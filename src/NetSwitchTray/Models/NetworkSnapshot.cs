using System;

namespace NetSwitchTray.Models
{
    public enum NetworkMode
    {
        Unknown,
        NoneEnabled,
        TelecomOnly,
        MobileOnly,
        BothEnabled
    }

    /// <summary>
    /// 两张受管网卡（默认「电信」和「移动」，支持用户自定义网卡名称）的联合实时快照。
    /// </summary>
    public sealed class NetworkSnapshot
    {
        public const string TelecomName = "电信";
        public const string MobileName = "移动";

        public AdapterState Telecom { get; private set; }
        public AdapterState Mobile { get; private set; }
        public DateTime CapturedAt { get; private set; }

        public NetworkSnapshot(AdapterState telecom, AdapterState mobile, DateTime capturedAt)
        {
            Telecom = telecom;
            Mobile = mobile;
            CapturedAt = capturedAt;
        }

        public NetworkMode Mode
        {
            get
            {
                if (!Telecom.Exists && !Mobile.Exists) return NetworkMode.Unknown;
                if (Telecom.IsEnabled && Mobile.IsEnabled) return NetworkMode.BothEnabled;
                if (Telecom.IsEnabled) return NetworkMode.TelecomOnly;
                if (Mobile.IsEnabled) return NetworkMode.MobileOnly;
                return NetworkMode.NoneEnabled;
            }
        }

        /// <summary>
        /// 按跃点数判断当前实际生效的默认出口网卡名称（双启用时尤其有用）。
        /// </summary>
        public string ActiveDefaultAdapterName
        {
            get
            {
                bool slot1Primary = Telecom.IsEnabled && Telecom.HasDefaultRoute && Telecom.IsPrimaryDefaultRoute;
                bool slot2Primary = Mobile.IsEnabled && Mobile.HasDefaultRoute && Mobile.IsPrimaryDefaultRoute;

                if (slot1Primary && !slot2Primary) return Telecom.Name;
                if (slot2Primary && !slot1Primary) return Mobile.Name;
                if (slot1Primary && slot2Primary) return "同跃点";

                if (Telecom.IsEnabled && Telecom.DefaultRouteMetric.HasValue &&
                    Mobile.IsEnabled && Mobile.DefaultRouteMetric.HasValue)
                {
                    if (Telecom.DefaultRouteMetric.Value < Mobile.DefaultRouteMetric.Value) return Telecom.Name;
                    if (Mobile.DefaultRouteMetric.Value < Telecom.DefaultRouteMetric.Value) return Mobile.Name;
                }

                return null;
            }
        }

        /// <summary>
        /// 判断当前实际生效网络是否为指定槽位（1=线路1，2=线路2）：
        /// - 仅启用该槽位；或
        /// - 双启用且按跃点数判断当前默认出口为该槽位。
        /// </summary>
        public bool IsCurrentNetworkSlot(int slotNumber)
        {
            if (slotNumber == 1)
            {
                if (Mode == NetworkMode.TelecomOnly) return true;
                if (Mode == NetworkMode.BothEnabled)
                {
                    return string.Equals(ActiveDefaultAdapterName, Telecom.Name, StringComparison.OrdinalIgnoreCase);
                }
                return false;
            }

            if (slotNumber == 2)
            {
                if (Mode == NetworkMode.MobileOnly) return true;
                if (Mode == NetworkMode.BothEnabled)
                {
                    return string.Equals(ActiveDefaultAdapterName, Mobile.Name, StringComparison.OrdinalIgnoreCase);
                }
                return false;
            }

            return false;
        }

        public bool IsCurrentNetworkTelecom
        {
            get { return IsCurrentNetworkSlot(1); }
        }

        public string ModeDisplayName
        {
            get
            {
                switch (Mode)
                {
                    case NetworkMode.TelecomOnly: return "仅" + Telecom.Name;
                    case NetworkMode.MobileOnly: return "仅" + Mobile.Name;
                    case NetworkMode.BothEnabled:
                        string activeDefault = ActiveDefaultAdapterName;
                        if (string.Equals(activeDefault, Telecom.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            return "双线 · 默认" + Telecom.Name;
                        }
                        if (string.Equals(activeDefault, Mobile.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            return "双线 · 默认" + Mobile.Name;
                        }
                        if (activeDefault == "同跃点") return "双线 · 跃点相同";
                        return "双线路已启用";
                    case NetworkMode.NoneEnabled: return "均已停用";
                    default: return "未检测到目标网卡";
                }
            }
        }

        public static NetworkSnapshot Empty
        {
            get
            {
                return new NetworkSnapshot(
                    AdapterState.Missing(TelecomName),
                    AdapterState.Missing(MobileName),
                    DateTime.Now);
            }
        }
    }
}
