using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NetSwitchTray.Models;

namespace NetSwitchTray.Services
{
    /// <summary>
    /// 高性能 Windows 网卡后端：
    /// - 常规实时状态、IP、默认路由及真实总跃点数均优先通过原生 iphlpapi.dll (GetIpForwardTable)
    ///   与 NetworkInterface 获取（耗时 &lt; 1ms，零 WMI 常驻轮询开销）。
    /// - WMI 仅用于首次/强制校验已停用网卡是否存在，以及真正执行 Enable()/Disable() 启停操作。
    /// </summary>
    public sealed class WindowsNetworkBackend : INetworkAdapterBackend
    {
        private const string StandardCimScope = @"\\.\root\StandardCimv2";
        private const string CimV2Scope = @"\\.\root\cimv2";
        private const uint ERROR_INSUFFICIENT_BUFFER = 122;
        private const int MIB_IPFORWARDROW_SIZE = 56;

        [DllImport("iphlpapi.dll", SetLastError = false)]
        private static extern uint GetIpForwardTable(IntPtr pIpForwardTable, ref int pdwSize, [MarshalAs(UnmanagedType.Bool)] bool bOrder);

        private readonly object _presenceLock = new object();
        private readonly Dictionary<string, bool> _knownAdapterExists = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private string _slot1Name;
        private string _slot2Name;

        public WindowsNetworkBackend(string slot1Name = NetworkSnapshot.TelecomName, string slot2Name = NetworkSnapshot.MobileName)
        {
            _slot1Name = string.IsNullOrWhiteSpace(slot1Name) ? NetworkSnapshot.TelecomName : slot1Name.Trim();
            _slot2Name = string.IsNullOrWhiteSpace(slot2Name) ? NetworkSnapshot.MobileName : slot2Name.Trim();
        }

        public void SetAdapterNames(string slot1Name, string slot2Name)
        {
            lock (_presenceLock)
            {
                _slot1Name = string.IsNullOrWhiteSpace(slot1Name) ? NetworkSnapshot.TelecomName : slot1Name.Trim();
                _slot2Name = string.IsNullOrWhiteSpace(slot2Name) ? NetworkSnapshot.MobileName : slot2Name.Trim();
                _knownAdapterExists.Clear();
            }
        }

        public Task<NetworkSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            return GetSnapshotInternalAsync(forceDeepPresenceCheck: false, cancellationToken: cancellationToken);
        }

