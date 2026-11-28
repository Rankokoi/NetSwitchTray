using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NetSwitchTray.Models;

namespace NetSwitchTray.Services
{
    public sealed class SwitchCoordinatorOptions
    {
        public TimeSpan CommandReturnTimeout { get; set; }
        public TimeSpan StateConfirmTimeout { get; set; }
        public TimeSpan LinkReadyTimeout { get; set; }
        public TimeSpan ScheduledReadyTimeout { get; set; }
        public TimeSpan PollInterval { get; set; }
        public TimeSpan PostDisableStabilityDelay { get; set; }
        public TimeSpan RollbackVerifyTimeout { get; set; }

        public SwitchCoordinatorOptions()
        {
            CommandReturnTimeout = TimeSpan.FromSeconds(25);
            StateConfirmTimeout = TimeSpan.FromSeconds(12);
            LinkReadyTimeout = TimeSpan.FromSeconds(15);
            ScheduledReadyTimeout = TimeSpan.FromSeconds(25);
            PollInterval = TimeSpan.FromMilliseconds(500);
            PostDisableStabilityDelay = TimeSpan.FromMilliseconds(1500);
            RollbackVerifyTimeout = TimeSpan.FromSeconds(10);
        }
    }

    /// <summary>
    /// 网卡切换与保护状态机。
    /// </summary>
    public sealed class SwitchCoordinator
    {
        private readonly INetworkAdapterBackend _backend;
        private readonly SwitchCoordinatorOptions _options;
        private readonly SemaphoreSlim _operationGate = new SemaphoreSlim(1, 1);
        private readonly object _stateLock = new object();

        private string _slot1Name;
        private string _slot2Name;
        private Task<AdapterCommandResult> _pendingUnconfirmedOsTask;
        private SwitchPauseState _pauseState = SwitchPauseState.None;
        private SwitchProgress _progress = SwitchProgress.Idle;
        private NetworkSnapshot _latestSnapshot = NetworkSnapshot.Empty;

        public SwitchCoordinator(
            INetworkAdapterBackend backend,
            SwitchCoordinatorOptions options = null,
            string slot1Name = NetworkSnapshot.TelecomName,
            string slot2Name = NetworkSnapshot.MobileName)
        {
            _backend = backend;
            _options = options ?? new SwitchCoordinatorOptions();
            _slot1Name = string.IsNullOrWhiteSpace(slot1Name) ? NetworkSnapshot.TelecomName : slot1Name.Trim();
            _slot2Name = string.IsNullOrWhiteSpace(slot2Name) ? NetworkSnapshot.MobileName : slot2Name.Trim();
            _latestSnapshot = new NetworkSnapshot(
                AdapterState.Missing(_slot1Name),
                AdapterState.Missing(_slot2Name),
                DateTime.Now);
        }

        public string Slot1Name
        {
            get { lock (_stateLock) { return _slot1Name; } }
        }

        public string Slot2Name
        {
            get { lock (_stateLock) { return _slot2Name; } }
        }

        public void UpdateAdapterNames(string slot1Name, string slot2Name)
        {
            string s1 = string.IsNullOrWhiteSpace(slot1Name) ? NetworkSnapshot.TelecomName : slot1Name.Trim();
            string s2 = string.IsNullOrWhiteSpace(slot2Name) ? NetworkSnapshot.MobileName : slot2Name.Trim();
            lock (_stateLock)
            {
                _slot1Name = s1;
                _slot2Name = s2;
            }

            WindowsNetworkBackend winBackend = _backend as WindowsNetworkBackend;
            if (winBackend != null)
            {
                winBackend.SetAdapterNames(s1, s2);
            }

            Log(string.Format("已更新受管网卡配置：线路1=「{0}」，线路2=「{1}」。", s1, s2));
        }

        public Task<IList<string>> ListAllAdapterNamesAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            return _backend.ListAllAdapterNamesAsync(cancellationToken);
        }

        public event Action<NetworkSnapshot> SnapshotUpdated;
        public event Action<SwitchProgress> ProgressChanged;
        public event Action<SwitchPauseState> PauseStateChanged;
        public event Action<string> ActivityLogged;

        public NetworkSnapshot LatestSnapshot
        {
            get { lock (_stateLock) { return _latestSnapshot; } }
        }

        public SwitchProgress CurrentProgress
        {
            get { lock (_stateLock) { return _progress; } }
        }

        public SwitchPauseState PauseState
        {
            get { lock (_stateLock) { return _pauseState; } }
        }

