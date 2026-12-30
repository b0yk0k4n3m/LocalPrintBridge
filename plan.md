# Kế hoạch Nâng cấp Thông minh — LocalPrintBridge (`v2.1.0` → `v3.0.0-smart`)

> **Tài liệu tự đủ ngữ cảnh (self-contained)** dành cho `command-code` thực thi tuần tự từng Phase mà không cần lịch sử chat.  
> **Quy tắc thực thi bắt buộc:** Chỉ thực thi **đúng 1 Phase** được đánh dấu là **`Phase hiện tại`** trong bảng tiến độ ở Mục 3. Không tự ý sửa file của các Phase khác hoặc nhảy sang Phase tiếp theo khi chưa có xác nhận review.

---

## 1. Mục tiêu (Goal & Acceptance Criteria)

Nâng cấp hệ thống cầu nối in nhiệt & thẻ rung `LocalPrintBridge` (`WebPOS Print Bridge`) qua **3 Giai đoạn lớn** được chia nhỏ thành **10 Phase tuần tự** (mỗi Phase chỉ chạm **2–4 file** để đảm bảo gọn ngữ cảnh, dễ review và biên dịch độc lập):

- **Giai đoạn 1 — Quick Wins (`Phase 1A`, `1B`, `1C`):**
  - Tự động dò máy in LAN (`TCP/9100`) & nhận diện thông minh cổng COM thẻ rung (PnP Registry + Hardware ID) kèm điều tiết sóng RF.
  - Gọi thẻ rung (Pager) từ Cloud qua Socket.IO (`pager_ring` + ACK).
  - Mini Local Web Dashboard nhúng trực tiếp tại `http://127.0.0.1:{Port}/` & Hot-Reload cấu hình.
- **Giai đoạn 2 — Độ ổn định cao (`Phase 2A`, `2B`, `2C`):**
  - Đọc trạng thái phần cứng thực tế của máy in (`ESC/POS DLE EOT` cho LAN và Win32 `GetPrinterW` Level 6 cho USB) + thông báo System Tray.
  - Circuit Breaker theo máy in, Printer Failover (Auto-Reroute), Priority Queue (`High`/`Normal`/`Low`), Dead-Letter Queue (DLQ) lưu bền vững `dlq.json` + Reprint tại chỗ.
  - Cập nhật Web Dashboard cho DLQ, trạng thái cảm biến máy in & Circuit Breaker + cập nhật `.gitignore`.
- **Giai đoạn 3 — Vận hành chuỗi, Bảo mật & Kiểm thử (`Phase 3A`, `3B`, `3C`, `3D`):**
  - Cloud Telemetry (`station_heartbeat`, `printer_status_changed`) & Remote Diagnostics/Commands qua Socket.IO.
  - Zero-Drop Auto-Update từ GitHub Releases có xác thực `SHA256SUMS.txt` (script thuần `cmd.exe`, không dùng PowerShell).
  - Bảo mật Local API bằng header `X-Bridge-Key` tùy chọn & mã hóa `BranchToken` bằng Windows DPAPI.
  - Cập nhật `appsettings.example.json` đầy đủ & bổ sung project Unit Tests (`xUnit`).

### Tiêu chí hoàn thành (Acceptance Criteria)
1. **Tương thích ngược 100%** với toàn bộ Local HTTP API hiện hữu (`GET /api/health`, `GET /api/printers`, `POST /api/print`, `GET /api/serial-ports`, `POST /api/pager/ring`) và toàn bộ Cloud Socket.IO events (`print_job`, `print_station_rejected`, `print_job_received`, `print_job_started`, `print_job_success`, `print_job_failed`).
2. Mỗi Phase sau khi hoàn tất đều pass `dotnet build LocalPrintBridge.csproj` với **0 errors** (hạn chế tối đa warning mới).
3. Từ Phase 3D trở đi, pass thêm `dotnet build LocalPrintBridge.sln`, `dotnet test LocalPrintBridge.sln`, và publish single-file `win-x64` thành công.
4. Giữ nguyên hành vi an toàn: thoát sạch (`OnExit` → `apiServer.Stop()`), không rò rỉ tài nguyên unmanaged/handle cổng COM, không lộ plaintext token/key trong log hay API response.

---

## 2. Quy ước dự án liên quan (Project Conventions & Guardrails)

- **Tech stack:** C# / `.NET 8` (`net8.0-windows`), `Microsoft.NET.Sdk.Web` kết hợp WinForms (`UseWindowsForms=true`, `OutputType=WinExe`), `Nullable=enable`, `ImplicitUsings=enable`, namespace chung `LocalPrintBridge`.
- **Package manager:** NuGet (`PackageReference` trong `LocalPrintBridge.csproj`).
  - Hiện có: `SocketIOClient` `3.1.2`, `System.IO.Ports` `8.0.0`.
  - Chỉ bổ sung `System.Security.Cryptography.ProtectedData` `8.0.0` ở **Phase 3C**. Tuyệt đối **không** thêm `System.Management`/WMI hay thư viện nặng gây phình bản single-file.
- **Tương thích single-file (`PublishSingleFile=true`):** Mọi tài nguyên giao diện Web Dashboard (HTML/CSS/JS) phải nhúng trực tiếp trong mã C# (`DashboardHtml.cs`), không phụ thuộc thư mục `wwwroot` ngoài hay CDN internet.
- **Đa luồng & quản lý tài nguyên:**
  - Giữ thread-safety cho `PrintQueueManager`, `PagerManager`, `ConfigManager`, `DeadLetterQueueStore`, `PrinterStatusService`, `LogHelper`.
  - Luôn giải phóng `IntPtr` unmanaged (`Marshal.FreeCoTaskMem` / `Marshal.FreeHGlobal`), `SerialPort`, `TcpClient`, `CancellationTokenSource` trong `finally` hoặc `Stop()`.
  - Ghi file trạng thái/cấu hình (`cache.json`, `dlq.json`, `appsettings.json`) luôn theo mẫu **atomic temp-swap** (ghi ra `.tmp` rồi `File.Move(tmp, target, true)`) bên trong `lock`.
- **Ràng buộc môi trường Windows:**
  - Tuyệt đối **KHÔNG sử dụng PowerShell** (kể cả trong script auto-update ở Phase 3B — bắt buộc viết file `.cmd` chạy qua `cmd.exe`).
  - Chạy lệnh qua `cmd.exe`; nếu gọi công cụ CLI agent thì dùng đúng tên `command-code`, không gọi tắt là `cmd`.
- **Bảo mật & Git hygiene:**
  - Không hardcode `BranchToken`, `LocalApiKey` hay bất kỳ secret nào.
  - Không commit: `appsettings.json`, `Logs/`, `cache.json`, `cache.json.tmp`, `dlq.json`, `dlq.json.tmp`, `updates/`, `*.bak`, `command-code.log`.
  - Không lộ plaintext token/key trong `Logs/*.txt` hoặc JSON response từ API.

---

## 3. Bảng tiến độ & Trạng thái Phase

| Phase | Giai đoạn | Tên hạng mục | Số file | Trạng thái |
| :---: | :---: | :--- | :---: | :--- |
| **`1A`** | GĐ 1 | Auto-Discovery LAN, Smart COM Fingerprinting & Pager RF Pacing | 3 | Đã hoàn thành |
| **`1B`** | GĐ 1 | Gọi thẻ rung (Pager) qua Cloud Socket.IO + ACK | 2 | Đã hoàn thành |
| **`1C`** | GĐ 1 | Mini Local Web Dashboard & Hot-Reload cấu hình | 4 | Đã hoàn thành |
| **`2A`** | GĐ 2 | Đọc trạng thái máy in (`DLE EOT` & Win32 `GetPrinterW`) | 4 | Đã hoàn thành |
| **`2B`** | GĐ 2 | Circuit Breaker, Printer Failover, Priority Queue & DLQ | 4 | Đã hoàn thành |
| **`2C`** | GĐ 2 | Cập nhật Dashboard (DLQ/Status/Circuit) & `.gitignore` | 2 | Đã hoàn thành |
| **`3A`** | GĐ 3 | Cloud Telemetry (`station_heartbeat`) & Remote Diagnostics | 3 | Đã hoàn thành |
| **`3B`** | GĐ 3 | Zero-Drop Auto-Update (GitHub Releases + SHA256 + `cmd.exe`) | 4 | Đã hoàn thành |
| **`3C`** | GĐ 3 | Bảo mật `X-Bridge-Key` & mã hóa `BranchToken` (DPAPI) | 4 | Đã hoàn thành |
| **`3D`** | GĐ 3 | Cấu hình mẫu đầy đủ & Bộ Unit Tests (`xUnit`) | 4 | Đã hoàn thành |
| **`3E`** | GĐ 3 | Sửa lỗi cảm biến `DLE EOT` Offline & Hot-Reload `PrintManager` | 4 | Đã hoàn thành |
| **`3F`** | GĐ 3 | Đồng bộ phiên bản, DPAPI fallback, `.gitignore` & Regression Tests | 4 | Đã hoàn thành |

