# LocalPrintBridge (WebPOS Print Bridge v3.0)

![.NET 8](https://img.shields.io/badge/.NET-8.0--windows-512BD4?logo=dotnet&logoColor=white)
![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white)
![Version](https://img.shields.io/badge/Version-3.0.0--smart-16a34a)
![Tests](https://img.shields.io/badge/Unit%20Tests-49%20passed-16a34a)

**LocalPrintBridge** là ứng dụng Windows chạy ngầm (System Tray) xây dựng trên **.NET 8 (WinForms + ASP.NET Core Minimal API)**, đóng vai trò cầu nối thông minh giữa hệ thống **MiniERP / WebPOS** với toàn bộ thiết bị ngoại vi tại cửa hàng:

- Máy in hóa đơn / tem nhãn qua **USB (Windows Driver RAW + đọc cờ Spooler)** và **LAN/Wi-Fi (TCP/IP port 9100 + cảm biến `ESC/POS DLE EOT`)** với định dạng **ESC/POS** & **TSPL**.
- Trạm in tự động chịu lỗi từ đám mây (**Autonomous Cloud Print Station**) qua **Socket.IO**, kèm telemetry `station_heartbeat` và 6 lệnh chẩn đoán từ xa.
- Bộ gọi **thẻ rung (Pager)** qua cổng **Serial (COM Port)** — hỗ trợ cả Local HTTP lẫn Cloud Socket.IO, nhận diện chip USB-Serial thông minh và điều tiết sóng RF.
- **Mini Local Web Dashboard** nhúng trực tiếp tại `http://127.0.0.1:1234/` (offline, không CDN).

---

## Tải bản phát hành (Download)

- **Tải trực tiếp bản mới nhất (Windows x64):** [LocalPrintBridge-win-x64.zip](https://github.com/b0yk0k4n3m/LocalPrintBridge/releases/latest/download/LocalPrintBridge-win-x64.zip)
- **Trang danh sách Releases:** https://github.com/b0yk0k4n3m/LocalPrintBridge/releases/latest

Gói `.zip` được build tự động bằng GitHub Actions, gồm `LocalPrintBridge.exe` (self-contained single-file, không cần cài sẵn .NET Runtime), `appsettings.json` (mẫu), `readme.md` và mã kiểm tra `SHA256SUMS.txt`.

---

## Tính năng chính (`v3.0.0-smart`)

### Điều phối in thông minh & Chịu lỗi
- **Priority Queue theo từng máy in (`PrintQueueManager`):** 3 mức ưu tiên (`High > Normal > Low`), in tuần tự trong 1 máy (nghỉ `50ms` giữa 2 bill) và song song giữa nhiều máy.
- **Chống in trùng (Idempotency):** theo cặp `(JobId, AttemptCount)`, lưu nguyên tử ra `cache.json` (`cache.json.tmp` → `File.Move`).
- **Circuit Breaker & Auto-Failover:** tự mở mạch khi lỗi liên tiếp đạt `FailureThreshold`, chuyển bill sang máy dự phòng (`FallbackTargets` / `ResilienceConfig:FallbackPrinters`), ghép thêm dòng `[FAILOVER FROM ...]` cho bill `ESCPOS` và gửi ACK kèm `actualTarget`, `isFailover`.
- **Dead-Letter Queue (`dlq.json`) & Reprint tại chỗ:** lưu lại bill lỗi bền vững để nhân viên xem, xóa hoặc in lại (đổi máy đích tùy ý) ngay trên Web Dashboard hoặc từ Cloud.

### Nhận biết phần cứng thời gian thực
- **Đọc cảm biến máy in thực tế (`PrinterStatusService`):** gửi `ESC/POS DLE EOT 1..4` cho máy LAN (phát hiện Offline, Mở nắp, Hết giấy, Sắp hết giấy, Lỗi dao cắt) và gọi Win32 `GetPrinterW` Level 6 (`PRINTER_INFO_6`) cho máy USB. Cảnh báo ngay qua Balloon Tip System Tray (throttle 60s) và đẩy `printer_status_changed` lên Cloud.
- **Auto-Discovery LAN (`GET /api/printers/discover`):** quét song song subnet IPv4 nội bộ cổng `9100` (`SemaphoreSlim(64)`).
- **Smart COM Fingerprinting & RF Pacing (`DeviceDiscoveryService` + `PagerManager`):** đọc Registry PnP nhận diện chip USB-Serial (`CH340`, `CH341`, `CP210`, `FTDI`, `PL2303`...), ghim theo `PreferredHardwareId` và điều tiết khoảng cách tối thiểu (`MinIntervalMs`) giữa 2 lệnh rung liên tiếp.

### Quản trị trực quan, Vận hành từ xa & Bảo mật
- **Mini Local Web Dashboard (`GET /`):** nhúng trực tiếp trong `.exe`, xem trạng thái tổng quan, quét máy in LAN, in thử, rung thử, kiểm tra cảm biến, quản lý Circuit Breaker, in lại DLQ, xem log gần nhất và sửa cấu hình nóng (`PUT /api/config`).
- **Cloud Telemetry & Remote Diagnostics:** gửi `station_heartbeat` định kỳ và hỗ trợ 6 lệnh từ xa (`remote_test_print`, `remote_get_logs`, `remote_discover_printers`, `remote_get_dlq`, `remote_reprint_dlq`, `remote_reload_config`).
- **Zero-Drop Auto-Update (`AutoUpdateService`):** kiểm tra GitHub Releases, xác thực `SHA256SUMS.txt`, bảo toàn tuyệt đối `appsettings.json`, đợi `PendingJobCount == 0` rồi mới thay `.exe` bằng batch script thuần `cmd.exe` (không dùng PowerShell).
- **Bảo mật nâng cao (`SecurityHelper`):** hỗ trợ CORS `AllowedOrigins`, xác thực `X-Bridge-Key` hằng thời gian (`FixedTimeEquals`) tùy chọn cho Local API, mã hóa `BranchToken` bằng **Windows DPAPI** (`dpapi:`, tương thích ngược plaintext cũ), che bí mật trên API/log và whitelist prefix log chống path traversal.

---

## Cấu trúc dự án

| File / Thư mục | Vai trò |
| :--- | :--- |
| `Program.cs` | Điểm vào ứng dụng, đặt CWD, kiểm tra `Mutex` chống chạy trùng và mở `MainForm`. |
| `MainForm.cs` | System Tray ẩn, double-click mở Dashboard, Balloon Tip cảnh báo, menu kiểm tra cập nhật & thoát sạch. |
| `ApiServer.cs` | Kestrel Minimal API (`http://127.0.0.1:{Port}`), CORS, middleware `X-Bridge-Key`, 20 route REST + Dashboard. |
| `DashboardHtml.cs` | Mini Local Web Dashboard HTML/CSS/JS thuần nhúng trực tiếp (offline, không CDN). |
| `CloudSocketClient.cs` | Kết nối Socket.IO (`print_job`, `pager_ring`, `print_station_rejected`, 6 lệnh `remote_*`), gửi ACK & heartbeat. |
| `ConfigManager.cs` | Đọc/ghi nguyên tử `appsettings.json`, che bí mật, mã hóa/giải mã DPAPI và phát hot-reload. |
| `SecurityHelper.cs` | Windows DPAPI (`dpapi:` prefix) & so sánh `X-Bridge-Key` hằng thời gian. |
| `PrintQueueManager.cs` | `PriorityPrinterQueue`, idempotency `cache.json`, Circuit Breaker, Auto-Failover, DLQ & `PendingJobCount`. |
| `PrintResilienceModels.cs` | `PrinterCircuitState`, `FailedPrintJob`, `DeadLetterQueueStore` (`dlq.json`). |
| `PrintManager.cs` | Liệt kê máy in Windows, in LAN bất đồng bộ (`PrintViaIpAsync`, Wake Prefix, Retry), điều hướng in USB. |
| `RawPrinterHelper.cs` | P/Invoke Unicode `winspool.Drv` gửi byte `RAW` và đọc `GetPrinterW` Level 6 (`PRINTER_INFO_6`). |
| `PrinterStatusService.cs` | Giải mã cảm biến `ESC/POS DLE EOT 1..4` (LAN) & Win32 status flags (USB). |
| `DeviceDiscoveryService.cs` | Quét máy in LAN subnet private, đọc Registry PnP nhận diện chip USB-Serial & resolve cổng COM. |
| `PagerManager.cs` | Cache `SerialPort` thread-safe (đủ 4 tham số) & điều tiết sóng RF (`MinIntervalMs`). |
| `AutoUpdateService.cs` | Kiểm tra GitHub Releases, xác thực SHA256, Zero-Drop Wait & script cập nhật thuần `cmd.exe`. |
| `LogHelper.cs` | Ghi log thread-safe, tự dọn log theo `RetentionDays`, whitelist prefix chống path traversal. |
| `appsettings.example.json` | Mẫu cấu hình đầy đủ 8 section (copy thành `appsettings.json` khi triển khai). |
| `tests/LocalPrintBridge.Tests/` | Bộ 49 unit tests `xUnit` kiểm thử bảo mật, cảm biến, hot-reload, discovery, DLQ, queue & log. |

---

## Hướng dẫn cài đặt & sử dụng (Cho cửa hàng / Thu ngân)

1. Giải nén gói phát hành vào thư mục cố định (ví dụ `C:\LocalPrintBridge`).
2. Chạy `LocalPrintBridge.exe`. Ứng dụng chạy ngầm dưới **khay hệ thống (System Tray)**.
3. **Nhấp đúp** vào biểu tượng System Tray (hoặc chuột phải → **Mở Bảng điều khiển (Web Dashboard)**) để mở `http://127.0.0.1:1234/`.
4. Các mục trên menu chuột phải System Tray:
   - **Trạng thái: Đang chạy (Port 1234)** & **Cloud: ...**
   - **Mở Bảng điều khiển (Web Dashboard)**
   - **Khởi động cùng Windows** (mặc định tự bật ở lần chạy đầu tiên)
   - **Mở file appsettings.json (Notepad)**
   - **Kiểm tra cập nhật**
   - **Thoát phần mềm** (dừng sạch Queue, Cloud, COM và HTTP server)

---

## Cấu hình `appsettings.json`

Sao chép từ `appsettings.example.json` và điều chỉnh theo môi trường thực tế (không commit `appsettings.json` chứa secret thật lên Git):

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

| Khóa cấu hình | Mặc định | Mô tả |
| :--- | :---: | :--- |
| `ServerConfig:Port` | `1234` | Cổng HTTP local (`1024..65535`). Đổi cổng cần khởi động lại ứng dụng. |
| `ServerConfig:AllowedOrigins` | `[]` | Danh sách origin CORS cho phép; trống sẽ giữ `AllowAll`. |
| `CloudConfig:CloudWsUrl` | — | URL Socket.IO của Backend (`ws://` / `wss://`). Trống sẽ tắt Cloud. |
| `CloudConfig:BranchToken` | — | Token chi nhánh (tự mã hóa `dpapi:` khi lưu qua Dashboard). |
| `CloudConfig:HeartbeatIntervalSeconds` | `60` | Chu kỳ gửi `station_heartbeat` (giây). Đặt `<= 0` để tắt. |
| `PrinterConfig:ConnectTimeoutMs` | `3000` | Timeout mở TCP tới máy in LAN (ms). |
| `PrinterConfig:SendTimeoutMs` | `5000` | Timeout gửi dữ liệu TCP (ms). |
| `PrinterConfig:ReceiveTimeoutMs` | `5000` | Timeout nhận phản hồi TCP (ms). |
| `PrinterConfig:MaxRetries` | `3` | Số lần retry tối đa khi lỗi TCP tạm thời. |
| `PrinterConfig:WarmupDelayMs` | `150` | Thời gian chờ sau Wake Prefix (ms). |
| `PagerConfig:PreferredHardwareId` | `""` | Ghim cổng COM thẻ rung theo Hardware ID. |
| `PagerConfig:MinIntervalMs` | `250` | Khoảng nghỉ tối thiểu giữa 2 lệnh RF (`0..2000` ms). |
| `ResilienceConfig:FailureThreshold` | `3` | Số lỗi liên tiếp để mở Circuit Breaker. |
| `ResilienceConfig:OpenDurationSeconds` | `30` | Thời gian giữ mạch `Open` trước khi thử `HalfOpen`. |
| `ResilienceConfig:MaxDeadLetterJobs` | `100` | Số bill lỗi tối đa lưu trong `dlq.json`. |
| `ResilienceConfig:FallbackPrinters` | `{}` | Map máy in chính → mảng máy dự phòng (vd: `{ "192.168.1.50:9100": ["192.168.1.51:9100"] }`). |
| `UpdateConfig:Enabled` | `true` | Bật/tắt tự kiểm tra cập nhật nền. |
| `UpdateConfig:GitHubRepo` | `b0yk0k4n3m/LocalPrintBridge` | Repo nguồn trên GitHub Releases. |
| `UpdateConfig:CheckIntervalMinutes` | `360` | Chu kỳ kiểm tra cập nhật (`15..10080` phút). |
| `UpdateConfig:AutoInstall` | `false` | Tự tải và áp dụng ngay khi có bản mới. |
| `SecurityConfig:EncryptBranchToken` | `true` | Tự mã hóa DPAPI khi lưu `BranchToken` mới. |
| `SecurityConfig:LocalApiKey` | `""` | Khóa bảo vệ Local API qua header `X-Bridge-Key` (bỏ trống để tắt). |
| `LoggingConfig:RetentionDays` | `14` | Số ngày lưu giữ file log trong `Logs/`. |

---

## Tài liệu Local HTTP API

Base URL mặc định: `http://127.0.0.1:1234`  
Nếu cấu hình `SecurityConfig:LocalApiKey`, mọi request `/api/*` (trừ `GET /api/health` và `OPTIONS`) cần gửi kèm header `X-Bridge-Key: <key>`.

| Method | Endpoint | Mô tả ngắn |
| :---: | :--- | :--- |
| `GET` | `/` | Mini Local Web Dashboard (`text/html`). |
| `GET` | `/api/health` | Sức khỏe hệ thống (`version`, `port`, `cloud`, `queues.activePrinters/cachedJobs/deadLetterCount`). |
| `GET` | `/api/printers` | Danh sách máy in đã cài trên Windows. |
| `GET` | `/api/printers/discover` | Quét máy in LAN (`?port=9100&timeoutMs=300`). |
| `GET` | `/api/printers/status` | Kiểm tra cảm biến thực tế (`?type=LAN\|USB&target=...`). |
| `GET` | `/api/printers/statuses` | Toàn bộ trạng thái máy in đã cache. |
| `POST` | `/api/printers/test` | Gửi bill test ESC/POS (`{ "type": "LAN", "target": "..." }`). |
| `GET` | `/api/printers/circuits` | Trạng thái Circuit Breaker từng máy in. |
| `POST` | `/api/printers/circuits/reset` | Reset Circuit Breaker (`?target=...` hoặc toàn bộ). |
| `POST` | `/api/print` | Đưa lệnh in vào hàng đợi (hỗ trợ thêm `Priority`, `FallbackTargets`). |
| `GET` | `/api/jobs/failed` | Danh sách bill lỗi trong DLQ (`{ jobs, count }`). |
| `POST` | `/api/jobs/failed/{id}/reprint` | In lại bill lỗi từ DLQ (body tùy chọn `{ "type": "...", "target": "..." }`). |
| `DELETE` | `/api/jobs/failed/{id}` | Xóa bill lỗi khỏi DLQ. |
| `GET` | `/api/serial-ports` | Danh sách cổng COM (`ports` + `details` gồm `friendlyName`, `hardwareId`, `isLikelyPager`). |
| `POST` | `/api/pager/ring` | Gửi lệnh rung thẻ qua hàng đợi RF pacing (trả thêm `comPort` thực tế). |
| `GET` | `/api/config` | Đọc cấu hình đã che bí mật (`hasBranchToken`, `hasLocalApiKey`). |
| `PUT` | `/api/config` | Validate, lưu nguyên tử & áp dụng nóng (`{ saved, requiresRestart }`). |
| `GET` | `/api/logs` | Đọc log ngày hôm nay (`?prefix=CloudLog&lines=100`, whitelist 5 prefix). |
| `GET` | `/api/update/check` | Kiểm tra bản cập nhật mới từ GitHub Releases. |
| `POST` | `/api/update/apply` | Tải, xác thực SHA256 và áp dụng bản cập nhật (zero-drop). |

### Ví dụ `POST /api/print` (có ưu tiên & failover)

```json
{
  "JobId": "job-001",
  "Type": "LAN",
  "Target": "192.168.1.150:9100",
  "Base64Data": "G0Bce0EBMQA=",
  "PrinterLanguage": "ESCPOS",
  "AttemptCount": 1,
  "Priority": 1,
  "FallbackTargets": ["192.168.1.151:9100", "usb:Xprinter XP-N160I"]
}
```

- `Priority`: `> 0` (High), `0` (Normal), `< 0` (Low).
- `FallbackTargets`: tùy chọn; được gộp với `ResilienceConfig:FallbackPrinters[Target]`.

---

## Giao thức Cloud Print Station (Socket.IO)

- **Kết nối:** tự chuyển `ws://` → `http://`, `wss://` → `https://`; xác thực `Auth: { token: "<BranchToken>" }`; `Reconnection = true`.
- **Quy ước `printerKey`:** `usb:TEN_MAY_IN` / `com:...` → `USB`; `IP:PORT` hoặc `IP` → `LAN` (mặc định `9100`).

### Sự kiện nhận từ Backend
- `print_job`: batch lệnh in (hỗ trợ thêm `priority`, `fallbackTargets`).
- `pager_ring`: lệnh gọi thẻ rung (hỗ trợ `{ data: [...] }` hoặc object đơn; nhận `base64Command` hoặc `command`).
- `print_station_rejected`: cảnh báo trùng trạm in trong cùng chi nhánh.
- **Lệnh chẩn đoán / điều khiển từ xa:** `remote_test_print`, `remote_get_logs`, `remote_discover_printers`, `remote_get_dlq`, `remote_reprint_dlq`, `remote_reload_config`.

### Sự kiện gửi ngược về Backend
- `print_job_received`, `print_job_started`, `print_job_success` (kèm `actualTarget`, `isFailover`), `print_job_failed`.
- `pager_ring_success` (`{ requestId, pagerId, comPort }`), `pager_ring_failed` (`{ requestId, pagerId, errorMessage }`).
- `station_heartbeat` (định kỳ theo `HeartbeatIntervalSeconds`).
- `printer_status_changed` (`PrinterHealthStatus` khi đổi trạng thái cảm biến).
- `remote_command_result` (`{ commandId, command, success, data, error }`).

---

## Hướng dẫn Build, Test & Publish (Cho Lập trình viên)

### Yêu cầu môi trường
- Windows 10/11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`net8.0-windows`)

### Build & chạy unit tests

```bat
copy appsettings.example.json appsettings.json
dotnet build LocalPrintBridge.sln
dotnet test LocalPrintBridge.sln
```

### Đóng gói bản độc lập (Self-Contained Single-File)

```bat
dotnet publish LocalPrintBridge.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

### Phát hành tự động qua GitHub Releases

```bat
git tag -a v3.0.0 -m "Release v3.0.0"
git push origin v3.0.0
```

---

## Ghi log & Dữ liệu cục bộ

| File / Thư mục | Nội dung |
| :--- | :--- |
| `Logs/CloudLog_yyyyMMdd.txt` | Kết nối Cloud, `print_job`, `pager_ring`, telemetry, lỗi giải mã DPAPI & remote command. |
| `Logs/ErrorLog_yyyyMMdd.txt` | Lỗi API `/api/print`, in thử, kiểm tra trạng thái, auto-update. |
| `Logs/QueueError_yyyyMMdd.txt` | Lỗi gửi lệnh in tới máy LAN/USB và lỗi Base64. |
| `Logs/PagerLog_yyyyMMdd.txt` | Lịch sử byte hex gửi ra cổng COM thẻ rung. |
| `Logs/PagerErrorLog_yyyyMMdd.txt` | Lỗi gọi thẻ rung qua cổng COM. |
| `cache.json` | Cache chống in trùng `(JobId, AttemptCount)`. |
| `dlq.json` | Hàng đợi bill lỗi Dead-Letter Queue (in lại từ Dashboard/Cloud). |
| `updates/` | Gói cập nhật tải về, `SHA256SUMS.txt`, `staging/` và `apply_update.cmd`. |
| `LocalPrintBridge.exe.bak` | Bản sao lưu tự động tạo trước khi áp dụng bản cập nhật mới. |
