📚 TÀI LIỆU HƯỚNG DẪN SỬ DỤNG: POS PRINT BRIDGE
POS Print Bridge là một ứng dụng chạy ngầm (Background Service) giúp kết nối hệ thống Web POS của bạn với các máy in hóa đơn (USB/LAN) tại cửa hàng một cách mượt mà, hỗ trợ in tốc độ cao và hàng đợi thông minh.

PHẦN 1: DÀNH CHO NGƯỜI SỬ DỤNG (CHỦ QUÁN / THU NGÂN)
1. Cài đặt và Khởi động
Phần mềm đã được đóng gói độc lập, không yêu cầu cài đặt thêm môi trường (.NET/Framework).

Nhận file POS_Print_Bridge.zip từ nhà cung cấp.

Giải nén thư mục này vào ổ D: hoặc ổ C:.

Nhấp đúp chuột vào file LocalPrintBridge.exe để chạy.

Lưu ý: Phần mềm sẽ KHÔNG hiện ra cửa sổ nào. Nó sẽ chạy ngầm dưới góc phải màn hình (khay hệ thống - System Tray).

2. Quản lý trạng thái và cấu hình
Nhìn xuống góc dưới cùng bên phải màn hình (gần chỗ hiển thị giờ/âm lượng), bạn sẽ thấy một biểu tượng (Icon) của phần mềm.

Click chuột phải vào Icon để xem Menu quản lý.

Trạng thái cổng: Dòng đầu tiên cho biết phần mềm đang nhận lệnh in ở Cổng (Port) số mấy (Mặc định: 1234).

Khởi động cùng Windows: Mặc định phần mềm sẽ tự chạy khi bật máy tính. Bạn có thể bật/tắt tính năng này bằng cách bấm vào dòng này trên menu.

Sửa Port (Cấu hình hệ thống): Nếu máy tính của bạn báo lỗi "Cổng 1234 bị phần mềm khác chiếm dụng", hãy bấm vào nút này. File cấu hình sẽ mở ra bằng Notepad, bạn chỉ cần sửa số 1234 thành 1235 hoặc 8080, lưu lại và khởi động lại phần mềm.

PHẦN 2: DÀNH CHO LẬP TRÌNH VIÊN (API INTEGRATION)
Phần mềm mở một Local HTTP Server trên máy khách. Frontend (Web POS) sẽ gọi trực tiếp xuống các API này qua địa chỉ http://127.0.0.1:{port}. Hỗ trợ CORS hoàn toàn.

Base URL
Plaintext
http://127.0.0.1:1234
(Lưu ý: Cổng 1234 có thể thay đổi, Frontend nên cho phép người dùng cấu hình cổng này trong giao diện Cài đặt Web POS).

1. API: Lấy danh sách máy in cục bộ
Dùng để hiển thị dropdown cho chủ quán chọn máy in (loại cắm USB) trên giao diện Web POS.

Endpoint: /api/printers

Method: GET

Response (200 OK):

JSON
[
  "Microsoft Print to PDF",
  "Xprinter XP-N160I",
  "EPSON TM-T82 Receipt"
]
2. API: Gửi lệnh in
Dùng để đẩy dữ liệu in (chuẩn ESC/POS) xuống máy in. Phần mềm đã tích hợp sẵn Hàng đợi (Queue), Frontend có thể spam hàng chục request cùng lúc mà không lo nghẽn mạng hay đè lệnh in.

Endpoint: /api/print

Method: POST

Headers: Content-Type: application/json

Payload (Body):

JSON
{
  "Type": "USB", 
  "Target": "Xprinter XP-N160I",
  "Base64Data": "G0Bce0EBMQA..."
}
Giải thích tham số:
Type (String): Loại kết nối. Chỉ nhận 2 giá trị:

"USB": In qua Driver Windows (Dùng cho máy cắm cáp USB).

"LAN": In qua cổng mạng Socket 9100 (Dùng cho máy in Bếp/Bar xa quầy).

Target (String): Mục tiêu gửi lệnh.

Nếu Type là USB: Điền chính xác Tên máy in lấy từ API /api/printers.

Nếu Type là LAN: Điền Địa chỉ IP tĩnh của máy in (VD: 192.168.1.200).

Base64Data (String): ĐÂY LÀ QUAN TRỌNG NHẤT. Bạn không gửi text HTML hay plain-text. Bạn phải gửi mảng Byte mã Hex nhị phân theo chuẩn ngôn ngữ ESC/POS, sau đó mã hóa (encode) chuỗi Byte đó thành định dạng Base64.

3. Ví dụ Code tích hợp (Javascript/Frontend)
JavaScript
// Ví dụ: Lệnh ESC/POS cắt giấy (0x1D 0x56 0x41 0x00)
const cutPaperCommand = new Uint8Array([0x1D, 0x56, 0x41, 0x00]);

// Hàm chuyển Uint8Array sang Base64
function toBase64(bytes) {
    let binary = '';
    for (let i = 0; i < bytes.byteLength; i++) {
        binary += String.fromCharCode(bytes[i]);
    }
    return window.btoa(binary);
}

// Hàm gửi lệnh in (Bắn ra máy in LAN ở Bếp)
async function printToKitchen() {
    try {
        const payload = {
            Type: "LAN",
            Target: "192.168.1.150",
            Base64Data: toBase64(cutPaperCommand)
        };

        const res = await fetch("http://127.0.0.1:1234/api/print", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify(payload)
        });

        const data = await res.json();
        console.log("Response:", data); // Sẽ trả về 200 OK: { status: "Queued" }
        
    } catch (error) {
        console.error("Lỗi: Không tìm thấy Print Bridge. Khách đã bật phần mềm chưa?", error);
    }
}
Mẹo tích hợp cho Frontend Developer
Để tạo ra chuỗi lệnh ESC/POS phức tạp (như in logo, tạo bảng, in đậm chữ, in mã QR), Frontend không nên tự viết mảng byte bằng tay. Hãy sử dụng các thư viện hỗ trợ render ESC/POS trên JS như:

escpos-encoder (NPM)

thermal-printer-encoder (NPM)

Các thư viện này sẽ giúp bạn biến một template JS thành mảng Uint8Array, sau đó bạn chỉ việc chuyển nó qua Base64 và đẩy xuống API của Print Bridge là xong!