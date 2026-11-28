using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using NetSwitchTray.Models;

namespace NetSwitchTray.Services
{
    public enum AppRouteCategory
    {
        Idle,
        Slot1,
        Slot2,
        Mixed,
        LocalProxy,
        FollowDefault
    }

    public sealed class TcpConnectionRecord
    {
        public uint LocalAddrRaw { get; private set; }
        public uint LocalPortRaw { get; private set; }
        public uint RemoteAddrRaw { get; private set; }
        public uint RemotePortRaw { get; private set; }
        public int SlotIndex { get; private set; } // 1 = Slot1, 2 = Slot2

        public TcpConnectionRecord(uint localAddr, uint localPort, uint remoteAddr, uint remotePort, int slotIndex)
        {
            LocalAddrRaw = localAddr;
            LocalPortRaw = localPort;
            RemoteAddrRaw = remoteAddr;
            RemotePortRaw = remotePort;
            SlotIndex = slotIndex;
        }
    }

    public sealed class OpenedAppNetworkInfo
    {
        public string AppKey { get; private set; }
        public string DisplayName { get; private set; }
        public string WindowTitle { get; private set; }
        public string ExePath { get; private set; }
        public int Slot1Count { get; private set; }
        public int Slot2Count { get; private set; }
        public int LoopbackProxyCount { get; private set; }
        public int UnboundUdpCount { get; private set; }
        public AppRouteCategory Category { get; private set; }
        public IList<TcpConnectionRecord> Slot1Ipv4Tcp { get; private set; }
        public IList<TcpConnectionRecord> Slot2Ipv4Tcp { get; private set; }

        public OpenedAppNetworkInfo(
            string appKey,
            string displayName,
            string windowTitle,
            string exePath,
            int slot1Count,
            int slot2Count,
            int loopbackProxyCount,
            int unboundUdpCount,
            IList<TcpConnectionRecord> slot1Ipv4Tcp,
            IList<TcpConnectionRecord> slot2Ipv4Tcp)
        {
            AppKey = appKey;
            DisplayName = displayName;
            WindowTitle = windowTitle ?? string.Empty;
            ExePath = exePath ?? string.Empty;
            Slot1Count = slot1Count;
            Slot2Count = slot2Count;
            LoopbackProxyCount = loopbackProxyCount;
            UnboundUdpCount = unboundUdpCount;
            Slot1Ipv4Tcp = slot1Ipv4Tcp ?? new List<TcpConnectionRecord>();
            Slot2Ipv4Tcp = slot2Ipv4Tcp ?? new List<TcpConnectionRecord>();

            if (slot1Count > 0 && slot2Count > 0) Category = AppRouteCategory.Mixed;
            else if (slot1Count > 0) Category = AppRouteCategory.Slot1;
            else if (slot2Count > 0) Category = AppRouteCategory.Slot2;
            else if (loopbackProxyCount > 0) Category = AppRouteCategory.LocalProxy;
            else if (unboundUdpCount > 0) Category = AppRouteCategory.FollowDefault;
            else Category = AppRouteCategory.Idle;
        }
    }

