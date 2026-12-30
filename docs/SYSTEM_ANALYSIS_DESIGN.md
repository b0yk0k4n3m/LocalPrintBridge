# Tài liệu Phân tích và Thiết kế Hệ thống (SAD) — LocalPrintBridge

> **Dự án:** `LocalPrintBridge` (`WebPOS Print Bridge`)  
> **Phiên bản mã nguồn:** `3.0.0` (`FileVersion: 3.0.0.0`, `InformationalVersion: 3.0.0-smart`)  
> **Nền tảng:** `.NET 8.0-windows` (Windows x64, WinForms + ASP.NET Core Minimal API)  
> **Tài liệu dựa trên:** Mã nguồn thực tế của repository `d:\Bitbucket\LocalPrintBridge` sau nâng cấp `v3.0.0-smart` (Phase `1A` → `3D`)

---

## Mục lục

1. [Tổng quan hệ thống (System Overview)](#1-tổng-quan-hệ-thống-system-overview)
2. [Đặc tả yêu cầu hệ thống (System Requirements)](#2-đặc-tả-yêu-cầu-hệ-thống-system-requirements)
3. [Kiến trúc tổng thể (System Architecture)](#3-kiến-trúc-tổng-thể-system-architecture)
4. [Thiết kế chi tiết các phân hệ (Detailed Component & Class Design)](#4-thiết-kế-chi-tiết-các-phân-hệ-detailed-component--class-design)
5. [Thiết kế luồng xử lý & Vòng đời dữ liệu (Sequence & State Diagrams)](#5-thiết-kế-luồng-xử-lý--vòng-đời-dữ-liệu-sequence--state-diagrams)
6. [Đặc tả Giao diện API & Giao thức truyền thông (API & Protocol Contracts)](#6-đặc-tả-giao-diện-api--giao-thức-truyền-thông-api--protocol-contracts)
7. [Thiết kế Cấu hình, Dữ liệu & Ghi log (Configuration, Data & Logging)](#7-thiết-kế-cấu-hình-dữ-liệu--ghi-log-configuration-data--logging)
8. [Thiết kế Đa luồng, Độ tin cậy & Xử lý lỗi (Concurrency & Fault Tolerance)](#8-thiết-kế-đa-luồng-độ-tin-cậy--xử-lý-lỗi-concurrency--fault-tolerance)
9. [Kiến trúc Triển khai & CI/CD (Deployment & Release Architecture)](#9-kiến-trúc-triển-khai--cicd-deployment--release-architecture)
10. [Phân tích Bảo mật (Security Analysis)](#10-phân-tích-bảo-mật-security-analysis)
11. [Đánh giá kỹ thuật, Trạng thái khắc phục & Phát hiện rà soát `git diff` v3.0.0-smart](#11-đánh-giá-kỹ-thuật-trạng-thái-khắc-phục--phát-hiện-rà-soát-git-diff-v300-smart)

---

## 1. Tổng quan hệ thống (System Overview)

### 1.1 Bối cảnh và bài toán nghiệp vụ

Hệ thống bán hàng trên nền tảng web (**WebPOS / MiniERP**) gặp các giới hạn kỹ thuật cố hữu của sandbox trình duyệt khi tương tác với phần cứng tại điểm bán (cửa hàng/chi nhánh):

- **Không thể mở TCP RAW socket (`port 9100`)**: Trình duyệt chỉ hỗ trợ HTTP/HTTPS/WebSocket, không thể bắn trực tiếp byte nhị phân **ESC/POS** (hóa đơn nhiệt) hoặc **TSPL** (tem nhãn) tới máy in mạng LAN/Wi-Fi.
- **Không thể truy cập trực tiếp Windows Print Spooler (`winspool.Drv`)**: Trình duyệt không thể in ngầm (*silent print*) ở chế độ `RAW` ra máy in USB, cũng không đọc được cờ trạng thái phần cứng từ Spooler.
- **Không có cơ chế ổn định cho cổng Serial (`COMx`)**: Điều khiển bộ gọi **thẻ rung (Pager)** đòi hỏi nhận diện đúng chip USB-Serial, giữ kết nối ổn định và điều tiết khoảng cách sóng RF để tránh chồng lệnh.
- **Nhu cầu Trạm in tự động, chịu lỗi và chẩn đoán từ xa**: Ở chuỗi cửa hàng, backend đám mây cần đẩy lệnh in/gọi thẻ rung trực tiếp về chi nhánh, theo dõi sức khỏe thiết bị, chuyển hướng máy in dự phòng (failover) khi lỗi giờ cao điểm, in lại bill lỗi (DLQ), chẩn đoán từ xa và tự động cập nhật phần mềm mà không làm rớt bill.

**LocalPrintBridge v3.0.0-smart** là tác nhân chạy ngầm (*desktop daemon*) trên Windows tại cửa hàng, kết nối hợp nhất WebPOS trình duyệt, Cloud Backend (NestJS/Socket.IO), giao diện quản trị Web Dashboard cục bộ và toàn bộ thiết bị ngoại vi.

### 1.2 Phạm vi hệ thống và các bên liên quan

| Bên liên quan / Thành phần | Vai trò trong hệ sinh thái | Giao tiếp với LocalPrintBridge |
| :--- | :--- | :--- |
| **WebPOS Frontend (Trình duyệt)** | Gửi lệnh in/gọi thẻ, kiểm tra trạng thái, dò máy in, xem bill lỗi | HTTP `127.0.0.1:{Port}` (JSON + Base64, CORS, tùy chọn `X-Bridge-Key`) |
| **MiniERP Cloud Backend (NestJS)** | Phát lệnh `print_job` / `pager_ring`, nhận telemetry/ACK, gửi lệnh chẩn đoán từ xa | Socket.IO (`ws://` / `wss://`, xác thực `BranchToken`) |
| **Máy tính Windows tại cửa hàng** | Chạy ngầm dưới System Tray, lưu cấu hình/cache/DLQ/log | OS (`Mutex`, Registry `HKCU`/`HKLM` read-only, DPAPI, FileSystem) |
| **Máy in nhiệt / tem nhãn LAN** | Nhận RAW (`ESCPOS` / `TSPL`) & phản hồi `DLE EOT` | TCP/IP (mặc định port `9100`) |
| **Máy in USB (driver Windows)** | Nhận RAW & cung cấp cờ `PRINTER_INFO_6` qua Spooler | Win32 API `winspool.Drv` |
| **Bộ phát thẻ rung (Pager Controller)** | Nhận khung byte điều khiển gọi số thẻ (có RF pacing) | Serial RS-232 / USB-to-COM (`COMx`) |
| **GitHub Releases** | Cung cấp bản cập nhật `LocalPrintBridge-win-x64.zip` + `SHA256SUMS.txt` | HTTPS (`AutoUpdateService`) |
| **Nhân viên thu ngân / Kỹ thuật IT** | Quản lý trực quan, in thử/rung thử, in lại bill lỗi, sửa cấu hình nóng | Mini Local Web Dashboard (`GET /`) & System Tray Menu |

### 1.3 Bảng thông tin kỹ thuật tổng quan

| Hạng mục | Giá trị thực tế trong mã nguồn |
| :--- | :--- |
| **Tên assembly / Sản phẩm** | `LocalPrintBridge` / `WebPOS Print Bridge` |
| **Phiên bản** | `Version: 3.0.0`, `FileVersion: 3.0.0.0`, `InformationalVersion: 3.0.0-smart` |
| **SDK & Framework** | `Microsoft.NET.Sdk.Web`, `net8.0-windows`, `OutputType: WinExe`, `UseWindowsForms: true` |
| **Thư viện NuGet chính** | `SocketIOClient` `3.1.2`, `System.IO.Ports` `8.0.0`, `System.Security.Cryptography.ProtectedData` `8.0.0` |
| **Kiểm thử tự động** | `tests/LocalPrintBridge.Tests` (`xUnit` `2.9.2`, `Microsoft.NET.Test.Sdk` `17.11.1`, 49/49 tests passed) |
| **Tích hợp Native OS** | P/Invoke `winspool.Drv` (`OpenPrinterW`, `GetPrinterW` Level 6, `StartDocPrinterW`, `WritePrinter`...), Registry PnP read-only (`USB`/`FTDIBUS`), Windows DPAPI |
| **Cơ chế đóng gói** | Self-contained, Single-file `win-x64` (`IncludeNativeLibrariesForSelfExtract=true`), dashboard HTML nhúng trực tiếp không cần `wwwroot` ngoài |
| **Cơ chế CI/CD & Auto-Update** | GitHub Actions (`.github/workflows/release.yml`) phát hành GitHub Releases + `AutoUpdateService` (batch thuần `cmd.exe`, không dùng PowerShell) |

---

## 2. Đặc tả yêu cầu hệ thống (System Requirements)

### 2.1 Yêu cầu chức năng (Functional Requirements)

| Mã | Tên yêu cầu | Mô tả chi tiết | Thành phần đảm nhận |
| :--- | :--- | :--- | :--- |
| **FR-01** | **Local HTTP API cho WebPOS** | Cung cấp 20 route HTTP tại `http://127.0.0.1:{Port}` (mặc định `1234`, hỗ trợ `AllowedOrigins` CORS và xác thực tùy chọn `X-Bridge-Key`). Tương thích ngược tự chuyển `Type: "LAN"` sang `"USB"` khi `Target` không phải IP/URL. | `ApiServer.cs` |
| **FR-02** | **Autonomous Cloud Print Station** | Đọc `CloudWsUrl` và `BranchToken` (tự giải mã DPAPI qua `ConfigManager.GetBranchToken()`), chuyển `ws://`/`wss://` sang `http://`/`https://`. Nhận `print_job` (hỗ trợ `priority`, `fallbackTargets`), `print_station_rejected`, và gửi ACK 4 trạng thái (`print_job_received`, `print_job_started`, `print_job_success` kèm `actualTarget`/`isFailover`, `print_job_failed`). | `CloudSocketClient.cs` |
| **FR-03** | **Hàng đợi ưu tiên theo từng máy in** | Phân vùng hàng đợi riêng theo `Target` bằng `PriorityPrinterQueue` (3 `ConcurrentQueue` cho `High`/`Normal`/`Low` + `SemaphoreSlim`). Xử lý tuần tự trong cùng máy in (nghỉ `50ms` giữa 2 bill) và song song giữa nhiều máy in. | `PrintQueueManager.cs` |
| **FR-04** | **Chống in trùng (Idempotency) bền vững** | Kiểm tra trùng theo `(JobId, AttemptCount)`. Lưu nguyên tử ra `cache.json` (`cache.json.tmp` → `File.Move`) trong `_cacheLock`. Tự dọn bản ghi cũ hơn `1 giờ` khi vượt `1000` mục. | `PrintQueueManager.cs` |
| **FR-05** | **In qua mạng LAN/Wi-Fi (`TCP/9100`)** | Hỗ trợ `ESCPOS` & `TSPL` bất đồng bộ (`PrintViaIpAsync`), bật `NoDelay`, gửi Wake Prefix (`\n\n` hoặc `0x00 0x20`), chờ `WarmupDelayMs`, retry có chọn lọc cho 4 lỗi TCP tạm thời (`TimedOut`, `ConnectionRefused`, `ConnectionReset`, `HostUnreachable`). | `PrintManager.cs` |
| **FR-06** | **In qua USB / Windows Printer Driver** | Gửi byte thô `RAW` qua Win32 Unicode API (`OpenPrinterW`, `StartDocPrinterW`, `WritePrinter`), tự bỏ tiền tố `usb:`, giải phóng bộ nhớ unmanaged trong `finally`. | `PrintManager.cs`, `RawPrinterHelper.cs` |
| **FR-07** | **Gọi thẻ rung Serial COM & System Tray** | Cache kết nối `SerialPort` thread-safe (kiểm tra đủ 4 thông số `BaudRate`, `DataBits`, `Parity`, `StopBits`). Khóa đơn tiến trình (`Mutex`), AutoStart lần đầu (bọc `"..."`), menu System Tray mở Dashboard, Notepad, kiểm tra cập nhật và thoát sạch. | `PagerManager.cs`, `Program.cs`, `MainForm.cs` |
| **FR-08** | **Auto-Discovery LAN & Smart COM** | Quét song song subnet IPv4 private cổng `9100` (`SemaphoreSlim(64)`, clamp timeout `100..3000ms`). Đọc Registry PnP (`HKLM\...\Enum\USB`, `FTDIBUS`) nhận diện chip USB-Serial (`CH340`, `CH341`, `CP210`, `FTDI`, `PL2303`, `PROLIFIC`, `USB-SERIAL`, `SILICON LABS`), ghim `PreferredHardwareId` và điều tiết sóng RF (`MinIntervalMs`). | `DeviceDiscoveryService.cs`, `PagerManager.cs` |
| **FR-09** | **Gọi thẻ rung qua Cloud** | Nhận sự kiện `pager_ring` từ Socket.IO (hỗ trợ cả `{ data: [...] }` lẫn object đơn, hỗ trợ alias `base64Command`/`command`), đưa qua hàng đợi RF pacing và gửi ACK `pager_ring_success` / `pager_ring_failed`. | `CloudSocketClient.cs`, `PagerManager.cs` |
| **FR-10** | **Mini Local Web Dashboard & Hot-Reload** | Nhúng giao diện quản trị offline tại `GET /` (`DashboardHtml.cs`) — trạng thái, in thử, quét LAN, kiểm tra cảm biến, quản lý Circuit Breaker, in lại DLQ, chỉnh cấu hình, xem log. `ConfigManager.cs` đọc/ghi nguyên tử `appsettings.json`, che bí mật (`hasBranchToken`/`hasLocalApiKey`), validate và phát `ConfigReloaded`. | `DashboardHtml.cs`, `ConfigManager.cs`, `ApiServer.cs` |
| **FR-11** | **Cảm biến trạng thái máy in** | Kiểm tra trạng thái thực tế qua `ESC/POS DLE EOT 1..4` (LAN, kiểm tra frame `(b & 0x93) == 0x12`) và Win32 `GetPrinterW` Level 6 (`PRINTER_INFO_6`). Cache theo `target`, chỉ phát `StatusChanged` khi cờ thay đổi, hiện Balloon Tip System Tray (throttle 60s/khóa) và đẩy `printer_status_changed` lên Cloud. | `PrinterStatusService.cs`, `RawPrinterHelper.cs`, `MainForm.cs` |
| **FR-12** | **Circuit Breaker, Failover & DLQ** | Theo dõi lỗi liên tiếp từng máy (`Closed`/`Open`/`HalfOpen`, `FailureThreshold`, `OpenDurationSeconds`). Tự chuyển máy dự phòng (`FallbackTargets` + `ResilienceConfig:FallbackPrinters`), ghép prefix `[FAILOVER FROM ...]\n` cho `ESCPOS`. Lưu bill lỗi bền vững vào `dlq.json` (`DeadLetterQueueStore`) hỗ trợ xem/xóa/in lại tại chỗ và đếm atomic `PendingJobCount`. | `PrintResilienceModels.cs`, `PrintQueueManager.cs` |
| **FR-13** | **Remote Ops, Auto-Update & Security** | Heartbeat `station_heartbeat` (`PeriodicTimer`), 6 lệnh điều khiển từ xa (`remote_test_print`, `remote_get_logs`, `remote_discover_printers`, `remote_get_dlq`, `remote_reprint_dlq`, `remote_reload_config`) trả `remote_command_result`. Tự kiểm tra GitHub Releases, xác thực `SHA256SUMS.txt`, bảo toàn `appsettings.json`, chờ `PendingJobCount == 0` rồi cập nhật bằng script batch thuần `cmd.exe`. Mã hóa `BranchToken` bằng DPAPI (`dpapi:`) và bảo vệ `/api/*` bằng `X-Bridge-Key`. | `CloudSocketClient.cs`, `AutoUpdateService.cs`, `SecurityHelper.cs`, `LogHelper.cs` |

### 2.2 Yêu cầu phi chức năng (Non-Functional Requirements)

| Nhóm | Yêu cầu cụ thể | Hiện thực trong hệ thống |
| :--- | :--- | :--- |
| **Hiệu năng** | Không chặn HTTP API khi in/rung; ưu tiên bill khẩn; giảm độ trễ gói TCP nhỏ. | `PriorityPrinterQueue` bất đồng bộ; `TcpClient.NoDelay = true`; quét LAN giới hạn `SemaphoreSlim(64)`; RF pacing `Task.Delay` ngoài `lock`. |
| **Độ tin cậy** | Chống in lặp, không mất bill khi máy lỗi, không rớt bill khi cập nhật phần mềm. | Idempotency `cache.json`; Circuit Breaker + Auto-Failover; DLQ `dlq.json` (atomic temp-swap); Zero-Drop Wait `PendingJobCount == 0` trước khi thay `.exe`. |
| **Khả năng triển khai** | Chạy độc lập không cần Admin hay .NET Runtime; không phụ thuộc thư mục ngoài. | `win-x64` self-contained single-file; `app.manifest` (`asInvoker`, `PerMonitorV2`); Dashboard HTML nhúng trực tiếp. |
| **Khả năng quan sát** | Dễ chẩn đoán tại quầy lẫn từ xa qua Cloud. | 5 file log theo ngày + tự dọn log (`RetentionDays`); whitelist prefix chống path traversal; `GET /api/logs`, `GET /api/health`, `station_heartbeat`, `remote_*`. |
| **An toàn & Bảo mật** | Bảo vệ token/key, ngăn truy cập trái phép từ trình duyệt hoặc script nội bộ. | Loopback `127.0.0.1`; CORS `AllowedOrigins`; `X-Bridge-Key` constant-time (`FixedTimeEquals`); DPAPI `CurrentUser`; SHA256 verification khi auto-update. |

---

## 3. Kiến trúc tổng thể (System Architecture)

### 3.1 Sơ đồ ngữ cảnh hệ thống (System Context Diagram)

```mermaid
flowchart LR
    WebPOS["WebPOS / Trình duyệt\n(API & Mini Dashboard)"]
    Cloud["MiniERP Cloud Backend\n(NestJS / Socket.IO)"]
    GitHub["GitHub Releases\n(.zip + SHA256SUMS.txt)"]
    Bridge["LocalPrintBridge v3.0.0-smart\n(Windows Desktop Agent)"]
    LanPrinter["Máy in LAN / Wi-Fi\n(ESC/POS, TSPL, DLE EOT)"]
    UsbPrinter["Máy in USB\n(RAW + PRINTER_INFO_6)"]
    Pager["Bộ gọi thẻ rung\n(Serial RS-232 / COMx)"]
    Storage["Lưu trữ cục bộ\n(appsettings.json, cache.json,\ndlq.json, Logs/, updates/)"]
    OS["Windows OS\n(Registry HKCU/HKLM, DPAPI, Mutex)"]

    WebPOS -- "HTTP 127.0.0.1:1234\n(CORS + X-Bridge-Key)" --> Bridge
    Cloud -- "Socket.IO\nprint_job, pager_ring, remote_*" --> Bridge
    Bridge -- "Socket.IO\nACK, station_heartbeat,\nprinter_status_changed" --> Cloud
    GitHub -- "HTTPS Release API\n& SHA256 verification" --> Bridge
    Bridge -- "TCP/IP Port 9100" --> LanPrinter
    Bridge -- "winspool.Drv (*W)" --> UsbPrinter
    Bridge -- "System.IO.Ports\n(RF Pacing)" --> Pager
    Bridge <--> Storage
    Bridge <--> OS
```

### 3.2 Sơ đồ kiến trúc phân lớp (Layered Architecture)

```mermaid
flowchart TD
    subgraph L1["Lớp Host & Giao diện (Host & UI Layer)"]
        Program["Program.cs\n(Mutex, CWD, Entry Point)"]
        MainForm["MainForm.cs\n(System Tray, Balloon Tip, Update Menu)"]
        Dashboard["DashboardHtml.cs\n(Embedded SPA Dashboard)"]
    end

    subgraph L2["Lớp Giao tiếp & Bảo mật (Gateway & Security Layer)"]
        ApiServer["ApiServer.cs\n(20 Routes, CORS, X-Bridge-Key)"]
        CloudClient["CloudSocketClient.cs\n(SocketIO, Telemetry, Remote Ops)"]
        Security["SecurityHelper.cs\n(DPAPI, FixedTimeEquals)"]
        ConfigMgr["ConfigManager.cs\n(Atomic JSON, Masking, Hot-Reload)"]
    end

    subgraph L3["Lớp Điều phối & Độ tin cậy (Orchestration & Ops Layer)"]
        QueueMgr["PrintQueueManager.cs\n(Priority Queue, Idempotency,\nCircuit Breaker, Failover)"]
        Resilience["PrintResilienceModels.cs\n(DeadLetterQueueStore, States)"]
        AutoUpd["AutoUpdateService.cs\n(SHA256, Zero-Drop, cmd.exe)"]
        LogHelp["LogHelper.cs\n(Thread-safe, Rotation, Whitelist)"]
    end

    subgraph L4["Lớp Thiết bị & Chẩn đoán (Device & Discovery Layer)"]
        PrintMgr["PrintManager.cs\n(TCP/9100 Async, Wake, Retry)"]
        RawHelper["RawPrinterHelper.cs\n(winspool.Drv *W, GetPrinterW L6)"]
        StatusSvc["PrinterStatusService.cs\n(DLE EOT & Win32 Flags)"]
        Discovery["DeviceDiscoveryService.cs\n(LAN Scan & PnP COM Match)"]
        PagerMgr["PagerManager.cs\n(SerialPool & RF Pacing)"]
    end

    Program --> MainForm
    MainForm --> ApiServer
    ApiServer --> Dashboard
    ApiServer --> Security
    ApiServer --> ConfigMgr
    ApiServer --> CloudClient
    ApiServer --> QueueMgr
    ApiServer --> AutoUpd
    ApiServer --> StatusSvc
    ApiServer --> Discovery
    ApiServer --> PagerMgr
    ConfigMgr --> Security
    CloudClient --> QueueMgr
    CloudClient --> PagerMgr
    CloudClient --> StatusSvc
    CloudClient --> Discovery
    CloudClient --> ConfigMgr
    QueueMgr --> Resilience
    QueueMgr --> PrintMgr
    PrintMgr --> RawHelper
    StatusSvc --> RawHelper
    PagerMgr --> Discovery
    ApiServer --> LogHelp
    CloudClient --> LogHelp
```

### 3.3 Bảng ánh xạ cấu trúc mã nguồn

| Đường dẫn tệp | Lớp / Thành phần | Vai trò trong kiến trúc |
| :--- | :--- | :--- |
| `Program.cs` | `Program` | Điểm khởi chạy `[STAThread]`, đặt CWD về `BaseDirectory`, khóa `Mutex`, mở `MainForm`. |
| `MainForm.cs` | `MainForm` | System Tray ẩn, double-click mở Dashboard, AutoStart HKCU, Balloon Tip cảnh báo máy in/cập nhật, menu kiểm tra cập nhật & thoát sạch. |
| `MainForm.Designer.cs` | `MainForm` (partial) | Mã tự sinh của WinForms Designer. |
| `ApiServer.cs` | `ApiServer`, DTOs | Kestrel Minimal API (`127.0.0.1:{Port}`), CORS, middleware `X-Bridge-Key`, 20 route REST + Dashboard, nối vòng đời toàn bộ services. |
| `DashboardHtml.cs` | `DashboardHtml` | Single-page HTML/CSS/JS thuần nhúng trực tiếp (tổng quan, máy in, quét LAN, cảm biến, Circuit Breaker, DLQ reprint, Pager, cấu hình nóng, logs). |
| `CloudSocketClient.cs` | `CloudSocketClient`, DTOs | Socket.IO client nhận `print_job`, `pager_ring`, `print_station_rejected`, 6 lệnh `remote_*`; gửi ACK, `station_heartbeat` (`PeriodicTimer`), `printer_status_changed`. |
| `ConfigManager.cs` | `ConfigManager` | Đọc/ghi nguyên tử `appsettings.json` (`lock`), che bí mật (`hasBranchToken`/`hasLocalApiKey`), validate, mã hóa DPAPI cho `BranchToken`, phát `ConfigReloaded`. |
| `SecurityHelper.cs` | `SecurityHelper` | Mã hóa/giải mã DPAPI `CurrentUser` (`dpapi:` prefix, tương thích plaintext cũ), so sánh `X-Bridge-Key` hằng thời gian (`FixedTimeEquals`). |
| `PrintQueueManager.cs` | `PrintQueueManager`, `JobCacheInfo` | `PriorityPrinterQueue` (`High > Normal > Low`), idempotency `cache.json`, Circuit Breaker, Auto-Failover, DLQ integration, đếm atomic `PendingJobCount`. |
| `PrintResilienceModels.cs` | `PrinterCircuitState`, `FailedPrintJob`, `DeadLetterQueueStore` | Models & lưu trữ bền vững `dlq.json` (atomic temp-swap, giới hạn `MaxJobs`, thread-safe). |
| `PrintManager.cs` | `PrintManager` | Đọc `PrinterConfig`, liệt kê máy in Windows, `PrintViaIpAsync` (Wake Prefix, retry chọn lọc), điều hướng in USB. |
| `RawPrinterHelper.cs` | `RawPrinterHelper`, `DOCINFOW`, `PRINTER_INFO_6` | P/Invoke Unicode `winspool.Drv` gửi byte `RAW` và đọc `GetPrinterStatusFlags` Level 6. |
| `PrinterStatusService.cs` | `PrinterStatusService`, `PrinterHealthStatus` | Đọc cảm biến `ESC/POS DLE EOT 1..4` (LAN) & Win32 flags (USB), cache trạng thái & phát `StatusChanged`. |
| `DeviceDiscoveryService.cs` | `DeviceDiscoveryService`, DTOs | Quét subnet private cổng `9100`, đọc Registry PnP `USB`/`FTDIBUS`, nhận diện chip thẻ rung & `ResolveComPort`. |
| `PagerManager.cs` | `PagerManager` | Quản lý pool `SerialPort` thread-safe (đủ 4 tham số), resolve cổng thông minh, điều tiết sóng RF (`SemaphoreSlim` + `MinIntervalMs`). |
| `AutoUpdateService.cs` | `AutoUpdateService`, `UpdateCheckResult` | Kiểm tra GitHub Releases, xác thực `SHA256SUMS.txt`, bảo toàn `appsettings.json`, chờ `PendingJobCount == 0`, chạy batch thuần `cmd.exe`. |
| `LogHelper.cs` | `LogHelper` | Ghi log thread-safe, tự dọn log theo `RetentionDays`, whitelist prefix chống path traversal & `ReadRecentLines`. |
| `LocalPrintBridge.csproj` | Project Manifest | Cấu hình `.NET 8.0-windows`, version `3.0.0-smart`, 3 NuGet packages, loại trừ `tests\**`, liên kết `app.manifest`. |
| `LocalPrintBridge.sln` | Solution | Gom `LocalPrintBridge` và `tests/LocalPrintBridge.Tests`. |
| `app.manifest` | Application Manifest | UAC `asInvoker`, DPI `PerMonitorV2`, tương thích Windows 8.1/10/11. |
| `appsettings.example.json` | Config Template | Mẫu đầy đủ 8 section cấu hình (không chứa secret thật). |
| `tests/LocalPrintBridge.Tests/` | `PrintBridgeCoreTests` | Bộ 49 unit tests `xUnit` cho `SecurityHelper`, `PrinterStatusService` (kể cả regression test `DLE EOT` Offline qua loopback TCP), `PrintManager.ReloadConfig()`, `DeviceDiscoveryService`, `DeadLetterQueueStore`, `PrintQueueManager`, `LogHelper`. |

---

## 4. Thiết kế chi tiết các phân hệ (Detailed Component & Class Design)

### 4.1 Lớp Host & UI (`Program.cs`, `MainForm.cs`, `DashboardHtml.cs`)

- **`Program.cs`**: Reset CWD về `AppDomain.CurrentDomain.BaseDirectory`, giữ `Mutex("WebPOS_PrintBridge_Unique_App")` (xử lý cả `AbandonedMutexException`).
- **`MainForm.cs`**:
  - Menu System Tray:
    1. `Trạng thái: Đang chạy (Port {CurrentPort})` (disabled)
    2. `Cloud: Chưa cấu hình / Đã kết nối / Đang kết nối / Mất kết nối` (disabled, cập nhật qua `BeginInvoke`)
    3. `Mở Bảng điều khiển (Web Dashboard)` (cũng gắn `trayIcon.DoubleClick`)
    4. `Khởi động cùng Windows` (checkbox HKCU `Run`, bọc `"..."`)
    5. `Mở file appsettings.json (Notepad)`
    6. `Kiểm tra cập nhật` (gọi `CheckForUpdateAsync` → hỏi Yes/No → `ApplyUpdateAsync`)
    7. `Thoát phần mềm` (ẩn & Dispose `trayIcon`, gọi `apiServer.Stop()`, `Application.Exit()`)
  - Balloon Tip cảnh báo máy in (`OnPrinterStatusChanged`) có throttle `ConcurrentDictionary<string, DateTime>` tối đa **1 thông báo / 60 giây** cho cùng khóa `{Target}|{Message}`.
  - Balloon Tip khi có bản cập nhật mới (`OnUpdateAvailable`) và gắn `OnShutdownRequested` phục vụ auto-update.
- **`DashboardHtml.cs`**: SPA HTML/CSS/JS thuần nhúng trực tiếp thành `const string Content` (offline 100%, không CDN), render động bằng `textContent`/`el()` chống XSS; helper `apiFetch` tự động đính kèm header `X-Bridge-Key` từ `sessionStorage` và tự bật `prompt()` khi gặp HTTP `401`.

### 4.2 Lớp Bảo mật & Cấu hình (`SecurityHelper.cs`, `ConfigManager.cs`)

- **`SecurityHelper.cs`**:
  - `ProtectSecret(plainText)`: trả `"dpapi:" + Base64(ProtectedData.Protect(..., DataProtectionScope.CurrentUser))`; bỏ qua nếu rỗng hoặc đã có tiền tố `dpapi:`.
  - `UnprotectSecret(storedValue)`: nếu không có tiền tố `dpapi:` trả nguyên chuỗi (tương thích plaintext cũ); nếu giải mã lỗi (`CryptographicException` / `FormatException`) ghi `CloudLog` và trả `""`.
  - `VerifyApiKey(providedKey, expectedKey)`: trả `true` nếu chưa cấu hình `expectedKey`; so sánh hằng thời gian bằng `CryptographicOperations.FixedTimeEquals`.
- **`ConfigManager.cs`**:
  - Bảo vệ đọc/ghi `appsettings.json` bằng `lock`, ghi nguyên tử qua `appsettings.json.tmp`.
  - `GetBranchToken()` & `GetLocalApiKey()` tự động giải mã DPAPI qua `SecurityHelper.UnprotectSecret`.
  - `GetMaskedConfig()` che cả `BranchToken` và `LocalApiKey` thành `""` kèm cờ `hasBranchToken` / `hasLocalApiKey`.
  - `UpdateConfig(JsonObject)` validate `Port` (`1024..65535`), `PrinterConfig` timeouts (`>0`), `MaxRetries` (`>=1`), `RetentionDays` (`>=1`); giữ nguyên secret cũ nếu gửi rỗng hoặc toàn `*` (trừ khi gửi `clearBranchToken`/`clearLocalApiKey = true`); tự mã hóa `BranchToken` khi `EncryptBranchToken == true` (mặc định); phát `ConfigReloaded` bên ngoài `lock`.

### 4.3 Lớp Thiết bị, Khám phá & Trạng thái (`DeviceDiscoveryService.cs`, `PagerManager.cs`, `PrinterStatusService.cs`, `RawPrinterHelper.cs`)

- **`DeviceDiscoveryService.cs`**:
  - `DiscoverLanPrintersAsync(port, timeoutMs, ct)`: lấy các interface IPv4 private đang `Up` (bỏ `Loopback`, `Tunnel`), sinh dải `.1..254` của subnet `/24`, quét song song với `SemaphoreSlim(64)`, đo `LatencyMs` bằng `Stopwatch`.
  - `GetDetailedSerialPorts()`: đọc read-only Registry `HKLM\SYSTEM\CurrentControlSet\Enum\USB` và `FTDIBUS` lấy `FriendlyName` (regex `(COM\d+)`) và `HardwareID`.
  - `IsLikelyPagerHardware(friendlyName, hardwareId)`: khớp case-insensitive các từ khóa `CH340`, `CH341`, `CP210`, `FTDI`, `PL2303`, `PROLIFIC`, `USB-SERIAL`, `SILICON LABS`.
  - `ResolveComPortFromList(ports, requested, preferredHardwareId)`: ưu tiên (1) cổng chỉ định rõ → (2) khớp `preferredHardwareId` → (3) `IsLikelyPager == true` → (4) `ports[0]`.
- **`PagerManager.cs`**:
  - Đọc `PagerConfig:PreferredHardwareId` & `PagerConfig:MinIntervalMs` (mặc định `250`, clamp `0..2000`), hỗ trợ `ReloadConfig()`.
  - `EnqueuePagerCommandAsync`: khóa riêng từng cổng COM bằng `SemaphoreSlim(1,1)`, chờ phần còn lại của `_minIntervalMs` bằng `Task.Delay` trước khi gọi `SendPagerCommand` đồng bộ (không giữ `_lockObj` khi chờ).
  - Kiểm tra đủ 4 tham số serial (`BaudRate`, `DataBits`, `Parity`, `StopBits`) trước khi tái sử dụng cổng cache.
- **`RawPrinterHelper.cs` & `PrinterStatusService.cs`**:
  - `RawPrinterHelper.GetPrinterStatusFlags(printerName)`: gọi Win32 `GetPrinterW` Level 6 (`PRINTER_INFO_6`), giải phóng `Marshal.FreeHGlobal` và `ClosePrinter` trong `finally`.
  - `PrinterStatusService.TryDecodeEscPosStatus(n1, n2, n3, n4, status)`: kiểm tra framing `(b & 0x93) == 0x12`, giải mã bit:
    - `n=1`: `(b & 0x08) != 0` → Offline.
    - `n=2`: `0x04` → Cover Open; `0x20` → Paper Out; `0x40` → Error.
    - `n=3`: `0x08` → Cutter Error.
    - `n=4`: `0x0C` → Paper Near-End; `0x60` → Paper Out.
  - `PrinterStatusService.DecodeWin32PrinterStatus`: giải mã `PAUSED (0x1)`, `ERROR (0x2)`, `PAPER_JAM (0x8)`, `PAPER_OUT (0x10)`, `OFFLINE (0x80)`, `NOT_AVAILABLE (0x1000)`, `USER_INTERVENTION (0x100000)`, `DOOR_OPEN (0x400000)`.
  - Lưu cache `_statuses` và chỉ phát `StatusChanged` khi `HasMeaningfulChange(...)` trả `true`.

### 4.4 Lớp Điều phối & Độ tin cậy (`PrintQueueManager.cs`, `PrintResilienceModels.cs`)

- **`PriorityPrinterQueue` (nội bộ `PrintQueueManager`)**: 3 hàng đợi `ConcurrentQueue<PrintRequest>` (`High`: `Priority > 0`, `Normal`: `Priority == 0`, `Low`: `Priority < 0`) + `SemaphoreSlim`; luôn rút theo thứ tự `High → Normal → Low`.
- **Idempotency & Pending Counter**: lọc trùng theo `(JobId, AttemptCount)` lưu `cache.json` nguyên tử; `_pendingJobCount` tăng bằng `Interlocked.Increment` khi vào queue và giảm an toàn không âm bằng `DecrementPending()` khi hoàn tất/xả.
- **Circuit Breaker**: cấu hình `FailureThreshold` (mặc định `3`), `OpenDurationSeconds` (mặc định `30`). Chuyển trạng thái `Closed → Open → HalfOpen → Closed`. Expose `GetCircuitStates()`, `ResetCircuit(target)`.
- **Auto-Failover**: xây danh sách ứng viên từ `(req.Type, req.Target)` + `req.FallbackTargets` + `ResilienceConfig:FallbackPrinters[req.Target]`. Tự bỏ qua ứng viên đang `Open`. Khi in thành công qua máy phụ và `PrinterLanguage == "ESCPOS"`, ghép prefix ASCII `[FAILOVER FROM {req.Target}]\n` trước payload gốc. Gửi ACK `print_job_success` kèm `actualTarget` và `isFailover`.
- **Dead-Letter Queue (`DeadLetterQueueStore`)**: lưu bền vững `dlq.json` (atomic temp-swap, giới hạn `MaxDeadLetterJobs` mặc định `100`, tự cắt bản ghi cũ nhất). Hỗ trợ `ReprintDeadLetterAsync` tăng `ReprintedCount`, đặt `Priority = 1` và tăng `AttemptCount = cachedInfo.AttemptCount + 1` để vượt qua idempotency cache.

### 4.5 Lớp Tự động cập nhật (`AutoUpdateService.cs`)

- Đọc `UpdateConfig` (`Enabled`, `GitHubRepo`, `CheckIntervalMinutes`, `AutoInstall`), kiểm tra định kỳ qua `PeriodicTimer` (trì hoãn 30s sau boot).
- `CheckForUpdateAsync`: gọi GitHub REST API `/releases/latest` (header `User-Agent: LocalPrintBridge`), trích asset `LocalPrintBridge-win-x64.zip` và `SHA256SUMS.txt`, so sánh `Version`.
- `ApplyUpdateAsync`:
  1. Tải `.zip` và `SHA256SUMS.txt` về `updates/`.
  2. Tính `SHA256.HashDataAsync`, đối chiếu case-insensitive; nếu lệch hash → xóa file & ném exception.
  3. Giải nén vào `updates/staging/` và **xóa `updates/staging/appsettings.json`** để bảo toàn cấu hình cửa hàng.
  4. **Zero-Drop Wait:** chờ `getPendingJobs() == 0` mỗi `500ms` (tối đa `30s`).
  5. Sinh `updates/apply_update.cmd` (thuần Batch `cmd.exe`, **không dùng PowerShell**): đợi PID cũ thoát → backup `LocalPrintBridge.exe.bak` → `xcopy` ghi đè → `start` lại app.
  6. Gọi `cmd.exe /c` bằng `ProcessStartInfo.ArgumentList` an toàn và kích hoạt `requestAppShutdown()`.

---

## 5. Thiết kế luồng xử lý & Vòng đời dữ liệu (Sequence & State Diagrams)

### 5.1 Biểu đồ trạng thái vòng đời lệnh in (có Priority, Circuit Breaker, Failover & DLQ)

```mermaid
stateDiagram-v2
    [*] --> Received: HTTP /api/print hoặc Socket print_job
    Received --> DuplicateDropped: JobId trùng và AttemptCount <= cached
    DuplicateDropped --> [*]

    Received --> PriorityQueued: Lưu cache.json & tăng PendingJobCount
    PriorityQueued --> Started: Worker rút High -> Normal -> Low
    Started --> CandidateLoop: BuildTargetCandidates (chính + fallback)

    CandidateLoop --> SkippedOpen: Circuit của ứng viên đang Open
    SkippedOpen --> CandidateLoop: Thử ứng viên tiếp theo

    CandidateLoop --> Printing: Gửi RAW (TCP Async / WinSpool)
    Printing --> Succeeded: Thành công (RecordSuccess, ACK kèm actualTarget)
    Succeeded --> [*]: Nghỉ 50ms & giảm PendingJobCount

    Printing --> CandidateLoop: Lỗi (RecordFailure -> có thể mở Circuit)
    CandidateLoop --> DeadLetter: Hết ứng viên / Base64 lỗi
    DeadLetter --> [*]: Lưu dlq.json, ACK print_job_failed, DrainPendingJobs

    PriorityQueued --> DeadLetter: Job đứng sau không còn fallback khả dụng
    DeadLetter --> PriorityQueued: Reprint từ Dashboard / Cloud (Priority=1)
```

### 5.2 Luồng Zero-Drop Auto-Update

```mermaid
sequenceDiagram
    participant Timer as PeriodicTimer / User
    participant Upd as AutoUpdateService
    participant GH as GitHub Releases
    participant Q as PrintQueueManager
    participant App as MainForm / ApiServer
    participant Cmd as apply_update.cmd (cmd.exe)

    Timer->>Upd: CheckForUpdateAsync()
    Upd->>GH: GET /releases/latest
    GH-->>Upd: tag_name, zip URL, SHA256SUMS URL
    Upd-->>App: UpdateAvailable (Balloon Tip / Dialog)

    App->>Upd: ApplyUpdateAsync()
    Upd->>GH: Tải LocalPrintBridge-win-x64.zip & SHA256SUMS.txt
    Upd->>Upd: Verify SHA256 (lệch -> xóa & hủy)
    Upd->>Upd: Giải nén updates/staging/ & xóa staging/appsettings.json
    loop Tối đa 30s (mỗi 500ms)
        Upd->>Q: PendingJobCount == 0?
    end
    Upd->>Cmd: Khởi chạy cmd.exe /c apply_update.cmd
    Upd->>App: requestAppShutdown() -> OnExit()
    Cmd->>Cmd: Chờ PID cũ thoát -> backup .bak -> xcopy -> start .exe
```

---

## 6. Đặc tả Giao diện API & Giao thức truyền thông (API & Protocol Contracts)

### 6.1 Local HTTP API (`http://127.0.0.1:{Port}`)

- **Xác thực tùy chọn:** Nếu `SecurityConfig:LocalApiKey` khác rỗng, mọi request bắt đầu bằng `/api/` (**trừ** `/api/health` và `OPTIONS` CORS preflight) bắt buộc mang header `X-Bridge-Key`; sai/thiếu trả `401 Unauthorized` `{ "error": "Thiếu hoặc sai X-Bridge-Key" }`.

| Method | Endpoint | Mục đích |
| :---: | :--- | :--- |
| `GET` | `/` | Trả về Mini Local Web Dashboard (`text/html; charset=utf-8`). |
| `GET` | `/api/health` | Sức khỏe hệ thống: `status`, `version`, `port`, `cloud { configured, connected }`, `queues { activePrinters, cachedJobs, deadLetterCount }`, `timestamp`. |
| `GET` | `/api/printers` | Danh sách tên máy in đã cài trên Windows (`string[]`). |
| `GET` | `/api/printers/discover` | Quét máy in LAN (`?port=9100&timeoutMs=300`) → `{ port, timeoutMs, printers: DiscoveredLanPrinter[] }`. |
| `GET` | `/api/printers/status` | Kiểm tra cảm biến thực tế (`?type=LAN\|USB&target=...`) → `PrinterHealthStatus`. |
| `GET` | `/api/printers/statuses` | Danh sách toàn bộ `PrinterHealthStatus` đã cache. |
| `POST` | `/api/printers/test` | Gửi bill test ESC/POS (`{ type, target }`) vào hàng đợi. |
| `GET` | `/api/printers/circuits` | Trạng thái Circuit Breaker của từng máy in (`{ circuits }`). |
| `POST` | `/api/printers/circuits/reset` | Reset Circuit Breaker (`?target=...` hoặc toàn bộ). |
| `POST` | `/api/print` | Đưa lệnh in vào `PrintQueueManager` (`JobId`, `Type`, `Target`, `Base64Data`, `PrinterLanguage`, `AttemptCount`, **`Priority`**, **`FallbackTargets`**). |
| `GET` | `/api/jobs/failed` | Danh sách bill lỗi trong Dead-Letter Queue (`{ jobs, count }`). |
| `POST` | `/api/jobs/failed/{id}/reprint` | In lại bill lỗi từ DLQ (body tùy chọn `{ type?, target? }`). |
| `DELETE` | `/api/jobs/failed/{id}` | Xóa bill lỗi khỏi DLQ. |
| `GET` | `/api/serial-ports` | Danh sách cổng COM (`{ ports: string[], details: SerialPortInfo[] }`). |
| `POST` | `/api/pager/ring` | Gửi lệnh rung thẻ qua hàng đợi RF pacing (`PagerId`, `Base64Command`, `ComPort`, `BaudRate`, `DataBits`, `StopBits`, `Parity`) → trả thêm `comPort` thực tế. |
| `GET` | `/api/config` | Đọc cấu hình đã che bí mật (`BranchToken`/`LocalApiKey` = `""`, kèm `hasBranchToken`/`hasLocalApiKey`). |
| `PUT` | `/api/config` | Validate, ghi nguyên tử `appsettings.json`, mã hóa DPAPI nếu bật, phát hot-reload → `{ saved, requiresRestart }`. |
| `GET` | `/api/logs` | Đọc log gần nhất (`?prefix=CloudLog&lines=100`, whitelist 5 prefix, clamp `1..500`). |
| `GET` | `/api/update/check` | Kiểm tra bản cập nhật mới từ GitHub Releases (`UpdateCheckResult`). |
| `POST` | `/api/update/apply` | Tải, xác thực SHA256 và áp dụng bản cập nhật nền (`{ status: "Applying" }`). |

### 6.2 Giao thức Cloud Socket.IO

- **Địa chỉ & xác thực:** `CloudConfig:CloudWsUrl` (chuyển `ws://`→`http://`, `wss://`→`https://`), `Auth = { token: ConfigManager.GetBranchToken() }`, `Reconnection = true`.

#### Sự kiện nhận (Backend → LocalPrintBridge)

| Tên sự kiện | Payload chính | Hành vi xử lý |
| :--- | :--- | :--- |
| `print_job` | `{ data: [{ id, printerKey, payload, payloadFormat, type, attemptCount, priority, fallbackTargets }] }` | Phân loại `LAN`/`USB`, đưa vào `PriorityPrinterQueue`. |
| `print_station_rejected` | *(không đọc payload)* | Ghi `CloudLog` và hiện cảnh báo `DefaultDesktopOnly`. |
| `pager_ring` | `{ data: [...] }` hoặc object đơn `{ id, pagerId, base64Command \| command, comPort, baudRate, dataBits, stopBits, parity }` | Đưa qua `PagerManager.EnqueuePagerCommandAsync` và gửi ACK. |
| `remote_test_print` | `{ commandId, type, target }` | Tạo bill test ESC/POS và đẩy vào hàng đợi. |
| `remote_get_logs` | `{ commandId, prefix, lines }` | Đọc log theo whitelist qua `LogHelper.ReadRecentLines`. |
| `remote_discover_printers` | `{ commandId, port, timeoutMs }` | Quét máy in LAN trong subnet nội bộ. |
| `remote_get_dlq` | `{ commandId }` | Trả danh sách bill lỗi trong `dlq.json`. |
| `remote_reprint_dlq` | `{ commandId, dlqId, overrideType, overrideTarget }` | In lại bill lỗi từ DLQ. |
| `remote_reload_config` | `{ commandId }` | Reload `PagerManager`/`PrintQueueManager` và `Restart()` Socket client sau `800ms`. |

#### Sự kiện gửi ngược (LocalPrintBridge → Backend)

| Tên sự kiện | Payload JSON | Thời điểm phát |
| :--- | :--- | :--- |
| `print_job_received` | `{ printJobId, attemptCount }` | Sau khi đưa job vào hàng đợi (1 lần duy nhất). |
| `print_job_started` | `{ printJobId, attemptCount }` | Worker bắt đầu xử lý job. |
| `print_job_success` | `{ printJobId, attemptCount, actualTarget, isFailover }` | In thành công (máy chính hoặc máy dự phòng). |
| `print_job_failed` | `{ printJobId, attemptCount, errorMessage }` | Tất cả ứng viên lỗi / Base64 lỗi / bị drain (đã lưu DLQ). |
| `pager_ring_success` | `{ requestId, pagerId, comPort }` | Gửi lệnh thẻ rung thành công. |
| `pager_ring_failed` | `{ requestId, pagerId, errorMessage }` | Lỗi rung thẻ. |
| `station_heartbeat` | `{ version, machineName, uptimeSeconds, port, usbPrinters, serialPorts, activeQueues, cachedJobs, deadLetterCount, circuits, timestamp }` | Định kỳ theo `CloudConfig:HeartbeatIntervalSeconds`. |
| `printer_status_changed` | `PrinterHealthStatus` | Khi cờ trạng thái cảm biến máy in thay đổi. |
| `remote_command_result` | `{ commandId, command, success, data, error }` | Kết quả thực thi 6 lệnh `remote_*`. |

---

## 7. Thiết kế Cấu hình, Dữ liệu & Ghi log (Configuration, Data & Logging)

### 7.1 Cấu hình `appsettings.json` (8 sections)

| Khóa cấu hình | Kiểu | Mặc định | Thành phần đọc | Ghi chú |
| :--- | :---: | :---: | :--- | :--- |
| `ServerConfig:Port` | `int` | `1234` | `ApiServer`, `ConfigManager` | Validate `1024..65535` khi lưu qua Dashboard. |
| `ServerConfig:AllowedOrigins` | `string[]` | `[]` | `ApiServer` | Trống giữ `AllowAll` để tương thích ngược. |
| `CloudConfig:CloudWsUrl` | `string?` | `null` | `CloudSocketClient` | Trống sẽ tắt chế độ Cloud. |
| `CloudConfig:BranchToken` | `string?` | `null` | `ConfigManager`, `CloudSocketClient` | Hỗ trợ plaintext cũ và prefix `dpapi:`. |
| `CloudConfig:HeartbeatIntervalSeconds` | `int` | `60` | `CloudSocketClient` | `<= 0` để tắt heartbeat. |
| `PrinterConfig:ConnectTimeoutMs` | `int` | `3000` | `PrintManager` | Timeout mở TCP (ms). |
| `PrinterConfig:SendTimeoutMs` | `int` | `5000` | `PrintManager` | Timeout gửi TCP (ms). |
| `PrinterConfig:ReceiveTimeoutMs` | `int` | `5000` | `PrintManager` | Timeout nhận TCP (ms). |
| `PrinterConfig:MaxRetries` | `int` | `3` | `PrintManager` | Số lần retry lỗi TCP tạm thời. |
| `PrinterConfig:WarmupDelayMs` | `int` | `150` | `PrintManager` | Thời gian chờ sau Wake Prefix (ms). |
| `PagerConfig:PreferredHardwareId` | `string` | `""` | `PagerManager` | Ghim USB-Serial theo Hardware ID. |
| `PagerConfig:MinIntervalMs` | `int` | `250` | `PagerManager` | Khoảng nghỉ tối thiểu giữa 2 lệnh RF (`0..2000` ms). |
| `ResilienceConfig:FailureThreshold` | `int` | `3` | `PrintQueueManager` | Số lỗi liên tiếp để mở Circuit. |
| `ResilienceConfig:OpenDurationSeconds` | `int` | `30` | `PrintQueueManager` | Thời gian giữ Circuit `Open` trước khi `HalfOpen`. |
| `ResilienceConfig:MaxDeadLetterJobs` | `int` | `100` | `PrintQueueManager` | Số bill lỗi tối đa lưu trong `dlq.json`. |
| `ResilienceConfig:FallbackPrinters` | `map<string, string[]>` | `{}` | `PrintQueueManager` | Ánh xạ máy in chính → danh sách máy phụ. |
| `UpdateConfig:Enabled` | `bool` | `true` | `AutoUpdateService` | Bật/tắt kiểm tra cập nhật nền. |
| `UpdateConfig:GitHubRepo` | `string` | `"b0yk0k4n3m/LocalPrintBridge"` | `AutoUpdateService` | Repo GitHub Releases. |
| `UpdateConfig:CheckIntervalMinutes` | `int` | `360` | `AutoUpdateService` | Chu kỳ kiểm tra (`15..10080` phút). |
| `UpdateConfig:AutoInstall` | `bool` | `false` | `AutoUpdateService` | Tự tải & áp dụng khi phát hiện bản mới. |
| `SecurityConfig:EncryptBranchToken` | `bool` | `true` | `ConfigManager` | Tự mã hóa DPAPI khi lưu `BranchToken` mới. |
| `SecurityConfig:LocalApiKey` | `string` | `""` | `ConfigManager`, `ApiServer` | Nếu khác rỗng, bắt buộc header `X-Bridge-Key`. |
| `LoggingConfig:RetentionDays` | `int` | `14` | `LogHelper` | Số ngày lưu giữ log trong `Logs/`. |

### 7.2 Dữ liệu runtime cục bộ & Ghi log

- `cache.json` (+ `.tmp`): cache idempotency `(JobId, AttemptCount)`.
- `dlq.json` (+ `.tmp`): hàng đợi bill lỗi Dead-Letter Queue.
- `updates/`: tải `.zip`, `SHA256SUMS.txt`, thư mục `staging/` và script `apply_update.cmd`.
- `LocalPrintBridge.exe.bak`: bản sao lưu do script cập nhật tạo trước khi ghi đè `.exe`.
- `Logs/`: 5 file theo ngày (`CloudLog`, `QueueError`, `ErrorLog`, `PagerLog`, `PagerErrorLog`), bảo vệ bởi whitelist `LogHelper.AllowedPrefixes` (chống path traversal) và tự xóa file cũ hơn `RetentionDays`.

---

## 8. Thiết kế Đa luồng, Độ tin cậy & Xử lý lỗi (Concurrency & Fault Tolerance)

- **WinForms STA UI Thread**: xử lý System Tray, cập nhật menu Cloud, Balloon Tip và hộp thoại cập nhật qua `BeginInvoke`.
- **Kestrel ThreadPool**: xử lý bất đồng bộ 20 route HTTP, middleware `X-Bridge-Key`.
- **Per-Printer Workers (`PriorityPrinterQueue`)**: cô lập lỗi giữa các máy in; `High > Normal > Low`; Circuit Breaker tránh treo retry; Auto-Failover chuyển bill sang máy phụ; DLQ giữ lại bill lỗi để in lại.
- **Per-COM RF Pacing (`SemaphoreSlim` + `lock`)**: tuần tự hóa và giãn cách tối thiểu `MinIntervalMs` trên từng cổng COM mà không chặn luồng trong thời gian chờ.
- **Lifecycle Shutdown (`ApiServer.Stop()`)**: gỡ event handlers, dừng `AutoUpdateService`, `PrintQueueManager`, `CloudSocketClient` (kèm hủy `_telemetryCts`), đóng sạch cổng Serial (`PagerManager.CloseAll()`), dừng Kestrel với timeout 2s.

---

## 9. Kiến trúc Triển khai & CI/CD (Deployment & Release Architecture)

- Pipeline `.github/workflows/release.yml` tự động build `win-x64` self-contained single-file từ tag `v*` (hoặc `workflow_dispatch`), luôn copy `appsettings.example.json` → `appsettings.json` để tránh lẫn token thật, nén `LocalPrintBridge-win-x64.zip` và xuất `SHA256SUMS.txt`.
- Kết hợp trực tiếp với `AutoUpdateService`: tải 2 file từ release mới nhất, xác thực `SHA256SUMS.txt`, giải nén vào `updates/staging/`, loại bỏ `appsettings.json` khỏi staging, chờ `PendingJobCount == 0` rồi chạy `apply_update.cmd` (thuần `cmd.exe`).

---

## 10. Phân tích Bảo mật (Security Analysis)

- **Cô lập mạng loopback**: chỉ bind `127.0.0.1:{Port}`.
- **CORS Origin Allowlist**: hỗ trợ `ServerConfig:AllowedOrigins` (fallback `AllowAll` nếu để trống).
- **Xác thực Local API (`X-Bridge-Key`)**: so sánh hằng thời gian bằng `CryptographicOperations.FixedTimeEquals`; bỏ qua `/api/health` và `OPTIONS`.
- **Mã hóa bí mật bằng Windows DPAPI (`DataProtectionScope.CurrentUser`)**: áp dụng tự động cho `BranchToken` mới khi `EncryptBranchToken = true` (prefix `dpapi:`).
- **Che bí mật**: log chỉ in `*** (len=...)`; `GET /api/config` luôn trả rỗng kèm cờ `hasBranchToken` / `hasLocalApiKey`.
- **Chống XSS & Path Traversal**: Dashboard render bằng `textContent`/`el()`; `GET /api/logs` và `remote_get_logs` kiểm tra whitelist prefix cố định.
- **Toàn vẹn cập nhật**: xác thực SHA256 bắt buộc trước khi giải nén và áp dụng bản mới; khởi chạy script qua `ProcessStartInfo.ArgumentList` tránh command injection.

---

## 11. Đánh giá kỹ thuật, Trạng thái khắc phục & Phát hiện rà soát `git diff` v3.0.0-smart

### 11.1 Trạng thái khắc phục các phát hiện từ bản `v2.1.0`

Toàn bộ các mục P0, P1, P2 từ đánh giá trước **đã được khắc phục hoàn toàn** trong `v3.0.0-smart`:
- Thoát sạch tài nguyên (`OnExit` → `apiServer.Stop()`), `_cacheLock` atomic temp-swap, hợp nhất 1 ACK `print_job_received` kèm `attemptCount`, parse TCP port an toàn (`1..65535`), kiểm tra đủ 4 thông số Serial COM, `app.manifest` tường minh.
- CORS `AllowedOrigins`, ẩn token trong log, bọc ngoặc kép `ExecutablePath`, `RawPrinterHelper` Unicode (`*W` + `GetPrinterW` Level 6), `/api/health`, trạng thái Cloud trên System Tray.
- `PrintViaIpAsync` bất đồng bộ, `LogHelper` rotation & whitelist, xác thực `X-Bridge-Key`, mã hóa DPAPI và bộ **49 unit tests `xUnit`**.

### 11.2 Kết quả kiểm thử hiện tại

- `dotnet build LocalPrintBridge.sln`: **0 Warning(s), 0 Error(s)**.
- `dotnet test LocalPrintBridge.sln`: **49/49 Passed** (`146 ms`).
- `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`: **Thành công**.

### 11.3 Trạng thái khắc phục các phát hiện rà soát `git diff` v3.0.0-smart

| Mức độ | Vị trí mã nguồn | Trạng thái | Ghi chú khắc phục (Phase `3E` & `3F`) |
| :---: | :--- | :---: | :--- |
| **Cao** | `PrinterStatusService.cs` | **Đã khắc phục** | Phase `3E`: xóa dòng `status.IsOnline = true;` trong nhánh `else` sau `TryDecodeEscPosStatus`; Phase `3F`: bổ sung regression test loopback TCP `DLE EOT 1 = 0x1A`. |
| **Trung bình** | `PrintManager.cs`, `PrintQueueManager.cs`, `ApiServer.cs` | **Đã khắc phục** | Phase `3E`: bỏ `readonly` 5 field `PrinterConfig`, thêm `PrintManager.ReloadConfig()` và gọi khi hot-reload (`OnConfigReloaded` & `PrintQueueManager.ReloadConfig`). |
| **Thấp** | `MainForm.cs`, `ApiServer.cs`, `CloudSocketClient.cs` | **Đã khắc phục** | Phase `3E` & `3F`: đồng bộ `trayIcon.Text = "WebPOS Print Bridge v3.0"` và fallback version `"3.0.0-smart"`. |
| **Thấp** | `CloudSocketClient.cs` | **Đã khắc phục** | Phase `3F`: bọc `SecurityHelper.UnprotectSecret(...)` cho nhánh fallback `CloudConfig:BranchToken` khi `_configManager == null`. |
| **Thấp** | `.gitignore` | **Đã khắc phục** | Phase `3F`: bổ sung `.commandcode/` vào cuối nhóm `# AI agent logs`. |
