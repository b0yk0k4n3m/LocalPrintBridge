using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace LocalPrintBridge
{
    public class PrinterHealthStatus
    {
        public string Target { get; set; } = string.Empty;
        public string Type { get; set; } = "LAN";
        public bool IsOnline { get; set; }
        public bool IsPaperOut { get; set; }
        public bool IsPaperNearEnd { get; set; }
        public bool IsCoverOpen { get; set; }
        public bool IsCutterError { get; set; }
        public bool IsPaused { get; set; }
        public bool IsError { get; set; }
        public bool SensorSupported { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset CheckedAt { get; set; } = DateTimeOffset.Now;
    }

    public class PrinterStatusService
    {
        private const uint PrinterStatusPaused = 0x1;
        private const uint PrinterStatusError = 0x2;
        private const uint PrinterStatusPaperJam = 0x8;
        private const uint PrinterStatusPaperOut = 0x10;
        private const uint PrinterStatusOffline = 0x80;
        private const uint PrinterStatusNotAvailable = 0x1000;
        private const uint PrinterStatusUserIntervention = 0x100000;
        private const uint PrinterStatusDoorOpen = 0x400000;

        private readonly ConcurrentDictionary<string, PrinterHealthStatus> _statuses =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly object _cacheLock = new();

        public event Action<PrinterHealthStatus>? StatusChanged;

        public List<PrinterHealthStatus> GetCachedStatuses()
        {
            return _statuses.Values
                .OrderBy(s => s.Target, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static bool TryDecodeEscPosStatus(byte? n1, byte? n2, byte? n3, byte? n4, PrinterHealthStatus status)
        {
            bool anyValid = false;

            if (n1.HasValue && (n1.Value & 0x93) == 0x12)
            {
                anyValid = true;
                status.IsOnline = (n1.Value & 0x08) == 0;
            }

            if (n2.HasValue && (n2.Value & 0x93) == 0x12)
            {
                anyValid = true;
                if ((n2.Value & 0x04) != 0) status.IsCoverOpen = true;
                if ((n2.Value & 0x20) != 0) status.IsPaperOut = true;
                if ((n2.Value & 0x40) != 0) status.IsError = true;
            }

            if (n3.HasValue && (n3.Value & 0x93) == 0x12)
            {
                anyValid = true;
                if ((n3.Value & 0x08) != 0) status.IsCutterError = true;
            }

            if (n4.HasValue && (n4.Value & 0x93) == 0x12)
            {
                anyValid = true;
                if ((n4.Value & 0x0C) == 0x0C) status.IsPaperNearEnd = true;
                if ((n4.Value & 0x60) == 0x60) status.IsPaperOut = true;
            }

            return anyValid;
        }

        public static PrinterHealthStatus DecodeWin32PrinterStatus(string printerName, bool opened, uint statusFlags, int win32Error)
        {
            var status = new PrinterHealthStatus
            {
                Target = printerName ?? string.Empty,
                Type = "USB",
                SensorSupported = true,
                CheckedAt = DateTimeOffset.Now
            };

            if (!opened)
            {
                status.IsOnline = false;
                status.IsError = true;
                status.Message = $"Không mở được máy in (Win32 {win32Error})";
                return status;
            }

            bool paused = (statusFlags & PrinterStatusPaused) != 0;
            bool error = (statusFlags & PrinterStatusError) != 0;
            bool paperJam = (statusFlags & PrinterStatusPaperJam) != 0;
            bool paperOut = (statusFlags & PrinterStatusPaperOut) != 0;
            bool offline = (statusFlags & PrinterStatusOffline) != 0;
            bool notAvailable = (statusFlags & PrinterStatusNotAvailable) != 0;
            bool userIntervention = (statusFlags & PrinterStatusUserIntervention) != 0;
            bool doorOpen = (statusFlags & PrinterStatusDoorOpen) != 0;

            status.IsPaused = paused;
            status.IsPaperOut = paperOut;
            status.IsCoverOpen = doorOpen;
            status.IsOnline = !(offline || notAvailable);
            status.IsError = error || paperJam || userIntervention;

            var messages = new List<string>();
            if (!status.IsOnline) messages.Add("Offline");
            if (paperOut) messages.Add("Hết giấy");
            if (paperJam) messages.Add("Kẹt giấy");
            if (doorOpen) messages.Add("Mở nắp máy in");
            if (paused) messages.Add("Đang tạm dừng");
            if (userIntervention) messages.Add("Cần xử lý thủ công");
            if (error && messages.Count == 0) messages.Add("Máy in báo lỗi");

            status.Message = messages.Count > 0 ? string.Join(", ", messages) : "Sẵn sàng";
            return status;
        }

        public async Task<PrinterHealthStatus> CheckLanStatusAsync(string target, int timeoutMs = 1500, CancellationToken ct = default)
        {
            timeoutMs = Math.Clamp(timeoutMs, 100, 10000);

            string trimmedTarget = (target ?? string.Empty).Trim();
            ParseHostAndPort(trimmedTarget, out string host, out int port);

            var status = new PrinterHealthStatus
            {
                Target = trimmedTarget,
                Type = "LAN",
                CheckedAt = DateTimeOffset.Now
            };

            if (string.IsNullOrWhiteSpace(host))
            {
                status.IsOnline = false;
                status.SensorSupported = false;
                status.Message = "Địa chỉ máy in không hợp lệ";
                return UpdateCacheAndNotify(status);
            }

            try
            {
                using var client = new TcpClient();
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(timeoutMs);

                bool connected;
                try
                {
                    await client.ConnectAsync(host, port, connectCts.Token).ConfigureAwait(false);
                    connected = client.Connected;
                }
                catch (SocketException)
                {
                    connected = false;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    connected = false;
                }

                if (!connected)
                {
                    status.IsOnline = false;
                    status.SensorSupported = false;
                    status.Message = "Không kết nối được TCP";
                    status.CheckedAt = DateTimeOffset.Now;
                    return UpdateCacheAndNotify(status);
                }

                status.IsOnline = true;

                NetworkStream stream = client.GetStream();
                stream.ReadTimeout = 350;
                stream.WriteTimeout = 350;

                var responses = new byte?[4];
                for (int n = 1; n <= 4; n++)
                {
                    if (ct.IsCancellationRequested)
                        break;

                    try
                    {
                        byte[] command = { 0x10, 0x04, (byte)n };
                        await stream.WriteAsync(command.AsMemory(0, command.Length), ct).ConfigureAwait(false);

                        var buffer = new byte[1];
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        readCts.CancelAfter(350);
                        int read = await stream.ReadAsync(buffer.AsMemory(0, 1), readCts.Token).ConfigureAwait(false);
                        if (read > 0)
                            responses[n - 1] = buffer[0];
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // Timeout đọc của lệnh này
                    }
                    catch (Exception)
                    {
                        // Lỗi từng lệnh DLE EOT
                    }
                }

                bool decoded = TryDecodeEscPosStatus(responses[0], responses[1], responses[2], responses[3], status);
                if (!decoded)
                {
                    status.IsOnline = true;
                    status.SensorSupported = false;
                    status.Message = "Online (máy in không phản hồi DLE EOT)";
                }
                else
                {
                    status.SensorSupported = true;
                    status.Message = BuildEscPosMessage(status);
                }
            }
            catch (Exception ex)
            {
                status.IsOnline = false;
                status.SensorSupported = false;
                status.Message = $"Không kiểm tra được trạng thái: {ex.Message}";
            }

            status.CheckedAt = DateTimeOffset.Now;
            return UpdateCacheAndNotify(status);
        }

        public PrinterHealthStatus CheckUsbStatus(string printerName)
        {
            string cleaned = (printerName ?? string.Empty).Trim();
            if (cleaned.StartsWith("usb:", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned.Substring(4).Trim();

            var (opened, flags, win32Error) = RawPrinterHelper.GetPrinterStatusFlags(cleaned);
            PrinterHealthStatus status = DecodeWin32PrinterStatus(cleaned, opened, flags, win32Error);
            status.Type = "USB";
            status.CheckedAt = DateTimeOffset.Now;
            return UpdateCacheAndNotify(status);
        }

        private PrinterHealthStatus UpdateCacheAndNotify(PrinterHealthStatus status)
        {
            string key = string.IsNullOrWhiteSpace(status.Target) ? "unknown" : status.Target;
            bool changed;

            lock (_cacheLock)
            {
                _statuses.TryGetValue(key, out PrinterHealthStatus? previous);
                changed = HasMeaningfulChange(previous, status);
                _statuses[key] = status;
            }

            if (changed)
            {
                try { StatusChanged?.Invoke(status); } catch { }
            }

            return status;
        }

        private static bool HasMeaningfulChange(PrinterHealthStatus? previous, PrinterHealthStatus current)
        {
            if (previous == null) return true;

            return previous.IsOnline != current.IsOnline ||
                   previous.IsPaperOut != current.IsPaperOut ||
                   previous.IsPaperNearEnd != current.IsPaperNearEnd ||
                   previous.IsCoverOpen != current.IsCoverOpen ||
                   previous.IsCutterError != current.IsCutterError ||
                   previous.IsPaused != current.IsPaused ||
                   previous.IsError != current.IsError ||
                   previous.SensorSupported != current.SensorSupported ||
                   !string.Equals(previous.Message, current.Message, StringComparison.Ordinal);
        }

        private static string BuildEscPosMessage(PrinterHealthStatus status)
        {
            var messages = new List<string>();

            if (!status.IsOnline) messages.Add("Offline");
            if (status.IsPaperOut) messages.Add("Hết giấy");
            if (status.IsCoverOpen) messages.Add("Mở nắp máy in");
            if (status.IsCutterError) messages.Add("Lỗi dao cắt");
            if (status.IsPaperNearEnd) messages.Add("Sắp hết giấy");
            if (status.IsError && messages.Count == 0) messages.Add("Máy in báo lỗi");

            return messages.Count > 0 ? string.Join(", ", messages) : "Sẵn sàng";
        }

        private static void ParseHostAndPort(string target, out string host, out int port)
        {
            host = target;
            port = 9100;

            if (string.IsNullOrWhiteSpace(target))
            {
                host = string.Empty;
                return;
            }

            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
                {
                    host = uri.Host;
                    port = (uri.Port >= 1 && uri.Port <= 65535) ? uri.Port : 9100;
                    return;
                }
            }

            int lastColon = target.LastIndexOf(':');
            if (lastColon > 0 && lastColon < target.Length - 1)
            {
                string portPart = target.Substring(lastColon + 1);
                if (int.TryParse(portPart, out int parsed) && parsed >= 1 && parsed <= 65535)
                {
                    host = target.Substring(0, lastColon);
                    port = parsed;
                }
            }
        }
    }
}