> **Lưu ý:** Sau khi `command-code` hoàn tất `Phase hiện tại`, Reviewer sẽ kiểm tra `command-code.log`, `git status`, `git diff` và build result trước khi chuyển cờ `Phase hiện tại` sang Phase tiếp theo.

---

## 4. Chi tiết kỹ thuật & Danh sách file theo từng Phase

### Phase 1A (Đã hoàn thành) — Auto-Discovery LAN Printers, Smart COM Fingerprinting & Pager RF Pacing

**Danh sách file cần tạo mới / sửa (3 file):**
1. **Tạo mới:** `DeviceDiscoveryService.cs`
2. **Sửa:** `PagerManager.cs`
3. **Sửa:** `ApiServer.cs`

**Chi tiết logic thay đổi:**

1. **`DeviceDiscoveryService.cs` (mới):**
   - Khai báo DTOs:
     ```csharp
     public record DiscoveredLanPrinter(string Ip, int Port, long LatencyMs, bool Reachable);
     public record SerialPortInfo(string PortName, string FriendlyName, string HardwareId, bool IsLikelyPager);
     ```
   - `public async Task<List<DiscoveredLanPrinter>> DiscoverLanPrintersAsync(int port = 9100, int timeoutMs = 300, CancellationToken ct = default)`:
     - Validate/clamp: `port = (port >= 1 && port <= 65535) ? port : 9100`; `timeoutMs = Math.Clamp(timeoutMs, 100, 3000)`.
     - Duyệt `NetworkInterface.GetAllNetworkInterfaces()` có `OperationalStatus == OperationalStatus.Up`, loại `NetworkInterfaceType.Loopback` và `NetworkInterfaceType.Tunnel`.
     - Lấy các địa chỉ IPv4 unicast private (`10.x.x.x`, `172.16.x.x`–`172.31.x.x`, `192.168.x.x`).
     - Với mỗi subnet, lấy 3 octet đầu sinh dải host `.1`..`.254` (loại trùng bằng `HashSet<string>`).
     - Quét song song giới hạn bằng `new SemaphoreSlim(64)`: mỗi IP tạo `TcpClient`, dùng `CancellationTokenSource.CreateLinkedTokenSource(ct)` + `CancelAfter(timeoutMs)`, đo thời gian kết nối bằng `Stopwatch`. Nếu `ConnectAsync` thành công → thêm `new DiscoveredLanPrinter(ip, port, sw.ElapsedMilliseconds, true)` vào `ConcurrentBag`.
     - Bỏ qua ngoại lệ từng IP (`SocketException`, `OperationCanceledException` do timeout cục bộ); dừng khi `ct.IsCancellationRequested`.
     - Trả danh sách sắp xếp theo IPv4 tăng dần (hoặc `Ip` nếu không parse được).
   - `public List<SerialPortInfo> GetDetailedSerialPorts()`:
     - Lấy danh sách nền từ `SerialPort.GetPortNames()` (loại trùng, sắp xếp tăng dần).
     - Xây từ điển metadata `(FriendlyName, HardwareId)` bằng cách đọc **read-only** Registry:
       - `HKLM\SYSTEM\CurrentControlSet\Enum\USB`
       - `HKLM\SYSTEM\CurrentControlSet\Enum\FTDIBUS`
       - Duyệt 2 cấp subkey (`deviceKey\instanceKey`), đọc `FriendlyName` (regex tìm `(COM\d+)` không phân biệt hoa thường) và mảng `HardwareID` (lấy phần tử đầu hoặc ghép `instanceKey`). Toàn bộ đọc Registry bọc trong `try/catch` để không lỗi nếu thiếu quyền hoặc khóa không tồn tại.
     - Tạo helper `public static bool IsLikelyPagerHardware(string? friendlyName, string? hardwareId)` trả `true` nếu khớp case-insensitive một trong các từ khóa: `"CH340"`, `"CH341"`, `"CP210"`, `"FTDI"`, `"PL2303"`, `"PROLIFIC"`, `"USB-SERIAL"`, `"SILICON LABS"`. (Tách hàm `static` để Phase 3D dễ unit test.)
     - Với mỗi cổng trong `SerialPort.GetPortNames()`, trả `SerialPortInfo` tương ứng (`FriendlyName` fallback về `PortName`, `HardwareId` fallback về `""`).
   - `public string ResolveComPort(string? requestedComPort, string? preferredHardwareId = null)`:
     - Gọi helper `public static string ResolveComPortFromList(IReadOnlyList<SerialPortInfo> ports, string? requestedComPort, string? preferredHardwareId = null)` (tách `static` để Phase 3D unit test không phụ thuộc phần cứng):
       1. Nếu `!string.IsNullOrWhiteSpace(requestedComPort)` → trả `requestedComPort.Trim()`.
       2. Nếu `ports.Count == 0` → ném `new Exception("Không tìm thấy cổng COM nào trên máy tính!")`.
       3. Nếu `!string.IsNullOrWhiteSpace(preferredHardwareId)` → tìm cổng đầu tiên có `HardwareId` chứa `preferredHardwareId` (case-insensitive).
       4. Nếu không khớp → tìm cổng đầu tiên có `IsLikelyPager == true`.
       5. Cuối cùng fallback về `ports[0].PortName`.

2. **`PagerManager.cs` (sửa):**
   - Thêm fields:
     - `private readonly DeviceDiscoveryService _discoveryService;`
     - `private string? _preferredHardwareId;`
     - `private int _minIntervalMs = 250;`
     - `private readonly ConcurrentDictionary<string, SemaphoreSlim> _portSemaphores = new(StringComparer.OrdinalIgnoreCase);`
     - `private readonly ConcurrentDictionary<string, DateTime> _lastSentAtUtc = new(StringComparer.OrdinalIgnoreCase);`
   - Constructor: `public PagerManager(DeviceDiscoveryService? discoveryService = null)` — gán `_discoveryService = discoveryService ?? new DeviceDiscoveryService()` và gọi `ReloadConfig()` đọc `PagerConfig:PreferredHardwareId` và `PagerConfig:MinIntervalMs` (mặc định `250`, clamp `0..2000`) từ `appsettings.json` (`optional: true`).
   - Thêm `public void ReloadConfig()` để Phase 1C/3A có thể gọi hot-reload.
   - Thêm `public List<SerialPortInfo> GetDetailedPorts() => _discoveryService.GetDetailedSerialPorts();`
   - Thêm `public async Task<string> EnqueuePagerCommandAsync(string? comPort, byte[] commandBytes, int baudRate = 9600, int dataBits = 8, int stopBits = 1, string parity = "none", CancellationToken ct = default)`:
     - Xác định `string resolvedPort = _discoveryService.ResolveComPort(comPort, _preferredHardwareId);`
     - Lấy `var sem = _portSemaphores.GetOrAdd(resolvedPort, _ => new SemaphoreSlim(1, 1));`
     - `await sem.WaitAsync(ct);`
     - Bên trong `try/finally` (luôn `sem.Release()`):
       - Nếu `_minIntervalMs > 0` và `_lastSentAtUtc.TryGetValue(resolvedPort, out var lastUtc)`: tính thời gian còn thiếu `remainingMs = _minIntervalMs - (int)(DateTime.UtcNow - lastUtc).TotalMilliseconds`; nếu `remainingMs > 0` → `await Task.Delay(remainingMs, ct);` (không giữ `_lockObj` khi đang delay!).
       - Gọi `SendPagerCommand(resolvedPort, commandBytes, baudRate, dataBits, stopBits, parity);`
       - Cập nhật `_lastSentAtUtc[resolvedPort] = DateTime.UtcNow;`
       - Trả về `resolvedPort`.
   - Trong `SendPagerCommand(...)` đồng bộ (giữ nguyên chữ ký để tương thích ngược): thay đoạn auto-detect `ports[0]` cũ bằng:
     ```csharp
     comPort = _discoveryService.ResolveComPort(comPort, _preferredHardwareId);
     ```
   - Trong `CloseAll()`: giữ nguyên đóng toàn bộ `_openPorts` an toàn.

3. **`ApiServer.cs` (sửa):**
   - Khởi tạo `private readonly DeviceDiscoveryService _discoveryService = new();` và truyền vào `private readonly PagerManager _pagerManager;` (khởi tạo trong constructor của `ApiServer`).
   - Thêm endpoint `GET /api/printers/discover`:
     ```csharp
     _app.MapGet("/api/printers/discover", async (int? port, int? timeoutMs, CancellationToken ct) =>
     {
         int targetPort = (port.HasValue && port.Value >= 1 && port.Value <= 65535) ? port.Value : 9100;
         int targetTimeout = Math.Clamp(timeoutMs ?? 300, 100, 3000);
         var printers = await _discoveryService.DiscoverLanPrintersAsync(targetPort, targetTimeout, ct);
         return Results.Ok(new { port = targetPort, timeoutMs = targetTimeout, printers });
     });
     ```
   - Nâng cấp `GET /api/serial-ports` (tương thích ngược): trả về `{ ports = _pagerManager.GetAvailablePorts(), details = _pagerManager.GetDetailedPorts() }`.
   - Cập nhật `POST /api/pager/ring`: chuyển lambda sang `async (PagerRequest req, CancellationToken ct) =>`, gọi `string actualPort = await _pagerManager.EnqueuePagerCommandAsync(req.ComPort, commandBytes, req.BaudRate, req.DataBits, req.StopBits, req.Parity, ct);` và trả về `{ status = "OK", message = $"Đã gửi lệnh rung thẻ #{req.PagerId} thành công", pagerId = req.PagerId, comPort = actualPort }`.

