using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LocalPrintBridge
{
    public record DiscoveredLanPrinter(string Ip, int Port, long LatencyMs, bool Reachable);

    public record SerialPortInfo(string PortName, string FriendlyName, string HardwareId, bool IsLikelyPager);

    public class DeviceDiscoveryService
    {
        private static readonly Regex ComPortRegex = new(@"COM\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly string[] PagerKeywords =
        {
            "CH340", "CH341", "CP210", "FTDI", "PL2303", "PROLIFIC", "USB-SERIAL", "SILICON LABS"
        };

        public async Task<List<DiscoveredLanPrinter>> DiscoverLanPrintersAsync(int port = 9100, int timeoutMs = 300, CancellationToken ct = default)
        {
            port = (port >= 1 && port <= 65535) ? port : 9100;
            timeoutMs = Math.Clamp(timeoutMs, 100, 3000);

            var candidateIps = new HashSet<string>(StringComparer.Ordinal);

            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up)
                        continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                        continue;

                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                            continue;

                        byte[] bytes = ua.Address.GetAddressBytes();
                        if (!IsPrivateIpv4(bytes))
                            continue;

                        string prefix = $"{bytes[0]}.{bytes[1]}.{bytes[2]}";
                        for (int host = 1; host <= 254; host++)
                            candidateIps.Add($"{prefix}.{host}");
                    }
                }
            }
            catch
            {
                // Không có interface khả dụng -> trả danh sách rỗng
            }

            var results = new ConcurrentBag<DiscoveredLanPrinter>();
            using var semaphore = new SemaphoreSlim(64, 64);

            var tasks = candidateIps.Select(async ip =>
            {
                try
                {
                    await semaphore.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    if (ct.IsCancellationRequested)
                        return;

                    using var client = new TcpClient();
                    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    linkedCts.CancelAfter(timeoutMs);

                    var sw = Stopwatch.StartNew();
                    try
                    {
                        await client.ConnectAsync(ip, port, linkedCts.Token).ConfigureAwait(false);
                        sw.Stop();
                        if (client.Connected)
                        {
                            results.Add(new DiscoveredLanPrinter(ip, port, sw.ElapsedMilliseconds, true));
                        }
                    }
                    catch (SocketException)
                    {
                        // IP không mở cổng -> bỏ qua
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // Timeout cục bộ của từng IP -> bỏ qua
                    }
                    catch (OperationCanceledException)
                    {
                        // Đã hủy toàn bộ
                    }
                }
                finally
                {
                    semaphore.Release();
                }
            }).ToList();

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Dừng khi ct bị hủy
            }

            return results
                .OrderBy(r => GetIPv4SortKey(r.Ip))
                .ThenBy(r => r.Ip, StringComparer.Ordinal)
                .ToList();
        }

        public List<SerialPortInfo> GetDetailedSerialPorts()
        {
            var metadata = ReadPortMetadataFromRegistry();
            var ports = GetNormalizedPortNames();
            var result = new List<SerialPortInfo>(ports.Count);

            foreach (string portName in ports)
            {
                metadata.TryGetValue(portName, out var meta);
                string friendlyName = string.IsNullOrWhiteSpace(meta.FriendlyName) ? portName : meta.FriendlyName;
                string hardwareId = string.IsNullOrWhiteSpace(meta.HardwareId) ? string.Empty : meta.HardwareId;
                result.Add(new SerialPortInfo(portName, friendlyName, hardwareId, IsLikelyPagerHardware(friendlyName, hardwareId)));
            }

            return result;
        }

        public static bool IsLikelyPagerHardware(string? friendlyName, string? hardwareId)
        {
            string combined = $"{friendlyName} {hardwareId}";
            foreach (string keyword in PagerKeywords)
            {
                if (combined.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public string ResolveComPort(string? requestedComPort, string? preferredHardwareId = null)
        {
            return ResolveComPortFromList(GetDetailedSerialPorts(), requestedComPort, preferredHardwareId);
        }

        public static string ResolveComPortFromList(IReadOnlyList<SerialPortInfo> ports, string? requestedComPort, string? preferredHardwareId = null)
        {
            if (!string.IsNullOrWhiteSpace(requestedComPort))
                return requestedComPort.Trim();

            if (ports.Count == 0)
                throw new Exception("Không tìm thấy cổng COM nào trên máy tính!");

            if (!string.IsNullOrWhiteSpace(preferredHardwareId))
            {
                var preferred = ports.FirstOrDefault(p =>
                    !string.IsNullOrEmpty(p.HardwareId) &&
                    p.HardwareId.Contains(preferredHardwareId, StringComparison.OrdinalIgnoreCase));
                if (preferred != null)
                    return preferred.PortName;
            }

            var likelyPager = ports.FirstOrDefault(p => p.IsLikelyPager);
            if (likelyPager != null)
                return likelyPager.PortName;

            return ports[0].PortName;
        }

        private static bool IsPrivateIpv4(byte[] bytes)
        {
            if (bytes.Length != 4)
                return false;

            if (bytes[0] == 10)
                return true;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                return true;
            if (bytes[0] == 192 && bytes[1] == 168)
                return true;

            return false;
        }

        private static long GetIPv4SortKey(string ip)
        {
            if (IPAddress.TryParse(ip, out var address) && address.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = address.GetAddressBytes();
                return ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3];
            }
            return long.MaxValue;
        }

        private static List<string> GetNormalizedPortNames()
        {
            return SerialPort.GetPortNames()
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static Dictionary<string, (string FriendlyName, string HardwareId)> ReadPortMetadataFromRegistry()
        {
            var map = new Dictionary<string, (string FriendlyName, string HardwareId)>(StringComparer.OrdinalIgnoreCase);

            try
            {
                string[] registryRoots =
                {
                    @"SYSTEM\CurrentControlSet\Enum\USB",
                    @"SYSTEM\CurrentControlSet\Enum\FTDIBUS"
                };

                foreach (string root in registryRoots)
                {
                    try
                    {
                        using var rootKey = Registry.LocalMachine.OpenSubKey(root, false);
                        if (rootKey == null)
                            continue;

                        foreach (string deviceName in rootKey.GetSubKeyNames())
                        {
                            try
                            {
                                using var deviceKey = rootKey.OpenSubKey(deviceName, false);
                                if (deviceKey == null)
                                    continue;

                                foreach (string instanceName in deviceKey.GetSubKeyNames())
                                {
                                    try
                                    {
                                        using var instanceKey = deviceKey.OpenSubKey(instanceName, false);
                                        if (instanceKey == null)
                                            continue;

                                        string friendly = instanceKey.GetValue("FriendlyName") as string ?? string.Empty;
                                        if (string.IsNullOrWhiteSpace(friendly))
                                            continue;

                                        var match = ComPortRegex.Match(friendly);
                                        if (!match.Success)
                                            continue;

                                        string comPort = match.Value.ToUpperInvariant();
                                        if (map.ContainsKey(comPort))
                                            continue;

                                        string hardwareId = string.Empty;
                                        object? rawHardwareId = instanceKey.GetValue("HardwareID");
                                        if (rawHardwareId is string[] idArray && idArray.Length > 0)
                                            hardwareId = idArray[0];
                                        else if (rawHardwareId is string singleId)
                                            hardwareId = singleId;

                                        if (string.IsNullOrWhiteSpace(hardwareId))
                                            hardwareId = instanceName;

                                        map[comPort] = (friendly.Trim(), hardwareId.Trim());
                                    }
                                    catch
                                    {
                                        // Bỏ qua instance lỗi quyền/đọc
                                    }
                                }
                            }
                            catch
                            {
                                // Bỏ qua device lỗi quyền/đọc
                            }
                        }
                    }
                    catch
                    {
                        // Bỏ qua root lỗi quyền/không tồn tại
                    }
                }
            }
            catch
            {
                // Không truy cập được Registry -> trả metadata rỗng
            }

            return map;
        }
    }
}
