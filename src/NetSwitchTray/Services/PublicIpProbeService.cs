using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NetSwitchTray.Services
{
    public sealed class PublicIpProbeResult
    {
        public bool Success { get; private set; }
        public string PublicIp { get; private set; }
        public string PublicIpv6 { get; private set; }
        public string LocationAndIsp { get; private set; }
        public long? DnsLatencyMs { get; private set; }
        public string GatewayLatencyText { get; private set; }
        public string ErrorMessage { get; private set; }

        public PublicIpProbeResult(
            bool success,
            string publicIp,
            string publicIpv6,
            string locationAndIsp,
            long? dnsLatencyMs,
            string gatewayLatencyText,
            string errorMessage)
        {
            Success = success;
            PublicIp = publicIp ?? string.Empty;
            PublicIpv6 = publicIpv6 ?? string.Empty;
            LocationAndIsp = locationAndIsp ?? string.Empty;
            DnsLatencyMs = dnsLatencyMs;
            GatewayLatencyText = gatewayLatencyText ?? string.Empty;
            ErrorMessage = errorMessage ?? string.Empty;
        }

        public string BuildCompactSummary()
        {
            if (!Success)
            {
                return string.IsNullOrWhiteSpace(ErrorMessage) ? "公网出口探测失败" : ErrorMessage;
            }

            var parts = new List<string>();
            parts.Add("出口 " + PublicIp);
            if (!string.IsNullOrWhiteSpace(LocationAndIsp))
            {
                parts.Add(LocationAndIsp);
            }
            if (!string.IsNullOrWhiteSpace(PublicIpv6))
            {
                parts.Add("IPv6=" + PublicIpv6);
            }
            if (DnsLatencyMs.HasValue)
            {
                parts.Add(string.Format("公网 {0}ms", DnsLatencyMs.Value));
            }
            if (!string.IsNullOrWhiteSpace(GatewayLatencyText))
            {
                parts.Add(GatewayLatencyText);
            }
            return string.Join(" · ", parts.ToArray());
        }
    }

    /// <summary>
    /// 按需触发的公网出口探测服务（强制走纯 IPv4 套接字直连国内节点，毫秒级响应、零 WPAD 代理卡顿、零后台流量）。
    /// </summary>
    public static class PublicIpProbeService
    {
        private static readonly Regex UnicodeEscapeRegex = new Regex(@"\\u([0-9a-fA-F]{4})", RegexOptions.Compiled);

        public static Task<PublicIpProbeResult> ProbeAsync(
            string slot1Name,
            string slot1Gateway,
            string slot2Name,
            string slot2Gateway,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return Task.Run(() => ProbeInternal(slot1Name, slot1Gateway, slot2Name, slot2Gateway, cancellationToken), cancellationToken);
        }

        private static PublicIpProbeResult ProbeInternal(
            string slot1Name,
            string slot1Gateway,
            string slot2Name,
            string slot2Gateway,
            CancellationToken ct)
        {
            string ipv4 = string.Empty;
            string loc = string.Empty;
            string err;

            // 并行执行轻量 Ping（1 秒硬超时，不拖慢整体返回）
            Task<long?> dnsPingTask = Task.Run(() => PingFirstAvailableMs(new[] { "223.5.5.5", "119.29.29.29" }, 1000));
            Task<long?> gw1Task = !string.IsNullOrWhiteSpace(slot1Gateway)
                ? Task.Run(() => PingSingleMs(slot1Gateway, 800))
                : Task.FromResult<long?>(null);
            Task<long?> gw2Task = !string.IsNullOrWhiteSpace(slot2Gateway)
                ? Task.Run(() => PingSingleMs(slot2Gateway, 800))
                : Task.FromResult<long?>(null);

            // 1. 首选：强制纯 IPv4 Socket + TLS1.2 直连 myip.ipip.net（国内 ~50ms 一次拿全 IPv4 + 中文归属地）
            if (!ct.IsCancellationRequested && TryProbeIpipIpv4(true, 2200, out ipv4, out loc, out err))
            {
                // 命中 HTTPS IPv4
            }
            // 2. 兜底：强制纯 IPv4 Socket HTTP 直连 myip.ipip.net
            else if (!ct.IsCancellationRequested && TryProbeIpipIpv4(false, 2000, out ipv4, out loc, out err))
            {
                // 命中 HTTP IPv4
            }
            // 3. 兜底：强制纯 IPv4 Socket 直连 4.ipw.cn
            else if (!ct.IsCancellationRequested && TryProbeIpwIpv4(2000, out ipv4, out err))
            {
                loc = string.Empty;
            }
            // 4. 兜底：强制纯 IPv4 Socket 直连 ip-api.com
            else if (!ct.IsCancellationRequested && TryProbeIpApiIpv4(2200, out ipv4, out loc, out err))
            {
                // 命中 ip-api IPv4
            }

            long? dnsMs = SafeAwaitResult(dnsPingTask, 1200);
            long? gw1Ms = SafeAwaitResult(gw1Task, 900);
            long? gw2Ms = SafeAwaitResult(gw2Task, 900);

            var gwParts = new List<string>();
            if (gw1Ms.HasValue) gwParts.Add(string.Format("{0}网关 {1}ms", slot1Name, gw1Ms.Value));
            if (gw2Ms.HasValue) gwParts.Add(string.Format("{0}网关 {1}ms", slot2Name, gw2Ms.Value));
            string gwText = string.Join(" / ", gwParts.ToArray());

            if (string.IsNullOrWhiteSpace(ipv4))
            {
                string failMsg = dnsMs.HasValue
                    ? string.Format("公网可达({0}ms)，但 IPv4 出口查询超时", dnsMs.Value)
                    : "公网出口查询失败，请检查网络连接";
                return new PublicIpProbeResult(false, string.Empty, string.Empty, string.Empty, dnsMs, gwText, failMsg);
            }

            return new PublicIpProbeResult(true, ipv4, string.Empty, loc, dnsMs, gwText, string.Empty);
        }

        private static bool TryProbeIpipIpv4(bool useTls, int timeoutMs, out string ip, out string location, out string error)
        {
            ip = string.Empty;
            location = string.Empty;
            error = string.Empty;

            string body;
            if (!TryRawIpv4HttpGet("myip.ipip.net", useTls ? 443 : 80, "/json", useTls, timeoutMs, out body, out error))
            {
                return false;
            }

            string candidate = ExtractJsonString(body, "ip");
            if (!IsIpv4(candidate))
            {
                return false;
            }

            ip = candidate;
            Match arrMatch = Regex.Match(body, "\"location\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
            if (arrMatch.Success)
            {
                MatchCollection items = Regex.Matches(arrMatch.Groups[1].Value, "\"((?:\\\\.|[^\"])*)\"");
                var tokens = new List<string>();
                foreach (Match m in items)
                {
                    string val = DecodeJsonString(m.Groups[1].Value).Trim();
                    if (!string.IsNullOrEmpty(val) && !string.Equals(val, "中国", StringComparison.Ordinal))
                    {
                        if (!tokens.Contains(val))
                        {
                            tokens.Add(val);
                        }
                    }
                }
                location = string.Join(" ", tokens.ToArray());
            }

            return true;
        }

        private static bool TryProbeIpwIpv4(int timeoutMs, out string ip, out string error)
        {
            ip = string.Empty;
            error = string.Empty;

            string body;
            if (!TryRawIpv4HttpGet("4.ipw.cn", 443, "/", true, timeoutMs, out body, out error))
            {
                return false;
            }

            string trimmed = body.Trim();
            if (!IsIpv4(trimmed))
            {
                return false;
            }

            ip = trimmed;
            return true;
        }

        private static bool TryProbeIpApiIpv4(int timeoutMs, out string ip, out string location, out string error)
        {
            ip = string.Empty;
            location = string.Empty;
            error = string.Empty;

            string body;
            if (!TryRawIpv4HttpGet("ip-api.com", 80, "/json/?lang=zh-CN", false, timeoutMs, out body, out error))
            {
                return false;
            }

            string candidate = ExtractJsonString(body, "query");
            if (!IsIpv4(candidate))
            {
                return false;
            }

            ip = candidate;
            string region = ExtractJsonString(body, "regionName");
            string city = ExtractJsonString(body, "city");
            string isp = ExtractJsonString(body, "isp");

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(region)) parts.Add(region);
            if (!string.IsNullOrWhiteSpace(city) && !string.Equals(city, region, StringComparison.Ordinal)) parts.Add(city);
            if (!string.IsNullOrWhiteSpace(isp)) parts.Add(isp);
            location = string.Join(" ", parts.ToArray());
            return true;
        }

        /// <summary>
        /// 使用纯 IPv4 套接字（AddressFamily.InterNetwork）直连目标主机，
        /// 彻底避免双栈走 IPv6 以及 HttpWebRequest 自动代理(WPAD)探测导致的卡顿。
        /// </summary>
        private static bool TryRawIpv4HttpGet(
            string host,
            int port,
            string path,
            bool useTls,
            int timeoutMs,
            out string body,
            out string error)
        {
            body = string.Empty;
            error = string.Empty;

            try
            {
                IPAddress ipv4Addr = ResolveFirstIpv4(host, Math.Min(1500, timeoutMs));
                if (ipv4Addr == null)
                {
                    error = "DNS 未解析到 IPv4 地址";
                    return false;
                }

                using (var tcp = new TcpClient(AddressFamily.InterNetwork))
                {
                    IAsyncResult ar = tcp.BeginConnect(ipv4Addr, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false))
                    {
                        error = "连接超时";
                        return false;
                    }
                    tcp.EndConnect(ar);
                    tcp.SendTimeout = timeoutMs;
                    tcp.ReceiveTimeout = timeoutMs;

                    string requestText = string.Format(
                        "GET {0} HTTP/1.0\r\nHost: {1}\r\nUser-Agent: NetSwitchTray/1.26\r\nAccept: */*\r\nAccept-Encoding: identity\r\nConnection: close\r\n\r\n",
                        path,
                        host);
                    byte[] reqBytes = Encoding.ASCII.GetBytes(requestText);

                    string rawResponse;
                    if (useTls)
                    {
                        using (var ssl = new SslStream(tcp.GetStream(), false))
                        {
                            ssl.ReadTimeout = timeoutMs;
                            ssl.WriteTimeout = timeoutMs;
                            ssl.AuthenticateAsClient(host, null, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false);
                            ssl.Write(reqBytes, 0, reqBytes.Length);
                            ssl.Flush();
                            rawResponse = ReadStreamToString(ssl, 65536);
                        }
                    }
                    else
                    {
                        NetworkStream ns = tcp.GetStream();
                        ns.ReadTimeout = timeoutMs;
                        ns.WriteTimeout = timeoutMs;
                        ns.Write(reqBytes, 0, reqBytes.Length);
                        ns.Flush();
                        rawResponse = ReadStreamToString(ns, 65536);
                    }

                    if (string.IsNullOrWhiteSpace(rawResponse))
                    {
                        error = "响应为空";
                        return false;
                    }

                    int sepIdx = rawResponse.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (sepIdx >= 0)
                    {
                        body = rawResponse.Substring(sepIdx + 4);
                    }
                    else
                    {
                        int lfIdx = rawResponse.IndexOf("\n\n", StringComparison.Ordinal);
                        body = lfIdx >= 0 ? rawResponse.Substring(lfIdx + 2) : rawResponse;
                    }

                    return !string.IsNullOrWhiteSpace(body);
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static IPAddress ResolveFirstIpv4(string host, int timeoutMs)
        {
            try
            {
                IAsyncResult ar = Dns.BeginGetHostAddresses(host, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false))
                {
                    return null;
                }
                IPAddress[] addrs = Dns.EndGetHostAddresses(ar);
                if (addrs == null) return null;
                foreach (IPAddress a in addrs)
                {
                    if (a.AddressFamily == AddressFamily.InterNetwork)
                    {
                        return a;
                    }
                }
            }
            catch
            {
                // 忽略 DNS 异常
            }
            return null;
        }

        private static string ReadStreamToString(Stream stream, int maxBytes)
        {
            byte[] buf = new byte[4096];
            using (var ms = new MemoryStream())
            {
                int total = 0;
                while (total < maxBytes)
                {
                    int read = stream.Read(buf, 0, Math.Min(buf.Length, maxBytes - total));
                    if (read <= 0) break;
                    ms.Write(buf, 0, read);
                    total += read;
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static bool IsIpv4(string text)
        {
            IPAddress addr;
            return !string.IsNullOrWhiteSpace(text) &&
                   IPAddress.TryParse(text.Trim(), out addr) &&
                   addr.AddressFamily == AddressFamily.InterNetwork;
        }

        private static string ExtractJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return string.Empty;
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"])*)\"";
            Match m = Regex.Match(json, pattern);
            return m.Success ? DecodeJsonString(m.Groups[1].Value).Trim() : string.Empty;
        }

        private static string DecodeJsonString(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            string unescaped = UnicodeEscapeRegex.Replace(raw, match =>
            {
                int code = Convert.ToInt32(match.Groups[1].Value, 16);
                return ((char)code).ToString();
            });
            return unescaped.Replace("\\\"", "\"").Replace("\\\\", "\\").Replace("\\/", "/");
        }

        private static long? PingFirstAvailableMs(string[] hosts, int timeoutMs)
        {
            foreach (string host in hosts)
            {
                long? ms = PingSingleMs(host, timeoutMs);
                if (ms.HasValue) return ms;
            }
            return null;
        }

        private static long? PingSingleMs(string host, int timeoutMs)
        {
            try
            {
                using (var ping = new Ping())
                {
                    PingReply reply = ping.Send(host, timeoutMs);
                    if (reply != null && reply.Status == IPStatus.Success)
                    {
                        return reply.RoundtripTime;
                    }
                }
            }
            catch
            {
                // 忽略单次探测异常
            }
            return null;
        }

        private static long? SafeAwaitResult(Task<long?> task, int waitMs)
        {
            try
            {
                if (task.Wait(waitMs))
                {
                    return task.Result;
                }
            }
            catch
            {
                // 忽略超时或取消
            }
            return null;
        }
    }
}