**Kiểm tra sau Phase 1A:**
- Chạy `dotnet build LocalPrintBridge.csproj` — xác nhận **0 errors**.

---

### Phase 1B (Đã hoàn thành) — Gọi thẻ rung (Pager) qua Cloud Socket.IO + ACK

**Danh sách file cần sửa (2 file):**
1. **Sửa:** `CloudSocketClient.cs`
2. **Sửa:** `ApiServer.cs`

**Chi tiết logic thay đổi:**

1. **`CloudSocketClient.cs`:**
   - Thêm `private readonly PagerManager? _pagerManager;`
   - Cập nhật constructor: `public CloudSocketClient(PrintQueueManager queueManager, PagerManager? pagerManager = null)` (mặc định `null` giữ tương thích ngược).
   - Thêm DTOs:
     ```csharp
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
     ```
   - Đăng ký `_client.On("pager_ring", async response => ...)` trong `Start()`:
     - Hỗ trợ cả 2 định dạng payload: `{ data: [ ... ] }` (`CloudPagerPayload`) hoặc object đơn `CloudPagerJob` (nếu `payload?.data` null/rỗng thì thử deserialize `response.GetValue<CloudPagerJob>()`).
     - Với từng job hợp lệ:
       - Nếu `_pagerManager == null` → emit `pager_ring_failed` và ghi `CloudLog`.
       - Lấy `string b64 = !string.IsNullOrWhiteSpace(job.base64Command) ? job.base64Command : (job.command ?? string.Empty);`
       - Nếu `string.IsNullOrWhiteSpace(b64)` → emit `pager_ring_failed` với lý do `"Base64Command không được để trống"`.
       - Giải mã `Convert.FromBase64String(b64)`, gọi `string actualPort = await _pagerManager.EnqueuePagerCommandAsync(job.comPort, bytes, job.baudRate > 0 ? job.baudRate : 9600, job.dataBits > 0 ? job.dataBits : 8, job.stopBits > 0 ? job.stopBits : 1, string.IsNullOrWhiteSpace(job.parity) ? "none" : job.parity);`
       - Thành công → ghi `CloudLog`, emit `pager_ring_success` với `{ requestId = job.id, pagerId = job.pagerId, comPort = actualPort }`.
       - Thất bại → ghi `CloudLog`, emit `pager_ring_failed` với `{ requestId = job.id, pagerId = job.pagerId, errorMessage = ex.Message }`.

2. **`ApiServer.cs`:**
   - Truyền `_pagerManager` khi khởi tạo `new CloudSocketClient(_queueManager, _pagerManager)`.

**Kiểm tra sau Phase 1B:**
- Chạy `dotnet build LocalPrintBridge.csproj` — xác nhận **0 errors**.

---

### Phase 1C (Đã hoàn thành) — Mini Local Web Dashboard (`http://127.0.0.1:{Port}/`) & Hot-Reload cấu hình

**Danh sách file cần tạo mới / sửa (4 file):**
1. **Tạo mới:** `ConfigManager.cs`
2. **Tạo mới:** `DashboardHtml.cs`
3. **Sửa:** `ApiServer.cs`
4. **Sửa:** `MainForm.cs`

**Chi tiết logic thay đổi:**

1. **`ConfigManager.cs` (mới):**
   - Quản lý file `Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json")` bằng `System.Text.Json.Nodes.JsonObject` với `private readonly object _lock = new();`.
   - `public event Action? ConfigReloaded;`
   - `public JsonObject ReadRawConfig()`: đọc `appsettings.json` (nếu chưa có file → trả `new JsonObject()`).
   - `public string GetBranchToken()`: đọc `CloudConfig:BranchToken` từ file cấu hình (ở Phase 3C sẽ bổ sung giải mã qua `SecurityHelper.UnprotectSecret(...)`).
   - `public JsonObject GetMaskedConfig()`: sao chép cấu trúc config hiện tại và che bí mật:
     - Đặt `CloudConfig.BranchToken = ""` và thêm `CloudConfig.hasBranchToken = !string.IsNullOrWhiteSpace(rawToken)`.
     - Đặt `SecurityConfig.LocalApiKey = ""` và thêm `SecurityConfig.hasLocalApiKey = !string.IsNullOrWhiteSpace(rawApiKey)` (chuẩn bị sẵn cho Phase 3C).
     - Tuyệt đối không trả plaintext secret ra HTTP API.
   - `public (bool Saved, bool RequiresRestart, string? Error) UpdateConfig(JsonObject incoming)`:
     - Đọc file hiện tại làm nền (trong `lock`), lấy `oldPort = current["ServerConfig"]?["Port"]?.GetValue<int>() ?? 1234`.
     - Validate:
       - `ServerConfig:Port`: phải nằm trong `1024..65535`.
       - `PrinterConfig:ConnectTimeoutMs`, `SendTimeoutMs`, `ReceiveTimeoutMs`: nếu có phải `> 0`.
       - `PrinterConfig:MaxRetries`: nếu có phải `>= 1`.
       - `LoggingConfig:RetentionDays`: nếu có phải `>= 1`.
     - Merge từng section hợp lệ (`ServerConfig`, `CloudConfig`, `PrinterConfig`, `PagerConfig`, `ResilienceConfig`, `UpdateConfig`, `SecurityConfig`, `LoggingConfig`).
     - Với `CloudConfig:BranchToken` và `SecurityConfig:LocalApiKey`: nếu giá trị gửi lên rỗng hoặc chỉ chứa `*` thì **giữ nguyên** giá trị cũ đang lưu trong file. (Khi có cờ `clearBranchToken: true` / `clearLocalApiKey: true` mới xóa hẳn.)
     - Ghi nguyên tử ra `appsettings.json.tmp` với `JsonSerializerOptions { WriteIndented = true }` rồi `File.Move(tmp, _configPath, true)`.
     - Phát `ConfigReloaded?.Invoke();` (bên ngoài `lock` để tránh deadlock).
     - Trả `(true, oldPort != newPort, null)`.

2. **`DashboardHtml.cs` (mới):**
   - `public static class DashboardHtml { public const string Content = @"..."; }`
   - Giao diện HTML + CSS + JS thuần (không dùng CDN ngoài, hoạt động offline hoàn toàn khi đóng gói single-file), phong cách sáng rõ, gọn gàng, tiếng Việt, responsive trên trình duyệt desktop:
     1. **Thanh trạng thái tổng quan** (auto-refresh 5 giây từ `GET /api/health`): Version, Port, Trạng thái Cloud (badge xanh/vàng/xám), Active Queues, Cached Jobs.
     2. **Máy in USB & Quét máy in LAN:** danh sách máy in từ `GET /api/printers` + nút **Quét máy in LAN** (`GET /api/printers/discover`), mỗi máy có nút **In thử** (`POST /api/printers/test`).
     3. **Cổng COM & Thẻ rung (Pager):** danh sách từ `GET /api/serial-ports` (hiển thị `FriendlyName`, `HardwareId` và badge `"Gợi ý: Thẻ rung"` nếu `isLikelyPager === true`) + form nhập `PagerId`/`Base64Command` và nút **Rung thử** (`POST /api/pager/ring`).
     4. **Cấu hình hệ thống:** form chỉnh `Port`, `CloudWsUrl`, `BranchToken` (placeholder giữ nguyên nếu đã có), `ConnectTimeoutMs`, `MaxRetries`, `MinIntervalMs` (Pager), `RetentionDays`, nút **Lưu & Áp dụng nóng** (`PUT /api/config`), hiện cảnh báo rõ khi `requiresRestart === true`.
     5. **Log gần nhất:** dropdown chọn prefix (`CloudLog`, `QueueError`, `ErrorLog`, `PagerLog`, `PagerErrorLog`), nút **Tải log** (`GET /api/logs?prefix=...&lines=100`).
     6. **Helper `apiFetch(url, options)`:** tự động đính kèm header `X-Bridge-Key` nếu đã lưu trong `sessionStorage.getItem('bridgeKey')`; nếu server trả HTTP `401`, bật `prompt()` yêu cầu nhập `X-Bridge-Key`, lưu `sessionStorage` và tự retry 1 lần (chuẩn bị sẵn cho Phase 3C).
     7. Dùng `textContent` / escape HTML khi render dữ liệu động để tránh XSS.

