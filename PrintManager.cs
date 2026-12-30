using System.Drawing.Printing;
using System.Net.Sockets;

namespace LocalPrintBridge
{
    public class PrintManager
    {
        private readonly int _connectTimeoutMs;
        private readonly int _sendTimeoutMs;
        private readonly int _receiveTimeoutMs;
        private readonly int _maxRetries;
        private readonly int _warmupDelayMs;

        public PrintManager()
        {
            var builder = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
            var config = builder.Build();

            _connectTimeoutMs = config.GetValue<int>("PrinterConfig:ConnectTimeoutMs", 3000);
            _sendTimeoutMs = config.GetValue<int>("PrinterConfig:SendTimeoutMs", 5000);
            _receiveTimeoutMs = config.GetValue<int>("PrinterConfig:ReceiveTimeoutMs", 5000);
            _maxRetries = config.GetValue<int>("PrinterConfig:MaxRetries", 3);
            _warmupDelayMs = config.GetValue<int>("PrinterConfig:WarmupDelayMs", 150);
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

        // Bắn lệnh qua mạng LAN/Wifi với cơ chế Retry chuẩn xác
        public void PrintViaIp(string target, byte[] data, string printerLanguage = "ESCPOS")
        {
            string ipAddress = target;
            int port = 9100;
            if (target.Contains(":"))
            {
                var parts = target.Split(':');
                ipAddress = parts[0];
                int.TryParse(parts[1], out port);
            }

            int maxRetries = _maxRetries;
            int attempt = 0;
            bool success = false;
            Exception lastEx = null;

            while (attempt < maxRetries && !success)
            {
                attempt++;
                try
                {
                    // Luôn khởi tạo Socket mới, không tái sử dụng
                    using var client = new TcpClient();
                    
                    // NoDelay = true để gói tin đi ngay lập tức không bị bộ đệm làm trễ
                    client.NoDelay = true;
                    client.SendTimeout = _sendTimeoutMs;
                    client.ReceiveTimeout = _receiveTimeoutMs;

                    var result = client.BeginConnect(ipAddress, port, null, null);
                    var connected = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(_connectTimeoutMs));

                    if (!connected || !client.Connected)
                    {
                        throw new SocketException((int)SocketError.TimedOut);
                    }

                    client.EndConnect(result);

                    using var stream = client.GetStream();
                    stream.WriteTimeout = _sendTimeoutMs;

                    // Gửi Wake Prefix theo chuẩn của máy in
                    if (printerLanguage == "TSPL")
                    {
                        // TSPL thường bỏ qua null byte hoặc space
                        stream.Write(new byte[] { 0x00, 0x20 }, 0, 2);
                    }
                    else
                    {
                        // ESC/POS an toàn với LF
                        stream.Write(System.Text.Encoding.ASCII.GetBytes("\n\n"), 0, 2);
                    }
                    stream.Flush();

                    // Warmup Delay cho máy in hay ngủ đông (50-100ms) SAU KHI gửi Wake Prefix
                    System.Threading.Thread.Sleep(_warmupDelayMs);

                    // Ghi và Flush dữ liệu thật
                    stream.Write(data, 0, data.Length);
                    stream.Flush();

                    success = true;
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
                    // Đợi 1.5s trước khi thử lại
                    System.Threading.Thread.Sleep(1500);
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
            // Gọi thẳng vào class helper vừa tạo
            RawPrinterHelper.Print(printerName, data);
        }
    }
}