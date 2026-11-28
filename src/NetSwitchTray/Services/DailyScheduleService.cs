using System;

namespace NetSwitchTray.Services
{
    public enum ScheduleDayStatus
    {
        PendingToday,
        TriggeredToday,
        SkippedMissedToday
    }

    /// <summary>
    /// 每日自定义时间（Windows 本地时间）自动切到移动的调度器。
    /// 因关机、休眠或退出程序错过当天的设定时间时，当天直接跳过。
    /// </summary>
    public sealed class DailyScheduleService
    {
        private static readonly TimeSpan TriggerWindow = TimeSpan.FromSeconds(59);
        private static readonly TimeSpan SleepJumpThreshold = TimeSpan.FromSeconds(65);

        private readonly Func<DateTime> _localNowProvider;
        private readonly object _lock = new object();

        private bool _enabled;
        private TimeSpan _targetTime;
        private DateTime _lastTickLocal;
        private DateTime? _handledDate;
        private ScheduleDayStatus _todayStatus;

        public DailyScheduleService(
            bool enabled,
            Func<DateTime> localNowProvider = null,
            int targetHour = 18,
            int targetMinute = 30)
        {
            _localNowProvider = localNowProvider ?? (() => DateTime.Now);
            _enabled = enabled;
            _targetTime = new TimeSpan(Clamp(targetHour, 0, 23), Clamp(targetMinute, 0, 59), 0);

            DateTime now = _localNowProvider();
            _lastTickLocal = now;
            DateTime today = now.Date;

            if (now.TimeOfDay >= _targetTime)
            {
                _handledDate = today;
                _todayStatus = ScheduleDayStatus.SkippedMissedToday;
            }
            else
            {
                _handledDate = null;
                _todayStatus = ScheduleDayStatus.PendingToday;
            }
        }

        public bool Enabled
        {
            get { lock (_lock) { return _enabled; } }
        }

        public TimeSpan TargetTime
        {
            get { lock (_lock) { return _targetTime; } }
        }

        public string TargetTimeText
        {
            get
            {
                lock (_lock)
                {
                    return string.Format("{0:00}:{1:00}", _targetTime.Hours, _targetTime.Minutes);
                }
            }
        }

        public void SetEnabled(bool enabled)
        {
            lock (_lock)
            {
                _enabled = enabled;
                DateTime now = _localNowProvider();
                _lastTickLocal = now;
                DateTime today = now.Date;

                if (enabled && now.TimeOfDay >= _targetTime && _handledDate != today)
                {
                    _handledDate = today;
                    _todayStatus = ScheduleDayStatus.SkippedMissedToday;
                }
                else if (enabled && now.TimeOfDay < _targetTime && _handledDate != today)
                {
                    _todayStatus = ScheduleDayStatus.PendingToday;
                }
            }
        }

        /// <summary>
        /// 更新每日定时切换时间，并依据当前本地时间重新评估今日是否待触发或跳过。
        /// </summary>
        public void SetTargetTime(int hour, int minute)
        {
            lock (_lock)
            {
                _targetTime = new TimeSpan(Clamp(hour, 0, 23), Clamp(minute, 0, 59), 0);
                DateTime now = _localNowProvider();
                _lastTickLocal = now;
                DateTime today = now.Date;

                if (now.TimeOfDay < _targetTime)
                {
                    // 新时间在今日未来时刻：允许今天按新时间触发
                    if (_handledDate == today)
                    {
                        _handledDate = null;
                    }
                    _todayStatus = ScheduleDayStatus.PendingToday;
                }
                else
                {
                    // 新时间在今日已经过去：不追溯补触发，从明天开始
                    _handledDate = today;
                    _todayStatus = ScheduleDayStatus.SkippedMissedToday;
                }
            }
        }

