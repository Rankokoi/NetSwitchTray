using System;
using System.Runtime.InteropServices;

namespace NetSwitchTray.Services
{
    /// <summary>
    /// 基于 Windows 原生 iphlpapi.dll（NotifyRouteChange2 + NotifyIpInterfaceChange）的事件驱动监听器。
    /// 路由、跃点、IP 或网卡接口变更时由内核直接推送通知，替代高频 WMI 轮询。
    /// </summary>
    public sealed class IpHelperNetworkMonitor : IDisposable
    {
        private const ushort AF_UNSPEC = 0;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void IpChangeNotificationCallback(IntPtr callerContext, IntPtr row, int notificationType);

        [DllImport("iphlpapi.dll", SetLastError = false)]
        private static extern uint NotifyRouteChange2(
            ushort addressFamily,
            IpChangeNotificationCallback callback,
            IntPtr callerContext,
            [MarshalAs(UnmanagedType.U1)] bool initialNotification,
            out IntPtr notificationHandle);

        [DllImport("iphlpapi.dll", SetLastError = false)]
        private static extern uint NotifyIpInterfaceChange(
            ushort addressFamily,
            IpChangeNotificationCallback callback,
            IntPtr callerContext,
            [MarshalAs(UnmanagedType.U1)] bool initialNotification,
            out IntPtr notificationHandle);

        [DllImport("iphlpapi.dll", SetLastError = false)]
        private static extern uint CancelMibChangeNotify2(IntPtr notificationHandle);

        // 持有委托引用，确保在注销通知前绝不被 GC 回收
        private readonly IpChangeNotificationCallback _routeCallback;
        private readonly IpChangeNotificationCallback _interfaceCallback;

        private IntPtr _routeHandle = IntPtr.Zero;
        private IntPtr _interfaceHandle = IntPtr.Zero;
        private bool _disposed;

        public bool IsRouteNotificationActive { get; private set; }
        public bool IsInterfaceNotificationActive { get; private set; }
        public uint LastRouteError { get; private set; }
        public uint LastInterfaceError { get; private set; }

        public event Action<string> NetworkChanged;

        public IpHelperNetworkMonitor()
        {
            _routeCallback = OnRouteChanged;
            _interfaceCallback = OnInterfaceChanged;
        }

        public void Start()
        {
            if (_disposed) return;

            try
            {
                IntPtr routeHandle;
                uint r1 = NotifyRouteChange2(AF_UNSPEC, _routeCallback, IntPtr.Zero, false, out routeHandle);
                LastRouteError = r1;
                if (r1 == 0 && routeHandle != IntPtr.Zero)
                {
                    _routeHandle = routeHandle;
                    IsRouteNotificationActive = true;
                }
            }
            catch
            {
                IsRouteNotificationActive = false;
            }

            try
            {
                IntPtr ifHandle;
                uint r2 = NotifyIpInterfaceChange(AF_UNSPEC, _interfaceCallback, IntPtr.Zero, false, out ifHandle);
                LastInterfaceError = r2;
                if (r2 == 0 && ifHandle != IntPtr.Zero)
                {
                    _interfaceHandle = ifHandle;
                    IsInterfaceNotificationActive = true;
                }
            }
            catch
            {
                IsInterfaceNotificationActive = false;
            }
        }

        private void OnRouteChanged(IntPtr callerContext, IntPtr row, int notificationType)
        {
            if (_disposed) return;
            Action<string> handler = NetworkChanged;
            if (handler != null) handler("route");
        }

        private void OnInterfaceChanged(IntPtr callerContext, IntPtr row, int notificationType)
        {
            if (_disposed) return;
            Action<string> handler = NetworkChanged;
            if (handler != null) handler("interface");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_routeHandle != IntPtr.Zero)
            {
                try { CancelMibChangeNotify2(_routeHandle); } catch { }
                _routeHandle = IntPtr.Zero;
            }

            if (_interfaceHandle != IntPtr.Zero)
            {
                try { CancelMibChangeNotify2(_interfaceHandle); } catch { }
                _interfaceHandle = IntPtr.Zero;
            }
        }
    }
}