    /// <summary>
    /// 当前打开的桌面程序网络出口识别服务：
    /// - 仅枚举用户真实打开的桌面窗口应用（排除系统壳与后台隐藏窗口），并自动归并多进程应用的子进程（如 Chrome/微信/WeGame）。
    /// - 通过原生 iphlpapi.dll (GetExtendedTcpTable / GetExtendedUdpTable) 依据本地源 IP 精准判定每个 App 走线路 1 还是线路 2。
    /// - 支持通过原生 SetTcpEntry 仅断开某应用在非默认线路上的粘滞 TCP 连接，无需重启应用即可切至新默认宽带。
    /// </summary>
    public static class AppNetworkInspectorService
    {
        private const int AF_INET = 2;
        private const int AF_INET6 = 23;
        private const int TCP_TABLE_OWNER_PID_ALL = 5;
        private const int UDP_TABLE_OWNER_PID = 1;
        private const uint MIB_TCP_STATE_SYN_SENT = 3;
        private const uint MIB_TCP_STATE_SYN_RCVD = 4;
        private const uint MIB_TCP_STATE_ESTAB = 5;
        private const uint MIB_TCP_STATE_CLOSE_WAIT = 8;
        private const uint MIB_TCP_STATE_DELETE_TCB = 12;

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const uint GW_OWNER = 4;
        private const int DWMWA_CLOAKED = 14;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, [MarshalAs(UnmanagedType.Bool)] bool sort, int ipVersion, int tblClass, uint reserved);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedUdpTable(IntPtr pUdpTable, ref int dwOutBufLen, [MarshalAs(UnmanagedType.Bool)] bool sort, int ipVersion, int tblClass, uint reserved);

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCPROW
        {
            public uint dwState;
            public uint dwLocalAddr;
            public uint dwLocalPort;
            public uint dwRemoteAddr;
            public uint dwRemotePort;
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint SetTcpEntry(ref MIB_TCPROW pTcpRow);

        private static readonly HashSet<string> IgnoredShellExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "textinputhost.exe",
            "shellexperiencehost.exe",
            "startmenuexperiencehost.exe",
            "searchhost.exe",
            "searchapp.exe",
            "lockapp.exe",
            "systemsettings.exe",
            "nvidia overlay.exe",
            "nvcontainer.exe",
            "applicationframehost.exe"
        };

