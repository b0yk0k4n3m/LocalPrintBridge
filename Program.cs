using System;
using System.Threading;
using System.Windows.Forms;

namespace LocalPrintBridge
{
    internal static class Program
    {
        // Tạo một khóa độc quyền với tên duy nhất
        private static Mutex mutex = new Mutex(true, "WebPOS_PrintBridge_Unique_App");

        [STAThread]
        static void Main()
        {
            // Quan trọng: Đặt lại thư mục gốc khi khởi động cùng Windows (mặc định là C:\Windows\System32)
            System.IO.Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);

            // Kiểm tra xem đã có bản copy nào đang chạy chưa
            if (!mutex.WaitOne(TimeSpan.Zero, true))
            {
                MessageBox.Show("Phần mềm Print Bridge đang chạy!",
                                "Thông báo",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
                return; // Thoát ngay, không tạo thêm bản copy nào nữa
            }

            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());

            // Giải phóng khóa khi thoát
            mutex.ReleaseMutex();
        }
    }
}