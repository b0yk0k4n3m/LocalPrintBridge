using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Extensions.Configuration;
using SocketIOClient;

namespace LocalPrintBridge
{
    public class CloudSocketClient
    {
        private global::SocketIOClient.SocketIO? _client;
        private readonly PrintQueueManager _queueManager;
        private readonly PagerManager? _pagerManager;
        private readonly PrinterStatusService? _statusService;
        private readonly DeviceDiscoveryService? _discoveryService;
        private readonly PrintManager? _printManager;
        private readonly ConfigManager? _configManager;
        private readonly int _localPort;
        private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
        private readonly object _lifecycleLock = new();
        private CancellationTokenSource? _telemetryCts;
        private int _heartbeatIntervalSeconds = 60;
        private string? _cloudWsUrl;
        private string? _branchToken;

        public bool IsConfigured { get; private set; }
        public bool IsConnected => _client?.Connected == true;
        public event Action<bool>? ConnectionStatusChanged;

        public CloudSocketClient(
            PrintQueueManager queueManager,
            PagerManager? pagerManager = null,
            PrinterStatusService? statusService = null,
            DeviceDiscoveryService? discoveryService = null,
            PrintManager? printManager = null,
            ConfigManager? configManager = null,
            int localPort = 1234)
        {
            _queueManager = queueManager;
            _pagerManager = pagerManager;
            _statusService = statusService;
            _discoveryService = discoveryService;
            _printManager = printManager;
            _configManager = configManager;
            _localPort = localPort;
        }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                try
                {
                    _telemetryCts?.Cancel();
                    _telemetryCts?.Dispose();
                }
                catch { }
                _telemetryCts = null;

                var builder = new ConfigurationBuilder()
                    .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
                var config = builder.Build();

                _cloudWsUrl = config.GetValue<string>("CloudConfig:CloudWsUrl");

                string? configuredToken = _configManager?.GetBranchToken();
                _branchToken = !string.IsNullOrWhiteSpace(configuredToken)
                    ? configuredToken
                    : SecurityHelper.UnprotectSecret(config.GetValue<string>("CloudConfig:BranchToken"));

                _heartbeatIntervalSeconds = config.GetValue<int>("CloudConfig:HeartbeatIntervalSeconds", 60);

                if (string.IsNullOrWhiteSpace(_cloudWsUrl) || string.IsNullOrWhiteSpace(_branchToken))
                {
                    IsConfigured = false;
                    Log("BranchToken hoặc CloudWsUrl trống. Vui lòng cập nhật cấu hình hệ thống và khởi động lại.");
                    return;
                }

                IsConfigured = true;

                // Đảm bảo dùng http/https vì thư viện SocketIOClient yêu cầu kết nối HTTP polling trước
                _cloudWsUrl = _cloudWsUrl.Replace("ws://", "http://").Replace("wss://", "https://");

                Log($"Đang kết nối tới Cloud WS: {_cloudWsUrl} với Token: *** (len={_branchToken.Length})");

                _client = new global::SocketIOClient.SocketIO(_cloudWsUrl, new SocketIOOptions
                {
                    Auth = new { token = _branchToken },
                    Reconnection = true
                });

                _client.OnConnected += (sender, e) =>
                {
                    Log("✅ KẾT NỐI CLOUD THÀNH CÔNG");
                    ConnectionStatusChanged?.Invoke(true);
                };

                _client.OnDisconnected += (sender, e) =>
                {
                    Log($"⚠️ Mất kết nối Cloud: {e}");
                    ConnectionStatusChanged?.Invoke(false);
                };

