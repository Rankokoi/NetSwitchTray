using System;
using System.Drawing;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NetSwitchTray.Models;
using NetSwitchTray.Services;

namespace NetSwitchTray.UI
{
    internal sealed partial class MainForm
    {
        // === 融合网卡卡片交互 ===
        private void UpdateUnifiedCardState(UnifiedAdapterCard card, NetworkSnapshot snap, int slotIndex, bool locked)
        {
            AdapterState self = slotIndex == 1 ? snap.Telecom : snap.Mobile;
            AdapterState other = slotIndex == 1 ? snap.Mobile : snap.Telecom;

            bool isBoth = snap.Mode == NetworkMode.BothEnabled;
            bool isSelfOnly = (slotIndex == 1 && snap.Mode == NetworkMode.TelecomOnly) ||
                              (slotIndex == 2 && snap.Mode == NetworkMode.MobileOnly);
            bool isPrimary = snap.IsCurrentNetworkSlot(slotIndex);

            bool toggleInteractive = !locked && self.Exists && !isSelfOnly;
            string bottomText;
            bool bottomIsPrimaryStatus = false;
            bool bottomClickable = false;

            if (!self.Exists)
            {
                bottomText = "未找到网卡";
            }
            else if (isBoth)
            {
                if (isPrimary)
                {
                    bottomText = "● 当前默认出口";
                    bottomIsPrimaryStatus = true;
                }
                else if (self.IsLinkReady)
                {
                    bottomText = "设为默认（零断流）";
                    bottomClickable = !locked;
                }
                else
                {
                    bottomText = "等待链路就绪";
                }
            }
            else if (isSelfOnly)
            {
                bottomText = "● 当前唯一在线";
                bottomIsPrimaryStatus = true;
            }
            else
            {
                // 当前网卡未启用：1 键直切到本线路（若另一条在线则会安全切过来）
                bottomText = other.Exists && other.IsEnabled
                    ? ("切到" + self.Name)
                    : ("启用" + self.Name);
                bottomClickable = !locked;
            }

            card.UpdateState(self, toggleInteractive, bottomText, bottomIsPrimaryStatus, bottomClickable);

            string tip;
            if (isBoth && !isPrimary && self.IsLinkReady)
            {
                tip = string.Format("右上角开关可单独停用「{0}」；点击底部按钮可无感改跃点设为默认出口", self.Name);
            }
            else if (isSelfOnly)
            {
                tip = string.Format("「{0}」为当前唯一在线线路；可打开另一张卡的开关启用双线", self.Name);
            }
            else if (!self.IsEnabled && self.Exists)
            {
                tip = string.Format("打开右上角开关可同时启用双线；点击底部「切到{0}」可一键切为单线", self.Name);
            }
            else
            {
                tip = string.Format("当前默认出口为「{0}」；关闭右上角开关可停用此网卡", self.Name);
            }
            _toolTip.SetToolTip(card, tip);
        }

