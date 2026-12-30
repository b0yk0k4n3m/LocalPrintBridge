# LocalPrintBridge (WebPOS Print Bridge v2.1)

![.NET 8](https://img.shields.io/badge/.NET-8.0--windows-512BD4?logo=dotnet&logoColor=white)
![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?logo=windows&logoColor=white)
![Version](https://img.shields.io/badge/Version-2.1.0--pager-16a34a)

**LocalPrintBridge** là ứng dụng Windows chạy ngầm (System Tray) xây dựng trên **.NET 8 (WinForms + ASP.NET Core)**, đóng vai trò cầu nối giữa hệ thống **MiniERP / WebPOS** với các thiết bị ngoại vi tại cửa hàng:

- Máy in hóa đơn / tem nhãn qua **USB (Windows Driver RAW)** và **LAN/Wi-Fi (TCP/IP port 9100)** với định dạng **ESC/POS** & **TSPL**.
- Trạm in tự động từ đám mây (**Autonomous Cloud Print Station**) thông qua **Socket.IO**.
- Bộ gọi **thẻ rung (Pager)** qua cổng **Serial (COM Port)**.

---

## Tải bản phát hành (Download)

- **Tải trực tiếp bản mới nhất (Windows x64):** [LocalPrintBridge-win-x64.zip](https://github.com/b0yk0k4n3m/LocalPrintBridge/releases/latest/download/LocalPrintBridge-win-x64.zip)
- **Trang danh sách Releases:** https://github.com/b0yk0k4n3m/LocalPrintBridge/releases/latest

Gói `.zip` được build tự động bằng GitHub Actions, gồm `LocalPrintBridge.exe` (self-contained, không cần cài sẵn .NET Runtime), `appsettings.json` (mẫu), `readme.md` và mã kiểm tra `SHA256SUMS.txt` đi kèm trong bản phát hành.

---

## Tính năng chính

- **Local HTTP API Server** (`http://127.0.0.1:1234`, bật CORS toàn phần): WebPOS có thể lấy danh sách máy in, cổng COM, gửi lệnh in hoặc rung thẻ trực tiếp từ trình duyệt.
- **Autonomous Cloud Print Station (Socket.IO)**: Kết nối tới Backend bằng `BranchToken`, nhận sự kiện `print_job` theo batch, gửi ACK đầy đủ 4 trạng thái (`print_job_received`, `print_job_started`, `print_job_success`, `print_job_failed`), và tự động cảnh báo khi trùng trạm in trong cùng chi nhánh (`print_station_rejected`).
- **Hàng đợi thông minh theo từng máy in (`PrintQueueManager`)**:
  - Xử lý **tuần tự** cho cùng một máy in (nghỉ `50ms` giữa 2 lệnh in liên tiếp) và **song song** giữa nhiều máy in khác nhau.
  - Chống in trùng (**Idempotency**) theo cặp `JobId` + `AttemptCount`, lưu bền vững ra file `cache.json` (ghi nguyên tử qua `cache.json.tmp`, tự dọn mục cũ hơn 1 giờ khi vượt `1000` bản ghi).
  - Khi một máy in gặp lỗi/offline, tự động hủy các lệnh đang chờ phía sau của đúng máy in đó để tránh in dồn cục khi máy bật lại.
- **In LAN/USB ổn định**:
  - **LAN (`TCP/9100`)**: Bật `NoDelay`, gửi *Wake Prefix* trước khi in (`\n\n` cho ESC/POS, `0x00 0x20` cho TSPL), chờ *Warmup Delay*, và tự động *retry* (cách nhau `1.5s`) khi gặp lỗi rớt mạng tạm thời (`TimedOut`, `ConnectionRefused`, `ConnectionReset`, `HostUnreachable`).
  - **USB (Driver Windows)**: Gửi dữ liệu thô (`RAW`) trực tiếp qua Win32 API `winspool.Drv` và giải phóng bộ nhớ unmanaged an toàn.
- **Hỗ trợ thẻ rung qua cổng Serial COM (`PagerManager`)**: Liệt kê cổng COM, tự động phát hiện cổng đầu tiên nếu không chỉ định, cache kết nối mở theo cổng (thread-safe) và đóng sạch khi thoát ứng dụng.
- **Chạy ngầm System Tray tiện lợi**: Đảm bảo chỉ 1 tiến trình chạy bằng Mutex (`WebPOS_PrintBridge_Unique_App`), tự đăng ký khởi động cùng Windows ở lần chạy đầu tiên (`HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run`).

---

## Cấu trúc dự án

| File | Vai trò |
| :--- | :--- |
| `Program.cs` | Điểm vào ứng dụng, đặt lại thư mục gốc, kiểm tra Mutex chống chạy trùng và mở `MainForm`. |
| `MainForm.cs` | Giao diện khay hệ thống (System Tray), menu ngữ cảnh, bật/tắt khởi động cùng Windows và mở `appsettings.json`. |
| `ApiServer.cs` | Khởi chạy ASP.NET Core Minimal API (`http://127.0.0.1:{Port}`), cấu hình CORS, khởi động queue và `CloudSocketClient`. |
| `CloudSocketClient.cs` | Kết nối Socket.IO lên Cloud bằng `BranchToken`, nhận `print_job`, xử lý `print_station_rejected` và gửi ACK. |
| `PrintQueueManager.cs` | Quản lý hàng đợi `Channel` riêng theo từng máy in, chống in trùng với `cache.json` và ghi log lỗi hàng đợi. |
| `PrintManager.cs` | Lấy danh sách máy in Windows, gửi lệnh in LAN (`TCP/9100` + Wake Prefix + retry) và USB (`RawPrinterHelper`). |
| `RawPrinterHelper.cs` | P/Invoke gọi `winspool.Drv` (`OpenPrinter`, `StartDocPrinter`, `WritePrinter`...) để in dữ liệu thô (`RAW`). |
| `PagerManager.cs` | Quản lý danh sách cổng Serial COM, cache `SerialPort` thread-safe và gửi mảng byte điều khiển thẻ rung. |
| `appsettings.example.json` | File cấu hình mẫu (copy thành `appsettings.json` khi triển khai; file thật đã nằm trong `.gitignore`). |

---

## Hướng dẫn cài đặt & sử dụng (Cho cửa hàng / Thu ngân)

1. Giải nén gói phát hành (gồm `LocalPrintBridge.exe` và `appsettings.json`) vào thư mục cố định (ví dụ `C:\LocalPrintBridge` hoặc `D:\LocalPrintBridge`).
2. Cấu hình `CloudWsUrl` và `BranchToken` trong `appsettings.json` (nếu dùng chế độ Cloud Print Station).
3. Nhấp đúp chuột vào `LocalPrintBridge.exe`. Phần mềm chạy ngầm dưới **khay hệ thống (System Tray)** ở góc phải màn hình, không mở cửa sổ.
4. **Click chuột phải vào biểu tượng** ở khay hệ thống để mở menu quản lý:
   - **Trạng thái: Đang chạy (Port 1234)**: Hiển thị cổng Local HTTP API đang hoạt động.
   - **Khởi động cùng Windows**: Bật/tắt tự chạy khi mở máy (mặc định tự bật ở lần chạy đầu tiên).
   - **Cấu hình hệ thống (Sửa Port)**: Mở trực tiếp file `appsettings.json` bằng Notepad. Lưu lại và khởi động lại ứng dụng để áp dụng.
   - **Thoát phần mềm**: Dọn icon khỏi khay hệ thống và đóng tiến trình ngay lập tức.

---

## Cấu hình `appsettings.json`

Sao chép từ `appsettings.example.json` và điều chỉnh theo môi trường thực tế:

```json
{
  "ServerConfig": {
    "Port": 1234
  },
  "CloudConfig": {
    "CloudWsUrl": "ws://localhost:3000/dashboard",
    "BranchToken": "YOUR_BRANCH_TOKEN_HERE"
  },
  "PrinterConfig": {
    "ConnectTimeoutMs": 3000,
    "SendTimeoutMs": 5000,
    "ReceiveTimeoutMs": 5000,
    "MaxRetries": 3,
    "WarmupDelayMs": 150
  }
}
```

> Lưu ý: Mục `PrinterConfig` là tùy chọn; nếu bỏ qua, phần mềm sẽ dùng các giá trị mặc định bên dưới. Không commit `appsettings.json` chứa `BranchToken` thật lên Git.

| Khóa cấu hình | Mặc định | Mô tả |
| :--- | :--- | :--- |
| `ServerConfig:Port` | `1234` | Cổng HTTP local lắng nghe tại `http://127.0.0.1:{Port}`. |
| `CloudConfig:CloudWsUrl` | — | URL Socket.IO của Backend (vd: `ws://localhost:3000/dashboard` hoặc `wss://domain/dashboard`). |
| `CloudConfig:BranchToken` | — | Token định danh chi nhánh dùng để xác thực trạm in với Cloud. |
| `PrinterConfig:ConnectTimeoutMs` | `3000` | Thời gian chờ tối đa (ms) khi mở kết nối TCP tới máy in LAN. |
| `PrinterConfig:SendTimeoutMs` | `5000` | Timeout gửi dữ liệu TCP (ms). |
| `PrinterConfig:ReceiveTimeoutMs` | `5000` | Timeout nhận phản hồi TCP (ms). |
| `PrinterConfig:MaxRetries` | `3` | Số lần thử lại tối đa khi kết nối máy in LAN gặp lỗi tạm thời. |
| `PrinterConfig:WarmupDelayMs` | `150` | Thời gian chờ (ms) sau khi gửi *Wake Prefix* để đánh thức máy in ngủ đông. |

---

## Tài liệu Local HTTP API

Base URL mặc định: `http://127.0.0.1:1234` (tất cả endpoint đều bật CORS).

### 1. `GET /api/printers` — Lấy danh sách máy in Windows

- **Response (`200 OK`)**:

```json
[
  "Microsoft Print to PDF",
  "Xprinter XP-N160I",
  "EPSON TM-T82 Receipt"
]
```

### 2. `POST /api/print` — Gửi lệnh in vào hàng đợi

- **Request Body (`application/json`)**:

```json
{
  "JobId": "job-001",
  "Type": "LAN",
  "Target": "192.168.1.150:9100",
  "Base64Data": "G0Bce0EBMQA=",
  "PrinterLanguage": "ESCPOS",
  "AttemptCount": 1
}
```

| Trường | Bắt buộc | Mô tả |
| :--- | :---: | :--- |
| `JobId` | Không | Mã lệnh in để kiểm tra idempotency và gửi ACK (nếu có). |
| `Type` | Có | `"LAN"` (TCP/IP port `9100`) hoặc `"USB"` (Windows Printer Driver). Nếu gửi `"LAN"` nhưng `Target` không chứa dấu `.` và không bắt đầu bằng `http`, hệ thống tự động chuyển về `"USB"` (và cắt hậu tố `:9100` nếu có). |
| `Target` | Có | Với `LAN`: IP hoặc `IP:Port` (mặc định port `9100`). Với `USB`: Tên máy in lấy từ `/api/printers` (hỗ trợ tiền tố `usb:`). |
| `Base64Data` | Có | Mảng byte nhị phân thô (`ESC/POS` hoặc `TSPL`) đã mã hóa Base64. |
| `PrinterLanguage` | Không | `"ESCPOS"` (mặc định) hoặc `"TSPL"`. |
| `AttemptCount` | Không | Số lần thử của job (mặc định `1`). Dùng cùng `JobId` để chống in lặp. |

- **Response (`200 OK`)**:

```json
{
  "status": "Queued",
  "message": "Lệnh in đã được đưa vào hàng đợi thành công"
}
```

- **Ví dụ JavaScript (gửi lệnh cắt giấy ESC/POS)**:

```javascript
const cutPaperCommand = new Uint8Array([0x1D, 0x56, 0x41, 0x00]);

function toBase64(bytes) {
  let binary = "";
  for (let i = 0; i < bytes.byteLength; i++) {
    binary += String.fromCharCode(bytes[i]);
  }
  return window.btoa(binary);
}

const res = await fetch("http://127.0.0.1:1234/api/print", {
  method: "POST",
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({
    Type: "LAN",
    Target: "192.168.1.150:9100",
    PrinterLanguage: "ESCPOS",
    Base64Data: toBase64(cutPaperCommand),
  }),
});

console.log(await res.json()); // { status: "Queued", message: "..." }
```

### 3. `GET /api/serial-ports` — Lấy danh sách cổng Serial COM

- **Response (`200 OK`)**:

```json
{
  "ports": ["COM3", "COM4"]
}
```

### 4. `POST /api/pager/ring` — Gửi lệnh gọi thẻ rung qua cổng COM

- **Request Body (`application/json`)**:

```json
{
  "PagerId": 12,
  "Base64Command": "AAECAwQ=",
  "ComPort": "COM3",
  "BaudRate": 9600,
  "DataBits": 8,
  "StopBits": 1,
  "Parity": "none"
}
```

| Trường | Mặc định | Mô tả |
| :--- | :--- | :--- |
| `PagerId` | — | Số thẻ rung cần gọi. |
| `Base64Command` | — | Chuỗi byte lệnh điều khiển thẻ rung mã hóa Base64 (bắt buộc). |
| `ComPort` | `null` | Tên cổng COM (vd: `"COM3"`). Nếu để trống, tự chọn cổng COM đầu tiên tìm thấy. |
| `BaudRate` | `9600` | Tốc độ truyền (baud rate). |
| `DataBits` | `8` | Số bit dữ liệu. |
| `StopBits` | `1` | Stop bits (`1` hoặc `2`). |
| `Parity` | `"none"` | `"none"`, `"even"`, `"odd"`, `"mark"`, hoặc `"space"`. |

- **Response (`200 OK`)**:

```json
{
  "status": "OK",
  "message": "Đã gửi lệnh rung thẻ #12 thành công",
  "pagerId": 12
}
```

---

## Giao thức Cloud Print Station (Socket.IO)

Khi `CloudConfig:CloudWsUrl` và `CloudConfig:BranchToken` đều được cấu hình:

- Ứng dụng tự chuyển giao thức `ws://` → `http://`, `wss://` → `https://` để tương thích handshake HTTP polling của `SocketIOClient`.
- Xác thực kết nối qua `Auth: { token: "<BranchToken>" }` với chế độ tự kết nối lại (`Reconnection = true`).

### Quy ước `printerKey`

| Định dạng `printerKey` | Loại kết nối được suy ra |
| :--- | :--- |
| `usb:TEN_MAY_IN` hoặc `com:...` | `USB` (in qua Windows Driver; tự bỏ tiền tố `usb:`) |
| `192.168.1.50:9100` (hoặc IP) | `LAN` (in qua TCP/IP; mặc định port `9100`) |

### Sự kiện nhận từ Backend

- **`print_job`**:

```json
{
  "data": [
    {
      "id": "job-uuid",
      "printerKey": "192.168.1.50:9100",
      "payload": "G0Bce0EBMQA=",
      "payloadFormat": "ESCPOS",
      "type": "KITCHEN",
      "attemptCount": 1
    }
  ]
}
```

- **`print_station_rejected`**: Phát ra khi đã có một trạm in khác trong cùng chi nhánh đang active; ứng dụng sẽ ghi log và hiển thị hộp thoại cảnh báo xung đột trạm in.

### Sự kiện ACK gửi ngược về Backend

| Sự kiện | Thời điểm gửi | Payload |
| :--- | :--- | :--- |
| `print_job_received` | Ngay khi nhận từ Socket và sau khi đưa vào hàng đợi | `{ printJobId }` / `{ printJobId, attemptCount }` |
| `print_job_started` | Bắt đầu xử lý in từ worker | `{ printJobId, attemptCount }` |
| `print_job_success` | In thành công | `{ printJobId, attemptCount }` |
| `print_job_failed` | Lỗi in hoặc job bị hủy do máy in đang lỗi/offline | `{ printJobId, attemptCount, errorMessage }` |

---

## Hướng dẫn Build & Publish (Cho Lập trình viên)

### Yêu cầu môi trường
- Windows 10/11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`net8.0-windows`)

### Chạy phát triển (Development)

```bash
# 1. Sao chép file cấu hình mẫu
copy appsettings.example.json appsettings.json

# 2. Chỉnh sửa CloudWsUrl / BranchToken / Port trong appsettings.json

# 3. Chạy ứng dụng
dotnet run
```

### Đóng gói bản phát hành độc lập (Self-Contained Single-File)

Không yêu cầu máy cửa hàng cài đặt sẵn .NET Runtime:

```bash
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

File đầu ra nằm tại `bin\Release\net8.0-windows\win-x64\publish\`.

### Phát hành tự động qua GitHub Releases

Repo đã cấu hình workflow [.github/workflows/release.yml](.github/workflows/release.yml) tự động build `win-x64` single-file, đóng gói `LocalPrintBridge-win-x64.zip` kèm `SHA256SUMS.txt` và đăng lên GitHub Releases:

```bash
# Tạo tag phiên bản mới và đẩy lên GitHub để kích hoạt build & release
git tag -a v2.1.1 -m "Release v2.1.1"
git push origin v2.1.1
```

Hoặc chạy thủ công trên GitHub tại tab **Actions → Build & Release LocalPrintBridge → Run workflow** và nhập tag phiên bản mong muốn.

---

## Ghi log & Xử lý sự cố thường gặp

Ứng dụng tạo thư mục `Logs/` và file `cache.json` ngay cạnh `LocalPrintBridge.exe`:

| File | Nội dung |
| :--- | :--- |
| `Logs/CloudLog_yyyyMMdd.txt` | Trạng thái kết nối Cloud Socket.IO, lệnh `print_job` nhận về và lỗi xử lý. |
| `Logs/ErrorLog_yyyyMMdd.txt` | Lỗi khi đẩy request từ `/api/print` vào hàng đợi. |
| `Logs/QueueError_yyyyMMdd.txt` | Lỗi xảy ra trong quá trình gửi lệnh tới máy in LAN/USB. |
| `Logs/PagerLog_yyyyMMdd.txt` | Lịch sử byte hex đã gửi ra cổng COM (thẻ rung). |
| `Logs/PagerErrorLog_yyyyMMdd.txt` | Lỗi khi mở cổng COM hoặc gửi lệnh rung thẻ. |
| `cache.json` | Cache chống in trùng (`JobId` + `AttemptCount`). |

### Xử lý nhanh các lỗi phổ biến

| Triệu chứng | Nguyên nhân & Cách khắc phục |
| :--- | :--- |
| Cảnh báo `Cổng 1234 đang bị phần mềm khác chiếm dụng` | Mở menu khay hệ thống → **Cấu hình hệ thống (Sửa Port)**, đổi `ServerConfig:Port` sang cổng khác (vd: `1235`, `8080`), lưu lại và khởi động lại ứng dụng. |
| Hộp thoại `Lỗi Xung Đột Trạm In` (`print_station_rejected`) | Đang có một máy tính khác trong cùng chi nhánh chạy `LocalPrintBridge` với cùng `BranchToken`. Chỉ giữ duy nhất 1 trạm in active cho mỗi chi nhánh. |
| Không kết nối được máy in LAN (`QueueError_*.txt`) | Kiểm tra dây mạng/Wi-Fi, ping IP máy in, xác nhận đúng port `9100`, hoặc tăng `ConnectTimeoutMs` / `MaxRetries` trong `PrinterConfig`. |
| Lỗi `Cổng COMx đang bị phần mềm khác chiếm dụng!` | Đóng phần mềm khác đang mở cổng COM đó hoặc kiểm tra lại `ComPort` trong request `/api/pager/ring`. |
| Báo `Phần mềm Print Bridge đang chạy!` | Đã có sẵn tiến trình chạy ngầm dưới khay hệ thống (System Tray) hoặc trong Task Manager. |
