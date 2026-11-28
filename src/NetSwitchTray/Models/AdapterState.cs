using System;

namespace NetSwitchTray.Models
{
    /// <summary>
    /// 单张网卡在 Windows 中的实时状态快照（含默认路由跃点数与是否为当前默认出口）。
    /// </summary>
    public sealed class AdapterState
    {
        public string Name { get; private set; }
        public bool Exists { get; private set; }
        public bool IsEnabled { get; private set; }
        public bool IsLinkReady { get; private set; }
        public bool HasValidIp { get; private set; }
        public bool HasDefaultRoute { get; private set; }
        public uint InterfaceIndex { get; private set; }
        public string PrimaryIp { get; private set; }
        public string Gateway { get; private set; }
        public string RawStatus { get; private set; }
        public int? DefaultRouteMetric { get; private set; }
        public bool IsPrimaryDefaultRoute { get; private set; }

        public AdapterState(
            string name,
            bool exists,
            bool isEnabled,
            bool isLinkReady,
            bool hasValidIp,
            bool hasDefaultRoute,
            uint interfaceIndex = 0,
            string primaryIp = null,
            string gateway = null,
            string rawStatus = null,
            int? defaultRouteMetric = null,
            bool isPrimaryDefaultRoute = false)
        {
            Name = name;
            Exists = exists;
            IsEnabled = isEnabled;
            IsLinkReady = isLinkReady;
            HasValidIp = hasValidIp;
            HasDefaultRoute = hasDefaultRoute;
            InterfaceIndex = interfaceIndex;
            PrimaryIp = primaryIp;
            Gateway = gateway;
            RawStatus = rawStatus;
            DefaultRouteMetric = defaultRouteMetric;
            IsPrimaryDefaultRoute = isPrimaryDefaultRoute;
        }

        public static AdapterState Missing(string name)
        {
            return new AdapterState(
                name: name,
                exists: false,
                isEnabled: false,
                isLinkReady: false,
                hasValidIp: false,
                hasDefaultRoute: false,
                interfaceIndex: 0,
                primaryIp: null,
                gateway: null,
                rawStatus: "未找到网卡",
                defaultRouteMetric: null,
                isPrimaryDefaultRoute: false);
        }

        public string DisplayStatus
        {
            get
            {
                if (!Exists) return "未找到网卡";
                if (!IsEnabled) return "已停用";
                if (!IsLinkReady) return "已启用（链路未就绪）";
                if (HasValidIp && HasDefaultRoute)
                {
                    if (IsPrimaryDefaultRoute) return "已连接 · 当前默认网络";
                    return "已连接 · 备用路由";
                }
                if (HasValidIp) return "已连接（无默认路由）";
                return "链路已就绪（获取 IP 中）";
            }
        }
    }
}