        private async Task HandleCardToggleClickedAsync(int slotIndex)
        {
            if (_coordinator.IsBusy || _coordinator.PauseState.IsPaused) return;

            NetworkSnapshot snap = _coordinator.LatestSnapshot;
            AdapterState self = slotIndex == 1 ? snap.Telecom : snap.Mobile;
            if (!self.Exists)
            {
                ShowToast("未找到名为「" + self.Name + "」的网卡", "!", DarkTheme.Warning, DarkTheme.BannerWarningBg);
                return;
            }

            if (snap.Mode == NetworkMode.BothEnabled)
            {
                // 双启用时关闭本卡开关 => 保留另一条线
                SwitchAction action = slotIndex == 1 ? SwitchAction.ToMobile : SwitchAction.ToTelecom;
                await TriggerSwitchAsync(action, false);
                return;
            }

            bool isSelfOnly = (slotIndex == 1 && snap.Mode == NetworkMode.TelecomOnly) ||
                              (slotIndex == 2 && snap.Mode == NetworkMode.MobileOnly);
            if (isSelfOnly)
            {
                ShowToast("至少保留一条在线线路，请先开启另一张网卡", "i", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
                return;
            }

            if (snap.Mode == NetworkMode.TelecomOnly || snap.Mode == NetworkMode.MobileOnly)
            {
                // 另一条已在线，打开本卡开关 => 同时启用双线
                await TriggerSwitchAsync(SwitchAction.EnableBoth, false);
            }
            else
            {
                // 两条都停用，打开本卡 => 启用本卡
                SwitchAction action = slotIndex == 1 ? SwitchAction.ToTelecom : SwitchAction.ToMobile;
                await TriggerSwitchAsync(action, false);
            }
        }

        private async Task HandleCardPrimaryActionClickedAsync(int slotIndex)
        {
            if (_coordinator.IsBusy || _coordinator.PauseState.IsPaused) return;

            NetworkSnapshot snap = _coordinator.LatestSnapshot;
            if (snap.Mode == NetworkMode.BothEnabled)
            {
                await TriggerMetricDefaultSwitchAsync(slotIndex == 2);
            }
            else
            {
                SwitchAction action = slotIndex == 1 ? SwitchAction.ToTelecom : SwitchAction.ToMobile;
                await TriggerSwitchAsync(action, false);
            }
        }

        // === 原地公网出口探测 ===
        private async Task TriggerPublicIpProbeAsync()
        {
            if (Interlocked.CompareExchange(ref _probeInFlight, 1, 0) != 0) return;

            PostToUi(() => _ipStrip.SetProbing());

            try
            {
                NetworkSnapshot snap = _coordinator.LatestSnapshot;
                string gw1 = snap.Telecom.IsLinkReady ? snap.Telecom.Gateway : string.Empty;
                string gw2 = snap.Mobile.IsLinkReady ? snap.Mobile.Gateway : string.Empty;

                PublicIpProbeResult result = await PublicIpProbeService.ProbeAsync(
                    _settings.Slot1AdapterName, gw1,
                    _settings.Slot2AdapterName, gw2);

                _logger.Info("公网出口探测：" + result.BuildCompactSummary());

                PostToUi(() =>
                {
                    if (result.Success)
                    {
                        _lastProbedPublicIp = result.PublicIp;
                        string compact = string.IsNullOrWhiteSpace(result.LocationAndIsp)
                            ? result.PublicIp
                            : string.Format("{0} · {1}", result.PublicIp, result.LocationAndIsp);
                        if (result.DnsLatencyMs.HasValue)
                        {
                            compact = string.Format("{0} · {1}ms", compact, result.DnsLatencyMs.Value);
                        }

                        _ipStrip.SetResult(true, compact, true);
                        string tip = "点击文字可复制公网 IP：" + result.PublicIp;
                        if (!string.IsNullOrWhiteSpace(result.PublicIpv6))
                        {
                            tip = tip + "\nIPv6：" + result.PublicIpv6;
                        }
                        if (!string.IsNullOrWhiteSpace(result.GatewayLatencyText))
                        {
                            tip = tip + "\n路由延迟：" + result.GatewayLatencyText;
                        }
                        _toolTip.SetToolTip(_ipStrip, tip);
                    }
                    else
                    {
                        _lastProbedPublicIp = string.Empty;
                        _ipStrip.SetResult(false, result.ErrorMessage, false);
                        _toolTip.SetToolTip(_ipStrip, "点击右侧「重测」重新探测公网出口");
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.Warn("公网出口探测异常：" + ex.Message);
                PostToUi(() => _ipStrip.SetResult(false, "公网探测发生异常", false));
            }
            finally
            {
                Interlocked.Exchange(ref _probeInFlight, 0);
            }
        }

        private void CopyProbedPublicIpToClipboard()
        {
            if (string.IsNullOrWhiteSpace(_lastProbedPublicIp)) return;
            try
            {
                Clipboard.SetText(_lastProbedPublicIp);
                ShowToast("已复制公网 IP：" + _lastProbedPublicIp, "✓", DarkTheme.Success, DarkTheme.BannerSuccessBg);
            }
            catch
            {
                ShowToast("复制到剪贴板失败", "!", DarkTheme.Warning, DarkTheme.BannerWarningBg);
            }
        }

        // === 2x2 快捷控制磁贴 ===
        private void RefreshAllQuickTiles()
        {
            RefreshAutoStartTile();
            RefreshScheduleTile();
            RefreshFailoverTile();
            RefreshHotkeyTile();
        }

        private void RefreshAutoStartTile()
        {
            bool on = StartupManager.IsAutoStartEnabled();
            _autoStartTile.UpdateTile(on, "免 UAC 自启", on ? "计划任务静默收托盘" : "已关闭 · 点击开启");
            _toolTip.SetToolTip(_autoStartTile, on
                ? "已开启：登录 Windows 时免 UAC 静默以管理员启动并收进托盘（点击关闭）"
                : "点击开启免 UAC 计划任务开机自启");
        }

        private void RefreshScheduleTile()
        {
            bool r1 = _scheduleService.Enabled;
            bool r2 = _scheduleService2.Enabled;
            bool anyOn = r1 || r2;

            string sub;
            if (r1 && r2)
            {
                sub = string.Format("{0}{1} · {2}{3}",
                    _scheduleService.TargetTimeText,
                    GetCompactModeArrow(_settings.DailySwitchTargetSlot),
                    _scheduleService2.TargetTimeText,
                    GetCompactModeArrow(_settings.DailySwitch2TargetSlot));
            }
            else if (r1)
            {
                sub = string.Format("{0} → {1}", _scheduleService.TargetTimeText, GetDailyModeShortLabel(_settings.DailySwitchTargetSlot));
            }
            else if (r2)
            {
                sub = string.Format("{0} → {1}", _scheduleService2.TargetTimeText, GetDailyModeShortLabel(_settings.DailySwitch2TargetSlot));
            }
            else
            {
                sub = "已关闭 · 点 ⚙ 配置定时";
            }

            _scheduleTile.UpdateTile(anyOn, "定时切换", sub);
            _toolTip.SetToolTip(_scheduleTile, anyOn
                ? string.Format("早晚定时已启用（{0}）\n点磁贴一键关闭，点右侧 ⚙ 精细配置早晚双定时", sub)
                : "早晚定时未开启\n点磁贴快速开启定时 ①，点右侧 ⚙ 配置时间与零断流模式");
        }

        private void RefreshFailoverTile()
        {
            bool on = _failoverGuard.Enabled;
            string raw = _failoverGuard.GetStatusSummary();
            string sub;
            if (!on)
            {
                sub = "已关闭 · 双启用生效";
            }
            else if (raw.Contains("连通异常"))
            {
                sub = raw.Replace("守护中 · ", string.Empty);
            }
            else if (raw.Contains("冷却"))
            {
                sub = raw.Replace("刚完成自动切备线 · ", string.Empty);
            }
            else
            {
                sub = "Failover 15秒探活";
            }

            _failoverTile.UpdateTile(on, "断网守护", sub);
            _toolTip.SetToolTip(_failoverTile, raw);
        }

        private string GetConfiguredHotkeyLabel()
        {
            return GlobalHotkeyManager.FormatShortcut(_settings.GlobalHotkeyModifiers, (Keys)_settings.GlobalHotkeyKey);
        }

        private void RefreshHotkeyTile()
        {
            bool active = _settings.GlobalHotkeyEnabled && _hotkeyManager.IsRegistered;
            string shortcut = GetConfiguredHotkeyLabel();
            _hotkeyTile.UpdateTile(
                active,
                "全局热键",
                active ? (shortcut + " · 已开启") : (shortcut + " · 已关闭"));
            _toolTip.SetToolTip(_hotkeyTile, active
                ? string.Format("全局热键已开启：任意窗口按 {0} 秒切电信/移动\n点磁贴关闭，点右侧 ⚙ 自定义快捷键", shortcut)
                : string.Format("当前配置热键：{0}（未开启）\n点磁贴一键开启，点右侧 ⚙ 自定义快捷键", shortcut));
        }

        private void OnAutoStartTileClicked()
        {
            bool desired = !StartupManager.IsAutoStartEnabled();
            string error;
            if (!StartupManager.SetAutoStartEnabled(desired, out error))
            {
                _logger.Error("设置开机自启失败：" + (error ?? "未知错误"));
                SetStickyAlert("开机自启设置失败", error ?? "无法更新 Windows 启动项。", DarkTheme.BannerErrorBg, DarkTheme.Danger, DarkTheme.Danger);
                UpdateAlertBarVisibility(_coordinator.CurrentProgress, _coordinator.PauseState);
                RefreshAutoStartTile();
                return;
            }

            RefreshAutoStartTile();
            _logger.Info(desired ? "已开启免 UAC 开机自启（Windows 计划任务 HighestAvailable --tray）。" : "已关闭开机自启。");
            ShowToast(
                desired ? "已开启免 UAC 开机自启（计划任务）" : "已关闭开机自启",
                desired ? "✓" : "i",
                desired ? DarkTheme.Success : DarkTheme.DualAccent,
                desired ? DarkTheme.BannerSuccessBg : DarkTheme.BannerInfoBg);
        }

        private void OnScheduleTileClicked()
        {
            bool anyOn = _scheduleService.Enabled || _scheduleService2.Enabled;
            if (anyOn)
            {
                _settings.DailySwitchToMobileEnabled = false;
                _settings.DailySwitch2Enabled = false;
                _scheduleService.SetEnabled(false);
                _scheduleService2.SetEnabled(false);
                SettingsStore.Save(_settings);
                RefreshScheduleTile();
                _settingsPage.RefreshAllUi();
                _logger.Info("已通过快捷磁贴一键关闭早晚定时切换。");
                ShowToast("已关闭定时切换（点 ⚙ 可在设置页调整）", "i", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
            }
            else
            {
                _settings.DailySwitchToMobileEnabled = true;
                _scheduleService.SetEnabled(true);
                SettingsStore.Save(_settings);
                RefreshScheduleTile();
                _settingsPage.RefreshAllUi();
                string summary = string.Format("{0} → {1}", _scheduleService.TargetTimeText, GetDailyModeShortLabel(_settings.DailySwitchTargetSlot));
                _logger.Info("已通过快捷磁贴开启定时 ①：" + summary);
                ShowToast("已开启定时：" + summary, "✓", DarkTheme.Success, DarkTheme.BannerSuccessBg);
            }
        }

        private void OnFailoverTileClicked()
        {
            bool next = !_failoverGuard.Enabled;
            _settings.FailoverGuardEnabled = next;
            SettingsStore.Save(_settings);

            _failoverGuard.SetEnabled(next);
            RefreshFailoverTile();

            _logger.Info(next
                ? "已开启双线断网自动切备线守护（Failover，双启用时每 15 秒探活）。"
                : "已关闭双线断网自动切备线守护。");
            ShowToast(
                next ? "已开启断网自动切备线守护" : "已关闭断网自动切备线守护",
                next ? "✓" : "i",
                next ? DarkTheme.Success : DarkTheme.DualAccent,
                next ? DarkTheme.BannerSuccessBg : DarkTheme.BannerInfoBg);
        }

        private void OnHotkeyTileClicked()
        {
            bool nextEnabled = !_settings.GlobalHotkeyEnabled;
            _settings.GlobalHotkeyEnabled = nextEnabled;
            SettingsStore.Save(_settings);

            SyncGlobalHotkeyRegistration(notifyOnFailure: true);
            _settingsPage.RefreshAllUi();
            string shortcut = GetConfiguredHotkeyLabel();

            if (nextEnabled && _hotkeyManager.IsRegistered)
            {
                ShowToast("已开启全局热键 " + shortcut, "✓", DarkTheme.Success, DarkTheme.BannerSuccessBg);
            }
            else if (!nextEnabled)
            {
                _logger.Info("已关闭全局切线热键 " + shortcut + "。");
                ShowToast("已关闭全局热键 " + shortcut, "i", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
            }
        }

        private void OnInlineHotkeyRecordingChanged(bool isRecording)
        {
            if (isRecording)
            {
                // 录制期间暂时注销旧热键，避免按下原组合键直接触发切线
                _hotkeyManager.Unregister();
            }
            else
            {
                SyncGlobalHotkeyRegistration(notifyOnFailure: false);
            }
        }

        private void OnInlineHotkeyUpdated(uint modifiers, Keys key)
        {
            _settings.GlobalHotkeyModifiers = modifiers;
            _settings.GlobalHotkeyKey = (int)key;
            _settings.GlobalHotkeyEnabled = true;
            SettingsStore.Save(_settings);

            SyncGlobalHotkeyRegistration(notifyOnFailure: true);
            _settingsPage.RefreshAllUi();

            if (_hotkeyManager.IsRegistered)
            {
                string shortcut = GetConfiguredHotkeyLabel();
                _logger.Info("用户自定义全局热键已保存并启用：" + shortcut + "。");
                ShowToast("全局热键已更新为 " + shortcut, "✓", DarkTheme.Success, DarkTheme.BannerSuccessBg);
            }
        }

        private void SyncGlobalHotkeyRegistration(bool notifyOnFailure)
        {
            if (!_settings.GlobalHotkeyEnabled)
            {
                _hotkeyManager.Unregister();
                RefreshHotkeyTile();
                return;
            }

            if (!IsHandleCreated) return;

            string err;
            if (_hotkeyManager.TryRegister(Handle, _settings.GlobalHotkeyModifiers, (Keys)_settings.GlobalHotkeyKey, out err))
            {
                _logger.Info("已注册全局切线热键：" + _hotkeyManager.DisplayShortcut + "。");
            }
            else
            {
                _settings.GlobalHotkeyEnabled = false;
                SettingsStore.Save(_settings);
                _logger.Warn(err);
                if (notifyOnFailure)
                {
                    ShowToast(string.Format("热键 {0} 已被其他软件占用", GetConfiguredHotkeyLabel()), "!", DarkTheme.Warning, DarkTheme.BannerWarningBg);
                }
            }
            RefreshHotkeyTile();
        }

        // === 定时调度 & 快捷切线执行 ===
        private string GetDailyModeShortLabel(int mode)
        {
            switch (mode)
            {
                case DailyTargetModes.MetricSlot1: return "默认" + _settings.Slot1AdapterName;
                case DailyTargetModes.MetricSlot2: return "默认" + _settings.Slot2AdapterName;
                case DailyTargetModes.Slot1Only: return "仅" + _settings.Slot1AdapterName;
                case DailyTargetModes.Slot2Only: return "仅" + _settings.Slot2AdapterName;
                default: return "双线路";
            }
        }

        private string GetCompactModeArrow(int mode)
        {
            switch (mode)
            {
                case DailyTargetModes.MetricSlot1:
                case DailyTargetModes.Slot1Only:
                    return "→" + _settings.Slot1AdapterName;
                case DailyTargetModes.MetricSlot2:
                case DailyTargetModes.Slot2Only:
                    return "→" + _settings.Slot2AdapterName;
                default:
                    return "→双线";
            }
        }

        private async Task CheckAndExecuteScheduleRuleAsync(int ruleIndex)
        {
            DailyScheduleService svc = ruleIndex == 2 ? _scheduleService2 : _scheduleService;
            bool skippedDueToMiss;
            bool shouldTrigger = svc.CheckShouldTrigger(out skippedDueToMiss);

            string tag = ruleIndex == 2 ? "定时 ②" : "定时 ①";
            string timeText = svc.TargetTimeText;

            if (skippedDueToMiss)
            {
                RefreshScheduleTile();
                _logger.Info(string.Format("检测到系统休眠或时间跳跃，已错过今日 {0}（{1}），当天跳过。", tag, timeText));
                ShowToast(string.Format("已错过今日 {0}（{1}），当天跳过", tag, timeText), "i", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
                return;
            }

            if (!shouldTrigger) return;

            RefreshScheduleTile();
            int mode = ruleIndex == 2 ? _settings.DailySwitch2TargetSlot : _settings.DailySwitchTargetSlot;
            _logger.Info(string.Format("命中每日 {0}（{1}），目标：{2}。", tag, timeText, GetDailyModeShortLabel(mode)));

            if (mode == DailyTargetModes.MetricSlot1 || mode == DailyTargetModes.MetricSlot2)
            {
                await ExecuteScheduledMetricDefaultAsync(mode == DailyTargetModes.MetricSlot2, timeText);
            }
            else
            {
                SwitchAction action = mode == DailyTargetModes.EnableBoth
                    ? SwitchAction.EnableBoth
                    : (mode == DailyTargetModes.Slot1Only ? SwitchAction.ToTelecom : SwitchAction.ToMobile);
                await TriggerSwitchAsync(action, true, timeText);
            }
        }

        private async Task ExecuteScheduledMetricDefaultAsync(bool toSlot2, string timeLabel)
        {
            _failoverGuard.ResetState();
            NetworkSnapshot snap = await _coordinator.RefreshSnapshotAsync(forceDeepCheck: false);
            string targetName = toSlot2 ? _settings.Slot2AdapterName : _settings.Slot1AdapterName;
            int targetSlot = toSlot2 ? 2 : 1;

            if (snap.IsCurrentNetworkSlot(targetSlot))
            {
                _logger.Info(string.Format("[{0} 定时] 当前默认网络已是「{1}」，无需调整。", timeLabel, targetName));
                return;
            }

            if (snap.Mode != NetworkMode.BothEnabled)
            {
                _logger.Info(string.Format("[{0} 定时] 当前未双启用，先开启双线再改跃点至「{1}」...", timeLabel, targetName));
                SwitchResult enableRes = await _coordinator.ExecuteSwitchAsync(SwitchAction.EnableBoth, true, timeLabel);
                if (!enableRes.IsSuccess)
                {
                    PostToUi(() =>
                    {
                        HandleSwitchResultFeedback(enableRes);
                        ApplyUiState(enableRes.LatestSnapshot, _coordinator.CurrentProgress, enableRes.PauseState);
                        if (!Visible) _tray.ShowBalloon("双线网卡切换", enableRes.Message, ToolTipIcon.Warning);
                    });
                    return;
                }
                await Task.Delay(1200);
            }

            await TriggerMetricDefaultSwitchAsync(toSlot2, showBalloonWhenHidden: true, prefixLabel: string.Format("[{0} 定时] ", timeLabel));
        }

        private async Task HandleFailoverTriggeredAsync(bool switchToSlot2, string reason)
        {
            await TriggerMetricDefaultSwitchAsync(switchToSlot2, showBalloonWhenHidden: true, prefixLabel: "[断网守护] ");
        }

        private async Task HandleQuickToggleAsync(string triggerSource)
        {
            if (_coordinator.IsBusy || _coordinator.PauseState.IsPaused)
            {
                if (!Visible)
                {
                    _tray.ShowBalloon("双线网卡切换", "当前正在切换或处于暂停保护状态，请稍后再试。", ToolTipIcon.Info);
                }
                return;
            }

            NetworkSnapshot snap = await _coordinator.RefreshSnapshotAsync(forceDeepCheck: false);
            _logger.Info(string.Format("收到快捷切线触发（来源：{0}，当前状态：{1}）。", triggerSource, snap.ModeDisplayName));

            if (snap.Mode == NetworkMode.BothEnabled)
            {
                bool toSlot2 = !snap.IsCurrentNetworkSlot(2);
                await TriggerMetricDefaultSwitchAsync(toSlot2, showBalloonWhenHidden: true, prefixLabel: string.Format("[{0}] ", triggerSource));
            }
            else if (snap.Mode == NetworkMode.TelecomOnly)
            {
                await TriggerSwitchAsync(SwitchAction.ToMobile, false, null, showBalloonWhenHidden: true);
            }
            else if (snap.Mode == NetworkMode.MobileOnly)
            {
                await TriggerSwitchAsync(SwitchAction.ToTelecom, false, null, showBalloonWhenHidden: true);
            }
            else
            {
                await TriggerSwitchAsync(SwitchAction.EnableBoth, false, null, showBalloonWhenHidden: true);
            }
        }

        // === 窗口位置记忆 & 切线清空旧出口 & 卡片实时网速 & 静态路由分流 ===
        private void RestoreSavedWindowPosition()
        {
            if (!_settings.WindowLeft.HasValue || !_settings.WindowTop.HasValue) return;
            var savedRect = new Rectangle(_settings.WindowLeft.Value, _settings.WindowTop.Value, Width, Height);

            bool visibleOnAnyScreen = false;
            foreach (Screen scr in Screen.AllScreens)
            {
                Rectangle inter = Rectangle.Intersect(scr.WorkingArea, savedRect);
                if (inter.Width >= S(80) && inter.Height >= S(46))
                {
                    visibleOnAnyScreen = true;
                    break;
                }
            }

            if (visibleOnAnyScreen)
            {
                StartPosition = FormStartPosition.Manual;
                Location = new Point(_settings.WindowLeft.Value, _settings.WindowTop.Value);
            }
        }

        private void SaveCurrentWindowPosition()
        {
            if (!Visible || WindowState != FormWindowState.Normal) return;
            if (_settings.WindowLeft == Location.X && _settings.WindowTop == Location.Y) return;
            _settings.WindowLeft = Location.X;
            _settings.WindowTop = Location.Y;
            SettingsStore.Save(_settings);
        }

        private void MarkPublicIpStripStale()
        {
            if (string.IsNullOrEmpty(_lastProbedPublicIp)) return;
            _lastProbedPublicIp = string.Empty;
            _ipStrip.SetIdle("线路已切换，点右侧「查出口」核对新出口");
            _toolTip.SetToolTip(_ipStrip, "线路已变更，点击右侧「查出口」重新探测公网 IP 与延迟");
        }

        private void SampleLiveTrafficSpeeds()
        {
            if (!Visible || IsDisposed || _cleanedUp) return;

            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                long rx1 = 0, tx1 = 0, rx2 = 0, tx2 = 0;
                bool found1 = false, found2 = false;

                foreach (NetworkInterface nic in nics)
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (!found1 && string.Equals(nic.Name, _settings.Slot1AdapterName, StringComparison.OrdinalIgnoreCase))
                    {
                        IPv4InterfaceStatistics stats = nic.GetIPv4Statistics();
                        rx1 = stats.BytesReceived;
                        tx1 = stats.BytesSent;
                        found1 = true;
                    }
                    else if (!found2 && string.Equals(nic.Name, _settings.Slot2AdapterName, StringComparison.OrdinalIgnoreCase))
                    {
                        IPv4InterfaceStatistics stats = nic.GetIPv4Statistics();
                        rx2 = stats.BytesReceived;
                        tx2 = stats.BytesSent;
                        found2 = true;
                    }
                }

                DateTime nowUtc = DateTime.UtcNow;
                if (_hasTrafficSample)
                {
                    double elapsed = (nowUtc - _lastTrafficSampleUtc).TotalSeconds;
                    if (elapsed >= 0.4)
                    {
                        if (found1)
                        {
                            double rxBps = Math.Max(0d, (rx1 - _lastSlot1Rx) / elapsed);
                            double txBps = Math.Max(0d, (tx1 - _lastSlot1Tx) / elapsed);
                            bool active;
                            _slot1Card.UpdateLiveSpeed(FormatCompactSpeed(rxBps, txBps, out active), active);
                        }
                        else
                        {
                            _slot1Card.UpdateLiveSpeed(string.Empty, false);
                        }

                        if (found2)
                        {
                            double rxBps = Math.Max(0d, (rx2 - _lastSlot2Rx) / elapsed);
                            double txBps = Math.Max(0d, (tx2 - _lastSlot2Tx) / elapsed);
                            bool active;
                            _slot2Card.UpdateLiveSpeed(FormatCompactSpeed(rxBps, txBps, out active), active);
                        }
                        else
                        {
                            _slot2Card.UpdateLiveSpeed(string.Empty, false);
                        }
                    }
                }

                _lastSlot1Rx = rx1;
                _lastSlot1Tx = tx1;
                _lastSlot2Rx = rx2;
                _lastSlot2Tx = tx2;
                _lastTrafficSampleUtc = nowUtc;
                _hasTrafficSample = true;
            }
            catch
            {
                // 网卡切换过渡期静默忽略
            }
        }

        private static string FormatCompactSpeed(double rxBytesPerSec, double txBytesPerSec, out bool isActiveTraffic)
        {
            bool showUpload = txBytesPerSec > rxBytesPerSec && txBytesPerSec >= 20480d;
            double bps = showUpload ? txBytesPerSec : rxBytesPerSec;
            string arrow = showUpload ? "↑ " : "↓ ";
            isActiveTraffic = bps >= 51200d; // >= 50 KB/s 高亮提示

            if (bps >= 1048576d)
            {
                return string.Format("{0}{1:0.0}M", arrow, bps / 1048576d);
            }
            if (bps >= 1024d)
            {
                return string.Format("{0}{1:0}K", arrow, bps / 1024d);
            }
            return string.Format("{0}{1:0}B", arrow, bps);
        }
    }
}