3. **`ApiServer.cs` (sửa):**
   - Khởi tạo `private readonly ConfigManager _configManager = new();`
   - Trong `Start()`, đăng ký `_configManager.ConfigReloaded += OnConfigReloaded;` — handler gọi `_printManager.ReloadConfig()`, `_pagerManager.ReloadConfig()`, và `_cloudClient?.Restart()` (nếu `CloudSocketClient` chưa có `Restart()` ở Phase 1C thì bổ sung hàm `Restart()` gọn trong `CloudSocketClient` hoặc gọi `Stop(); Start();` — lưu ý chỉ sửa 4 file trong Phase 1C nên dùng `_cloudClient.Stop(); _cloudClient.Start();` trong `ApiServer.cs` để không phải sửa thêm `CloudSocketClient.cs`).
   - Thêm `public void ReloadConfig()` trên `PrintManager`? Không sửa `PrintManager.cs` ở Phase 1C để giữ đúng giới hạn 4 file — trong `OnConfigReloaded()` gọi `_pagerManager.ReloadConfig()` và `_cloudClient?.Stop(); _cloudClient?.Start();`, đồng thời ghi chú rõ `PrintManager` tự đọc config qua `IConfiguration` (`reloadOnChange: true`) hoặc tạo lại ở Phase 2B.
   - Thêm các endpoint:
     - `GET /`: `Results.Content(DashboardHtml.Content, "text/html; charset=utf-8")`.
     - `GET /api/config`: `Results.Ok(_configManager.GetMaskedConfig())`.
     - `PUT /api/config`: nhận `JsonObject`, gọi `_configManager.UpdateConfig(body)`; thành công trả `200 OK { saved, requiresRestart }`, lỗi validation trả `400 Bad Request { error }`.
     - `POST /api/printers/test`: nhận `{ type, target }`, validate `target` không rỗng, tạo payload ESC/POS ngắn (`ESC @` + text `"LocalPrintBridge Test Print\nTarget: {target}\nTime: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n\n\n"` + `GS V 66 0` cắt giấy), mã hóa Base64, đẩy vào `_queueManager.EnqueueAsync(...)` và trả `200 OK { status = "Queued", message = "Đã gửi lệnh in thử" }`.
     - `GET /api/logs?prefix=CloudLog&lines=100`: đọc file `Logs/{prefix}_{yyyyMMdd}.txt` với whitelist prefix cố định (`CloudLog`, `QueueError`, `ErrorLog`, `PagerLog`, `PagerErrorLog`) chống path traversal; `lines = Math.Clamp(lines ?? 100, 1, 500)`; trả `{ prefix, date, lines }`. (Ở Phase 3A sẽ chuyển sang gọi `LogHelper.ReadRecentLines`.)

4. **`MainForm.cs` (sửa):**
   - Trong `ContextMenuStrip`, thêm mục `"Mở Bảng điều khiển (Web Dashboard)"` (đặt ở vị trí dễ thấy trên đầu các action) gọi `OnOpenDashboard` mở trình duyệt mặc định tới `http://127.0.0.1:{apiServer.CurrentPort}/` bằng `Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })`.
   - Gán `trayIcon.DoubleClick += OnOpenDashboard;`.
   - Đổi nhãn mục cũ `"Cấu hình hệ thống (Sửa Port)"` thành `"Mở file appsettings.json (Notepad)"` để không gây nhầm lẫn với Dashboard.

**Kiểm tra sau Phase 1C:**
- Chạy `dotnet build LocalPrintBridge.csproj` — xác nhận **0 errors**.

---

### Phase 2A (Đã hoàn thành) — Đọc trạng thái thực tế của máy in (ESC/POS `DLE EOT` & Windows Spooler `GetPrinterW`)

**Danh sách file cần tạo mới / sửa (4 file):**
1. **Tạo mới:** `PrinterStatusService.cs`
2. **Sửa:** `RawPrinterHelper.cs`
3. **Sửa:** `ApiServer.cs`
4. **Sửa:** `MainForm.cs`

**Chi tiết logic thay đổi:**

1. **`RawPrinterHelper.cs` (sửa):**
   - Thêm struct & P/Invoke cho `GetPrinterW` Level 6 (`PRINTER_INFO_6` chỉ chứa `uint dwStatus`, nhẹ và ổn định hơn Level 2):
     ```csharp
     [StructLayout(LayoutKind.Sequential)]
     public struct PRINTER_INFO_6
     {
         public uint dwStatus;
     }

     [DllImport("winspool.Drv", EntryPoint = "GetPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
     public static extern bool GetPrinter(IntPtr hPrinter, uint level, IntPtr pPrinter, uint cbBuf, out uint pcbNeeded);
     ```
   - Thêm `public static (bool Opened, uint StatusFlags, int Win32Error) GetPrinterStatusFlags(string printerName)`:
     - Mở máy in bằng `OpenPrinter(printerName, out hPrinter, IntPtr.Zero)`.
     - Nếu thất bại → trả `(false, 0, Marshal.GetLastWin32Error())`.
     - Gọi `GetPrinter(hPrinter, 6, IntPtr.Zero, 0, out uint needed)` lấy kích thước buffer; nếu `needed == 0` → đóng handle, trả `(true, 0, Marshal.GetLastWin32Error())`.
     - Cấp phát `IntPtr buffer = Marshal.AllocHGlobal((int)needed);` trong khối `try/finally` (luôn gọi `Marshal.FreeHGlobal(buffer)` và `ClosePrinter(hPrinter)`).
     - Gọi lại `GetPrinter(hPrinter, 6, buffer, needed, out _)`; nếu thành công đọc `Marshal.PtrToStructure<PRINTER_INFO_6>(buffer).dwStatus` và trả `(true, info.dwStatus, 0)`.

2. **`PrinterStatusService.cs` (mới):**
   - Model `PrinterHealthStatus`:
     ```csharp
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
     ```
   - `public event Action<PrinterHealthStatus>? StatusChanged;`
   - Cache `_statuses = new ConcurrentDictionary<string, PrinterHealthStatus>(StringComparer.OrdinalIgnoreCase)`.
   - Tách 2 hàm `public static` thuần để Phase 3D unit test không cần phần cứng:
     - `public static bool TryDecodeEscPosStatus(byte? n1, byte? n2, byte? n3, byte? n4, PrinterHealthStatus status)`:
       - Kiểm tra framing ESC/POS hợp lệ `(b & 0x93) == 0x12` cho từng byte khác `null`. Nếu không có byte nào hợp lệ → trả `false`.
       - `n=1` (printer status): `(b & 0x08) != 0` → `status.IsOnline = false`.
       - `n=2` (offline status): `(b & 0x04) != 0` → `status.IsCoverOpen = true`; `(b & 0x20) != 0` → `status.IsPaperOut = true`; `(b & 0x40) != 0` → `status.IsError = true`.
       - `n=3` (error status): `(b & 0x08) != 0` → `status.IsCutterError = true`.
       - `n=4` (paper sensor): `(b & 0x0C) == 0x0C` → `status.IsPaperNearEnd = true`; `(b & 0x60) == 0x60` → `status.IsPaperOut = true`.
       - Trả `true`.
     - `public static PrinterHealthStatus DecodeWin32PrinterStatus(string printerName, bool opened, uint statusFlags, int win32Error)`:
       - Giải mã các bit Win32: `PRINTER_STATUS_PAUSED = 0x1`, `ERROR = 0x2`, `PAPER_JAM = 0x8`, `PAPER_OUT = 0x10`, `OFFLINE = 0x80`, `NOT_AVAILABLE = 0x1000`, `USER_INTERVENTION = 0x100000`, `DOOR_OPEN = 0x400000`.
       - Nếu `!opened` → `IsOnline = false, IsError = true, Message = $"Không mở được máy in (Win32 {win32Error})"`.
       - Tổng hợp `Message` tiếng Việt ngắn gọn (ví dụ: `"Hết giấy"`, `"Mở nắp máy in"`, `"Kẹt giấy"`, `"Đang tạm dừng"`, `"Offline"`, `"Sẵn sàng"`).
   - `public async Task<PrinterHealthStatus> CheckLanStatusAsync(string target, int timeoutMs = 1500, CancellationToken ct = default)`:
     - Parse `IP:Port` (mặc định `9100`, validate `1..65535`).
     - Mở `TcpClient` với timeout `timeoutMs`. Nếu không kết nối được → tạo status `IsOnline = false, SensorSupported = false, Message = "Không kết nối được TCP"`.
     - Nếu kết nối thành công → gửi lần lượt `DLE EOT 1..4` (`new byte[] { 0x10, 0x04, n }`), đọc 1 byte với timeout `350ms`/lệnh (bọc `try/catch` từng lệnh).
     - Gọi `TryDecodeEscPosStatus(...)`: nếu `false` thì gán `IsOnline = true, SensorSupported = false, Message = "Online (máy in không phản hồi DLE EOT)"`; nếu `true` thì `SensorSupported = true` và tổng hợp `Message`.
     - Cập nhật cache và chỉ phát `StatusChanged` khi các cờ chính thay đổi so với lần kiểm tra trước (`HasMeaningfulChange`).
   - `public PrinterHealthStatus CheckUsbStatus(string printerName)`: cắt tiền tố `"usb:"`, gọi `RawPrinterHelper.GetPrinterStatusFlags`, giải mã bằng `DecodeWin32PrinterStatus`, cập nhật cache & phát `StatusChanged` khi đổi trạng thái.
   - `public List<PrinterHealthStatus> GetCachedStatuses() => _statuses.Values.OrderBy(s => s.Target).ToList();`

