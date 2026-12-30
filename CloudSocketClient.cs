using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using SocketIOClient;
using Microsoft.Extensions.Configuration;

namespace LocalPrintBridge
{
    public class CloudSocketClient
    {
        private global::SocketIOClient.SocketIO? _client;
        private readonly PrintQueueManager _queueManager;
        private string? _cloudWsUrl;
        private string? _branchToken;

        public CloudSocketClient(PrintQueueManager queueManager)
        {
            _queueManager = queueManager;
        }

        public void Start()
        {
            var builder = new ConfigurationBuilder()
                .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
            var config = builder.Build();

            _cloudWsUrl = config.GetValue<string>("CloudConfig:CloudWsUrl");
            _branchToken = config.GetValue<string>("CloudConfig:BranchToken");

            if (string.IsNullOrWhiteSpace(_cloudWsUrl) || string.IsNullOrWhiteSpace(_branchToken))
            {
                Log("BranchToken hoặc CloudWsUrl trống. Vui lòng cập nhật cấu hình hệ thống và khởi động lại.");
                return;
            }

            // Đảm bảo dùng http/https vì thư viện SocketIOClient yêu cầu kết nối HTTP polling trước
            _cloudWsUrl = _cloudWsUrl.Replace("ws://", "http://").Replace("wss://", "https://");

            Log($"Đang kết nối tới Cloud WS: {_cloudWsUrl} với Token: {_branchToken.Substring(0, Math.Min(10, _branchToken.Length))}***");

            _client = new global::SocketIOClient.SocketIO(_cloudWsUrl, new SocketIOOptions
            {
                Auth = new { token = _branchToken },
                Reconnection = true
            });

            _client.OnConnected += (sender, e) =>
            {
                Log("✅ KẾT NỐI CLOUD THÀNH CÔNG");
            };

            _client.OnDisconnected += (sender, e) =>
            {
                Log($"⚠️ Mất kết nối Cloud: {e}");
            };

            _client.On("print_station_rejected", response =>
            {
                Log("🚫 Trạm in bị từ chối kết nối (đã có trạm khác đang active).");
                MessageBox.Show("Trạm in của bạn đã bị từ chối kết nối tới Đám mây do một trạm in khác (trong cùng Chi nhánh) đang hoạt động.\n\nHệ thống chỉ cho phép 1 Trạm In chạy ngầm trên mỗi chi nhánh tại một thời điểm để tránh lỗi in lặp.",
                    "Lỗi Xung Đột Trạm In", MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
            });

            // Đăng ký nhận sự kiện in từ Cloud theo chuẩn mới
            _client.On("print_job", response =>
            {
                try
                {
                    Log("📥 Nhận lệnh in (print_job) từ Cloud");
                    var payload = response.GetValue<PrintPayload>();
                    if (payload != null && payload.data != null)
                    {
                        foreach (var jobData in payload.data)
                        {
                            // printerKey = IP:Port hoặc Name
                            var targetIp = jobData.printerKey;
                            
                            // fallback
                            if (string.IsNullOrEmpty(targetIp)) targetIp = "127.0.0.1";
                            
                            // Xác định loại kết nối dựa vào printerKey format:
                            //   "usb:PRINTER_NAME" → USB (qua Windows Driver)
                            //   "192.168.1.50:9100" → LAN (qua TCP/IP)
                            var type = "LAN";
                            if (targetIp.StartsWith("usb:", StringComparison.OrdinalIgnoreCase) || 
                                targetIp.StartsWith("com:", StringComparison.OrdinalIgnoreCase))
                            {
                                type = "USB";
                            }

                            // Send ACK received immediately
                            if (!string.IsNullOrEmpty(jobData.id))
                            {
                                SendAck("print_job_received", new { printJobId = jobData.id });
                            }

                            string payloadData = jobData.payload ?? "";
                            string base64Data = payloadData;

                            var req = new PrintRequest
                            {
                                JobId = jobData.id,
                                Type = type,
                                Target = targetIp,
                                Base64Data = base64Data,
                                PrinterLanguage = (jobData.payloadFormat ?? "ESCPOS").ToUpper(),
                                AttemptCount = jobData.attemptCount
                            };
                            _queueManager.EnqueueAsync(req).AsTask().Wait();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log($"❌ Lỗi xử lý lệnh in: {ex.Message}");
                }
            });

            try
            {
                _client.ConnectAsync().ContinueWith(t => 
                {
                    if (t.IsFaulted) Log($"❌ LỖI KẾT NỐI CLOUD: {t.Exception?.GetBaseException().Message}");
                });
            }
            catch(Exception ex)
            {
                Log($"❌ LỖI KHỞI TẠO SOCKET: {ex.Message}");
            }
        }

        public void Stop()
        {
            if (_client != null)
            {
                _client.DisconnectAsync().Wait();
                _client.Dispose();
            }
        }

        private void Log(string message)
        {
            try
            {
                string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                Directory.CreateDirectory(logDir);
                string logFile = Path.Combine(logDir, $"CloudLog_{DateTime.Now:yyyyMMdd}.txt");
                File.AppendAllText(logFile, $"[{DateTime.Now:HH:mm:ss}] {message}\n");
            }
            catch { }
        }

        public void SendAck(string eventName, object data)
        {
            if (_client != null && _client.Connected)
            {
                _client.EmitAsync(eventName, data);
            }
        }

        // Cấu trúc JSON nhận từ NestJS
        public class PrintPayload
        {
            public List<CloudPrintJob>? data { get; set; }
        }

        public class CloudPrintJob
        {
            public string? id { get; set; }
            public string? printerKey { get; set; }
            public string? payload { get; set; } // Dữ liệu in
            public string? payloadFormat { get; set; }
            public string? type { get; set; } // KITCHEN, LABEL, RECEIPT
            public int attemptCount { get; set; }
        }
    }
}