                _client.On("print_station_rejected", response =>
                {
                    Log("🚫 Trạm in bị từ chối kết nối (đã có trạm khác đang active).");
                    MessageBox.Show("Trạm in của bạn đã bị từ chối kết nối tới Đám mây do một trạm in khác (trong cùng Chi nhánh) đang hoạt động.\n\nHệ thống chỉ cho phép 1 Trạm In chạy ngầm trên mỗi chi nhánh tại một thời điểm để tránh lỗi in lặp.",
                        "Lỗi Xung Đột Trạm In", MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
                });

                // Đăng ký nhận sự kiện in từ Cloud theo chuẩn mới
                _client.On("print_job", async response =>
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

                                var req = new PrintRequest
                                {
                                    JobId = jobData.id,
                                    Type = type,
                                    Target = targetIp,
                                    Base64Data = jobData.payload ?? "",
                                    PrinterLanguage = (jobData.payloadFormat ?? "ESCPOS").ToUpper(),
                                    AttemptCount = jobData.attemptCount,
                                    Priority = jobData.priority,
                                    FallbackTargets = jobData.fallbackTargets
                                };

                                // PrintQueueManager chịu trách nhiệm phát duy nhất 1 ACK print_job_received kèm attemptCount
                                await _queueManager.EnqueueAsync(req);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"❌ Lỗi xử lý lệnh in: {ex.Message}");
                    }
                });

                // Đăng ký nhận lệnh rung thẻ (Pager) từ Cloud
                _client.On("pager_ring", async response =>
                {
                    try
                    {
                        Log("📥 Nhận lệnh rung thẻ (pager_ring) từ Cloud");

                        var payload = response.GetValue<CloudPagerPayload>();
                        List<CloudPagerJob> jobs;
                        if (payload?.data != null && payload.data.Count > 0)
                        {
                            jobs = payload.data;
                        }
                        else
                        {
                            CloudPagerJob? single = null;
                            try { single = response.GetValue<CloudPagerJob>(); } catch { }
                            jobs = single != null ? new List<CloudPagerJob> { single } : new List<CloudPagerJob>();
                        }

                        foreach (var job in jobs)
                        {
                            if (job == null) continue;

                            try
                            {
                                if (_pagerManager == null)
                                {
                                    Log($"❌ Không có PagerManager để xử lý pager_ring (pagerId={job.pagerId})");
                                    SendAck("pager_ring_failed", new
                                    {
                                        requestId = job.id,
                                        pagerId = job.pagerId,
                                        errorMessage = "PagerManager chưa được khởi tạo"
                                    });
                                    continue;
                                }

                                string b64 = !string.IsNullOrWhiteSpace(job.base64Command)
                                    ? job.base64Command
                                    : (job.command ?? string.Empty);

                                if (string.IsNullOrWhiteSpace(b64))
                                {
                                    Log($"❌ pager_ring thiếu Base64Command (pagerId={job.pagerId})");
                                    SendAck("pager_ring_failed", new
                                    {
                                        requestId = job.id,
                                        pagerId = job.pagerId,
                                        errorMessage = "Base64Command không được để trống"
                                    });
                                    continue;
                                }

                                byte[] bytes = Convert.FromBase64String(b64);
                                string actualPort = await _pagerManager.EnqueuePagerCommandAsync(
                                    job.comPort,
                                    bytes,
                                    job.baudRate > 0 ? job.baudRate : 9600,
                                    job.dataBits > 0 ? job.dataBits : 8,
                                    job.stopBits > 0 ? job.stopBits : 1,
                                    string.IsNullOrWhiteSpace(job.parity) ? "none" : job.parity
                                );

                                Log($"✅ Đã gửi lệnh rung thẻ pagerId={job.pagerId} qua cổng {actualPort}");
                                SendAck("pager_ring_success", new
                                {
                                    requestId = job.id,
                                    pagerId = job.pagerId,
                                    comPort = actualPort
                                });
                            }
                            catch (Exception ex)
                            {
                                Log($"❌ Lỗi rung thẻ pagerId={job.pagerId}: {ex.Message}");
                                SendAck("pager_ring_failed", new
                                {
                                    requestId = job.id,
                                    pagerId = job.pagerId,
                                    errorMessage = ex.Message
                                });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"❌ Lỗi xử lý pager_ring: {ex.Message}");
                    }
                });

                RegisterRemoteCommandHandlers();

                // Đẩy trạng thái cảm biến máy in lên Cloud mỗi khi có thay đổi
                if (_statusService != null)
                {
                    _statusService.StatusChanged -= OnPrinterStatusChanged;
                    _statusService.StatusChanged += OnPrinterStatusChanged;
                }

                StartTelemetryLoop();

                try
                {
                    _client.ConnectAsync().ContinueWith(t =>
                    {
                        if (t.IsFaulted) Log($"❌ LỖI KẾT NỐI CLOUD: {t.Exception?.GetBaseException().Message}");
                    });
                }
                catch (Exception ex)
                {
                    Log($"❌ LỖI KHỞI TẠO SOCKET: {ex.Message}");
                }
            }
        }

        private void RegisterRemoteCommandHandlers()
        {
            if (_client == null) return;

            _client.On("remote_test_print", async response =>
                await HandleRemoteCommand(response, "remote_test_print", async req =>
                {
                    string target = (req.target ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(target))
                        throw new ArgumentException("Target không được để trống");

                    string type = string.IsNullOrWhiteSpace(req.type) ? "LAN" : req.type.Trim();
                    if (type.Equals("LAN", StringComparison.OrdinalIgnoreCase) &&
                        !target.Contains(".") &&
                        !target.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        type = "USB";
                    }

                    string text = $"LocalPrintBridge Test Print\nTarget: {target}\nTime: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n\n\n";
                    var payload = new List<byte> { 0x1B, 0x40 };
                    payload.AddRange(Encoding.ASCII.GetBytes(text));
                    payload.AddRange(new byte[] { 0x1D, 0x56, 0x42, 0x00 });

                    await _queueManager.EnqueueAsync(new PrintRequest
                    {
                        Type = type,
                        Target = target,
                        Base64Data = Convert.ToBase64String(payload.ToArray()),
                        PrinterLanguage = "ESCPOS"
                    });

                    return new { status = "Queued", message = "Đã gửi lệnh in thử" };
                }));

            _client.On("remote_get_logs", async response =>
                await HandleRemoteCommand(response, "remote_get_logs", req =>
                {
                    string prefix = string.IsNullOrWhiteSpace(req.prefix) ? "CloudLog" : req.prefix.Trim();
                    int maxLines = Math.Clamp(req.lines ?? 100, 1, 500);
                    var lines = LogHelper.ReadRecentLines(prefix, maxLines);
                    return Task.FromResult<object?>(new { prefix, lines });
                }));

            _client.On("remote_discover_printers", async response =>
                await HandleRemoteCommand(response, "remote_discover_printers", async req =>
                {
                    if (_discoveryService == null)
                        throw new InvalidOperationException("DeviceDiscoveryService chưa được khởi tạo");

                    int port = (req.port.HasValue && req.port.Value >= 1 && req.port.Value <= 65535) ? req.port.Value : 9100;
                    int timeoutMs = Math.Clamp(req.timeoutMs ?? 300, 100, 3000);
                    var printers = await _discoveryService.DiscoverLanPrintersAsync(port, timeoutMs);
                    return new { port, timeoutMs, printers };
                }));

            _client.On("remote_get_dlq", async response =>
                await HandleRemoteCommand(response, "remote_get_dlq", req =>
                    Task.FromResult<object?>(new
                    {
                        jobs = _queueManager.GetFailedJobs(),
                        count = _queueManager.DeadLetterCount
                    })));

            _client.On("remote_reprint_dlq", async response =>
                await HandleRemoteCommand(response, "remote_reprint_dlq", async req =>
                {
                    string dlqId = (req.dlqId ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(dlqId))
                        throw new ArgumentException("dlqId không được để trống");

                    bool reprinted = await _queueManager.ReprintDeadLetterAsync(dlqId, req.overrideType, req.overrideTarget);
                    if (!reprinted)
                        throw new InvalidOperationException("Không tìm thấy bill lỗi trong DLQ");

                    return new { status = "Queued", dlqId };
                }));

            _client.On("remote_reload_config", async response =>
                await HandleRemoteCommand(response, "remote_reload_config", req =>
                {
                    try { _pagerManager?.ReloadConfig(); } catch { }
                    try { _queueManager.ReloadConfig(); } catch { }

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(800).ConfigureAwait(false);
                            Restart();
                        }
                        catch { }
                    });

                    return Task.FromResult<object?>(new { reloaded = true });
                }));
        }

        private async Task HandleRemoteCommand(SocketIOResponse response, string command, Func<RemoteCommandRequest, Task<object?>> action)
        {
            string? commandId = null;
            try
            {
                var req = response.GetValue<RemoteCommandRequest>() ?? new RemoteCommandRequest();
                commandId = req.commandId;
                object? data = await action(req).ConfigureAwait(false);
                SendAck("remote_command_result", new { commandId, command, success = true, data, error = (string?)null });
                Log($"✅ Đã xử lý lệnh điều khiển từ xa: {command}");
            }
            catch (Exception ex)
            {
                SendAck("remote_command_result", new { commandId, command, success = false, data = (object?)null, error = ex.Message });
                Log($"❌ Lỗi xử lý lệnh điều khiển từ xa {command}: {ex.Message}");
            }
        }

        private void OnPrinterStatusChanged(PrinterHealthStatus status)
        {
            try { SendAck("printer_status_changed", status); } catch { }
        }

        private void StartTelemetryLoop()
        {
            if (_heartbeatIntervalSeconds <= 0) return;

            var cts = new CancellationTokenSource();
            _telemetryCts = cts;
            var token = cts.Token;
            int intervalSeconds = _heartbeatIntervalSeconds;

            _ = Task.Run(async () =>
            {
                try
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
                    while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                    {
                        if (!IsConnected) continue;
                        try
                        {
                            SendAck("station_heartbeat", BuildHeartbeatPayload());
                        }
                        catch (Exception ex)
                        {
                            Log($"⚠️ Lỗi gửi station_heartbeat: {ex.Message}");
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                catch (Exception ex)
                {
                    Log($"⚠️ Vòng lặp telemetry dừng: {ex.Message}");
                }
            }, token);
        }

        private object BuildHeartbeatPayload()
        {
            string appVersion = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? "3.0.0-smart";

            return new
            {
                version = appVersion,
                machineName = Environment.MachineName,
                uptimeSeconds = (long)(DateTimeOffset.UtcNow - _startedAt).TotalSeconds,
                port = _localPort,
                usbPrinters = _printManager?.GetInstalledPrinters() ?? new List<string>(),
                serialPorts = _pagerManager?.GetDetailedPorts() ?? new List<SerialPortInfo>(),
                activeQueues = _queueManager.ActiveQueueCount,
                cachedJobs = _queueManager.CachedJobCount,
                deadLetterCount = _queueManager.DeadLetterCount,
                circuits = _queueManager.GetCircuitStates(),
                timestamp = DateTimeOffset.Now
            };
        }

        public void Restart()
        {
            lock (_lifecycleLock)
            {
                Stop();
                Start();
            }
        }

        public void Stop()
        {
            lock (_lifecycleLock)
            {
                try
                {
                    _telemetryCts?.Cancel();
                    _telemetryCts?.Dispose();
                }
                catch { }
                _telemetryCts = null;

                if (_statusService != null)
                {
                    try { _statusService.StatusChanged -= OnPrinterStatusChanged; } catch { }
                }

                if (_client != null)
                {
                    try
                    {
                        if (_client.Connected)
                        {
                            _client.DisconnectAsync().Wait(TimeSpan.FromSeconds(2));
                        }
                    }
                    catch { }
                    finally
                    {
                        try { _client.Dispose(); } catch { }
                        _client = null;
                        ConnectionStatusChanged?.Invoke(false);
                    }
                }
            }
        }

        private void Log(string message)
        {
            LogHelper.Write("CloudLog", message);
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
            public int priority { get; set; } = 0;
            public List<string>? fallbackTargets { get; set; }
        }

        public class CloudPagerPayload
        {
            public List<CloudPagerJob>? data { get; set; }
        }

        public class CloudPagerJob
        {
            public string? id { get; set; }
            public int pagerId { get; set; }
            public string? base64Command { get; set; }
            public string? command { get; set; } // alias fallback nếu backend gửi tên trường "command"
            public string? comPort { get; set; }
            public int baudRate { get; set; } = 9600;
            public int dataBits { get; set; } = 8;
            public int stopBits { get; set; } = 1;
            public string? parity { get; set; } = "none";
        }

        public class RemoteCommandRequest
        {
            public string? commandId { get; set; }
            public string? type { get; set; }
            public string? target { get; set; }
            public string? prefix { get; set; }
            public int? lines { get; set; }
            public int? port { get; set; }
            public int? timeoutMs { get; set; }
            public string? dlqId { get; set; }
            public string? overrideType { get; set; }
            public string? overrideTarget { get; set; }
        }
    }
}
