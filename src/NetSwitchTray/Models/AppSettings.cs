using System;
using Microsoft.Win32;

namespace NetSwitchTray.Models
{
    public static class DailyTargetModes
    {
        public const int EnableBoth = 0;
        public const int Slot1Only = 1;
        public const int Slot2Only = 2;
        public const int MetricSlot1 = 3;
        public const int MetricSlot2 = 4;

        public static int Clamp(int value, int fallback)
        {
            return (value >= EnableBoth && value <= MetricSlot2) ? value : fallback;
        }
    }

    /// <summary>
    /// 持久化用户配置（存入当前用户注册表 HKCU\SOFTWARE\NetSwitchTray，零第三方依赖）。
    /// </summary>
    public sealed class AppSettings
    {
        public string Slot1AdapterName { get; set; }
        public string Slot2AdapterName { get; set; }

        // 每日定时规则 ①（默认 18:30，兼容旧版注册表键名）
        public bool DailySwitchToMobileEnabled { get; set; }
        public int DailySwitchTargetSlot { get; set; }
        public int DailySwitchHour { get; set; }
        public int DailySwitchMinute { get; set; }

        // 每日定时规则 ②（默认 08:30 默认走线路1·零断流，默认关闭）
        public bool DailySwitch2Enabled { get; set; }
        public int DailySwitch2TargetSlot { get; set; }
        public int DailySwitch2Hour { get; set; }
        public int DailySwitch2Minute { get; set; }

        // 双线断网自动切备线（Failover 守护，默认关闭）
        public bool FailoverGuardEnabled { get; set; }

        // 全局一键切线热键（默认 Ctrl+Alt+S，默认关闭，支持用户自定义组合键）
        public bool GlobalHotkeyEnabled { get; set; }
        public uint GlobalHotkeyModifiers { get; set; }
        public int GlobalHotkeyKey { get; set; }

        // 记住主窗口上次拖动位置（多屏变化时自动校验边界）
        public int? WindowLeft { get; set; }
        public int? WindowTop { get; set; }

        // 应用走线页：是否仅显示有联网活动的应用
        public bool HideIdleApps { get; set; }

        public AppSettings()
        {
            Slot1AdapterName = NetworkSnapshot.TelecomName;
            Slot2AdapterName = NetworkSnapshot.MobileName;

            DailySwitchToMobileEnabled = false;
            DailySwitchTargetSlot = DailyTargetModes.MetricSlot2;
            DailySwitchHour = 18;
            DailySwitchMinute = 30;

            DailySwitch2Enabled = false;
            DailySwitch2TargetSlot = DailyTargetModes.MetricSlot1;
            DailySwitch2Hour = 8;
            DailySwitch2Minute = 30;

            FailoverGuardEnabled = false;
            GlobalHotkeyEnabled = false;
            GlobalHotkeyModifiers = 0x0002u | 0x0001u; // Ctrl + Alt
            GlobalHotkeyKey = 83; // Keys.S
        }
    }

    public static class SettingsStore
    {
        private const string SettingsKeyPath = @"SOFTWARE\NetSwitchTray";
        private const string Slot1NameValue = "Slot1AdapterName";
        private const string Slot2NameValue = "Slot2AdapterName";
        private const string DailySwitchValueName = "DailySwitchToMobileEnabled";
        private const string DailySwitchTargetSlotName = "DailySwitchTargetSlot";
        private const string DailySwitchHourName = "DailySwitchHour";
        private const string DailySwitchMinuteName = "DailySwitchMinute";
        private const string DailySwitch2EnabledName = "DailySwitch2Enabled";
        private const string DailySwitch2TargetSlotName = "DailySwitch2TargetSlot";
        private const string DailySwitch2HourName = "DailySwitch2Hour";
        private const string DailySwitch2MinuteName = "DailySwitch2Minute";
        private const string FailoverGuardEnabledName = "FailoverGuardEnabled";
        private const string GlobalHotkeyEnabledName = "GlobalHotkeyEnabled";
        private const string GlobalHotkeyModifiersName = "GlobalHotkeyModifiers";
        private const string GlobalHotkeyKeyName = "GlobalHotkeyKey";
        private const string WindowLeftName = "WindowLeft";
        private const string WindowTopName = "WindowTop";
        private const string HideIdleAppsName = "HideIdleApps";