        public bool NotifyPowerResumed()
        {
            lock (_lock)
            {
                DateTime now = _localNowProvider();
                DateTime today = now.Date;
                DateTime todayTarget = today + _targetTime;

                bool missedToday = _handledDate != today && now > todayTarget + TriggerWindow;
                if (missedToday)
                {
                    _handledDate = today;
                    _todayStatus = ScheduleDayStatus.SkippedMissedToday;
                }

                _lastTickLocal = now;
                return missedToday;
            }
        }

        public bool CheckShouldTrigger(out bool skippedDueToMiss)
        {
            skippedDueToMiss = false;

            lock (_lock)
            {
                DateTime now = _localNowProvider();
                DateTime prev = _lastTickLocal;
                _lastTickLocal = now;

                DateTime today = now.Date;
                DateTime todayTarget = today + _targetTime;

                if (_handledDate.HasValue && _handledDate.Value < today)
                {
                    _handledDate = null;
                    _todayStatus = ScheduleDayStatus.PendingToday;
                }

                TimeSpan elapsed = now - prev;
                if (elapsed > SleepJumpThreshold)
                {
                    if (_handledDate != today && now > todayTarget + TriggerWindow)
                    {
                        _handledDate = today;
                        _todayStatus = ScheduleDayStatus.SkippedMissedToday;
                        skippedDueToMiss = true;
                    }
                    return false;
                }

                if (!_enabled || elapsed < TimeSpan.Zero)
                {
                    return false;
                }

                if (_handledDate == today)
                {
                    return false;
                }

                if (now > todayTarget + TriggerWindow)
                {
                    _handledDate = today;
                    _todayStatus = ScheduleDayStatus.SkippedMissedToday;
                    skippedDueToMiss = true;
                    return false;
                }

                if (now >= todayTarget && now <= todayTarget + TriggerWindow)
                {
                    _handledDate = today;
                    _todayStatus = ScheduleDayStatus.TriggeredToday;
                    return true;
                }

                return false;
            }
        }

        public string GetStatusDescription(string sourceConditionName = "电信", bool isBothTarget = false)
        {
            lock (_lock)
            {
                string t = string.Format("{0:00}:{1:00}", _targetTime.Hours, _targetTime.Minutes);
                if (!_enabled)
                {
                    return isBothTarget
                        ? string.Format("未开启 · 每天 {0} 同时启用双线，错过跳过", t)
                        : string.Format("未开启 · 仅当前为{0}时于 {1} 切换，错过跳过", sourceConditionName, t);
                }

                DateTime now = _localNowProvider();
                DateTime today = now.Date;

                if (_handledDate == today)
                {
                    return _todayStatus == ScheduleDayStatus.TriggeredToday
                        ? string.Format("今日 {0} 已触发 · 下次：明天 {0}", t)
                        : string.Format("已过今日 {0}（当天跳过）· 下次：明天 {0}", t);
                }

                return now.TimeOfDay < _targetTime
                    ? string.Format("已开启 · 下次：今天 {0}（错过跳过）", t)
                    : string.Format("已开启 · 下次：明天 {0}", t);
            }
        }

        public string GetCompactStatusDescription(string disabledHint)
        {
            lock (_lock)
            {
                string t = string.Format("{0:00}:{1:00}", _targetTime.Hours, _targetTime.Minutes);
                if (!_enabled)
                {
                    return string.Format("未开启 · {0}", disabledHint);
                }

                DateTime now = _localNowProvider();
                DateTime today = now.Date;

                if (_handledDate == today)
                {
                    return _todayStatus == ScheduleDayStatus.TriggeredToday
                        ? string.Format("今日 {0} 已触发 · 下次：明天 {0}", t)
                        : string.Format("已过今日 {0}（跳过）· 下次：明天 {0}", t);
                }

                return now.TimeOfDay < _targetTime
                    ? string.Format("已开启 · 下次：今天 {0}", t)
                    : string.Format("已开启 · 下次：明天 {0}", t);
            }
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
