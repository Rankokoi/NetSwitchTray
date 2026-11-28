using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NetSwitchTray.Models;

namespace NetSwitchTray.Services
{
    /// <summary>
    /// 双线断网自动切备线守护（Failover Guard）：
    /// - 仅在开启且当前处于「双线同时启用」并明确存在主/备路由时低频运行（每 15 秒一次）。
    /// - 采用 TCP:53 双公网 DNS（223.5.5.5 / 119.29.29.29）探活，避免运营商禁 ICMP 导致误判。
    /// - 连续 3 次（约 45 秒）均不可达才触发改跃点切到备线，并附带 120 秒防震荡冷却期。
    /// </summary>
    public sealed class FailoverGuardService : IDisposable
    {
        private const int ProbeIntervalMs = 15000;
        private const int TcpConnectTimeoutMs = 2500;
        private const int ConsecutiveFailuresThreshold = 3;
        private const int CooldownSeconds = 120;

        private readonly Func<NetworkSnapshot> _snapshotProvider;
        private readonly Func<bool> _isBusyOrPausedProvider;
        private readonly object _lock = new object();
        private readonly Timer _timer;

        private bool _enabled;
        private int _consecutiveFailures;
        private int _probeInFlight;
        private DateTime _cooldownUntilUtc = DateTime.MinValue;
        private bool _disposed;

        public event Action<bool, string> FailoverTriggered;
        public event Action<string> StatusChanged;
        public event Action<string> ActivityLogged;

        public FailoverGuardService(
            bool enabled,
            Func<NetworkSnapshot> snapshotProvider,
            Func<bool> isBusyOrPausedProvider)
        {
            _enabled = enabled;
            _snapshotProvider = snapshotProvider;
            _isBusyOrPausedProvider = isBusyOrPausedProvider;
            _timer = new Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        }

        public bool Enabled
        {
            get { lock (_lock) { return _enabled; } }
        }

        public void Start()
        {
            if (_disposed) return;
            _timer.Change(ProbeIntervalMs, ProbeIntervalMs);
        }

        public void SetEnabled(bool enabled)
        {
            lock (_lock)
            {
                _enabled = enabled;
                _consecutiveFailures = 0;
                _cooldownUntilUtc = DateTime.MinValue;
            }
            RaiseStatusChanged(GetStatusSummary());
        }

        public void ResetState()
        {
            lock (_lock)
            {
                _consecutiveFailures = 0;
            }
            RaiseStatusChanged(GetStatusSummary());
        }

        public string GetStatusSummary()
        {
            lock (_lock)
            {
                if (!_enabled)
                {
                    return "仅双启用时生效，连续 3 次断网探测自动切跃点至备线";
                }

                DateTime nowUtc = DateTime.UtcNow;
                if (nowUtc < _cooldownUntilUtc)
                {
                    int leftSec = Math.Max(1, (int)Math.Ceiling((_cooldownUntilUtc - nowUtc).TotalSeconds));
                    return string.Format("刚完成自动切备线 · 防震荡冷却中（剩余 {0}s）", leftSec);
                }

                if (_consecutiveFailures > 0)
                {
                    return string.Format("守护中 · 检测到连通异常（{0}/{1}）", _consecutiveFailures, ConsecutiveFailuresThreshold);
                }

                return "守护中 · 双启用时每 15 秒探活，异常自动切备线";
            }
        }

        private void OnTimerTick(object state)
        {
            if (_disposed || !Enabled) return;
            if (Interlocked.CompareExchange(ref _probeInFlight, 1, 0) != 0) return;

            Task.Run(() =>
            {
                try
                {
                    RunSingleCheck();
                }
                finally
                {
                    Interlocked.Exchange(ref _probeInFlight, 0);
                }
            });
        }

        private void RunSingleCheck()
        {
            if (_disposed || !Enabled) return;
            if (_isBusyOrPausedProvider()) return;

            NetworkSnapshot snap = _snapshotProvider();
            if (snap == null || snap.Mode != NetworkMode.BothEnabled)
            {
                ResetFailuresSilently();
                return;
            }

            // 必须两条线都处于链路就绪且有明确默认出口，才具备切换备线条件
            if (!snap.Telecom.IsLinkReady || !snap.Mobile.IsLinkReady)
            {
                ResetFailuresSilently();
                return;
            }

            bool slot1IsPrimary = snap.IsCurrentNetworkSlot(1);
            bool slot2IsPrimary = snap.IsCurrentNetworkSlot(2);
            if (!slot1IsPrimary && !slot2IsPrimary)
            {
                ResetFailuresSilently();
                return;
            }

            lock (_lock)
            {
                if (DateTime.UtcNow < _cooldownUntilUtc)
                {
                    RaiseStatusChanged(GetStatusSummary());
                    return;
                }
            }

            bool reachable = ProbeTcpConnect("223.5.5.5", 53, TcpConnectTimeoutMs) ||
                             ProbeTcpConnect("119.29.29.29", 53, TcpConnectTimeoutMs);

            if (reachable)
            {
                bool hadFailure;
                lock (_lock)
                {
                    hadFailure = _consecutiveFailures > 0;
                    _consecutiveFailures = 0;
                }
                if (hadFailure)
                {
                    Log("Failover 守护：主线路公网连通已恢复，失败计数清零。");
                    RaiseStatusChanged(GetStatusSummary());
                }
                return;
            }

            int failCount;
            lock (_lock)
            {
                _consecutiveFailures++;
                failCount = _consecutiveFailures;
            }

            string currentName = slot1IsPrimary ? snap.Telecom.Name : snap.Mobile.Name;
            string backupName = slot1IsPrimary ? snap.Mobile.Name : snap.Telecom.Name;
            Log(string.Format("Failover 守护：当前默认线路「{0}」公网探活失败（{1}/{2}）。", currentName, failCount, ConsecutiveFailuresThreshold));
            RaiseStatusChanged(GetStatusSummary());

            if (failCount >= ConsecutiveFailuresThreshold)
            {
                bool switchToSlot2 = slot1IsPrimary;
                lock (_lock)
                {
                    _consecutiveFailures = 0;
                    _cooldownUntilUtc = DateTime.UtcNow.AddSeconds(CooldownSeconds);
                }

                string reason = string.Format("「{0}」连续 {1} 次公网探测失败，已自动切默认路由至「{2}」", currentName, ConsecutiveFailuresThreshold, backupName);
                Log("Failover 守护触发自动切线：" + reason);
                RaiseStatusChanged(GetStatusSummary());

                Action<bool, string> handler = FailoverTriggered;
                if (handler != null)
                {
                    handler(switchToSlot2, reason);
                }
            }
        }

        private void ResetFailuresSilently()
        {
            bool changed;
            lock (_lock)
            {
                changed = _consecutiveFailures != 0;
                _consecutiveFailures = 0;
            }
            if (changed)
            {
                RaiseStatusChanged(GetStatusSummary());
            }
        }

        private static bool ProbeTcpConnect(string ip, int port, int timeoutMs)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect(ip, port, null, null);
                    bool signaled = ar.AsyncWaitHandle.WaitOne(timeoutMs, false);
                    if (!signaled)
                    {
                        return false;
                    }
                    client.EndConnect(ar);
                    return client.Connected;
                }
            }
            catch
            {
                return false;
            }
        }

        private void RaiseStatusChanged(string text)
        {
            Action<string> h = StatusChanged;
            if (h != null) h(text);
        }

        private void Log(string msg)
        {
            Action<string> h = ActivityLogged;
            if (h != null) h(msg);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
        }
    }
}
