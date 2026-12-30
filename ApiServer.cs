using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Threading.Tasks;
using System.IO;
using System.Windows.Forms; // Bắt buộc phải có để dùng MessageBox

namespace LocalPrintBridge
{
    // Model hứng dữ liệu JSON từ Web POS gửi xuống
    public class PrintRequest
    {
        public string? JobId { get; set; } // Map to PrintJob ID for ACKs
        public string Type { get; set; } = string.Empty; // "LAN" hoặc "USB"
        public string Target { get; set; } = string.Empty; // IP (vd: 192.168.1.100) hoặc Tên máy in (vd: Xprinter)
        public string Base64Data { get; set; } = string.Empty; // Chuỗi lệnh in đã mã hóa Base64
        public string PrinterLanguage { get; set; } = "ESCPOS"; // "ESCPOS" hoặc "TSPL"
        public int AttemptCount { get; set; } = 1;
    }

    // Model hứng dữ liệu JSON từ Web POS gửi xuống cho thẻ rung
    public class PagerRequest
    {
        public int PagerId { get; set; }                     // Số thẻ rung cần gọi
        public string Base64Command { get; set; } = string.Empty; // Chuỗi lệnh đã mã hóa Base64
        public string? ComPort { get; set; }                  // Cổng COM (null = auto detect)
        public int BaudRate { get; set; } = 9600;
        public int DataBits { get; set; } = 8;
        public int StopBits { get; set; } = 1;
        public string Parity { get; set; } = "none";
    }

    public class ApiServer
    {
        private WebApplication? _app;

        // Vẫn giữ PrintManager để dùng cho API lấy danh sách máy in (GET)
        private readonly PrintManager _printManager = new();

        // Hàng đợi quản lý luồng in (Chống nghẽn)
        private readonly PrintQueueManager _queueManager = new();

        // Quản lý thẻ rung (Serial COM Port)
        private readonly PagerManager _pagerManager = new();

        // Máy khách kết nối Cloud WS
        private CloudSocketClient? _cloudClient;

        public int CurrentPort { get; private set; }

        public void Start()
        {
            // Bật công nhân xử lý hàng đợi chạy ngầm
            _queueManager.StartProcessing();

            // Bật kết nối Cloud Socket
            _cloudClient = new CloudSocketClient(_queueManager);
            _queueManager.SetAckHandler((evt, data) => _cloudClient?.SendAck(evt, data));
            _cloudClient.Start();

            var builder = WebApplication.CreateBuilder();

            // 1. Đọc Port từ file appsettings.json
            CurrentPort = builder.Configuration.GetValue<int>("ServerConfig:Port", 1234);

            builder.Services.AddCors(options => {
                options.AddPolicy("AllowAll", p => p
                    .SetIsOriginAllowed(_ => true)
                    .AllowAnyMethod()
                    .AllowAnyHeader()
                    .AllowCredentials());
            });

            _app = builder.Build();
            _app.UseCors("AllowAll");

            // --- ĐỊNH NGHĨA CÁC API ENDPOINTS ---

            // API 1: Lấy danh sách máy in
            _app.MapGet("/api/printers", () => Results.Ok(_printManager.GetInstalledPrinters()));

            // API 2: Nhận lệnh in
            _app.MapPost("/api/print", async (PrintRequest req) => {
                try
                {
                    // LƯU Ý QUAN TRỌNG: Sửa lỗi Web POS cũ gửi nhầm Type LAN cho máy in USB
                    if (req.Type.Equals("LAN", StringComparison.OrdinalIgnoreCase))
                    {
                        string target = req.Target ?? "";
                        // Nếu target không phải là định dạng IP (vd: 192.168.1.x) thì tự động chuyển thành USB
                        if (!target.Contains(".") && !target.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        {
                            req.Type = "USB";
                            // Loại bỏ cổng :9100 nếu Web POS tự động thêm vào
                            if (target.EndsWith(":9100"))
                            {
                                req.Target = target.Substring(0, target.Length - 5);
                            }
                        }
                    }

                    // Chỉ cần ném gói dữ liệu vào Queue là xong nhiệm vụ của API.
                    await _queueManager.EnqueueAsync(req);

                    // Trả về cho Web POS ngay lập tức trong 0.01 giây
                    return Results.Ok(new { status = "Queued", message = "Lệnh in đã được đưa vào hàng đợi thành công" });
                }
                catch (Exception ex)
                {
                    // Ghi lỗi hệ thống nếu Queue có vấn đề
                    string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                    Directory.CreateDirectory(logDir);
                    string logFile = Path.Combine(logDir, $"ErrorLog_{DateTime.Now:yyyyMMdd}.txt");

                    string logMessage = $"[{DateTime.Now:HH:mm:ss}] Lỗi đẩy vào Queue {req.Target}: {ex.Message}\n";
                    File.AppendAllText(logFile, logMessage);

                    return Results.BadRequest(new { error = ex.Message });
                }
            });

            // API 3: Lấy danh sách cổng COM (Serial Port) trên máy
            _app.MapGet("/api/serial-ports", () => {
                try
                {
                    var ports = _pagerManager.GetAvailablePorts();
                    return Results.Ok(new { ports });
                }
                catch (Exception ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

            // API 4: Gửi lệnh rung thẻ qua cổng COM
            _app.MapPost("/api/pager/ring", (PagerRequest req) => {
                try
                {
                    if (string.IsNullOrWhiteSpace(req.Base64Command))
                        return Results.BadRequest(new { error = "Base64Command không được để trống" });

                    byte[] commandBytes = Convert.FromBase64String(req.Base64Command);

                    _pagerManager.SendPagerCommand(
                        req.ComPort,
                        commandBytes,
                        req.BaudRate,
                        req.DataBits,
                        req.StopBits,
                        req.Parity
                    );

                    return Results.Ok(new {
                        status = "OK",
                        message = $"Đã gửi lệnh rung thẻ #{req.PagerId} thành công",
                        pagerId = req.PagerId
                    });
                }
                catch (Exception ex)
                {
                    // Log lỗi
                    string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                    Directory.CreateDirectory(logDir);
                    string logFile = Path.Combine(logDir, $"PagerErrorLog_{DateTime.Now:yyyyMMdd}.txt");
                    string logMessage = $"[{DateTime.Now:HH:mm:ss}] Lỗi rung thẻ #{req.PagerId}: {ex.Message}\n";
                    File.AppendAllText(logFile, logMessage);

                    return Results.BadRequest(new { error = ex.Message });
                }
            });

            // Chạy API Server ngầm trên Port chỉ định
            Task.Run(() => {
                try
                {
                    _app.Run($"http://127.0.0.1:{CurrentPort}");
                }
                catch (Exception)
                {
                    // Nếu cổng bị phần mềm khác chiếm, hiện Popup cảnh báo ngay!
                    MessageBox.Show(
                        $"Không thể khởi động Print Bridge!\nCổng {CurrentPort} đang bị phần mềm khác chiếm dụng.\n\nVui lòng mở mục 'Cấu hình hệ thống' đổi sang cổng khác (vd: 1235, 8080...) và khởi động lại.",
                        "Lỗi xung đột hệ thống",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                    Environment.Exit(0);
                }
            });
        }

        public void Stop()
        {
            _cloudClient?.Stop();
            _pagerManager.CloseAll();
            _app?.StopAsync().Wait();
        }
    }
}