3. **`ApiServer.cs` (sửa):**
   - Khởi tạo `private readonly PrinterStatusService _printerStatusService = new();`
   - Expose `public event Action<PrinterHealthStatus>? PrinterStatusChanged;` nối từ `_printerStatusService.StatusChanged`.
   - Thêm endpoints:
     - `GET /api/printers/status?type=LAN&target=...`: validate `target` không rỗng; gọi `CheckLanStatusAsync` (nếu `LAN`) hoặc `CheckUsbStatus` (nếu `USB`), trả `200 OK PrinterHealthStatus`.
     - `GET /api/printers/statuses`: trả `200 OK { statuses = _printerStatusService.GetCachedStatuses() }`.

4. **`MainForm.cs` (sửa):**
   - Đăng ký `apiServer.PrinterStatusChanged += OnPrinterStatusChanged;`.
   - Thêm `private readonly ConcurrentDictionary<string, DateTime> _lastAlertUtc = new(StringComparer.OrdinalIgnoreCase);` (hoặc `Dictionary` kèm `lock`) để chống spam tối đa **1 Balloon Tip / 60 giây** cho cùng khóa `"{status.Target}|{status.Message}"`.
   - Khi `!status.IsOnline || status.IsPaperOut || status.IsCoverOpen || status.IsCutterError`, marshaling qua `BeginInvoke` gọi `trayIcon.ShowBalloonTip(5000, $"Cảnh báo máy in: {status.Target}", status.Message, ToolTipIcon.Warning)`.

**Kiểm tra sau Phase 2A:**
- Chạy `dotnet build LocalPrintBridge.csproj` — xác nhận **0 errors**.

---

### Phase 2B (Đã hoàn thành) — Circuit Breaker, Printer Failover (Auto-Reroute), Priority Queue & Dead-Letter Queue (DLQ)

**Danh sách file cần tạo mới / sửa (4 file):**
1. **Tạo mới:** `PrintResilienceModels.cs`
2. **Sửa:** `PrintQueueManager.cs`
3. **Sửa:** `ApiServer.cs`
4. **Sửa:** `CloudSocketClient.cs`

**Chi tiết logic thay đổi:**

1. **`PrintResilienceModels.cs` (mới):**
   - `public class PrinterCircuitState`: `string Target`, `string State` (`"Closed"`, `"Open"`, `"HalfOpen"`), `int ConsecutiveFailures`, `DateTimeOffset? OpenedUntil`, `string? LastError`, `DateTimeOffset? LastFailureAt`.
   - `public class FailedPrintJob`: `string Id` (Guid `"N"`), `string? OriginalJobId`, `string Type`, `string Target`, `List<string> AttemptedTargets`, `string Base64Data`, `string PrinterLanguage`, `int Priority`, `string ErrorMessage`, `DateTimeOffset FailedAt`, `int ReprintedCount`.
   - `public class DeadLetterQueueStore`:
     - Lưu bền vững vào `Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dlq.json")` theo mẫu atomic temp-swap (`dlq.json.tmp` → `File.Move(..., true)`) bên trong `lock (_lock)`.
     - Giới hạn `MaxJobs` (mặc định `100`, cập nhật qua `SetMaxJobs(int maxJobs)` — loại bản ghi cũ nhất khi vượt quá).
     - Các method: `Add(FailedPrintJob job)`, `List<FailedPrintJob> GetAll()` (sắp mới nhất lên đầu), `FailedPrintJob? GetById(string id)`, `bool IncrementReprint(string id)`, `bool Remove(string id)`, `void Clear()`, `int Count`.

2. **`PrintQueueManager.cs` (sửa):**
   - **Priority Queue:** thay `Channel<PrintRequest>` đơn bằng lớp nội bộ `PriorityPrinterQueue` chứa 3 `ConcurrentQueue<PrintRequest>` (`High` cho `Priority > 0`, `Normal` cho `Priority == 0`, `Low` cho `Priority < 0`) + `SemaphoreSlim _signal = new(0)`.
     - Method `Enqueue(PrintRequest req)` thêm vào queue tương ứng và gọi `_signal.Release()`.
     - Method `TryDequeue(out PrintRequest? req)` luôn rút theo thứ tự **`High` → `Normal` → `Low`**.
     - Method `WaitToReadAsync(CancellationToken ct)` chờ `_signal.WaitAsync(ct)`.
   - **Circuit Breaker:**
     - Đọc từ `appsettings.json` (`ReloadConfig()`):
       - `ResilienceConfig:FailureThreshold` (mặc định `3`, min `1`)
       - `ResilienceConfig:OpenDurationSeconds` (mặc định `30`, min `5`)
       - `ResilienceConfig:MaxDeadLetterJobs` (mặc định `100`, min `10`)
       - `ResilienceConfig:FallbackPrinters` (`Dictionary<string, List<string>>`)
     - Lưu `ConcurrentDictionary<string, PrinterCircuitState> _circuits` (bảo vệ mutation bằng `lock (_circuitLock)`).
     - Helper `bool IsCircuitOpen(string target, out bool isHalfOpenProbe)`: nếu `State == "Open"`:
       - Nếu `DateTimeOffset.Now < OpenedUntil` → trả `true` (đang ngắt mạch, bỏ qua gọi máy đó).
       - Ngược lại → chuyển `State = "HalfOpen"`, trả `false` và `isHalfOpenProbe = true` (cho 1 lệnh thử).
     - Helper `RecordSuccess(string target)` → reset `ConsecutiveFailures = 0, State = "Closed", OpenedUntil = null, LastError = null`.
     - Helper `RecordFailure(string target, string error)` → tăng `ConsecutiveFailures`; nếu `>= _failureThreshold` hoặc đang `HalfOpen` thì đặt `State = "Open", OpenedUntil = DateTimeOffset.Now.AddSeconds(_openDurationSeconds)`.
     - Expose `List<PrinterCircuitState> GetCircuitStates()` và `void ResetCircuit(string? target = null)`.
   - **Auto-Failover (Auto-Reroute):**
     - Hàm `List<(string Type, string Target)> BuildTargetCandidates(PrintRequest req)`:
       1. Đứng đầu luôn là `(req.Type, req.Target)`.
       2. Nối thêm các đích từ `req.FallbackTargets` và `_fallbackPrinters[req.Target]` (so sánh không phân biệt hoa thường, loại trùng và loại chính `req.Target`).
       3. Suy luận `Type` cho mỗi đích phụ: bắt đầu bằng `"usb:"` hoặc `"com:"` hoặc không chứa `.` và không bắt đầu bằng `"http"` → `"USB"`, ngược lại → `"LAN"`.
     - Trong worker, duyệt từng ứng viên `(candType, candTarget)`:
       - Nếu `IsCircuitOpen(candTarget, out _)` → bỏ qua ứng viên này và ghi chú vào `attemptedTargets` (`"{candTarget} (circuit open)"`).
       - Nếu `candTarget != req.Target` (đang failover) và `PrinterLanguage` là `"ESCPOS"` → ghép prefix ASCII `Encoding.ASCII.GetBytes($"[FAILOVER FROM {req.Target}]\n")` vào trước byte payload gốc (không ghép cho `TSPL` để tránh hỏng cú pháp tem nhãn).
       - Gửi lệnh qua `_printManager.PrintViaIpAsync` (nếu `LAN`) hoặc `_printManager.PrintViaDriver` (nếu `USB`).
       - Nếu thành công: `RecordSuccess(candTarget)`, emit ACK `print_job_success` với `{ printJobId = req.JobId, attemptCount = req.AttemptCount, actualTarget = candTarget, isFailover = !candTarget.Equals(req.Target, StringComparison.OrdinalIgnoreCase) }`, nghỉ `50ms` và kết thúc job.
       - Nếu lỗi: `RecordFailure(candTarget, ex.Message)` và thử ứng viên kế tiếp.
   - **Dead-Letter Queue (DLQ):**
     - Khi tất cả ứng viên đều thất bại (hoặc Base64 sai định dạng), lưu job vào `_dlqStore.Add(new FailedPrintJob { ... })`, ghi `QueueError`, emit `print_job_failed`.
     - Khi xả các job đang chờ phía sau của máy lỗi (chỉ xả những job không còn fallback nào đang đóng mạch), cũng lưu từng job bị hủy vào `_dlqStore` trước khi emit `print_job_failed` để nhân viên có thể **In lại** trên Dashboard.
     - Expose: `DeadLetterCount`, `GetFailedJobs()`, `DeleteFailedJob(string id)`, `ClearFailedJobs()`, và `Task<bool> ReprintDeadLetterAsync(string dlqId, string? overrideType = null, string? overrideTarget = null)` (lấy job từ DLQ, tăng `ReprintedCount`, đẩy lại vào hàng đợi với `JobId = null` hoặc `AttemptCount + 1` để vượt qua idempotency cache, ưu tiên `Priority = 1`).
   - Hỗ trợ `public void ReloadConfig()` đọc lại `ResilienceConfig` và cập nhật `_dlqStore.SetMaxJobs(...)`.
   - Hỗ trợ constructor tùy chọn `PrintQueueManager(string? cacheFilePath = null, string? dlqFilePath = null)` (mặc định dùng `cache.json`/`dlq.json` ở `BaseDirectory`) để Phase 3D có thể unit test bằng thư mục temp cô lập!