        public bool IsBusy
        {
            get { return CurrentProgress.IsBusy; }
        }

        public bool IsPaused
        {
            get { return PauseState.IsPaused; }
        }

        public async Task<NetworkSnapshot> RefreshSnapshotAsync(
            CancellationToken cancellationToken = default(CancellationToken),
            bool forceDeepCheck = false)
        {
            WindowsNetworkBackend winBackend = _backend as WindowsNetworkBackend;
            NetworkSnapshot snapshot = (forceDeepCheck && winBackend != null)
                ? await winBackend.GetDeepSnapshotAsync(cancellationToken).ConfigureAwait(false)
                : await _backend.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            SetLatestSnapshot(snapshot);
            return snapshot;
        }

        public async Task<ResumeCheckResult> TryVerifyAndResumeAsync()
        {
            Task<AdapterCommandResult> pending;
            SwitchPauseState pause;
            lock (_stateLock)
            {
                pending = _pendingUnconfirmedOsTask;
                pause = _pauseState;
            }

            if (!pause.IsPaused)
            {
                NetworkSnapshot snap = await RefreshSnapshotAsync().ConfigureAwait(false);
                return new ResumeCheckResult(true, "当前未处于暂停状态，已刷新网卡实时状态。", snap);
            }

            if (pending != null && !pending.IsCompleted)
            {
                NetworkSnapshot snap = await RefreshSnapshotAsync().ConfigureAwait(false);
                string msg = string.Format(
                    "Windows 仍未结束「{0}」的{1}指令，为避免指令冲突将继续暂停切换。",
                    pause.AdapterName,
                    pause.OperationDescription);
                Log(msg);
                return new ResumeCheckResult(false, msg, snap);
            }

            NetworkSnapshot latest = await RefreshSnapshotAsync().ConfigureAwait(false);
            lock (_stateLock)
            {
                _pendingUnconfirmedOsTask = null;
            }
            SetPauseState(SwitchPauseState.None);

            string resumedMsg = string.Format("已重新核对 Windows 实时状态（当前：{0}），恢复切换功能。", latest.ModeDisplayName);
            Log(resumedMsg);
            return new ResumeCheckResult(true, resumedMsg, latest);
        }

        public async Task<SwitchResult> ExecuteSwitchAsync(
            SwitchAction action,
            bool isScheduled = false,
            string scheduledTimeText = null)
        {
            if (IsPaused)
            {
                NetworkSnapshot snap = await RefreshSnapshotAsync().ConfigureAwait(false);
                string msg = PauseState.Reason ?? "上一条网卡启停指令未获 Windows 确认，已暂停后续切换。";
                return new SwitchResult(SwitchOutcomeKind.RejectedBusyOrPaused, msg, snap, PauseState);
            }

            if (!await _operationGate.WaitAsync(0).ConfigureAwait(false))
            {
                return new SwitchResult(
                    SwitchOutcomeKind.RejectedBusyOrPaused,
                    "已有网卡切换正在后台执行，请等待当前操作完成。",
                    LatestSnapshot,
                    PauseState);
            }

            try
            {
                Exception caughtException = null;
                try
                {
                    if (IsPaused)
                    {
                        NetworkSnapshot snap = await RefreshSnapshotAsync().ConfigureAwait(false);
                        return new SwitchResult(
                            SwitchOutcomeKind.RejectedBusyOrPaused,
                            PauseState.Reason ?? "当前已暂停后续切换。",
                            snap,
                            PauseState);
                    }

                    switch (action)
                    {
                        case SwitchAction.ToMobile:
                            return await SwitchToSingleAsync(
                                Slot2Name,
                                Slot1Name,
                                action,
                                isScheduled,
                                scheduledTimeText).ConfigureAwait(false);

                        case SwitchAction.ToTelecom:
                            return await SwitchToSingleAsync(
                                Slot1Name,
                                Slot2Name,
                                action,
                                isScheduled,
                                scheduledTimeText).ConfigureAwait(false);

                        case SwitchAction.EnableBoth:
                            return await EnableBothAsync().ConfigureAwait(false);

                        default:
                            return new SwitchResult(SwitchOutcomeKind.FailedError, "未知的切换操作。", LatestSnapshot, PauseState);
                    }
                }
                catch (Exception ex)
                {
                    caughtException = ex;
                }

                NetworkSnapshot errSnap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                string errMsg = string.Format("切换过程发生异常：{0}", caughtException.Message);
                Log(errMsg);
                return new SwitchResult(SwitchOutcomeKind.FailedError, errMsg, errSnap, PauseState);
            }
            finally
            {
                SetProgress(SwitchProgress.Idle);
                _operationGate.Release();
            }
        }

