using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace LocalPrintBridge
{
    public class PrintManager
    {
        private int _connectTimeoutMs = 3000;
        private int _sendTimeoutMs = 5000;
        private int _receiveTimeoutMs = 5000;
        private int _maxRetries = 3;
        private int _warmupDelayMs = 150;

        public PrintManager()
        {
            ReloadConfig();
        }

        public void ReloadConfig()
        {
            try
            {
                var builder = new ConfigurationBuilder()
                    .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);
                var config = builder.Build();

                _connectTimeoutMs = config.GetValue<int>("PrinterConfig:ConnectTimeoutMs", _connectTimeoutMs);
                _sendTimeoutMs = config.GetValue<int>("PrinterConfig:SendTimeoutMs", _sendTimeoutMs);
                _receiveTimeoutMs = config.GetValue<int>("PrinterConfig:ReceiveTimeoutMs", _receiveTimeoutMs);
                _maxRetries = config.GetValue<int>("PrinterConfig:MaxRetries", _maxRetries);
                _warmupDelayMs = config.GetValue<int>("PrinterConfig:WarmupDelayMs", _warmupDelayMs);
            }
            catch
            {
            }
        }

        // Trả về danh sách máy in đang cài trên Windows
        public List<string> GetInstalledPrinters()
        {
            var printers = new List<string>();
            foreach (string printer in PrinterSettings.InstalledPrinters)
            {
                printers.Add(printer);
            }
            return printers;
        }

        // Wrapper đồng bộ để giữ tương thích ngược
        public void PrintViaIp(string target, byte[] data, string printerLanguage = "ESCPOS")
            => PrintViaIpAsync(target, data, printerLanguage).GetAwaiter().GetResult();

        // Bắn lệnh qua mạng LAN/Wifi bất đồng bộ với cơ chế Retry chuẩn xác
        public async Task PrintViaIpAsync(string target, byte[] data, string printerLanguage = "ESCPOS", CancellationToken cancellationToken = default)
        {
            string ipAddress = target.Trim();
            int port = 9100;
            if (ipAddress.Contains(':'))
            {
                var parts = ipAddress.Split(':', 2);
                ipAddress = parts[0].Trim();
                if (int.TryParse(parts[1].Trim(), out int parsedPort) && parsedPort > 0 && parsedPort <= 65535)
                {
                    port = parsedPort;
                }
            }

            int maxRetries = _maxRetries > 0 ? _maxRetries : 1;
            int attempt = 0;
            bool success = false;
            Exception? lastEx = null;

            while (attempt < maxRetries && !success)
            {
                attempt++;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Luôn khởi tạo Socket mới, không tái sử dụng
                    using var client = new TcpClient();

                    // NoDelay = true để gói tin đi ngay lập tức không bị bộ đệm làm trễ
                    client.NoDelay = true;
                    client.SendTimeout = _sendTimeoutMs;
                    client.ReceiveTimeout = _receiveTimeoutMs;

                    using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        connectCts.CancelAfter(_connectTimeoutMs);
                        try
                        {
                            await client.ConnectAsync(ipAddress, port, connectCts.Token);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            throw new SocketException((int)SocketError.TimedOut);
                        }
                    }

                    using var stream = client.GetStream();
                    stream.WriteTimeout = _sendTimeoutMs;

                    // Gửi Wake Prefix theo chuẩn của máy in
                    byte[] wakePrefix = string.Equals(printerLanguage, "TSPL", StringComparison.OrdinalIgnoreCase)
                        ? new byte[] { 0x00, 0x20 }       // TSPL thường bỏ qua null byte hoặc space
                        : Encoding.ASCII.GetBytes("\n\n"); // ESC/POS an toàn với LF

                    using (var prefixCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        prefixCts.CancelAfter(_sendTimeoutMs);
                        await stream.WriteAsync(wakePrefix, prefixCts.Token);
                        await stream.FlushAsync(prefixCts.Token);
                    }

                    // Warmup Delay cho máy in hay ngủ đông SAU KHI gửi Wake Prefix
                    await Task.Delay(_warmupDelayMs, cancellationToken);

                    // Ghi và Flush dữ liệu thật
                    using (var writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        writeCts.CancelAfter(_sendTimeoutMs);
                        await stream.WriteAsync(data, writeCts.Token);
                        await stream.FlushAsync(writeCts.Token);
                    }

                    success = true;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw; // Đang tắt ứng dụng, không retry
                }
                catch (SocketException ex)
                {
                    lastEx = ex;
                    // Chỉ retry với các lỗi rớt mạng/kẹt port tạm thời
                    if (ex.SocketErrorCode != SocketError.TimedOut &&
                        ex.SocketErrorCode != SocketError.ConnectionRefused &&
                        ex.SocketErrorCode != SocketError.ConnectionReset &&
                        ex.SocketErrorCode != SocketError.HostUnreachable)
                    {
                        throw;
                    }
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    throw; // Lỗi khác thì ném ra luôn
                }

                if (!success && attempt < maxRetries)
                {
                    // Đợi 1.5s trước khi thử lại (không chặn thread)
                    await Task.Delay(1500, cancellationToken);
                }
            }

            if (!success && lastEx != null)
            {
                throw new Exception($"Không thể kết nối máy in tại {ipAddress}:{port} sau {maxRetries} lần thử. Lỗi cuối: {lastEx.Message}", lastEx);
            }
        }

        // Bắn lệnh qua USB/Driver Windows
        public void PrintViaDriver(string printerName, byte[] data)
        {
            if (printerName.StartsWith("usb:", StringComparison.OrdinalIgnoreCase))
            {
                printerName = printerName.Substring(4);
            }
            RawPrinterHelper.Print(printerName, data);
        }
    }
}