3. **`ApiServer.cs` (sửa):**
   - Mở rộng `PrintRequest`:
     ```csharp
     public int Priority { get; set; } = 0; // >0: High, 0: Normal, <0: Low
     public List<string>? FallbackTargets { get; set; }
     ```
   - Thêm DTO `ReprintRequest(string? Type, string? Target)`.
   - Thêm endpoints:
     - `GET /api/jobs/failed` → `{ jobs = _queueManager.GetFailedJobs(), count = _queueManager.DeadLetterCount }`.
     - `POST /api/jobs/failed/{id}/reprint` → nhận body tùy chọn `ReprintRequest?`; gọi `ReprintDeadLetterAsync`; trả `200 OK` hoặc `404 Not Found`.
     - `DELETE /api/jobs/failed/{id}` → xóa khỏi DLQ.
     - `GET /api/printers/circuits` → `{ circuits = _queueManager.GetCircuitStates() }`.
     - `POST /api/printers/circuits/reset` → query tùy chọn `string? target`; gọi `_queueManager.ResetCircuit(target)`.
   - Cập nhật `/api/health` bổ sung `deadLetterCount = _queueManager.DeadLetterCount` trong `queues`.
   - Trong `OnConfigReloaded()`, gọi thêm `_queueManager.ReloadConfig()`.

4. **`CloudSocketClient.cs` (sửa):**
   - Mở rộng `CloudPrintJob`:
     ```csharp
     public int priority { get; set; } = 0;
     public List<string>? fallbackTargets { get; set; }
     ```
   - Map `Priority = jobData.priority` và `FallbackTargets = jobData.fallbackTargets` khi tạo `PrintRequest`.

**Kiểm tra sau Phase 2B:**
- Chạy `dotnet build LocalPrintBridge.csproj` — xác nhận **0 errors**.

---

### Phase 2C (Đã hoàn thành) — Cập nhật Dashboard cho DLQ, Trạng thái máy in & Circuit Breaker + `.gitignore`

**Danh sách file cần sửa (2 file):**
1. **Sửa:** `DashboardHtml.cs`
2. **Sửa:** `.gitignore`

**Chi tiết logic thay đổi:**

1. **`DashboardHtml.cs`:**
   - Thêm thẻ **Trạng thái máy in & Circuit Breaker:**
     - Ô kiểm tra nhanh trạng thái cảm biến (`LAN`/`USB` + `Target`) gọi `GET /api/printers/status`, hiển thị badge rõ ràng (`Sẵn sàng`, `Hết giấy`, `Sắp hết giấy`, `Mở nắp`, `Lỗi dao cắt`, `Offline`).
     - Bảng danh sách Circuit Breaker từ `GET /api/printers/circuits` (State badge màu xanh/đỏ/vàng, số lỗi liên tiếp, lỗi cuối) + nút **Reset mạch** (`POST /api/printers/circuits/reset`).
   - Thêm thẻ **Hàng đợi Bill lỗi (DLQ):**
     - Nút **Tải lại** (`GET /api/jobs/failed`), hiển thị thời gian lỗi, máy in, lý do lỗi, số lần in lại.
     - Ô nhập máy in đích thay thế (tùy chọn) + nút **In lại** (`POST /api/jobs/failed/{id}/reprint`) và **Xóa** (`DELETE /api/jobs/failed/{id}`).
   - Cập nhật thẻ Tổng quan hiển thị thêm `Dead-Letter Queue: X`.

2. **`.gitignore`:**
   - Bổ sung các dòng:
     ```
     dlq.json
     dlq.json.tmp
     updates/
     *.bak
     ```

**Kiểm tra sau Phase 2C:**
- Chạy `dotnet build LocalPrintBridge.csproj` — xác nhận **0 errors**.

---

### Phase 3A (Đã hoàn thành) — Cloud Telemetry (`station_heartbeat`) & Remote Diagnostics/Commands

**Danh sách file cần sửa (3 file):**
1. **Sửa:** `LogHelper.cs`
2. **Sửa:** `CloudSocketClient.cs`
3. **Sửa:** `ApiServer.cs`

**Chi tiết logic thay đổi:**

1. **`LogHelper.cs` (sửa):**
   - Khai báo whitelist: `private static readonly string[] AllowedPrefixes = { "CloudLog", "QueueError", "ErrorLog", "PagerLog", "PagerErrorLog" };`
   - Thêm `public static string[] GetAllowedPrefixes() => AllowedPrefixes.ToArray();`
   - Thêm `public static bool IsAllowedPrefix(string? prefix)`: kiểm tra `!string.IsNullOrWhiteSpace(prefix)` và nằm trong `AllowedPrefixes` (không phân biệt hoa thường) — chặn tuyệt đối path traversal (`../appsettings`, `..\\`, v.v.).
   - Thêm `public static List<string> ReadRecentLines(string prefix, int maxLines = 100)`:
     - Nếu `!IsAllowedPrefix(prefix)` → trả `new List<string>()` (hoặc ném `ArgumentException` — **chọn ném `ArgumentException("Prefix log không hợp lệ.")`** để API trả `400 Bad Request` rõ ràng và dễ unit test).
     - Giới hạn `maxLines = Math.Clamp(maxLines, 1, 500)`.
     - Đọc file `Logs/{matchedCanonicalPrefix}_{DateTime.Now:yyyyMMdd}.txt` trong `lock (_logLock)` và trả tối đa `maxLines` dòng cuối.

2. **`CloudSocketClient.cs` (sửa):**
   - Thêm các dependency tùy chọn trong constructor để giữ tương thích:
     `PrinterStatusService? statusService = null`, `DeviceDiscoveryService? discoveryService = null`, `PrintManager? printManager = null`, `ConfigManager? configManager = null`, `int localPort = 1234`.
   - Thêm `private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;` và `private CancellationTokenSource? _telemetryCts;`.
   - Khi đọc token kết nối Cloud: ưu tiên `_configManager?.GetBranchToken()`, fallback về `IConfiguration` nếu `_configManager == null`.
   - Lưu `HeartbeatIntervalSeconds` đọc từ `CloudConfig:HeartbeatIntervalSeconds` (mặc định `60`; nếu `<= 0` thì tắt heartbeat).
   - Chạy vòng lặp `PeriodicTimer` trong `Task.Run(...)` (hủy sạch qua `_telemetryCts` khi `Stop()`): khi `IsConnected == true`, emit `station_heartbeat` với payload:
     ```csharp
     new {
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
     }
     ```
   - Đăng ký `_statusService.StatusChanged` (gỡ đăng ký khi `Stop()` để tránh memory leak!) → emit `printer_status_changed` kèm object `PrinterHealthStatus`.
   - Đăng ký 6 sự kiện điều khiển từ xa (tất cả đều trả kết quả qua `SendAck("remote_command_result", new { commandId, command, success, data, error })`):
     - `remote_test_print` (`{ commandId, type, target }`)
     - `remote_get_logs` (`{ commandId, prefix, lines }`)
     - `remote_discover_printers` (`{ commandId, port, timeoutMs }`)
     - `remote_get_dlq` (`{ commandId }`)
     - `remote_reprint_dlq` (`{ commandId, dlqId, overrideType, overrideTarget }`)
     - `remote_reload_config` (`{ commandId }`)
   - Thêm `public void Restart()` (gọi `Stop(); Start();`) an toàn với `lock (_lifecycleLock)`.

3. **`ApiServer.cs` (sửa):**
   - Truyền đủ dependencies (`_queueManager, _pagerManager, _printerStatusService, _discoveryService, _printManager, _configManager, CurrentPort`) khi khởi tạo `CloudSocketClient`.
   - Chuyển `GET /api/logs` sang gọi `LogHelper.ReadRecentLines(prefix, lines)` và bắt `ArgumentException` trả `400 Bad Request`.
   - Trong `OnConfigReloaded()`, gọi `_cloudClient?.Restart()`.

**Kiểm tra sau Phase 3A:**
- Chạy `dotnet build LocalPrintBridge.csproj` — xác nhận **0 errors**.

---

### Phase 3B (Đã hoàn thành) — Zero-Drop Auto-Update từ GitHub Releases (SHA256 + thuần `cmd.exe`)

**Danh sách file cần tạo mới / sửa (4 file):**
1. **Tạo mới:** `AutoUpdateService.cs`
2. **Sửa:** `PrintQueueManager.cs`
3. **Sửa:** `ApiServer.cs`
4. **Sửa:** `MainForm.cs`

**Chi tiết logic thay đổi:**

1. **`PrintQueueManager.cs` (sửa):**
   - Thêm `private int _pendingJobCount;`
   - Expose `public int PendingJobCount => Math.Max(0, Volatile.Read(ref _pendingJobCount));`
   - Tăng bằng `Interlocked.Increment(ref _pendingJobCount)` khi job được ghi thành công vào `PriorityPrinterQueue`.
   - Giảm bằng `Interlocked.Decrement(ref _pendingJobCount)` trong `finally` sau khi xử lý xong hoặc khi xả queue (chặn âm bằng helper `DecrementPending()`).

