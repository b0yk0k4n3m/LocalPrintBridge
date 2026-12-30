using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace LocalPrintBridge
{
    /// <summary>
    /// Quản lý gửi lệnh rung thẻ qua cổng Serial (COM Port).
    /// Tự động mở/đóng cổng, hỗ trợ nhiều request đồng thời (thread-safe).
    /// </summary>
    public class PagerManager
    {
        // Cache giữ cổng Serial đang mở (key = COM port name)
        private readonly ConcurrentDictionary<string, SerialPort> _openPorts = new();
        private readonly object _lockObj = new();

        private readonly DeviceDiscoveryService _discoveryService;
        private string? _preferredHardwareId;
        private int _minIntervalMs = 250;
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _portSemaphores = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DateTime> _lastSentAtUtc = new(StringComparer.OrdinalIgnoreCase);

        public PagerManager(DeviceDiscoveryService? discoveryService = null)
        {
            _discoveryService = discoveryService ?? new DeviceDiscoveryService();
            ReloadConfig();
        }

        /// <summary>
        /// Đọc lại cấu hình PagerConfig từ appsettings.json (hỗ trợ hot-reload).
        /// </summary>
        public void ReloadConfig()
        {
            try
            {
                var builder = new ConfigurationBuilder()
                    .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);
                var config = builder.Build();

                _preferredHardwareId = config["PagerConfig:PreferredHardwareId"];
                int minInterval = config.GetValue<int>("PagerConfig:MinIntervalMs", 250);
                _minIntervalMs = Math.Clamp(minInterval, 0, 2000);
            }
            catch
            {
                _preferredHardwareId = null;
                _minIntervalMs = 250;
            }
        }

        public List<SerialPortInfo> GetDetailedPorts() => _discoveryService.GetDetailedSerialPorts();

        /// <summary>
        /// Trả về danh sách tất cả các cổng COM đang có trên máy (vd: COM3, COM4...)
        /// </summary>
        public string[] GetAvailablePorts()
        {
            return SerialPort.GetPortNames();
        }

        public async Task<string> EnqueuePagerCommandAsync(
            string? comPort,
            byte[] commandBytes,
            int baudRate = 9600,
            int dataBits = 8,
            int stopBits = 1,
            string parity = "none",
            CancellationToken ct = default)
        {
            string resolvedPort = _discoveryService.ResolveComPort(comPort, _preferredHardwareId);
            var semaphore = _portSemaphores.GetOrAdd(resolvedPort, _ => new SemaphoreSlim(1, 1));

            await semaphore.WaitAsync(ct);
            try
            {
                if (_minIntervalMs > 0 && _lastSentAtUtc.TryGetValue(resolvedPort, out var lastUtc))
                {
                    int remainingMs = _minIntervalMs - (int)(DateTime.UtcNow - lastUtc).TotalMilliseconds;
                    if (remainingMs > 0)
                        await Task.Delay(remainingMs, ct);
                }

                SendPagerCommand(resolvedPort, commandBytes, baudRate, dataBits, stopBits, parity);
                _lastSentAtUtc[resolvedPort] = DateTime.UtcNow;
                return resolvedPort;
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>
        /// Gửi lệnh rung thẻ qua Serial COM port.
        /// </summary>
        /// <param name="comPort">Tên cổng COM (vd: "COM3"). Nếu null/empty, dùng cổng COM đầu tiên tìm thấy.</param>
        /// <param name="commandBytes">Chuỗi byte lệnh rung (đã decode từ Base64)</param>
        /// <param name="baudRate">Tốc độ truyền (vd: 9600)</param>
        /// <param name="dataBits">Data bits (mặc định 8)</param>
        /// <param name="stopBits">Stop bits (mặc định 1)</param>
        /// <param name="parity">Parity (mặc định "none")</param>
        public void SendPagerCommand(
            string? comPort,
            byte[] commandBytes,
            int baudRate = 9600,
            int dataBits = 8,
            int stopBits = 1,
            string parity = "none")
        {
            // Tự detect cổng COM thông minh nếu không chỉ định
            comPort = _discoveryService.ResolveComPort(comPort, _preferredHardwareId);

            var parsedParity = ParseParity(parity);
            var parsedStopBits = ParseStopBits(stopBits);

            lock (_lockObj)
            {
                SerialPort? port = null;

                // Kiểm tra xem cổng đã được cache và đang mở chưa
                if (_openPorts.TryGetValue(comPort, out port) && port.IsOpen)
                {
                    // Kiểm tra đầy đủ 4 thông số cấu hình
                    if (port.BaudRate != baudRate ||
                        port.DataBits != dataBits ||
                        port.Parity != parsedParity ||
                        port.StopBits != parsedStopBits)
                    {
                        // Config khác → đóng rồi mở lại
                        SafeClosePort(port);
                        _openPorts.TryRemove(comPort, out _);
                        port = null;
                    }
                }
                else
                {
                    port = null;
                }

                // Mở cổng mới nếu chưa có
                if (port == null)
                {
                    port = new SerialPort(comPort, baudRate, parsedParity, dataBits, parsedStopBits)
                    {
                        WriteTimeout = 3000,
                        ReadTimeout = 3000
                    };

                    try
                    {
                        port.Open();
                    }
                    catch (UnauthorizedAccessException)
                    {
                        throw new Exception($"Cổng {comPort} đang bị phần mềm khác chiếm dụng!");
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"Không thể mở cổng {comPort}: {ex.Message}");
                    }

                    _openPorts[comPort] = port;
                }

                // Gửi lệnh rung
                try
                {
                    port.Write(commandBytes, 0, commandBytes.Length);
                    // Log debug
                    LogPagerCommand(comPort, commandBytes);
                }
                catch (Exception ex)
                {
                    // Cổng bị lỗi → đóng và xóa cache
                    SafeClosePort(port);
                    _openPorts.TryRemove(comPort, out _);
                    throw new Exception($"Lỗi gửi lệnh rung qua {comPort}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Đóng tất cả cổng đang mở (gọi khi thoát ứng dụng)
        /// </summary>
        public void CloseAll()
        {
            lock (_lockObj)
            {
                foreach (var kv in _openPorts)
                {
                    SafeClosePort(kv.Value);
                }
                _openPorts.Clear();
            }
        }

        private static void SafeClosePort(SerialPort? port)
        {
            try
            {
                if (port?.IsOpen == true)
                    port.Close();
                port?.Dispose();
            }
            catch { /* Ignore close errors */ }
        }

        private static Parity ParseParity(string parity)
        {
            return parity?.ToLower() switch
            {
                "even" => Parity.Even,
                "odd" => Parity.Odd,
                "mark" => Parity.Mark,
                "space" => Parity.Space,
                _ => Parity.None,
            };
        }

        private static StopBits ParseStopBits(int bits)
        {
            return bits switch
            {
                2 => StopBits.Two,
                _ => StopBits.One,
            };
        }

        private static void LogPagerCommand(string comPort, byte[] data)
        {
            string hex = BitConverter.ToString(data).Replace("-", " ");
            LogHelper.Write("PagerLog", $"Sent to {comPort}: {hex}");
        }
    }
}