        private static readonly Dictionary<string, string> FriendlyNameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "wechat.exe", "微信" },
            { "weixin.exe", "微信" },
            { "qq.exe", "QQ" },
            { "wegame.exe", "WeGame" },
            { "tgp_daemon.exe", "WeGame" },
            { "chrome.exe", "Google Chrome" },
            { "msedge.exe", "Microsoft Edge" },
            { "firefox.exe", "Firefox" },
            { "steam.exe", "Steam" },
            { "cloudmusic.exe", "网易云音乐" },
            { "qqmusic.exe", "QQ 音乐" },
            { "code.exe", "VS Code" },
            { "dingtalk.exe", "钉钉" },
            { "feishu.exe", "飞书" },
            { "wxwork.exe", "企业微信" },
            { "telegram.exe", "Telegram" },
            { "qbittorrent.exe", "qBittorrent" },
            { "thunder.exe", "迅雷" },
            { "bilibili.exe", "哔哩哔哩" }
        };

        private sealed class MutableAppGroup
        {
            public string AppKey;
            public string DisplayName;
            public string WindowTitle;
            public string ExePath;
            public string InstallDir;
            public readonly HashSet<uint> Pids = new HashSet<uint>();
            public int Slot1Count;
            public int Slot2Count;
            public int LoopbackProxyCount;
            public int UnboundUdpCount;
            public readonly List<TcpConnectionRecord> Slot1Ipv4Tcp = new List<TcpConnectionRecord>();
            public readonly List<TcpConnectionRecord> Slot2Ipv4Tcp = new List<TcpConnectionRecord>();
        }

        public static IList<OpenedAppNetworkInfo> InspectOpenedApps(string slot1Name, string slot2Name)
        {
            var slot1Ips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var slot2Ips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectAdapterIps(slot1Name, slot2Name, slot1Ips, slot2Ips);

            var pidPathCache = new Dictionary<uint, string>();
            uint selfPid = (uint)Process.GetCurrentProcess().Id;

            // 1. 枚举所有可见桌面应用窗口并按程序归并
            var groupsByKey = new Dictionary<string, MutableAppGroup>(StringComparer.OrdinalIgnoreCase);
            var groupsByExePath = new Dictionary<string, MutableAppGroup>(StringComparer.OrdinalIgnoreCase);
            var groupsByInstallDir = new Dictionary<string, MutableAppGroup>(StringComparer.OrdinalIgnoreCase);

            EnumWindows((hwnd, lParam) =>
            {
                if (!IsRealDesktopAppWindow(hwnd)) return true;

                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0u || pid == selfPid) return true;

                string winTitle = ReadWindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(winTitle)) return true;

                string exePath = GetProcessPathCached(pid, pidPathCache);
                if (string.IsNullOrWhiteSpace(exePath)) return true;

                string exeFile = Path.GetFileName(exePath) ?? string.Empty;

                // UWP 应用外壳：向下查找真实的 CoreWindow 子进程
                if (string.Equals(exeFile, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                {
                    uint childPid = FindRealUwpChildPid(hwnd, pid);
                    if (childPid != 0u && childPid != pid)
                    {
                        string childPath = GetProcessPathCached(childPid, pidPathCache);
                        if (!string.IsNullOrWhiteSpace(childPath))
                        {
                            pid = childPid;
                            exePath = childPath;
                            exeFile = Path.GetFileName(exePath) ?? string.Empty;
                        }
                    }
                }

                if (IgnoredShellExes.Contains(exeFile)) return true;
                if (string.Equals(exeFile, "explorer.exe", StringComparison.OrdinalIgnoreCase) &&
                    (winTitle == "Program Manager" || winTitle == "Windows 输入体验"))
                {
                    return true;
                }

                string appKey = exePath.ToLowerInvariant();
                MutableAppGroup group;
                if (!groupsByKey.TryGetValue(appKey, out group))
                {
                    string installDir = ExtractSafeAppInstallDir(exePath);
                    group = new MutableAppGroup
                    {
                        AppKey = appKey,
                        DisplayName = ResolveFriendlyAppName(exePath, exeFile, winTitle),
                        WindowTitle = winTitle,
                        ExePath = exePath,
                        InstallDir = installDir
                    };
                    groupsByKey[appKey] = group;
                    groupsByExePath[appKey] = group;
                    if (!string.IsNullOrEmpty(installDir) && !groupsByInstallDir.ContainsKey(installDir))
                    {
                        groupsByInstallDir[installDir] = group;
                    }
                }

                group.Pids.Add(pid);
                return true;
            }, IntPtr.Zero);

            if (groupsByKey.Count == 0)
            {
                return new List<OpenedAppNetworkInfo>();
            }

            // 建立 PID -> AppGroup 的快速查找器（包含多进程子进程与同目录组件进程）
            var pidToGroupCache = new Dictionary<uint, MutableAppGroup>();
            foreach (MutableAppGroup g in groupsByKey.Values)
            {
                foreach (uint p in g.Pids)
                {
                    pidToGroupCache[p] = g;
                }
            }

            Func<uint, MutableAppGroup> resolveOwnerGroup = pid =>
            {
                MutableAppGroup cached;
                if (pidToGroupCache.TryGetValue(pid, out cached))
                {
                    return cached;
                }

                string pPath = GetProcessPathCached(pid, pidPathCache);
                MutableAppGroup found = null;
                if (!string.IsNullOrEmpty(pPath))
                {
                    string lowerPath = pPath.ToLowerInvariant();
                    if (!groupsByExePath.TryGetValue(lowerPath, out found))
                    {
                        string dir = ExtractSafeAppInstallDir(pPath);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            groupsByInstallDir.TryGetValue(dir, out found);
                        }
                    }
                }

                pidToGroupCache[pid] = found;
                return found;
            };

            // 2. 扫描 IPv4 TCP、IPv6 TCP 与 IPv4 UDP 表并归属到对应桌面应用
            ScanIpv4TcpTable(slot1Ips, slot2Ips, resolveOwnerGroup);
            ScanIpv6TcpTable(slot1Ips, slot2Ips, resolveOwnerGroup);
            ScanIpv4UdpTable(slot1Ips, slot2Ips, resolveOwnerGroup);

            // 3. 排序：活跃直连应用 > 本地代理/默认路由 > 暂无外网连接
            var result = new List<OpenedAppNetworkInfo>(groupsByKey.Count);
            foreach (MutableAppGroup g in groupsByKey.Values)
            {
                result.Add(new OpenedAppNetworkInfo(
                    g.AppKey,
                    g.DisplayName,
                    g.WindowTitle,
                    g.ExePath,
                    g.Slot1Count,
                    g.Slot2Count,
                    g.LoopbackProxyCount,
                    g.UnboundUdpCount,
                    g.Slot1Ipv4Tcp,
                    g.Slot2Ipv4Tcp));
            }

            result.Sort((a, b) =>
            {
                int rankA = GetCategorySortRank(a.Category);
                int rankB = GetCategorySortRank(b.Category);
                if (rankA != rankB) return rankA.CompareTo(rankB);

                int totalA = a.Slot1Count + a.Slot2Count;
                int totalB = b.Slot1Count + b.Slot2Count;
                if (totalA != totalB) return totalB.CompareTo(totalA);

                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
            });

            return result;
        }

        public static int CloseStickyTcpConnections(IEnumerable<TcpConnectionRecord> records)
        {
            if (records == null) return 0;
            int closed = 0;
            foreach (TcpConnectionRecord rec in records)
            {
                if (rec == null) continue;
                var row = new MIB_TCPROW
                {
                    dwState = MIB_TCP_STATE_DELETE_TCB,
                    dwLocalAddr = rec.LocalAddrRaw,
                    dwLocalPort = rec.LocalPortRaw,
                    dwRemoteAddr = rec.RemoteAddrRaw,
                    dwRemotePort = rec.RemotePortRaw
                };
                if (SetTcpEntry(ref row) == 0u)
                {
                    closed++;
                }
            }
            return closed;
        }

        private static int GetCategorySortRank(AppRouteCategory cat)
        {
            switch (cat)
            {
                case AppRouteCategory.Mixed: return 0;
                case AppRouteCategory.Slot1: return 1;
                case AppRouteCategory.Slot2: return 2;
                case AppRouteCategory.LocalProxy: return 3;
                case AppRouteCategory.FollowDefault: return 4;
                default: return 5;
            }
        }

        private static void CollectAdapterIps(string slot1Name, string slot2Name, HashSet<string> slot1Ips, HashSet<string> slot2Ips)
        {
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    bool isSlot1 = string.Equals(nic.Name, slot1Name, StringComparison.OrdinalIgnoreCase);
                    bool isSlot2 = string.Equals(nic.Name, slot2Name, StringComparison.OrdinalIgnoreCase);
                    if (!isSlot1 && !isSlot2) continue;

                    HashSet<string> targetSet = isSlot1 ? slot1Ips : slot2Ips;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (uni.Address == null) continue;
                        if (uni.Address.AddressFamily == AddressFamily.InterNetwork ||
                            uni.Address.AddressFamily == AddressFamily.InterNetworkV6)
                        {
                            targetSet.Add(NormalizeIpKey(uni.Address));
                        }
                    }
                }
            }
            catch
            {
                // 忽略过渡期异常
            }
        }

        private static string NormalizeIpKey(IPAddress addr)
        {
            if (addr.AddressFamily == AddressFamily.InterNetworkV6 && addr.ScopeId != 0)
            {
                return new IPAddress(addr.GetAddressBytes()).ToString();
            }
            return addr.ToString();
        }

        private static void ScanIpv4TcpTable(
            HashSet<string> slot1Ips,
            HashSet<string> slot2Ips,
            Func<uint, MutableAppGroup> resolveOwnerGroup)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
            if (size <= 4) return;

            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0u) return;

                int count = Marshal.ReadInt32(buf, 0);
                int maxRows = (size - 4) / 24;
                if (count > maxRows) count = maxRows;

                for (int i = 0; i < count; i++)
                {
                    int off = 4 + i * 24;
                    uint state = unchecked((uint)Marshal.ReadInt32(buf, off + 0));
                    if (state != MIB_TCP_STATE_ESTAB && state != MIB_TCP_STATE_SYN_SENT &&
                        state != MIB_TCP_STATE_SYN_RCVD && state != MIB_TCP_STATE_CLOSE_WAIT)
                    {
                        continue;
                    }

                    uint pid = unchecked((uint)Marshal.ReadInt32(buf, off + 20));
                    MutableAppGroup group = resolveOwnerGroup(pid);
                    if (group == null) continue;

                    uint localAddrRaw = unchecked((uint)Marshal.ReadInt32(buf, off + 4));
                    uint localPortRaw = unchecked((uint)Marshal.ReadInt32(buf, off + 8));
                    uint remoteAddrRaw = unchecked((uint)Marshal.ReadInt32(buf, off + 12));
                    uint remotePortRaw = unchecked((uint)Marshal.ReadInt32(buf, off + 16));

                    var localIp = new IPAddress(localAddrRaw);
                    var remoteIp = new IPAddress(remoteAddrRaw);
                    string localKey = localIp.ToString();

                    if (IPAddress.IsLoopback(remoteIp) || IPAddress.IsLoopback(localIp))
                    {
                        group.LoopbackProxyCount++;
                        continue;
                    }

                    if (slot1Ips.Contains(localKey))
                    {
                        group.Slot1Count++;
                        if (state == MIB_TCP_STATE_ESTAB || state == MIB_TCP_STATE_CLOSE_WAIT)
                        {
                            group.Slot1Ipv4Tcp.Add(new TcpConnectionRecord(localAddrRaw, localPortRaw, remoteAddrRaw, remotePortRaw, 1));
                        }
                    }
                    else if (slot2Ips.Contains(localKey))
                    {
                        group.Slot2Count++;
                        if (state == MIB_TCP_STATE_ESTAB || state == MIB_TCP_STATE_CLOSE_WAIT)
                        {
                            group.Slot2Ipv4Tcp.Add(new TcpConnectionRecord(localAddrRaw, localPortRaw, remoteAddrRaw, remotePortRaw, 2));
                        }
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private static void ScanIpv6TcpTable(
            HashSet<string> slot1Ips,
            HashSet<string> slot2Ips,
            Func<uint, MutableAppGroup> resolveOwnerGroup)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0);
            if (size <= 4) return;

            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0) != 0u) return;

                int count = Marshal.ReadInt32(buf, 0);
                int maxRows = (size - 4) / 56;
                if (count > maxRows) count = maxRows;

                byte[] localBytes = new byte[16];
                byte[] remoteBytes = new byte[16];

                for (int i = 0; i < count; i++)
                {
                    int off = 4 + i * 56;
                    uint state = unchecked((uint)Marshal.ReadInt32(buf, off + 48));
                    if (state != MIB_TCP_STATE_ESTAB && state != MIB_TCP_STATE_SYN_SENT &&
                        state != MIB_TCP_STATE_SYN_RCVD && state != MIB_TCP_STATE_CLOSE_WAIT)
                    {
                        continue;
                    }

                    uint pid = unchecked((uint)Marshal.ReadInt32(buf, off + 52));
                    MutableAppGroup group = resolveOwnerGroup(pid);
                    if (group == null) continue;

                    Marshal.Copy(new IntPtr(buf.ToInt64() + off), localBytes, 0, 16);
                    Marshal.Copy(new IntPtr(buf.ToInt64() + off + 24), remoteBytes, 0, 16);

                    var localIp = new IPAddress(localBytes);
                    var remoteIp = new IPAddress(remoteBytes);
                    if (IPAddress.IsLoopback(localIp) || IPAddress.IsLoopback(remoteIp))
                    {
                        group.LoopbackProxyCount++;
                        continue;
                    }

                    string localKey = localIp.ToString();
                    if (slot1Ips.Contains(localKey)) group.Slot1Count++;
                    else if (slot2Ips.Contains(localKey)) group.Slot2Count++;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private static void ScanIpv4UdpTable(
            HashSet<string> slot1Ips,
            HashSet<string> slot2Ips,
            Func<uint, MutableAppGroup> resolveOwnerGroup)
        {
            int size = 0;
            GetExtendedUdpTable(IntPtr.Zero, ref size, false, AF_INET, UDP_TABLE_OWNER_PID, 0);
            if (size <= 4) return;

            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedUdpTable(buf, ref size, false, AF_INET, UDP_TABLE_OWNER_PID, 0) != 0u) return;

                int count = Marshal.ReadInt32(buf, 0);
                int maxRows = (size - 4) / 12;
                if (count > maxRows) count = maxRows;

                for (int i = 0; i < count; i++)
                {
                    int off = 4 + i * 12;
                    uint pid = unchecked((uint)Marshal.ReadInt32(buf, off + 8));
                    MutableAppGroup group = resolveOwnerGroup(pid);
                    if (group == null) continue;

                    uint localAddrRaw = unchecked((uint)Marshal.ReadInt32(buf, off + 0));
                    if (localAddrRaw == 0u)
                    {
                        group.UnboundUdpCount++;
                        continue;
                    }

                    var localIp = new IPAddress(localAddrRaw);
                    if (IPAddress.IsLoopback(localIp)) continue;

                    string localKey = localIp.ToString();
                    if (slot1Ips.Contains(localKey)) group.Slot1Count++;
                    else if (slot2Ips.Contains(localKey)) group.Slot2Count++;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private static bool IsRealDesktopAppWindow(IntPtr hwnd)
        {
            if (!IsWindowVisible(hwnd)) return false;
            if (GetWindowTextLength(hwnd) <= 0) return false;

            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0)
            {
                return false;
            }

            if ((exStyle & WS_EX_APPWINDOW) == 0 && GetWindow(hwnd, GW_OWNER) != IntPtr.Zero)
            {
                return false;
            }

            try
            {
                int cloaked;
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                {
                    return false;
                }
            }
            catch
            {
                // 忽略旧环境不支持
            }

            return true;
        }

        private static uint FindRealUwpChildPid(IntPtr hostHwnd, uint hostPid)
        {
            uint found = 0u;
            EnumChildWindows(hostHwnd, (child, lParam) =>
            {
                uint cpid;
                GetWindowThreadProcessId(child, out cpid);
                if (cpid != 0u && cpid != hostPid)
                {
                    found = cpid;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static string ReadWindowTitle(IntPtr hwnd)
        {
            int len = GetWindowTextLength(hwnd);
            if (len <= 0) return string.Empty;
            var sb = new StringBuilder(Math.Min(len + 1, 256));
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString().Trim();
        }

        private static string GetProcessPathCached(uint pid, Dictionary<uint, string> cache)
        {
            string cached;
            if (cache.TryGetValue(pid, out cached)) return cached;

            string path = string.Empty;
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(520);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(hProc, 0, sb, ref size) && size > 0)
                    {
                        path = sb.ToString(0, size);
                    }
                }
                finally
                {
                    CloseHandle(hProc);
                }
            }

            cache[pid] = path;
            return path;
        }

        private static string ExtractSafeAppInstallDir(string exePath)
        {
            try
            {
                string dir = Path.GetDirectoryName(exePath);
                if (string.IsNullOrWhiteSpace(dir)) return string.Empty;
                string lower = dir.TrimEnd('\\').ToLowerInvariant();

                if (lower.EndsWith("\\windows") || lower.EndsWith("\\system32") || lower.EndsWith("\\syswow64") ||
                    lower.EndsWith("\\program files") || lower.EndsWith("\\program files (x86)") ||
                    lower.EndsWith("\\desktop") || lower.EndsWith("\\downloads"))
                {
                    return string.Empty;
                }
                return lower;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ResolveFriendlyAppName(string exePath, string exeFile, string windowTitle)
        {
            string mapped;
            if (FriendlyNameMap.TryGetValue(exeFile, out mapped))
            {
                return mapped;
            }

            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.FileDescription))
                {
                    string desc = info.FileDescription.Trim();
                    if (desc.Length <= 28 && !string.Equals(desc, "Application", StringComparison.OrdinalIgnoreCase))
                    {
                        return desc;
                    }
                }
                if (!string.IsNullOrWhiteSpace(info.ProductName))
                {
                    string prod = info.ProductName.Trim();
                    if (prod.Length <= 28) return prod;
                }
            }
            catch
            {
                // 忽略版本信息读取异常
            }

            string baseName = Path.GetFileNameWithoutExtension(exeFile);
            return !string.IsNullOrWhiteSpace(baseName) ? baseName : windowTitle;
        }
    }
}