2. **`AutoUpdateService.cs` (mới):**
   - DTO: `public record UpdateCheckResult(bool UpdateAvailable, string CurrentVersion, string LatestVersion, string? ZipDownloadUrl, string? ChecksumsDownloadUrl, string? ReleaseUrl, string? Error);`
   - Đọc `UpdateConfig` từ `appsettings.json`: `Enabled` (mặc định `true`), `GitHubRepo` (mặc định `"b0yk0k4n3m/LocalPrintBridge"`), `CheckIntervalMinutes` (mặc định `360`, clamp `15..10080`), `AutoInstall` (mặc định `false`).
   - `public event Action<UpdateCheckResult>? UpdateAvailable;`
   - `public void Start(Func<int> getPendingJobs, Action requestAppShutdown)` — nếu `Enabled == true`, chạy nền `PeriodicTimer` kiểm tra định kỳ (trì hoãn 30s sau khi app khởi động).
   - `public void Stop()` — hủy `CancellationTokenSource` sạch sẽ.
   - `public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)`:
     - Gọi `GET https://api.github.com/repos/{_repo}/releases/latest` (dùng `HttpClient` tĩnh/dùng chung có `User-Agent: LocalPrintBridge`).
     - Parse JSON lấy `tag_name`, `html_url`, asset `LocalPrintBridge-win-x64.zip` và asset `SHA256SUMS.txt`.
     - So sánh `Version` (bỏ tiền tố `v` và hậu tố `-...` trước khi `Version.TryParse`).
   - `public async Task ApplyUpdateAsync(Func<int> getPendingJobs, Action requestAppShutdown, CancellationToken ct = default)`:
     - Gọi `CheckForUpdateAsync` xác nhận có `ZipDownloadUrl` và `ChecksumsDownloadUrl`.
     - Tạo thư mục `updates/` cạnh `BaseDirectory`; tải `.zip` và `SHA256SUMS.txt`.
     - Tính SHA256 bằng `SHA256.HashDataAsync`, đối chiếu case-insensitive với hash tương ứng của `LocalPrintBridge-win-x64.zip` trong `SHA256SUMS.txt`. **Không khớp → xóa file `.zip` và ném exception.**
     - Giải nén vào `updates/staging/` bằng `ZipFile.ExtractToDirectory(..., overwriteFiles: true)`.
     - **Bảo toàn cấu hình cửa hàng:** xóa `updates/staging/appsettings.json` nếu tồn tại.
     - **Zero-Drop Wait:** chờ `getPendingJobs() == 0` mỗi `500ms` (tối đa `30s`).
     - Sinh script `updates/apply_update.cmd` (thuần Batch `cmd.exe`, **tuyệt đối KHÔNG dùng PowerShell**):
       ```bat
       @echo off
       setlocal
       set "PID_TO_WAIT={currentPid}"
       set "APP_DIR={baseDir}"
       set "STAGING_DIR={stagingDir}"
       :wait_loop
       tasklist /FI "PID eq %PID_TO_WAIT%" 2>NUL | find "%PID_TO_WAIT%" >NUL
       if not errorlevel 1 (
           ping 127.0.0.1 -n 2 >NUL
           goto wait_loop
       )
       if exist "%APP_DIR%\LocalPrintBridge.exe" copy /Y "%APP_DIR%\LocalPrintBridge.exe" "%APP_DIR%\LocalPrintBridge.exe.bak" >NUL
       xcopy /E /Y /I "%STAGING_DIR%\*" "%APP_DIR%\" >NUL
       start "" "%APP_DIR%\LocalPrintBridge.exe"
       endlocal
       exit /b 0
       ```
     - Khởi chạy `cmd.exe /c "{cmdPath}"` (`CreateNoWindow = true, UseShellExecute = false`), sau đó gọi `requestAppShutdown()`.

3. **`ApiServer.cs` (sửa):**
   - Khởi tạo `_autoUpdateService = new AutoUpdateService();`
   - Expose `event Action<UpdateCheckResult>? UpdateAvailable` và `public Action? OnShutdownRequested { get; set; }`.
   - Khởi động `_autoUpdateService.Start(() => _queueManager.PendingJobCount, () => OnShutdownRequested?.Invoke())` và dừng trong `Stop()`.
   - Thêm endpoints:
     - `GET /api/update/check` → gọi `CheckForUpdateAsync`.
     - `POST /api/update/apply` → gọi `ApplyUpdateAsync` (trả `200 OK { status = "Applying", message = "..." }` trước hoặc sau khi bắt đầu task cập nhật).
   - Expose `public Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)` và `public Task ApplyUpdateAsync(CancellationToken ct = default)` cho `MainForm`.

4. **`MainForm.cs` (sửa):**
   - Gắn `apiServer.OnShutdownRequested = () => { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(() => OnExit(null, EventArgs.Empty))); };`
   - Đăng ký `apiServer.UpdateAvailable` → hiện Balloon Tip thông báo có phiên bản mới.
   - Thêm menu `"Kiểm tra cập nhật"` gọi `CheckForUpdateAsync`, hiển thị `MessageBox` hỏi người dùng có muốn cập nhật ngay không (`Yes` → gọi `ApplyUpdateAsync`).

**Kiểm tra sau Phase 3B:**
- Chạy `dotnet build LocalPrintBridge.csproj` — xác nhận **0 errors**.

---

### Phase 3C (Đã hoàn thành) — Bảo mật nâng cao (`X-Bridge-Key` & mã hóa `BranchToken` bằng Windows DPAPI)

**Danh sách file cần tạo mới / sửa (4 file):**
1. **Tạo mới:** `SecurityHelper.cs`
2. **Sửa:** `LocalPrintBridge.csproj`
3. **Sửa:** `ConfigManager.cs`
4. **Sửa:** `ApiServer.cs`

**Chi tiết logic thay đổi:**

1. **`LocalPrintBridge.csproj` (sửa):**
   - Thêm package: `<PackageReference Include="System.Security.Cryptography.ProtectedData" Version="8.0.0" />`
   - Nâng phiên bản assembly:
     - `<Version>3.0.0</Version>`
     - `<FileVersion>3.0.0.0</FileVersion>`
     - `<InformationalVersion>3.0.0-smart</InformationalVersion>`

2. **`SecurityHelper.cs` (mới):**
   - `private const string DpapiPrefix = "dpapi:";`
   - `public static string ProtectSecret(string plainText)`:
     - Nếu rỗng → trả `string.Empty`.
     - Nếu đã bắt đầu bằng `"dpapi:"` → trả nguyên chuỗi (tránh mã hóa 2 lần).
     - Dùng `ProtectedData.Protect(Encoding.UTF8.GetBytes(plainText), null, DataProtectionScope.CurrentUser)` → trả `"dpapi:" + Convert.ToBase64String(encrypted)`.
   - `public static string UnprotectSecret(string? storedValue)`:
     - Nếu null/rỗng → trả `string.Empty`.
     - Nếu không bắt đầu bằng `"dpapi:"` → trả nguyên `storedValue` (tương thích ngược 100% với plaintext cũ).
     - Giải mã Base64 + `ProtectedData.Unprotect(..., null, DataProtectionScope.CurrentUser)` → trả chuỗi UTF-8. Nếu lỗi `CryptographicException` (ví dụ copy file từ user Windows khác) → ghi `CloudLog` và trả `string.Empty`.
   - `public static bool VerifyApiKey(string? providedKey, string? expectedKey)`:
     - Nếu `string.IsNullOrEmpty(expectedKey)` → trả `true` (chưa bật khóa).
     - Nếu `string.IsNullOrEmpty(providedKey)` → trả `false`.
     - So sánh hằng thời gian bằng `CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(providedKey), Encoding.UTF8.GetBytes(expectedKey))`.

3. **`ConfigManager.cs` (sửa):**
   - Trong `UpdateConfig(JsonObject incoming)`: nếu có `CloudConfig:BranchToken` mới (khác rỗng và không toàn `*`) và `SecurityConfig:EncryptBranchToken` (mặc định `true` khi lưu qua Dashboard) là `true` → gọi `SecurityHelper.ProtectSecret(newToken)` trước khi ghi xuống `appsettings.json`.
   - Đổi `public string GetBranchToken()` (đã có từ Phase 1C) để đọc `CloudConfig:BranchToken` từ file và trả qua `SecurityHelper.UnprotectSecret(...)` (nhờ vậy `CloudSocketClient` ở Phase 3A tự động nhận token giải mã mà Phase 3C chỉ chạm đúng 4 file).
   - Thêm `public string GetLocalApiKey()`: đọc `SecurityConfig:LocalApiKey` từ file (hỗ trợ giải mã nếu có prefix `dpapi:`).

4. **`ApiServer.cs` (sửa):**
   - Thêm middleware xác thực `X-Bridge-Key` ngay sau `_app.UseCors("AllowAll");`:
     ```csharp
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
     ```
   - Nhờ `ConfigManager.GetBranchToken()` đã gọi `SecurityHelper.UnprotectSecret(...)`, `CloudSocketClient` tự động nhận token đã giải mã khi kết nối hoặc khi hot-reload cấu hình.

**Kiểm tra sau Phase 3C:**
- Chạy `dotnet build LocalPrintBridge.csproj` — xác nhận **0 errors**.