        public static AppSettings Load()
        {
            var settings = new AppSettings();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsKeyPath, false))
                {
                    if (key != null)
                    {
                        string s1 = key.GetValue(Slot1NameValue) as string;
                        if (!string.IsNullOrWhiteSpace(s1)) settings.Slot1AdapterName = s1.Trim();

                        string s2 = key.GetValue(Slot2NameValue) as string;
                        if (!string.IsNullOrWhiteSpace(s2)) settings.Slot2AdapterName = s2.Trim();

                        if (string.Equals(settings.Slot1AdapterName, settings.Slot2AdapterName, StringComparison.OrdinalIgnoreCase))
                        {
                            settings.Slot1AdapterName = NetworkSnapshot.TelecomName;
                            settings.Slot2AdapterName = NetworkSnapshot.MobileName;
                        }

                        object enabledVal = key.GetValue(DailySwitchValueName);
                        if (enabledVal != null)
                        {
                            settings.DailySwitchToMobileEnabled = Convert.ToInt32(enabledVal) != 0;
                        }

                        object targetSlotVal = key.GetValue(DailySwitchTargetSlotName);
                        if (targetSlotVal != null)
                        {
                            settings.DailySwitchTargetSlot = DailyTargetModes.Clamp(Convert.ToInt32(targetSlotVal), DailyTargetModes.MetricSlot2);
                        }

                        object hourVal = key.GetValue(DailySwitchHourName);
                        if (hourVal != null)
                        {
                            int h = Convert.ToInt32(hourVal);
                            if (h >= 0 && h <= 23) settings.DailySwitchHour = h;
                        }

                        object minVal = key.GetValue(DailySwitchMinuteName);
                        if (minVal != null)
                        {
                            int m = Convert.ToInt32(minVal);
                            if (m >= 0 && m <= 59) settings.DailySwitchMinute = m;
                        }

                        object enabled2Val = key.GetValue(DailySwitch2EnabledName);
                        if (enabled2Val != null)
                        {
                            settings.DailySwitch2Enabled = Convert.ToInt32(enabled2Val) != 0;
                        }

                        object target2Val = key.GetValue(DailySwitch2TargetSlotName);
                        if (target2Val != null)
                        {
                            settings.DailySwitch2TargetSlot = DailyTargetModes.Clamp(Convert.ToInt32(target2Val), DailyTargetModes.MetricSlot1);
                        }

                        object hour2Val = key.GetValue(DailySwitch2HourName);
                        if (hour2Val != null)
                        {
                            int h2 = Convert.ToInt32(hour2Val);
                            if (h2 >= 0 && h2 <= 23) settings.DailySwitch2Hour = h2;
                        }

                        object min2Val = key.GetValue(DailySwitch2MinuteName);
                        if (min2Val != null)
                        {
                            int m2 = Convert.ToInt32(min2Val);
                            if (m2 >= 0 && m2 <= 59) settings.DailySwitch2Minute = m2;
                        }

                        object failoverVal = key.GetValue(FailoverGuardEnabledName);
                        if (failoverVal != null)
                        {
                            settings.FailoverGuardEnabled = Convert.ToInt32(failoverVal) != 0;
                        }

                        object hotkeyVal = key.GetValue(GlobalHotkeyEnabledName);
                        if (hotkeyVal != null)
                        {
                            settings.GlobalHotkeyEnabled = Convert.ToInt32(hotkeyVal) != 0;
                        }

                        object hotkeyModVal = key.GetValue(GlobalHotkeyModifiersName);
                        if (hotkeyModVal != null)
                        {
                            uint mods = unchecked((uint)Convert.ToInt32(hotkeyModVal)) & 0x000Fu;
                            if (mods != 0u) settings.GlobalHotkeyModifiers = mods;
                        }

                        object hotkeyKeyVal = key.GetValue(GlobalHotkeyKeyName);
                        if (hotkeyKeyVal != null)
                        {
                            int vk = Convert.ToInt32(hotkeyKeyVal);
                            if (vk >= 0x20 && vk <= 0x87) settings.GlobalHotkeyKey = vk;
                        }

                        object winXVal = key.GetValue(WindowLeftName);
                        object winYVal = key.GetValue(WindowTopName);
                        if (winXVal != null && winYVal != null)
                        {
                            settings.WindowLeft = Convert.ToInt32(winXVal);
                            settings.WindowTop = Convert.ToInt32(winYVal);
                        }

                        object hideIdleVal = key.GetValue(HideIdleAppsName);
                        if (hideIdleVal != null)
                        {
                            settings.HideIdleApps = Convert.ToInt32(hideIdleVal) != 0;
                        }
                    }
                }
            }
            catch
            {
                // 读取失败时回退默认值
            }
            return settings;
        }

        public static void Save(AppSettings settings)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsKeyPath))
                {
                    if (key != null)
                    {
                        key.SetValue(
                            Slot1NameValue,
                            string.IsNullOrWhiteSpace(settings.Slot1AdapterName) ? NetworkSnapshot.TelecomName : settings.Slot1AdapterName.Trim(),
                            RegistryValueKind.String);
                        key.SetValue(
                            Slot2NameValue,
                            string.IsNullOrWhiteSpace(settings.Slot2AdapterName) ? NetworkSnapshot.MobileName : settings.Slot2AdapterName.Trim(),
                            RegistryValueKind.String);
                        key.SetValue(
                            DailySwitchValueName,
                            settings.DailySwitchToMobileEnabled ? 1 : 0,
                            RegistryValueKind.DWord);
                        key.SetValue(
                            DailySwitchTargetSlotName,
                            DailyTargetModes.Clamp(settings.DailySwitchTargetSlot, DailyTargetModes.MetricSlot2),
                            RegistryValueKind.DWord);
                        key.SetValue(
                            DailySwitchHourName,
                            Math.Max(0, Math.Min(23, settings.DailySwitchHour)),
                            RegistryValueKind.DWord);
                        key.SetValue(
                            DailySwitchMinuteName,
                            Math.Max(0, Math.Min(59, settings.DailySwitchMinute)),
                            RegistryValueKind.DWord);
                        key.SetValue(
                            DailySwitch2EnabledName,
                            settings.DailySwitch2Enabled ? 1 : 0,
                            RegistryValueKind.DWord);
                        key.SetValue(
                            DailySwitch2TargetSlotName,
                            DailyTargetModes.Clamp(settings.DailySwitch2TargetSlot, DailyTargetModes.MetricSlot1),
                            RegistryValueKind.DWord);
                        key.SetValue(
                            DailySwitch2HourName,
                            Math.Max(0, Math.Min(23, settings.DailySwitch2Hour)),
                            RegistryValueKind.DWord);
                        key.SetValue(
                            DailySwitch2MinuteName,
                            Math.Max(0, Math.Min(59, settings.DailySwitch2Minute)),
                            RegistryValueKind.DWord);
                        key.SetValue(
                            FailoverGuardEnabledName,
                            settings.FailoverGuardEnabled ? 1 : 0,
                            RegistryValueKind.DWord);
                        key.SetValue(
                            GlobalHotkeyEnabledName,
                            settings.GlobalHotkeyEnabled ? 1 : 0,
                            RegistryValueKind.DWord);
                        key.SetValue(
                            GlobalHotkeyModifiersName,
                            unchecked((int)(settings.GlobalHotkeyModifiers & 0x000Fu)),
                            RegistryValueKind.DWord);
                        key.SetValue(
                            GlobalHotkeyKeyName,
                            settings.GlobalHotkeyKey,
                            RegistryValueKind.DWord);

                        if (settings.WindowLeft.HasValue && settings.WindowTop.HasValue)
                        {
                            key.SetValue(WindowLeftName, settings.WindowLeft.Value, RegistryValueKind.DWord);
                            key.SetValue(WindowTopName, settings.WindowTop.Value, RegistryValueKind.DWord);
                        }

                        key.SetValue(HideIdleAppsName, settings.HideIdleApps ? 1 : 0, RegistryValueKind.DWord);
                    }
                }
            }
            catch
            {
                // 忽略写入异常
            }
        }
    }
}