        private async Task<SwitchResult> SwitchToSingleAsync(
            string targetName,
            string sourceName,
            SwitchAction action,
            bool isScheduled,
            string scheduledTimeText)
        {
            string timeLabel = string.IsNullOrWhiteSpace(scheduledTimeText) ? "18:30" : scheduledTimeText;
            string prefix = isScheduled ? string.Format("[{0} 定时] ", timeLabel) : string.Empty;
            SetProgress(new SwitchProgress(true, action, prefix + "正在读取网卡实时状态...", isScheduled));

            NetworkSnapshot initial = await RefreshSnapshotAsync(forceDeepCheck: true).ConfigureAwait(false);

            // 每日定时切换：仅当当前网络是源线路（另一条线）时才执行切换
            if (isScheduled)
            {
                int requiredSourceSlot = action == SwitchAction.ToMobile ? 1 : 2;
                if (!initial.IsCurrentNetworkSlot(requiredSourceSlot))
                {
                    string skipMsg = string.Format("{0}当前网络并非「{1}」（当前：{2}），已跳过本次切换。", prefix, sourceName, initial.ModeDisplayName);
                    Log(skipMsg);
                    return new SwitchResult(SwitchOutcomeKind.NoOpAlreadyInTargetState, skipMsg, initial, PauseState);
                }
            }

            AdapterState target = GetAdapter(initial, targetName);
            AdapterState source = GetAdapter(initial, sourceName);

            if (!target.Exists)
            {
                string missingMsg = string.Format("{0}未找到名为「{1}」的网卡，已取消切换。", prefix, targetName);
                Log(missingMsg);
                return new SwitchResult(SwitchOutcomeKind.FailedError, missingMsg, initial, PauseState);
            }

            bool targetWasOriginallyEnabled = target.IsEnabled;
            bool sourceWasOriginallyEnabled = source.Exists && source.IsEnabled;

            if (target.IsEnabled && (!source.Exists || !source.IsEnabled))
            {
                string noopMsg = string.Format("{0}当前已是仅「{1}」在线，无需切换。", prefix, targetName);
                Log(noopMsg);
                return new SwitchResult(SwitchOutcomeKind.NoOpAlreadyInTargetState, noopMsg, initial, PauseState);
            }

            // 步骤 1：如果目标网卡未启用，先启用它；若早已启用，只读取状态，不重复下发启用指令
            if (!targetWasOriginallyEnabled)
            {
                SetProgress(new SwitchProgress(true, action, string.Format("{0}正在启用「{1}」...", prefix, targetName), isScheduled));
                Log(string.Format("{0}「{1}」当前已停用，正在启用...", prefix, targetName));

                CommandProtectionOutcome enableOutcome = await ExecutePowerCommandWithProtectionAsync(targetName, true).ConfigureAwait(false);
                if (enableOutcome.Paused)
                {
                    NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                    return new SwitchResult(SwitchOutcomeKind.PausedUnconfirmedCommand, enableOutcome.Message, snap, PauseState);
                }

                if (!enableOutcome.Succeeded)
                {
                    NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                    string err = string.Format("{0}启用「{1}」失败：{2}，已保留原网卡状态。", prefix, targetName, enableOutcome.Message);
                    Log(err);
                    return new SwitchResult(SwitchOutcomeKind.FailedError, err, snap, PauseState);
                }
            }
            else
            {
                Log(string.Format("{0}「{1}」早已启用，仅读取其当前状态。", prefix, targetName));
            }

            // 步骤 2：停用原网卡前，确认目标网卡链路已就绪（定时切换额外验证有效 IP 和默认路由）
            string readyCheckDesc = isScheduled
                ? string.Format("{0}正在确认「{1}」链路、IP 与默认路由就绪...", prefix, targetName)
                : string.Format("{0}正在确认「{1}」链路已就绪...", prefix, targetName);
            SetProgress(new SwitchProgress(true, action, readyCheckDesc, isScheduled));

            TimeSpan readyTimeout = isScheduled ? _options.ScheduledReadyTimeout : _options.LinkReadyTimeout;
            AdapterState verifiedTarget = await WaitForTargetReadyAsync(targetName, isScheduled, readyTimeout).ConfigureAwait(false);

            if (!IsTargetHealthy(verifiedTarget, isScheduled))
            {
                NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                string detail = BuildUnreadyReason(verifiedTarget, isScheduled);
                string failMsg = sourceWasOriginallyEnabled
                    ? string.Format("{0}「{1}」{2}，已中止停用「{3}」以保护网络连接。", prefix, targetName, detail, sourceName)
                    : string.Format("{0}「{1}」{2}。", prefix, targetName, detail);
                Log(failMsg);
                return new SwitchResult(SwitchOutcomeKind.FailedTargetNotReady, failMsg, snap, PauseState);
            }

            // 步骤 3：停用原网卡
            if (sourceWasOriginallyEnabled)
            {
                AdapterState liveSource = await _backend.GetAdapterStateAsync(sourceName).ConfigureAwait(false);
                if (liveSource.Exists && liveSource.IsEnabled)
                {
                    SetProgress(new SwitchProgress(true, action, string.Format("{0}「{1}」已就绪，正在停用「{2}」...", prefix, targetName, sourceName), isScheduled));
                    Log(string.Format("{0}「{1}」已就绪，开始停用「{2}」...", prefix, targetName, sourceName));

                    CommandProtectionOutcome disableOutcome = await ExecutePowerCommandWithProtectionAsync(sourceName, false).ConfigureAwait(false);
                    if (disableOutcome.Paused)
                    {
                        NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                        return new SwitchResult(SwitchOutcomeKind.PausedUnconfirmedCommand, disableOutcome.Message, snap, PauseState);
                    }

                    if (!disableOutcome.Succeeded)
                    {
                        NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                        string err = string.Format("{0}停用「{1}」失败：{2}", prefix, sourceName, disableOutcome.Message);
                        Log(err);
                        return new SwitchResult(SwitchOutcomeKind.FailedError, err, snap, PauseState);
                    }
                }
            }

            // 步骤 4：复检目标网卡稳定性，若切换中目标线路失效，尝试恢复原网卡
            SetProgress(new SwitchProgress(true, action, string.Format("{0}正在复检「{1}」线路稳定性...", prefix, targetName), isScheduled));
            if (_options.PostDisableStabilityDelay > TimeSpan.Zero)
            {
                await Task.Delay(_options.PostDisableStabilityDelay).ConfigureAwait(false);
            }

            AdapterState postTarget = await _backend.GetAdapterStateAsync(targetName).ConfigureAwait(false);
            if (!IsTargetHealthy(postTarget, isScheduled))
            {
                string reason = BuildUnreadyReason(postTarget, isScheduled);
                Log(string.Format("{0}切换后检测到「{1}」失效（{2}）。", prefix, targetName, reason));

                if (sourceWasOriginallyEnabled)
                {
                    SetProgress(new SwitchProgress(true, action, string.Format("{0}「{1}」失效，正在尝试恢复「{2}」...", prefix, targetName, sourceName), isScheduled));
                    Log(string.Format("{0}正在尝试恢复原网卡「{1}」...", prefix, sourceName));

                    CommandProtectionOutcome rollbackOutcome = await ExecutePowerCommandWithProtectionAsync(sourceName, true).ConfigureAwait(false);
                    if (rollbackOutcome.Paused)
                    {
                        NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                        return new SwitchResult(
                            SwitchOutcomeKind.PausedUnconfirmedCommand,
                            string.Format("{0}「{1}」失效，恢复「{2}」时：{3}", prefix, targetName, sourceName, rollbackOutcome.Message),
                            snap,
                            PauseState);
                    }

                    if (rollbackOutcome.Succeeded)
                    {
                        await WaitForTargetReadyAsync(sourceName, false, _options.RollbackVerifyTimeout).ConfigureAwait(false);
                        NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                        string rolledBackMsg = string.Format("{0}切换中「{1}」线路失效（{2}），已自动恢复「{3}」。", prefix, targetName, reason, sourceName);
                        Log(rolledBackMsg);
                        return new SwitchResult(SwitchOutcomeKind.RolledBackAfterTargetFailure, rolledBackMsg, snap, PauseState);
                    }
                    else
                    {
                        NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                        string failRollbackMsg = string.Format("{0}切换中「{1}」线路失效，且恢复「{2}」失败：{3}", prefix, targetName, sourceName, rollbackOutcome.Message);
                        Log(failRollbackMsg);
                        return new SwitchResult(SwitchOutcomeKind.FailedRollbackAlsoFailed, failRollbackMsg, snap, PauseState);
                    }
                }

                NetworkSnapshot failedSnap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                return new SwitchResult(
                    SwitchOutcomeKind.FailedTargetNotReady,
                    string.Format("{0}切换后「{1}」线路失效（{2}）。", prefix, targetName, reason),
                    failedSnap,
                    PauseState);
            }

            NetworkSnapshot finalSnap = await RefreshSnapshotAsync().ConfigureAwait(false);
            string successMsg = string.Format("{0}已成功切换至仅「{1}」。", prefix, targetName);
            Log(successMsg);
            return new SwitchResult(SwitchOutcomeKind.Succeeded, successMsg, finalSnap, PauseState);
        }