---

### Phase 3D (Đã hoàn thành) — Cấu hình mẫu đầy đủ & Bộ Unit Tests (`xUnit`)

**Danh sách file cần tạo mới / sửa (4 file):**
1. **Sửa:** `appsettings.example.json`
2. **Sửa:** `LocalPrintBridge.sln`
3. **Tạo mới:** `tests/LocalPrintBridge.Tests/LocalPrintBridge.Tests.csproj`
4. **Tạo mới:** `tests/LocalPrintBridge.Tests/PrintBridgeCoreTests.cs`

**Chi tiết logic thay đổi:**

1. **`appsettings.example.json` (sửa):**
   - Bổ sung đầy đủ các section với giá trị mặc định an toàn (tuyệt đối không chứa token/key thật):
     ```json
     {
       "ServerConfig": {
         "Port": 1234,
         "AllowedOrigins": []
       },
       "CloudConfig": {
         "CloudWsUrl": "ws://localhost:3000/dashboard",
         "BranchToken": "YOUR_BRANCH_TOKEN_HERE",
         "HeartbeatIntervalSeconds": 60
       },
       "PrinterConfig": {
         "ConnectTimeoutMs": 3000,
         "SendTimeoutMs": 5000,
         "ReceiveTimeoutMs": 5000,
         "MaxRetries": 3,
         "WarmupDelayMs": 150
       },
       "PagerConfig": {
         "PreferredHardwareId": "",
         "MinIntervalMs": 250
       },
       "ResilienceConfig": {
         "FailureThreshold": 3,
         "OpenDurationSeconds": 30,
         "MaxDeadLetterJobs": 100,
         "FallbackPrinters": {}
       },
       "UpdateConfig": {
         "Enabled": true,
         "GitHubRepo": "b0yk0k4n3m/LocalPrintBridge",
         "CheckIntervalMinutes": 360,
         "AutoInstall": false
       },
       "SecurityConfig": {
         "EncryptBranchToken": true,
         "LocalApiKey": ""
       },
       "LoggingConfig": {
         "RetentionDays": 14
       }
     }
     ```

2. **`tests/LocalPrintBridge.Tests/LocalPrintBridge.Tests.csproj` (mới):**
   - Target `net8.0-windows`, `IsPackable=false`, `Nullable=enable`, `ImplicitUsings=enable`.
   - Packages: `Microsoft.NET.Test.Sdk` (`17.11.1`), `xunit` (`2.9.2`), `xunit.runner.visualstudio` (`2.8.2`).
   - `<ProjectReference Include="..\..\LocalPrintBridge.csproj" />`

3. **`tests/LocalPrintBridge.Tests/PrintBridgeCoreTests.cs` (mới):**
   - Viết đầy đủ unit tests (không phụ thuộc máy in/COM thật, dùng thư mục temp cho file cache/dlq):
     1. **`SecurityHelper`:** DPAPI encrypt/decrypt roundtrip; tương thích ngược plaintext; double-protect không mã hóa 2 lần; `VerifyApiKey` (trống, đúng, sai).
     2. **`PrinterStatusService`:** `TryDecodeEscPosStatus` với frame Online, Cover Open, Paper Near-End, Paper Out, Cutter Error và frame byte sai; `DecodeWin32PrinterStatus` với các cờ `PAUSED`, `PAPER_OUT`, `DOOR_OPEN`, `OFFLINE`, và `!opened`.
     3. **`DeviceDiscoveryService`:** `IsLikelyPagerHardware` nhận diện `CH340`, `CP2102`, `FTDI`, `PL2303` và loại trừ thiết bị lạ; `ResolveComPortFromList` ưu tiên explicit port → `preferredHardwareId` → `IsLikelyPager` → `ports[0]`.
     4. **`DeadLetterQueueStore` & `PrintQueueManager`:** giới hạn `MaxJobs`, `Add`/`GetById`/`IncrementReprint`/`Remove`, `ResetCircuit`, kiểm tra lưu file atomic trong temp dir.
     5. **`LogHelper`:** `IsAllowedPrefix` chấp nhận prefix hợp lệ và chặn `"../appsettings"`, `"..\\CloudLog"`; `ReadRecentLines` ném `ArgumentException` khi truyền prefix không hợp lệ.

4. **`LocalPrintBridge.sln` (sửa):**
   - Đăng ký project `tests\LocalPrintBridge.Tests\LocalPrintBridge.Tests.csproj` vào solution (qua `dotnet sln add` hoặc chỉnh `.sln` chuẩn GUID).

**Kiểm tra sau Phase 3D:**
- `dotnet build LocalPrintBridge.sln`
- `dotnet test LocalPrintBridge.sln`
- `dotnet publish LocalPrintBridge.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`

---

### Phase 3E (Đã hoàn thành) — Sửa lỗi cảm biến `DLE EOT` Offline & Hot-Reload `PrintManager`

**Danh sách file cần sửa (4 file):**
1. **Sửa:** `PrinterStatusService.cs`
2. **Sửa:** `PrintManager.cs`
3. **Sửa:** `PrintQueueManager.cs`
4. **Sửa:** `ApiServer.cs`

**Chi tiết logic thay đổi:**

1. **`PrinterStatusService.cs`:**
   - Trong `CheckLanStatusAsync`, ở nhánh `else` sau khi `TryDecodeEscPosStatus(...)` trả về `true`, **xóa dòng `status.IsOnline = true;`** để giữ nguyên trạng thái Offline (`IsOnline = false`) do `DLE EOT 1` (Bit 3 = `0x08`) giải mã.
2. **`PrintManager.cs`:**
   - Bỏ từ khóa `readonly` trên 5 field `_connectTimeoutMs`, `_sendTimeoutMs`, `_receiveTimeoutMs`, `_maxRetries`, `_warmupDelayMs`.
   - Bổ sung `public void ReloadConfig()` đọc lại section `PrinterConfig` từ `appsettings.json` (`optional: true, reloadOnChange: false`), bọc `try/catch` giữ giá trị mặc định/hiện tại nếu lỗi.
   - Gọi `ReloadConfig();` trong constructor `PrintManager()`.
3. **`PrintQueueManager.cs`:**
   - Trong `ReloadConfig()`, gọi thêm `_printManager.ReloadConfig();`.
4. **`ApiServer.cs`:**
   - Trong `OnConfigReloaded()`, gọi thêm `_printManager.ReloadConfig();` và xóa bình luận cũ về `PrintManager`.
   - Cập nhật chuỗi fallback version `"2.1.0"` → `"3.0.0-smart"`.

**Kiểm tra sau Phase 3E:**
- `dotnet build LocalPrintBridge.sln` — xác nhận **0 errors, 0 warnings**.

---

### Phase 3F (Đã hoàn thành) — Đồng bộ phiên bản, DPAPI fallback, `.gitignore` & Regression Unit Tests

**Danh sách file cần sửa (4 file):**
1. **Sửa:** `CloudSocketClient.cs`
2. **Sửa:** `MainForm.cs`
3. **Sửa:** `.gitignore`
4. **Sửa:** `tests/LocalPrintBridge.Tests/PrintBridgeCoreTests.cs`

**Chi tiết logic thay đổi:**

1. **`CloudSocketClient.cs`:**
   - Bọc `SecurityHelper.UnprotectSecret(...)` cho nhánh fallback `config.GetValue<string>("CloudConfig:BranchToken")` khi `_configManager == null`.
   - Cập nhật chuỗi fallback version `"2.1.0"` → `"3.0.0-smart"` trong `BuildHeartbeatPayload()`.
2. **`MainForm.cs`:**
   - Cập nhật `trayIcon.Text = "WebPOS Print Bridge v3.0"`.
3. **`.gitignore`:**
   - Bổ sung `.commandcode/` ở cuối nhóm `# AI agent logs`.
4. **`tests/LocalPrintBridge.Tests/PrintBridgeCoreTests.cs`:**
   - Bổ sung regression unit test cho `PrinterStatusService.CheckLanStatusAsync`: dùng `TcpListener` trên `IPAddress.Loopback` cổng `0` (ngẫu nhiên) giả lập máy in trả `0x1A` cho `DLE EOT 1` (Bit 3 = Offline) và `0x12` cho các lệnh `2..4` → khẳng định `status.IsOnline == false`, `status.SensorSupported == true`, và `status.Message` chứa `"Offline"`.
   - Bổ sung test `PrintManager.ReloadConfig()` thực thi an toàn không ném ngoại lệ.

**Kiểm tra sau Phase 3F:**
- `dotnet build LocalPrintBridge.sln`
- `dotnet test LocalPrintBridge.sln --no-build`
- `dotnet publish LocalPrintBridge.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`

---

## 5. Lệnh build / test / kiểm tra cần chạy

- **Sau mỗi Phase `1A` → `3C`:**
  ```bat
  dotnet build LocalPrintBridge.csproj
  ```
- **Sau Phase `3D` (nghiệm thu cuối):**
  ```bat
  dotnet build LocalPrintBridge.sln
  dotnet test LocalPrintBridge.sln
  dotnet publish LocalPrintBridge.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
  ```
