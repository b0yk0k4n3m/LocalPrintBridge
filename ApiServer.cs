using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
        public int Priority { get; set; } = 0; // >0: High, 0: Normal, <0: Low
        public List<string>? FallbackTargets { get; set; }
    }

    // Model nhận yêu cầu in lại bill lỗi từ DLQ (body tùy chọn)
    public record ReprintRequest(string? Type, string? Target);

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

    // Model nhận yêu cầu in thử từ Dashboard
    public class TestPrintRequest
    {
        public string? Type { get; set; }
        public string? Target { get; set; }
    }

    public class ApiServer
    {
        private WebApplication? _app;

        // Vẫn giữ PrintManager để dùng cho API lấy danh sách máy in (GET)
        private readonly PrintManager _printManager = new();

        // Hàng đợi quản lý luồng in (Chống nghẽn)
        private readonly PrintQueueManager _queueManager = new();

        // Dịch vụ dò máy in LAN & nhận diện cổng COM thông minh
        private readonly DeviceDiscoveryService _discoveryService = new();

        // Quản lý cấu hình appsettings.json (đọc/ghi an toàn, hot-reload)
        private readonly ConfigManager _configManager = new();

        // Đọc trạng thái cảm biến thực tế của máy in (DLE EOT & Win32 GetPrinterW)
        private readonly PrinterStatusService _printerStatusService = new();

        // Dịch vụ tự động kiểm tra và cập nhật phiên bản mới từ GitHub Releases
        private readonly AutoUpdateService _autoUpdateService = new();

        // Quản lý thẻ rung (Serial COM Port)
        private readonly PagerManager _pagerManager;

        // Máy khách kết nối Cloud WS
        private CloudSocketClient? _cloudClient;

        public ApiServer()
        {
            _pagerManager = new PagerManager(_discoveryService);
            _printerStatusService.StatusChanged += status => PrinterStatusChanged?.Invoke(status);
        }

        public int CurrentPort { get; private set; }
        public bool IsCloudConfigured => _cloudClient?.IsConfigured == true;
        public bool IsCloudConnected => _cloudClient?.IsConnected == true;
        public event Action<bool>? CloudConnectionStatusChanged;
        public event Action<PrinterHealthStatus>? PrinterStatusChanged;
        public event Action<UpdateCheckResult>? UpdateAvailable;

        // Yêu cầu tắt ứng dụng (dùng cho auto-update)
        public Action? OnShutdownRequested { get; set; }

        public void Start()
        {
            LogHelper.CleanupOldLogs();

            // Bật công nhân xử lý hàng đợi chạy ngầm
            _queueManager.StartProcessing();

            var builder = WebApplication.CreateBuilder();

            // 1. Đọc Port từ file appsettings.json
            CurrentPort = builder.Configuration.GetValue<int>("ServerConfig:Port", 1234);

            // Bật kết nối Cloud Socket
            _cloudClient = new CloudSocketClient(
                _queueManager,
                _pagerManager,
                _printerStatusService,
                _discoveryService,
                _printManager,
                _configManager,
                CurrentPort);
            _cloudClient.ConnectionStatusChanged += connected => CloudConnectionStatusChanged?.Invoke(connected);
            _queueManager.SetAckHandler((evt, data) => _cloudClient?.SendAck(evt, data));
            _cloudClient.Start();

            // 2. Cấu hình CORS: ưu tiên AllowedOrigins nếu được khai báo; ngược lại giữ AllowAll để tương thích ngược
            var allowedOrigins = builder.Configuration
                .GetSection("ServerConfig:AllowedOrigins")
                .Get<string[]>()?
                .Where(o => !string.IsNullOrWhiteSpace(o))
                .ToArray();

            builder.Services.AddCors(options =>
            {
                options.AddPolicy("AllowAll", p =>
                {
                    if (allowedOrigins != null && allowedOrigins.Length > 0)
                    {
                        p.WithOrigins(allowedOrigins)
                         .AllowAnyMethod()
                         .AllowAnyHeader()
                         .AllowCredentials();
                    }
                    else
                    {
                        p.SetIsOriginAllowed(_ => true)
                         .AllowAnyMethod()
                         .AllowAnyHeader()
                         .AllowCredentials();
                    }
                });
            });

            _app = builder.Build();
            _app.UseCors("AllowAll");

            _app.Use(async (context, next) =>
            {
                string path = context.Request.Path.Value ?? "";
                bool isApi = path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase);
                bool isHealth = path.Equals("/api/health", StringComparison.OrdinalIgnoreCase);
                bool isOptions = HttpMethods.IsOptions(context.Request.Method);

                if (isApi && !isHealth && !isOptions)
                {
                    string expectedKey = _configManager.GetLocalApiKey();
                    if (!string.IsNullOrEmpty(expectedKey))
                    {
                        string? providedKey = context.Request.Headers["X-Bridge-Key"].FirstOrDefault();
                        if (!SecurityHelper.VerifyApiKey(providedKey, expectedKey))
                        {
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            await context.Response.WriteAsJsonAsync(new { error = "Thiếu hoặc sai X-Bridge-Key" });
                            return;
                        }
                    }
                }
                await next();
            });

            _configManager.ConfigReloaded += OnConfigReloaded;

            _autoUpdateService.UpdateAvailable += OnUpdateAvailable;
            _autoUpdateService.ReloadConfig();
            _autoUpdateService.Start(() => _queueManager.PendingJobCount, () => OnShutdownRequested?.Invoke());

            string appVersion = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? "3.0.0-smart";

            // --- ĐỊNH NGHĨA CÁC API ENDPOINTS ---

            // API 0: Kiểm tra sức khỏe & trạng thái kết nối Cloud/Queue
            _app.MapGet("/api/health", () => Results.Ok(new
            {
                status = "OK",
                version = appVersion,
                port = CurrentPort,
                cloud = new
                {
                    configured = IsCloudConfigured,
                    connected = IsCloudConnected
                },
                queues = new
                {
                    activePrinters = _queueManager.ActiveQueueCount,
                    cachedJobs = _queueManager.CachedJobCount,
                    deadLetterCount = _queueManager.DeadLetterCount
                },
                timestamp = DateTimeOffset.Now
            }));

            // API 1: Lấy danh sách máy in
            _app.MapGet("/api/printers", () => Results.Ok(_printManager.GetInstalledPrinters()));

            // API 1b: Tự động dò máy in LAN (TCP/9100) trong các subnet private
            _app.MapGet("/api/printers/discover", async (int? port, int? timeoutMs, CancellationToken ct) =>
            {
                int targetPort = (port.HasValue && port.Value >= 1 && port.Value <= 65535) ? port.Value : 9100;
                int targetTimeout = Math.Clamp(timeoutMs ?? 300, 100, 3000);
                var printers = await _discoveryService.DiscoverLanPrintersAsync(targetPort, targetTimeout, ct);
                return Results.Ok(new { port = targetPort, timeoutMs = targetTimeout, printers });
            });

            // API 1c: Kiểm tra trạng thái cảm biến thực tế của máy in
            _app.MapGet("/api/printers/status", async (string? type, string? target, CancellationToken ct) =>
            {
                string trimmedTarget = (target ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(trimmedTarget))
                    return Results.BadRequest(new { error = "Target không được để trống" });

                string normalizedType = string.IsNullOrWhiteSpace(type) ? "LAN" : type.Trim();

                try
                {
                    PrinterHealthStatus status;
                    if (normalizedType.Equals("LAN", StringComparison.OrdinalIgnoreCase))
                    {
                        status = await _printerStatusService.CheckLanStatusAsync(trimmedTarget, 1500, ct);
                    }
                    else if (normalizedType.Equals("USB", StringComparison.OrdinalIgnoreCase))
                    {
                        status = _printerStatusService.CheckUsbStatus(trimmedTarget);
                    }
                    else
                    {
                        return Results.BadRequest(new { error = "Type phải là LAN hoặc USB" });
                    }

                    return Results.Ok(status);
                }
                catch (Exception ex)
                {
                    LogHelper.Write("ErrorLog", $"Lỗi kiểm tra trạng thái máy in {trimmedTarget}: {ex.Message}");
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

            // API 1d: Lấy toàn bộ trạng thái máy in đã cache
            _app.MapGet("/api/printers/statuses", () =>
            {
                return Results.Ok(new { statuses = _printerStatusService.GetCachedStatuses() });
            });

            // API 1e: Danh sách bill lỗi trong Dead-Letter Queue (DLQ)
            _app.MapGet("/api/jobs/failed", () => Results.Ok(new
            {
                jobs = _queueManager.GetFailedJobs(),
                count = _queueManager.DeadLetterCount
            }));

            // API 1f: In lại bill lỗi từ DLQ (body tùy chọn { type, target })
            _app.MapPost("/api/jobs/failed/{id}/reprint", async (string id, HttpRequest httpRequest, CancellationToken ct) =>
            {
                string? overrideType = null;
                string? overrideTarget = null;

                try
                {
                    using var reader = new StreamReader(httpRequest.Body, Encoding.UTF8);
                    string rawBody = await reader.ReadToEndAsync(ct);
                    if (!string.IsNullOrWhiteSpace(rawBody))
                    {
                        using var doc = JsonDocument.Parse(rawBody);
                        if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var prop in doc.RootElement.EnumerateObject())
                            {
                                if (prop.Name.Equals("type", StringComparison.OrdinalIgnoreCase) &&
                                    prop.Value.ValueKind == JsonValueKind.String)
                                {
                                    overrideType = prop.Value.GetString();
                                }
                                else if (prop.Name.Equals("target", StringComparison.OrdinalIgnoreCase) &&
                                         prop.Value.ValueKind == JsonValueKind.String)
                                {
                                    overrideTarget = prop.Value.GetString();
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // Body tùy chọn hỏng định dạng thì bỏ qua, dùng cấu hình gốc của job
                }

                bool reprinted = await _queueManager.ReprintDeadLetterAsync(id, overrideType, overrideTarget);
                if (!reprinted)
                    return Results.NotFound(new { error = "Không tìm thấy bill lỗi trong DLQ" });

                return Results.Ok(new { status = "Queued", message = "Đã đưa bill lỗi trở lại hàng đợi in" });
            });

            // API 1g: Xóa bill lỗi khỏi DLQ
            _app.MapDelete("/api/jobs/failed/{id}", (string id) =>
            {
                bool removed = _queueManager.DeleteFailedJob(id);
                return removed
                    ? Results.Ok(new { status = "OK", message = "Đã xóa bill lỗi khỏi DLQ", id })
                    : Results.NotFound(new { error = "Không tìm thấy bill lỗi trong DLQ" });
            });

            // API 1h: Trạng thái Circuit Breaker theo từng máy in
            _app.MapGet("/api/printers/circuits", () =>
            {
                return Results.Ok(new { circuits = _queueManager.GetCircuitStates() });
            });

            // API 1i: Reset Circuit Breaker (toàn bộ hoặc theo target)
            _app.MapPost("/api/printers/circuits/reset", (string? target) =>
            {
                _queueManager.ResetCircuit(target);
                return Results.Ok(new
                {
                    status = "OK",
                    message = string.IsNullOrWhiteSpace(target)
                        ? "Đã reset toàn bộ mạch in"
                        : $"Đã reset mạch in cho {target}",
                    target
                });
            });

            // API 2: Nhận lệnh in
            _app.MapPost("/api/print", async (PrintRequest req) =>
            {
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

                    // Trả về cho Web POS ngay lập tức
                    return Results.Ok(new { status = "Queued", message = "Lệnh in đã được đưa vào hàng đợi thành công" });
                }
                catch (Exception ex)
                {
                    LogHelper.Write("ErrorLog", $"Lỗi đẩy vào Queue {req.Target}: {ex.Message}");
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

            // API 3: Lấy danh sách cổng COM (Serial Port) trên máy
            _app.MapGet("/api/serial-ports", () =>
            {
                try
                {
                    var ports = _pagerManager.GetAvailablePorts();
                    var details = _pagerManager.GetDetailedPorts();
                    return Results.Ok(new { ports, details });
                }
                catch (Exception ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

            // API 4: Gửi lệnh rung thẻ qua cổng COM
            _app.MapPost("/api/pager/ring", async (PagerRequest req, CancellationToken ct) =>
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(req.Base64Command))
                        return Results.BadRequest(new { error = "Base64Command không được để trống" });

                    byte[] commandBytes = Convert.FromBase64String(req.Base64Command);

                    string actualPort = await _pagerManager.EnqueuePagerCommandAsync(
                        req.ComPort,
                        commandBytes,
                        req.BaudRate,
                        req.DataBits,
                        req.StopBits,
                        req.Parity,
                        ct
                    );

                    return Results.Ok(new
                    {
                        status = "OK",
                        message = $"Đã gửi lệnh rung thẻ #{req.PagerId} thành công",
                        pagerId = req.PagerId,
                        comPort = actualPort
                    });
                }
                catch (Exception ex)
                {
                    LogHelper.Write("PagerErrorLog", $"Lỗi rung thẻ #{req.PagerId}: {ex.Message}");
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

            // API 5: Mini Local Web Dashboard
            _app.MapGet("/", () => Results.Content(DashboardHtml.Content, "text/html; charset=utf-8"));

            // API 6: Đọc cấu hình (che bí mật)
            _app.MapGet("/api/config", () => Results.Ok(_configManager.GetMaskedConfig()));

            // API 7: Cập nhật cấu hình & áp dụng nóng
            _app.MapPut("/api/config", (JsonElement bodyElement) =>
            {
                JsonObject? body = null;
                try { body = JsonNode.Parse(bodyElement.GetRawText()) as JsonObject; } catch { }

                if (body == null)
                    return Results.BadRequest(new { error = "Cấu hình không hợp lệ." });

                var (saved, requiresRestart, error) = _configManager.UpdateConfig(body);
                if (!saved)
                    return Results.BadRequest(new { error = error ?? "Cấu hình không hợp lệ." });

                return Results.Ok(new { saved, requiresRestart });
            });

            // API 8: Gửi lệnh in thử ESC/POS
            _app.MapPost("/api/printers/test", async (TestPrintRequest req) =>
            {
                try
                {
                    string target = (req.Target ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(target))
                        return Results.BadRequest(new { error = "Target không được để trống" });

                    string type = string.IsNullOrWhiteSpace(req.Type) ? "LAN" : req.Type.Trim();

                    if (type.Equals("LAN", StringComparison.OrdinalIgnoreCase) &&
                        !target.Contains(".") && !target.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        type = "USB";
                    }

                    string text = $"LocalPrintBridge Test Print\nTarget: {target}\nTime: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n\n\n";
                    var payload = new List<byte> { 0x1B, 0x40 };
                    payload.AddRange(Encoding.ASCII.GetBytes(text));
                    payload.AddRange(new byte[] { 0x1D, 0x56, 0x42, 0x00 });

                    var printReq = new PrintRequest
                    {
                        Type = type,
                        Target = target,
                        Base64Data = Convert.ToBase64String(payload.ToArray()),
                        PrinterLanguage = "ESCPOS"
                    };

                    await _queueManager.EnqueueAsync(printReq);
                    return Results.Ok(new { status = "Queued", message = "Đã gửi lệnh in thử" });
                }
                catch (Exception ex)
                {
                    LogHelper.Write("ErrorLog", $"Lỗi in thử tới {req.Target}: {ex.Message}");
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

            // API 9: Đọc log gần nhất theo prefix hợp lệ
            _app.MapGet("/api/logs", (string? prefix, int? lines) =>
            {
                string requested = string.IsNullOrWhiteSpace(prefix) ? "CloudLog" : prefix.Trim();
                string? canonical = LogHelper.GetAllowedPrefixes()
                    .FirstOrDefault(p => p.Equals(requested, StringComparison.OrdinalIgnoreCase));
                if (canonical == null)
                    return Results.BadRequest(new { error = "Prefix log không hợp lệ." });

                int maxLines = Math.Clamp(lines ?? 100, 1, 500);
                string date = DateTime.Now.ToString("yyyyMMdd");
                List<string> resultLines;

                try
                {
                    resultLines = LogHelper.ReadRecentLines(canonical, maxLines);
                }
                catch (ArgumentException)
                {
                    return Results.BadRequest(new { error = "Prefix log không hợp lệ." });
                }
                catch (Exception ex)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }

                return Results.Ok(new { prefix = canonical, date, lines = resultLines });
            });

            // API 10: Kiểm tra bản cập nhật mới từ GitHub Releases
            _app.MapGet("/api/update/check", async (CancellationToken ct) =>
            {
                var result = await _autoUpdateService.CheckForUpdateAsync(ct);
                return Results.Ok(result);
            });

            // API 11: Tải và áp dụng bản cập nhật (zero-drop)
            _app.MapPost("/api/update/apply", () =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await ApplyUpdateAsync(CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.Write("ErrorLog", $"Lỗi áp dụng cập nhật: {ex.Message}");
                    }
                });

                return Results.Ok(new
                {
                    status = "Applying",
                    message = "Đã bắt đầu tải và áp dụng bản cập nhật. Ứng dụng sẽ tự khởi động lại."
                });
            });

            // Chạy API Server ngầm trên Port chỉ định
            Task.Run(() =>
            {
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

        private void OnUpdateAvailable(UpdateCheckResult result)
        {
            UpdateAvailable?.Invoke(result);
        }

        public Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
            => _autoUpdateService.CheckForUpdateAsync(ct);

        public Task ApplyUpdateAsync(CancellationToken ct = default)
            => _autoUpdateService.ApplyUpdateAsync(
                () => _queueManager.PendingJobCount,
                () => OnShutdownRequested?.Invoke(),
                ct);

        private void OnConfigReloaded()
        {
            try { _pagerManager.ReloadConfig(); } catch { }
            try { _printManager.ReloadConfig(); } catch { }
            try { _queueManager.ReloadConfig(); } catch { }
            try { _autoUpdateService.ReloadConfig(); } catch { }

            try
            {
                _cloudClient?.Restart();
            }
            catch (Exception ex)
            {
                LogHelper.Write("ErrorLog", $"Lỗi áp dụng nóng cấu hình Cloud: {ex.Message}");
            }
        }

        public void Stop()
        {
            try { _configManager.ConfigReloaded -= OnConfigReloaded; } catch { }
            try { _autoUpdateService.UpdateAvailable -= OnUpdateAvailable; } catch { }
            try { _autoUpdateService.Stop(); } catch { }
            try { _queueManager.Stop(); } catch { }
            try { _cloudClient?.Stop(); } catch { }
            try { _pagerManager.CloseAll(); } catch { }

            try
            {
                if (_app != null)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    _app.StopAsync(cts.Token).GetAwaiter().GetResult();
                }
            }
            catch { }
        }
    }
}