        private async Task<SwitchResult> EnableBothAsync()
        {
            SetProgress(new SwitchProgress(true, SwitchAction.EnableBoth, "正在读取双网卡实时状态..."));
            NetworkSnapshot initial = await RefreshSnapshotAsync(forceDeepCheck: true).ConfigureAwait(false);

            if (!initial.Telecom.Exists || !initial.Mobile.Exists)
            {
                string missing = (!initial.Telecom.Exists && !initial.Mobile.Exists)
                    ? string.Format("未找到「{0}」与「{1}」网卡", Slot1Name, Slot2Name)
                    : (!initial.Telecom.Exists
                        ? string.Format("未找到「{0}」网卡", Slot1Name)
                        : string.Format("未找到「{0}」网卡", Slot2Name));
                Log(missing + "，无法同时启用。");
                return new SwitchResult(SwitchOutcomeKind.FailedError, missing + "，无法同时启用。", initial, PauseState);
            }

            if (initial.Telecom.IsEnabled && initial.Mobile.IsEnabled)
            {
                string msg = string.Format("「{0}」和「{1}」均已启用，无需重复操作。", Slot1Name, Slot2Name);
                Log(msg);
                return new SwitchResult(SwitchOutcomeKind.NoOpAlreadyInTargetState, msg, initial, PauseState);
            }

            AdapterState[] adapters = new AdapterState[] { initial.Telecom, initial.Mobile };
            foreach (AdapterState adapter in adapters)
            {
                if (adapter.IsEnabled)
                {
                    Log(string.Format("「{0}」早已启用，仅读取其当前状态。", adapter.Name));
                    continue;
                }

                SetProgress(new SwitchProgress(true, SwitchAction.EnableBoth, string.Format("正在启用「{0}」...", adapter.Name)));
                Log(string.Format("正在启用「{0}」...", adapter.Name));

                CommandProtectionOutcome outcome = await ExecutePowerCommandWithProtectionAsync(adapter.Name, true).ConfigureAwait(false);
                if (outcome.Paused)
                {
                    NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                    return new SwitchResult(SwitchOutcomeKind.PausedUnconfirmedCommand, outcome.Message, snap, PauseState);
                }

                if (!outcome.Succeeded)
                {
                    NetworkSnapshot snap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                    string err = string.Format("启用「{0}」失败：{1}", adapter.Name, outcome.Message);
                    Log(err);
                    return new SwitchResult(SwitchOutcomeKind.FailedError, err, snap, PauseState);
                }
            }

            NetworkSnapshot finalSnap = await RefreshSnapshotAsync().ConfigureAwait(false);
            string successMsg = string.Format("已同时启用「{0}」与「{1}」双线路。", Slot1Name, Slot2Name);
            Log(successMsg);
            return new SwitchResult(SwitchOutcomeKind.Succeeded, successMsg, finalSnap, PauseState);
        }