        /// <summary>
        /// 强制通过 WMI 重新核对网卡存在性（用于启动初始化、手动点击刷新或执行切换前）。
        /// </summary>
        public Task<NetworkSnapshot> GetDeepSnapshotAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            return GetSnapshotInternalAsync(forceDeepPresenceCheck: true, cancellationToken: cancellationToken);
        }

        private Task<NetworkSnapshot> GetSnapshotInternalAsync(bool forceDeepPresenceCheck, CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                string s1;
                string s2;
                lock (_presenceLock)
                {
                    s1 = _slot1Name;
                    s2 = _slot2Name;
                }

                DefaultRouteTable routeTable = QueryDefaultRouteTable();
                NetworkInterface[] liveNics = SafeGetAllNetworkInterfaces();

                AdapterState telecom = QueryAdapterFast(s1, liveNics, routeTable, forceDeepPresenceCheck);
                AdapterState mobile = QueryAdapterFast(s2, liveNics, routeTable, forceDeepPresenceCheck);

                return new NetworkSnapshot(telecom, mobile, DateTime.Now);
            }, cancellationToken);
        }

        public Task<AdapterState> GetAdapterStateAsync(string adapterName, CancellationToken cancellationToken = default(CancellationToken))
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                DefaultRouteTable routeTable = QueryDefaultRouteTable();
                NetworkInterface[] liveNics = SafeGetAllNetworkInterfaces();
                // 单卡精确查询（用于切换等待/校验阶段）保证及时准确
                return QueryAdapterFast(adapterName, liveNics, routeTable, forceDeepPresenceCheck: false);
            }, cancellationToken);
        }

        public Task<AdapterCommandResult> EnableAdapterAsync(string adapterName)
        {
            return Task.Run(() => InvokeAdapterPowerMethod(adapterName, true));
        }

        public Task<AdapterCommandResult> DisableAdapterAsync(string adapterName)
        {
            return Task.Run(() => InvokeAdapterPowerMethod(adapterName, false));
        }

        /// <summary>
        /// 按 InterfaceIndex 调整网卡接口跃点数（自动关闭自动跃点，实现双启用下不断网切换默认出口）。
        /// </summary>
        public Task<AdapterCommandResult> SetInterfaceMetricAsync(uint interfaceIndex, int metric)
        {
            return Task.Run(() => InvokeSetInterfaceMetric(interfaceIndex, metric));
        }

        /// <summary>
        /// 枚举 Windows 本机所有网络适配器名称（含已启用与已停用网卡，用于配置页下拉选择）。
        /// </summary>
        public Task<IList<string>> ListAllAdapterNamesAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            return Task.Run<IList<string>>(() => QueryAllAdapterNamesSync(cancellationToken), cancellationToken);
        }

        private static AdapterCommandResult InvokeSetInterfaceMetric(uint interfaceIndex, int metric)
        {
            if (interfaceIndex == 0u)
            {
                return AdapterCommandResult.Fail("无效的网卡 InterfaceIndex。");
            }

            if (metric < 1) metric = 1;
            if (metric > 9999) metric = 9999;

            try
            {
                string outputV4;
                int rcV4 = RunNetsh(
                    string.Format("interface ipv4 set interface interface={0} metric={1}", interfaceIndex, metric),
                    out outputV4);

                // 尽力把 0.0.0.0/0 默认路由自身 RouteMetric 归零，避免残留路由跃点叠加导致数值越滚越大
                try
                {
                    DefaultRouteTable rt = QueryDefaultRouteTable();
                    DefaultRouteEntry entry = rt.FindBestForInterface(interfaceIndex);
                    if (entry != null && entry.IsIPv4 && !string.IsNullOrWhiteSpace(entry.NextHop))
                    {
                        string routeOut;
                        RunNetsh(
                            string.Format("interface ipv4 set route prefix=0.0.0.0/0 interface={0} nexthop={1} metric=0", interfaceIndex, entry.NextHop),
                            out routeOut);
                    }
                }
                catch
                {
                    // 归零路由跃点为尽力优化，失败不影响主流程
                }

                // IPv6 尽力同步（部分网卡未启用 IPv6 时忽略失败）
                string outputV6;
                RunNetsh(
                    string.Format("interface ipv6 set interface interface={0} metric={1}", interfaceIndex, metric),
                    out outputV6);

                if (rcV4 != 0)
                {
                    return AdapterCommandResult.Fail(string.Format("调整 IPv4 跃点失败（退出码 {0}）：{1}", rcV4, outputV4));
                }

                return AdapterCommandResult.Ok;
            }
            catch (Exception ex)
            {
                return AdapterCommandResult.Fail("调整网卡跃点异常：" + ex.Message);
            }
        }

        private static int RunNetsh(string arguments, out string combinedOutput)
        {
            combinedOutput = string.Empty;
            var psi = new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (Process proc = Process.Start(psi))
            {
                if (proc == null) return -1;
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(8000))
                {
                    try { proc.Kill(); } catch { }
                    combinedOutput = "执行 netsh 超时";
                    return -1;
                }
                combinedOutput = (stderr + " " + stdout).Trim();
                return proc.ExitCode;
            }
        }

        private static IList<string> QueryAllAdapterNamesSync(CancellationToken cancellationToken)
        {
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();

            Action<string> addName = name =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                string trimmed = name.Trim();
                if (unique.Add(trimmed))
                {
                    list.Add(trimmed);
                }
            };

            // 1. MSFT_NetAdapter（覆盖所有启用及已停用的物理/虚拟网卡）
            try
            {
                var scope = new ManagementScope(StandardCimScope);
                scope.Connect();
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT Name FROM MSFT_NetAdapter")))
                using (ManagementObjectCollection items = searcher.Get())
                {
                    foreach (ManagementBaseObject item in items)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        using (item)
                        {
                            object val = item["Name"];
                            if (val != null) addName(val.ToString());
                        }
                    }
                }
            }
            catch
            {
            }

            // 2. Win32_NetworkAdapter 兜底
            if (list.Count == 0)
            {
                try
                {
                    var scope = new ManagementScope(CimV2Scope);
                    scope.Connect();
                    using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT NetConnectionID FROM Win32_NetworkAdapter WHERE NetConnectionID IS NOT NULL")))
                    using (ManagementObjectCollection items = searcher.Get())
                    {
                        foreach (ManagementBaseObject item in items)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            using (item)
                            {
                                object val = item["NetConnectionID"];
                                if (val != null) addName(val.ToString());
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            // 3. 补充实时活跃的 NetworkInterface
            foreach (NetworkInterface nic in SafeGetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                {
                    addName(nic.Name);
                }
            }

            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            return list;
        }

        private sealed class DefaultRouteEntry
        {
            public uint InterfaceIndex { get; private set; }
            public bool IsIPv4 { get; private set; }
            public int EffectiveMetric { get; private set; }
            public string NextHop { get; private set; }

            public DefaultRouteEntry(uint interfaceIndex, bool isIPv4, int effectiveMetric, string nextHop)
            {
                InterfaceIndex = interfaceIndex;
                IsIPv4 = isIPv4;
                EffectiveMetric = effectiveMetric;
                NextHop = nextHop;
            }
        }

        private sealed class DefaultRouteTable
        {
            public List<DefaultRouteEntry> Entries { get; private set; }
            public int? MinIPv4Metric { get; private set; }
            public int? MinIPv6Metric { get; private set; }

            public DefaultRouteTable(List<DefaultRouteEntry> entries)
            {
                Entries = entries;
                foreach (DefaultRouteEntry entry in entries)
                {
                    if (entry.IsIPv4)
                    {
                        if (!MinIPv4Metric.HasValue || entry.EffectiveMetric < MinIPv4Metric.Value)
                        {
                            MinIPv4Metric = entry.EffectiveMetric;
                        }
                    }
                    else
                    {
                        if (!MinIPv6Metric.HasValue || entry.EffectiveMetric < MinIPv6Metric.Value)
                        {
                            MinIPv6Metric = entry.EffectiveMetric;
                        }
                    }
                }
            }

            public DefaultRouteEntry FindBestForInterface(uint interfaceIndex)
            {
                DefaultRouteEntry bestV4 = null;
                DefaultRouteEntry bestV6 = null;

                foreach (DefaultRouteEntry entry in Entries)
                {
                    if (entry.InterfaceIndex != interfaceIndex) continue;

                    if (entry.IsIPv4)
                    {
                        if (bestV4 == null || entry.EffectiveMetric < bestV4.EffectiveMetric)
                        {
                            bestV4 = entry;
                        }
                    }
                    else
                    {
                        if (bestV6 == null || entry.EffectiveMetric < bestV6.EffectiveMetric)
                        {
                            bestV6 = entry;
                        }
                    }
                }

                return bestV4 ?? bestV6;
            }

            public bool IsPrimary(DefaultRouteEntry entry)
            {
                if (entry == null) return false;
                if (entry.IsIPv4)
                {
                    return MinIPv4Metric.HasValue && entry.EffectiveMetric == MinIPv4Metric.Value;
                }
                return !MinIPv4Metric.HasValue && MinIPv6Metric.HasValue && entry.EffectiveMetric == MinIPv6Metric.Value;
            }
        }

        private AdapterState QueryAdapterFast(
            string adapterName,
            NetworkInterface[] liveNics,
            DefaultRouteTable routeTable,
            bool forceDeepPresenceCheck)
        {
            // 1. 优先从原生 NetworkInterface 实时表查找（Windows 上所有已启用的网卡均在此表，含拔线状态）
            NetworkInterface nic = FindMatchingNetworkInterface(liveNics, adapterName);
            if (nic != null)
            {
                RecordKnownPresence(adapterName, true);

                bool isLinkReady = nic.OperationalStatus == OperationalStatus.Up;
                uint interfaceIndex = 0u;
                string primaryIp = null;
                bool hasValidIp = false;
                string gatewayFromNic = null;

                try
                {
                    IPInterfaceProperties ipProps = nic.GetIPProperties();
                    interfaceIndex = TryGetInterfaceIndex(nic, ipProps);
                    primaryIp = ExtractBestValidIp(ipProps);
                    hasValidIp = !string.IsNullOrEmpty(primaryIp);
                    gatewayFromNic = ExtractFirstGateway(ipProps);
                }
                catch
                {
                    // 网卡切换过渡期可能抛出 NetworkInformationException
                }

                bool hasDefaultRoute = false;
                string routeGateway = null;
                int? defaultRouteMetric = null;
                bool isPrimaryDefaultRoute = false;

                if (isLinkReady && interfaceIndex > 0 && routeTable != null)
                {
                    DefaultRouteEntry bestRoute = routeTable.FindBestForInterface(interfaceIndex);
                    if (bestRoute != null)
                    {
                        hasDefaultRoute = true;
                        routeGateway = bestRoute.NextHop;
                        defaultRouteMetric = bestRoute.EffectiveMetric;
                        isPrimaryDefaultRoute = routeTable.IsPrimary(bestRoute);
                    }
                }

                return new AdapterState(
                    name: adapterName,
                    exists: true,
                    isEnabled: true,
                    isLinkReady: isLinkReady,
                    hasValidIp: hasValidIp,
                    hasDefaultRoute: hasDefaultRoute,
                    interfaceIndex: interfaceIndex,
                    primaryIp: primaryIp,
                    gateway: routeGateway ?? gatewayFromNic,
                    rawStatus: nic.OperationalStatus.ToString(),
                    defaultRouteMetric: defaultRouteMetric,
                    isPrimaryDefaultRoute: isPrimaryDefaultRoute);
            }

            // 2. 不在已启用 NIC 列表中：说明网卡已停用或不存在。
            // 若已知存在且非强制核对，直接返回「已停用」避免重复调用 WMI。
            bool knownExists;
            bool hasCache;
            lock (_presenceLock)
            {
                hasCache = _knownAdapterExists.TryGetValue(adapterName, out knownExists);
            }

            if (hasCache && !forceDeepPresenceCheck)
            {
                if (!knownExists)
                {
                    return AdapterState.Missing(adapterName);
                }

                return new AdapterState(
                    name: adapterName,
                    exists: true,
                    isEnabled: false,
                    isLinkReady: false,
                    hasValidIp: false,
                    hasDefaultRoute: false,
                    interfaceIndex: 0u,
                    primaryIp: null,
                    gateway: null,
                    rawStatus: "Disabled",
                    defaultRouteMetric: null,
                    isPrimaryDefaultRoute: false);
            }

            // 3. 首次或强制核对时查询一次 WMI，确认该网卡是否存在以及是否真的被停用
            bool existsInWmi;
            bool enabledInWmi;
            uint wmiIfIndex;
            QueryWmiDisabledPresence(adapterName, out existsInWmi, out enabledInWmi, out wmiIfIndex);
            RecordKnownPresence(adapterName, existsInWmi);

            if (!existsInWmi)
            {
                return AdapterState.Missing(adapterName);
            }

            return new AdapterState(
                name: adapterName,
                exists: true,
                isEnabled: enabledInWmi,
                isLinkReady: false,
                hasValidIp: false,
                hasDefaultRoute: false,
                interfaceIndex: wmiIfIndex,
                primaryIp: null,
                gateway: null,
                rawStatus: enabledInWmi ? "EnabledNoLink" : "Disabled",
                defaultRouteMetric: null,
                isPrimaryDefaultRoute: false);
        }

        private void RecordKnownPresence(string adapterName, bool exists)
        {
            lock (_presenceLock)
            {
                _knownAdapterExists[adapterName] = exists;
            }
        }

        /// <summary>
        /// 优先通过原生 iphlpapi.dll (GetIpForwardTable) 读取所有 IPv4 0.0.0.0/0 默认路由及真实总跃点数。
        /// 仅在纯 IPv6 环境或原生调用异常时回退至 WMI。
        /// </summary>
        private static DefaultRouteTable QueryDefaultRouteTable()
        {
            var entries = new List<DefaultRouteEntry>();

            if (TryPopulateIPv4RoutesViaIpHelper(entries) && entries.Count > 0)
            {
                return new DefaultRouteTable(entries);
            }

            // 纯 IPv6 或原生表为空时的兜底查询
            TryPopulateRoutesViaStandardCim(entries);
            return new DefaultRouteTable(entries);
        }

        private static bool TryPopulateIPv4RoutesViaIpHelper(List<DefaultRouteEntry> entries)
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int size = 0;
                uint res = GetIpForwardTable(IntPtr.Zero, ref size, false);
                if (res != ERROR_INSUFFICIENT_BUFFER && res != 0)
                {
                    return false;
                }

                if (size <= 4)
                {
                    return true;
                }

                buffer = Marshal.AllocHGlobal(size);
                res = GetIpForwardTable(buffer, ref size, false);
                if (res != 0)
                {
                    return false;
                }

                int count = Marshal.ReadInt32(buffer, 0);
                int maxPossible = (size - 4) / MIB_IPFORWARDROW_SIZE;
                if (count > maxPossible) count = maxPossible;

                for (int i = 0; i < count; i++)
                {
                    int rowOffset = 4 + i * MIB_IPFORWARDROW_SIZE;
                    uint dest = unchecked((uint)Marshal.ReadInt32(buffer, rowOffset + 0));
                    uint mask = unchecked((uint)Marshal.ReadInt32(buffer, rowOffset + 4));

                    // 0.0.0.0 / 0.0.0.0 即默认路由
                    if (dest != 0u || mask != 0u) continue;

                    int nextHopRaw = Marshal.ReadInt32(buffer, rowOffset + 12);
                    uint ifIndex = unchecked((uint)Marshal.ReadInt32(buffer, rowOffset + 16));
                    int metric1 = Marshal.ReadInt32(buffer, rowOffset + 36);

                    if (ifIndex == 0u || metric1 < 0) continue;

                    string nextHop = new IPAddress(BitConverter.GetBytes(nextHopRaw)).ToString();
                    entries.Add(new DefaultRouteEntry(ifIndex, true, metric1, nextHop));
                }

                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }

        private static void TryPopulateRoutesViaStandardCim(List<DefaultRouteEntry> entries)
        {
            try
            {
                var scope = new ManagementScope(StandardCimScope);
                scope.Connect();

                var interfaceMetrics = new Dictionary<string, int>();
                using (var ifSearcher = new ManagementObjectSearcher(
                    scope,
                    new ObjectQuery("SELECT InterfaceIndex, AddressFamily, InterfaceMetric FROM MSFT_NetIPInterface")))
                using (ManagementObjectCollection ifItems = ifSearcher.Get())
                {
                    foreach (ManagementBaseObject item in ifItems)
                    {
                        using (item)
                        {
                            uint ifIdx = ReadUInt32(item, "InterfaceIndex");
                            int af = ReadInt32(item, "AddressFamily", 2);
                            int ifMetric = ReadInt32(item, "InterfaceMetric", 0);
                            if (ifIdx > 0)
                            {
                                interfaceMetrics[ifIdx + ":" + af] = ifMetric;
                            }
                        }
                    }
                }

                string routeQuery =
                    "SELECT InterfaceIndex, DestinationPrefix, NextHop, RouteMetric, AddressFamily " +
                    "FROM MSFT_NetRoute WHERE DestinationPrefix = '0.0.0.0/0' OR DestinationPrefix = '::/0'";

                using (var routeSearcher = new ManagementObjectSearcher(scope, new ObjectQuery(routeQuery)))
                using (ManagementObjectCollection routeItems = routeSearcher.Get())
                {
                    foreach (ManagementBaseObject item in routeItems)
                    {
                        using (item)
                        {
                            uint ifIdx = ReadUInt32(item, "InterfaceIndex");
                            if (ifIdx == 0) continue;

                            object prefixObj = item["DestinationPrefix"];
                            string prefix = prefixObj != null ? prefixObj.ToString() : string.Empty;
                            bool isV4 = string.Equals(prefix, "0.0.0.0/0", StringComparison.Ordinal);
                            bool isV6 = string.Equals(prefix, "::/0", StringComparison.Ordinal);
                            if (!isV4 && !isV6) continue;

                            int af = ReadInt32(item, "AddressFamily", isV4 ? 2 : 23);
                            int routeMetric = ReadInt32(item, "RouteMetric", 0);
                            int ifMetric;
                            if (!interfaceMetrics.TryGetValue(ifIdx + ":" + af, out ifMetric))
                            {
                                ifMetric = 0;
                            }

                            object hopObj = item["NextHop"];
                            string hop = hopObj != null ? hopObj.ToString() : null;
                            if (string.IsNullOrWhiteSpace(hop)) hop = null;

                            entries.Add(new DefaultRouteEntry(ifIdx, isV4, routeMetric + ifMetric, hop));
                        }
                    }
                }
            }
            catch
            {
                // 忽略
            }
        }

        private static void QueryWmiDisabledPresence(
            string adapterName,
            out bool exists,
            out bool isEnabled,
            out uint interfaceIndex)
        {
            exists = false;
            isEnabled = false;
            interfaceIndex = 0u;

            string escaped = EscapeWql(adapterName);

            try
            {
                var scope = new ManagementScope(StandardCimScope);
                scope.Connect();

                string query = "SELECT Name, InterfaceIndex, AdminStatus, State FROM MSFT_NetAdapter WHERE Name = '" + escaped + "'";
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query)))
                using (ManagementObjectCollection items = searcher.Get())
                {
                    foreach (ManagementBaseObject item in items)
                    {
                        using (item)
                        {
                            exists = true;
                            interfaceIndex = ReadUInt32(item, "InterfaceIndex");
                            int adminStatus = ReadInt32(item, "AdminStatus", -1);
                            int state = ReadInt32(item, "State", -1);
                            isEnabled = adminStatus == 1 || (adminStatus != 2 && state == 2);
                            return;
                        }
                    }
                }
            }
            catch
            {
                // 回退至 Win32_NetworkAdapter
            }

            try
            {
                var scope = new ManagementScope(CimV2Scope);
                scope.Connect();

                string query =
                    "SELECT NetConnectionID, InterfaceIndex, NetEnabled, ConfigManagerErrorCode " +
                    "FROM Win32_NetworkAdapter WHERE NetConnectionID = '" + escaped + "'";

                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query)))
                using (ManagementObjectCollection items = searcher.Get())
                {
                    foreach (ManagementBaseObject item in items)
                    {
                        using (item)
                        {
                            exists = true;
                            interfaceIndex = ReadUInt32(item, "InterfaceIndex");
                            int cmError = ReadInt32(item, "ConfigManagerErrorCode", -1);
                            object netEnabledObj = item["NetEnabled"];
                            bool netEnabled = netEnabledObj is bool && (bool)netEnabledObj;
                            isEnabled = cmError != 22 && (cmError == 0 || netEnabled);
                            return;
                        }
                    }
                }
            }
            catch
            {
                // 忽略
            }
        }

        private static AdapterCommandResult InvokeAdapterPowerMethod(string adapterName, bool enable)
        {
            string methodName = enable ? "Enable" : "Disable";
            string escaped = EscapeWql(adapterName);

            try
            {
                var scope = new ManagementScope(StandardCimScope);
                scope.Connect();

                string query = "SELECT * FROM MSFT_NetAdapter WHERE Name = '" + escaped + "'";
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query)))
                using (ManagementObjectCollection items = searcher.Get())
                {
                    foreach (ManagementObject mo in items)
                    {
                        using (mo)
                        using (ManagementBaseObject outParams = mo.InvokeMethod(methodName, null, null))
                        {
                            uint returnCode = outParams != null ? ReadUInt32(outParams, "ReturnValue") : 0u;
                            if (returnCode == 0u)
                            {
                                return AdapterCommandResult.Ok;
                            }

                            AdapterCommandResult fallback = InvokeWin32PowerMethod(escaped, methodName);
                            if (fallback.Succeeded) return fallback;
                            return AdapterCommandResult.Fail(string.Format("MSFT_NetAdapter.{0} 返回错误码 {1}", methodName, returnCode));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AdapterCommandResult fallback = InvokeWin32PowerMethod(escaped, methodName);
                if (fallback.Succeeded) return fallback;
                return AdapterCommandResult.Fail(string.Format("调用网卡 {0} 失败：{1}", methodName, ex.Message));
            }

            return InvokeWin32PowerMethod(escaped, methodName);
        }

        private static AdapterCommandResult InvokeWin32PowerMethod(string escapedName, string methodName)
        {
            try
            {
                var scope = new ManagementScope(CimV2Scope);
                scope.Connect();

                string query = "SELECT * FROM Win32_NetworkAdapter WHERE NetConnectionID = '" + escapedName + "'";
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query)))
                using (ManagementObjectCollection items = searcher.Get())
                {
                    foreach (ManagementObject mo in items)
                    {
                        using (mo)
                        using (ManagementBaseObject outParams = mo.InvokeMethod(methodName, null, null))
                        {
                            uint returnCode = outParams != null ? ReadUInt32(outParams, "ReturnValue") : 0u;
                            return returnCode == 0u
                                ? AdapterCommandResult.Ok
                                : AdapterCommandResult.Fail(string.Format("Win32_NetworkAdapter.{0} 返回错误码 {1}", methodName, returnCode));
                        }
                    }
                }

                return AdapterCommandResult.Fail("未找到目标网卡");
            }
            catch (Exception ex)
            {
                return AdapterCommandResult.Fail(ex.Message);
            }
        }

        private static NetworkInterface[] SafeGetAllNetworkInterfaces()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces();
            }
            catch
            {
                return new NetworkInterface[0];
            }
        }

        private static NetworkInterface FindMatchingNetworkInterface(NetworkInterface[] all, string adapterName)
        {
            foreach (NetworkInterface nic in all)
            {
                if (string.Equals(nic.Name, adapterName, StringComparison.OrdinalIgnoreCase))
                {
                    return nic;
                }
            }
            return null;
        }

        private static uint TryGetInterfaceIndex(NetworkInterface nic, IPInterfaceProperties ipProps)
        {
            try
            {
                if (nic.Supports(NetworkInterfaceComponent.IPv4))
                {
                    IPv4InterfaceProperties v4 = ipProps.GetIPv4Properties();
                    if (v4 != null && v4.Index > 0) return (uint)v4.Index;
                }
            }
            catch
            {
            }

            try
            {
                if (nic.Supports(NetworkInterfaceComponent.IPv6))
                {
                    IPv6InterfaceProperties v6 = ipProps.GetIPv6Properties();
                    if (v6 != null && v6.Index > 0) return (uint)v6.Index;
                }
            }
            catch
            {
            }

            return 0u;
        }

        private static string ExtractBestValidIp(IPInterfaceProperties ipProps)
        {
            string ipv6Fallback = null;

            foreach (UnicastIPAddressInformation ua in ipProps.UnicastAddresses)
            {
                IPAddress addr = ua.Address;
                if (addr == null) continue;

                if (addr.AddressFamily == AddressFamily.InterNetwork)
                {
                    if (IPAddress.IsLoopback(addr) || addr.Equals(IPAddress.Any))
                    {
                        continue;
                    }

                    byte[] bytes = addr.GetAddressBytes();
                    if (bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254)
                    {
                        continue;
                    }

                    return addr.ToString();
                }

                if (addr.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    if (IPAddress.IsLoopback(addr) ||
                        addr.IsIPv6LinkLocal ||
                        addr.IsIPv6SiteLocal ||
                        addr.Equals(IPAddress.IPv6Any) ||
                        addr.Equals(IPAddress.IPv6None))
                    {
                        continue;
                    }

                    if (ipv6Fallback == null)
                    {
                        ipv6Fallback = addr.ToString();
                    }
                }
            }

            return ipv6Fallback;
        }

        private static string ExtractFirstGateway(IPInterfaceProperties ipProps)
        {
            foreach (GatewayIPAddressInformation gw in ipProps.GatewayAddresses)
            {
                if (gw.Address != null &&
                    !gw.Address.Equals(IPAddress.Any) &&
                    !gw.Address.Equals(IPAddress.IPv6Any))
                {
                    return gw.Address.ToString();
                }
            }

            return null;
        }

        private static string EscapeWql(string value)
        {
            return value.Replace("\\", "\\\\").Replace("'", "\\'");
        }

        private static uint ReadUInt32(ManagementBaseObject obj, string propertyName)
        {
            try
            {
                object val = obj[propertyName];
                return val == null ? 0u : Convert.ToUInt32(val);
            }
            catch
            {
                return 0u;
            }
        }

        private static int ReadInt32(ManagementBaseObject obj, string propertyName, int defaultValue)
        {
            try
            {
                object val = obj[propertyName];
                return val == null ? defaultValue : Convert.ToInt32(val);
            }
            catch
            {
                return defaultValue;
            }
        }
    }
}