        /// <summary>
        /// 双启用状态下仅调整接口跃点数切换默认出口（不断网，目标跃点设为 10，另一条设为 100）。
        /// </summary>
        public async Task<SwitchResult> SetDefaultRouteByMetricAsync(bool toSlot2)
        {
            if (IsPaused)
            {
                NetworkSnapshot snap = await RefreshSnapshotAsync().ConfigureAwait(false);
                return new SwitchResult(SwitchOutcomeKind.RejectedBusyOrPaused, PauseState.Reason ?? "当前已暂停切换。", snap, PauseState);
            }

            if (!await _operationGate.WaitAsync(0).ConfigureAwait(false))
            {
                return new SwitchResult(
                    SwitchOutcomeKind.RejectedBusyOrPaused,
                    "已有切换操作正在执行，请稍候。",
                    LatestSnapshot,
                    PauseState);
            }

            try
            {
                Exception caught = null;
                try
                {
                    SwitchAction visualAction = toSlot2 ? SwitchAction.ToMobile : SwitchAction.ToTelecom;
                    SetProgress(new SwitchProgress(true, visualAction, "正在读取双线路跃点状态..."));

                    NetworkSnapshot snap = await RefreshSnapshotAsync(forceDeepCheck: false).ConfigureAwait(false);
                    if (snap.Mode != NetworkMode.BothEnabled)
                    {
                        string msg = "仅在双线路同时启用时支持改跃点切换默认出口。";
                        Log(msg);
                        return new SwitchResult(SwitchOutcomeKind.FailedError, msg, snap, PauseState);
                    }

                    AdapterState target = toSlot2 ? snap.Mobile : snap.Telecom;
                    AdapterState other = toSlot2 ? snap.Telecom : snap.Mobile;

                    if (!target.IsLinkReady || target.InterfaceIndex == 0u)
                    {
                        string msg = string.Format("「{0}」链路未就绪，无法设为默认出口。", target.Name);
                        Log(msg);
                        return new SwitchResult(SwitchOutcomeKind.FailedTargetNotReady, msg, snap, PauseState);
                    }

                    if (string.Equals(snap.ActiveDefaultAdapterName, target.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        string msg = string.Format("「{0}」已是当前默认网络，无需调整跃点。", target.Name);
                        Log(msg);
                        return new SwitchResult(SwitchOutcomeKind.NoOpAlreadyInTargetState, msg, snap, PauseState);
                    }

                    const int PreferredMetric = 10;
                    const int BackupMetric = 100;

                    SetProgress(new SwitchProgress(true, visualAction, string.Format("正在调整跃点，将默认网络切到「{0}」...", target.Name)));
                    Log(string.Format(
                        "开始无感改跃点切默认网络（固定互换 {0}/{1}）：目标「{2}」(IP={3}, 网关={4}, 原跃点={5}, IfIdx={6})，备用「{7}」(IP={8}, 网关={9}, 原跃点={10}, IfIdx={11})。",
                        PreferredMetric, BackupMetric,
                        target.Name, target.PrimaryIp ?? "-", target.Gateway ?? "-", target.DefaultRouteMetric.HasValue ? target.DefaultRouteMetric.Value.ToString() : "-", target.InterfaceIndex,
                        other.Name, other.PrimaryIp ?? "-", other.Gateway ?? "-", other.DefaultRouteMetric.HasValue ? other.DefaultRouteMetric.Value.ToString() : "-", other.InterfaceIndex));

                    // 固定互换：目标设为 10，备用设为 100，不再叠加滚雪球
                    AdapterCommandResult r1 = await _backend.SetInterfaceMetricAsync(target.InterfaceIndex, PreferredMetric).ConfigureAwait(false);
                    if (!r1.Succeeded)
                    {
                        NetworkSnapshot errSnap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                        string err = string.Format("设置「{0}」跃点失败：{1}", target.Name, r1.ErrorMessage);
                        Log(err);
                        return new SwitchResult(SwitchOutcomeKind.FailedError, err, errSnap, PauseState);
                    }

                    if (other.InterfaceIndex > 0u)
                    {
                        AdapterCommandResult r2 = await _backend.SetInterfaceMetricAsync(other.InterfaceIndex, BackupMetric).ConfigureAwait(false);
                        if (!r2.Succeeded)
                        {
                            Log(string.Format("设置备用网卡「{0}」跃点警告：{1}", other.Name, r2.ErrorMessage));
                        }
                    }

                    await Task.Delay(350).ConfigureAwait(false);
                    NetworkSnapshot finalSnap = await RefreshSnapshotAsync(forceDeepCheck: false).ConfigureAwait(false);
                    AdapterState finalTarget = toSlot2 ? finalSnap.Mobile : finalSnap.Telecom;
                    AdapterState finalOther = toSlot2 ? finalSnap.Telecom : finalSnap.Mobile;

                    // 兜底校验：仅当目标仍受外部路由惩罚导致总跃点不低于备线时，才补齐一次最小安全差值（且设上限，绝不无限递增）
                    if (other.InterfaceIndex > 0u &&
                        finalTarget.DefaultRouteMetric.HasValue &&
                        finalOther.DefaultRouteMetric.HasValue &&
                        finalOther.DefaultRouteMetric.Value <= finalTarget.DefaultRouteMetric.Value)
                    {
                        int safeBackup = Math.Min(999, finalTarget.DefaultRouteMetric.Value + 50);
                        await _backend.SetInterfaceMetricAsync(other.InterfaceIndex, safeBackup).ConfigureAwait(false);
                        await Task.Delay(250).ConfigureAwait(false);
                        finalSnap = await RefreshSnapshotAsync(forceDeepCheck: false).ConfigureAwait(false);
                        finalTarget = toSlot2 ? finalSnap.Mobile : finalSnap.Telecom;
                        finalOther = toSlot2 ? finalSnap.Telecom : finalSnap.Mobile;
                    }
                    string metricInfo = finalTarget.DefaultRouteMetric.HasValue
                        ? string.Format("（跃点 {0}，不断网）", finalTarget.DefaultRouteMetric.Value)
                        : "（不断网）";

                    Log(string.Format(
                        "改跃点完成：「{0}」跃点={1}，「{2}」跃点={3}，当前默认={4}（注：已建立的浏览器长连接需新建连接后生效）。",
                        finalTarget.Name, finalTarget.DefaultRouteMetric.HasValue ? finalTarget.DefaultRouteMetric.Value.ToString() : "-",
                        finalOther.Name, finalOther.DefaultRouteMetric.HasValue ? finalOther.DefaultRouteMetric.Value.ToString() : "-",
                        finalSnap.ActiveDefaultAdapterName ?? "-"));

                    string okMsg = string.Format("已将默认网络切到「{0}」{1}", target.Name, metricInfo);
                    return new SwitchResult(SwitchOutcomeKind.Succeeded, okMsg, finalSnap, PauseState);
                }
                catch (Exception ex)
                {
                    caught = ex;
                }

                NetworkSnapshot failSnap = await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                string failMsg = "调整跃点发生异常：" + caught.Message;
                Log(failMsg);
                return new SwitchResult(SwitchOutcomeKind.FailedError, failMsg, failSnap, PauseState);
            }
            finally
            {
                SetProgress(SwitchProgress.Idle);
                _operationGate.Release();
            }
        }

        private sealed class CommandProtectionOutcome
        {
            public bool Succeeded { get; private set; }
            public bool Paused { get; private set; }
            public string Message { get; private set; }

            public CommandProtectionOutcome(bool succeeded, bool paused, string message)
            {
                Succeeded = succeeded;
                Paused = paused;
                Message = message;
            }
        }

        private async Task<CommandProtectionOutcome> ExecutePowerCommandWithProtectionAsync(string adapterName, bool enable)
        {
            string opDesc = enable ? "启用" : "停用";

            Task<AdapterCommandResult> osCallTask = enable
                ? _backend.EnableAdapterAsync(adapterName)
                : _backend.DisableAdapterAsync(adapterName);

            Task completed = await Task.WhenAny(osCallTask, Task.Delay(_options.CommandReturnTimeout)).ConfigureAwait(false);
            if (completed != osCallTask)
            {
                string reason = string.Format(
                    "Windows 未在 {0} 秒内确认「{1}」{2}指令结束，已暂停后续切换以避免指令冲突。",
                    (int)_options.CommandReturnTimeout.TotalSeconds,
                    adapterName,
                    opDesc);

                var pauseState = new SwitchPauseState(
                    isPaused: true,
                    adapterName: adapterName,
                    operationDescription: opDesc,
                    reason: reason,
                    pausedAt: DateTime.Now,
                    hasPendingOsCall: true);

                lock (_stateLock)
                {
                    _pendingUnconfirmedOsTask = osCallTask;
                }
                SetPauseState(pauseState);
                Log(reason);

                Task continuation = osCallTask.ContinueWith(async t =>
                {
                    bool shouldUpdate = false;
                    SwitchPauseState updated = null;
                    lock (_stateLock)
                    {
                        if (ReferenceEquals(_pendingUnconfirmedOsTask, osCallTask))
                        {
                            _pendingUnconfirmedOsTask = null;
                            if (_pauseState.IsPaused)
                            {
                                updated = new SwitchPauseState(
                                    isPaused: true,
                                    adapterName: _pauseState.AdapterName,
                                    operationDescription: _pauseState.OperationDescription,
                                    reason: string.Format("Windows 延迟返回了「{0}」的{1}指令，请点击「重新检测」核对当前状态后恢复切换。", adapterName, opDesc),
                                    pausedAt: _pauseState.PausedAt,
                                    hasPendingOsCall: false);
                                shouldUpdate = true;
                            }
                        }
                    }

                    if (shouldUpdate && updated != null)
                    {
                        SetPauseState(updated);
                        Log(string.Format("后台滞留的「{0}」{1}指令已返回。", adapterName, opDesc));
                        await SafeRefreshSnapshotAsync().ConfigureAwait(false);
                    }
                }, TaskScheduler.Default);
                GC.KeepAlive(continuation);

                return new CommandProtectionOutcome(false, true, reason);
            }

            AdapterCommandResult cmdResult;
            try
            {
                cmdResult = await osCallTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new CommandProtectionOutcome(false, false, ex.Message);
            }

            if (!cmdResult.Succeeded)
            {
                return new CommandProtectionOutcome(false, false, cmdResult.ErrorMessage ?? "系统返回失败");
            }

            DateTime deadline = DateTime.UtcNow + _options.StateConfirmTimeout;
            while (true)
            {
                AdapterState current = await _backend.GetAdapterStateAsync(adapterName).ConfigureAwait(false);
                if (current.Exists && current.IsEnabled == enable)
                {
                    return new CommandProtectionOutcome(true, false, "OK");
                }

                if (DateTime.UtcNow >= deadline)
                {
                    string reason = string.Format(
                        "已下发「{0}」{1}指令，但 Windows 未在 {2} 秒内确认状态变更完成，已暂停后续切换以防指令冲突。",
                        adapterName,
                        opDesc,
                        (int)_options.StateConfirmTimeout.TotalSeconds);

                    SetPauseState(new SwitchPauseState(
                        isPaused: true,
                        adapterName: adapterName,
                        operationDescription: opDesc,
                        reason: reason,
                        pausedAt: DateTime.Now,
                        hasPendingOsCall: false));
                    Log(reason);
                    return new CommandProtectionOutcome(false, true, reason);
                }

                await Task.Delay(_options.PollInterval).ConfigureAwait(false);
            }
        }

        private async Task<AdapterState> WaitForTargetReadyAsync(
            string adapterName,
            bool requireIpAndRoute,
            TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            AdapterState latest = await _backend.GetAdapterStateAsync(adapterName).ConfigureAwait(false);

            while (!IsTargetHealthy(latest, requireIpAndRoute) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(_options.PollInterval).ConfigureAwait(false);
                latest = await _backend.GetAdapterStateAsync(adapterName).ConfigureAwait(false);
            }

            return latest;
        }

        public static bool IsTargetHealthy(AdapterState state, bool requireIpAndRoute)
        {
            if (!state.Exists || !state.IsEnabled || !state.IsLinkReady)
            {
                return false;
            }

            if (requireIpAndRoute)
            {
                return state.HasValidIp && state.HasDefaultRoute;
            }

            return true;
        }

        private static string BuildUnreadyReason(AdapterState state, bool requireIpAndRoute)
        {
            if (!state.Exists) return "未找到网卡";
            if (!state.IsEnabled) return "处于停用状态";
            if (!state.IsLinkReady) return "链路未就绪";
            if (requireIpAndRoute && !state.HasValidIp && !state.HasDefaultRoute) return "未获取到有效 IP 且无默认路由";
            if (requireIpAndRoute && !state.HasValidIp) return "未获取到有效 IP 地址";
            if (requireIpAndRoute && !state.HasDefaultRoute) return "未就绪默认路由";
            return "状态未就绪";
        }

        private AdapterState GetAdapter(NetworkSnapshot snapshot, string adapterName)
        {
            return string.Equals(adapterName, snapshot.Telecom.Name, StringComparison.OrdinalIgnoreCase)
                ? snapshot.Telecom
                : snapshot.Mobile;
        }

        private async Task<NetworkSnapshot> SafeRefreshSnapshotAsync()
        {
            try
            {
                return await RefreshSnapshotAsync().ConfigureAwait(false);
            }
            catch
            {
                return LatestSnapshot;
            }
        }

        private void SetLatestSnapshot(NetworkSnapshot snapshot)
        {
            lock (_stateLock)
            {
                _latestSnapshot = snapshot;
            }
            Action<NetworkSnapshot> handler = SnapshotUpdated;
            if (handler != null) handler(snapshot);
        }

        private void SetProgress(SwitchProgress progress)
        {
            lock (_stateLock)
            {
                _progress = progress;
            }
            Action<SwitchProgress> handler = ProgressChanged;
            if (handler != null) handler(progress);
        }

        private void SetPauseState(SwitchPauseState pauseState)
        {
            lock (_stateLock)
            {
                _pauseState = pauseState;
            }
            Action<SwitchPauseState> handler = PauseStateChanged;
            if (handler != null) handler(pauseState);
        }

        private void Log(string message)
        {
            Action<string> handler = ActivityLogged;
            if (handler != null) handler(message);
        }
    }
}
