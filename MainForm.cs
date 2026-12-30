using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.AspNetCore.Hosting.Server;
using System.Diagnostics;
using Microsoft.Win32;

namespace LocalPrintBridge
{
    public partial class MainForm : Form
    {
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private ApiServer apiServer;
        private ToolStripMenuItem autoStartMenuItem; // Thêm biến này

        public MainForm()
        {
            EnsureAutoStartOnFirstRun();

            apiServer = new ApiServer();
            try
            {
                apiServer.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Cổng máy in 9100 đang bị chiếm dụng!\n\nKhả năng rất cao là đang có một bản LocalPrintBridge khác chạy ngầm. Vui lòng kiểm tra dưới góc phải màn hình (khay hệ thống) hoặc Task Manager để tắt bản cũ trước khi bật bản mới.", "Lỗi khởi động", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.Exit(1);
            }

            trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add($"Trạng thái: Đang chạy (Port {apiServer.CurrentPort})").Enabled = false;
            trayMenu.Items.Add("-");

            // Thêm nút Khởi động cùng Windows
            autoStartMenuItem = new ToolStripMenuItem("Khởi động cùng Windows", null, OnAutoStartToggle);
            autoStartMenuItem.Checked = IsAutoStartEnabled();
            trayMenu.Items.Add(autoStartMenuItem);

            trayMenu.Items.Add("Cấu hình hệ thống (Sửa Port)", null, OnOpenConfig);
            trayMenu.Items.Add("-");
            trayMenu.Items.Add("Thoát phần mềm", null, OnExit);

            trayIcon = new NotifyIcon();
            trayIcon.Text = "WebPOS Print Bridge v2.1";
            // Sử dụng icon của ứng dụng thay vì icon mặc định Windows
            try
            {
                string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico");
                if (File.Exists(iconPath))
                    trayIcon.Icon = new Icon(iconPath);
                else
                    trayIcon.Icon = SystemIcons.Application;
            }
            catch
            {
                trayIcon.Icon = SystemIcons.Application;
            }
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.Visible = true;

            this.WindowState = FormWindowState.Minimized;
            this.ShowInTaskbar = false;
        }
        private void EnsureAutoStartOnFirstRun()
        {
            try
            {
                // Tạo một thư mục riêng của app bạn trong Registry để lưu trạng thái
                using RegistryKey appKey = Registry.CurrentUser.CreateSubKey("SOFTWARE\\WebPOS_PrintBridge_Settings");

                // Nếu chưa có biến "FirstRunDone", nghĩa là app mới tinh vừa tải về
                if (appKey.GetValue("FirstRunDone") == null)
                {
                    // Mở Registry quản lý khởi động của Windows
                    using RegistryKey startupKey = Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", true);

                    // Ghi đường dẫn file .exe vào để Windows tự bật
                    if (startupKey != null)
                    {
                        startupKey.SetValue("WebPOS_PrintBridge", Application.ExecutablePath);
                    }

                    // Đánh dấu là đã xử lý xong lần đầu, các lần bật máy sau sẽ không chạy vào if này nữa
                    appKey.SetValue("FirstRunDone", "1");
                }
            }
            catch (Exception)
            {
                // Bỏ qua lỗi nếu hệ điều hành bảo mật quá cao không cho ghi Registry ngầm
            }
        }
        // --- CÁC HÀM XỬ LÝ AUTO START ---
        private bool IsAutoStartEnabled()
        {
            using RegistryKey key = Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", false);
            return key?.GetValue("WebPOS_PrintBridge") != null;
        }

        private void OnAutoStartToggle(object? sender, EventArgs e)
        {
            using RegistryKey key = Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", true);

            if (autoStartMenuItem.Checked)
            {
                // Nếu đang bật -> Tắt đi
                key.DeleteValue("WebPOS_PrintBridge", false);
                autoStartMenuItem.Checked = false;
            }
            else
            {
                // Nếu đang tắt -> Bật lên (Lưu đường dẫn file .exe vào Registry)
                key.SetValue("WebPOS_PrintBridge", Application.ExecutablePath);
                autoStartMenuItem.Checked = true;
            }
        }
        // Hàm mở file cấu hình cho khách
        private void OnOpenConfig(object? sender, EventArgs e)
        {
            try
            {
                // Mở thẳng file appsettings.json bằng Notepad
                string configPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json");
                Process.Start(new ProcessStartInfo("notepad.exe", configPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("Không tìm thấy file cấu hình!", "Lỗi");
            }
        }

        protected override void SetVisibleCore(bool value)
        {
            // Ngăn Windows hiển thị cửa sổ lúc khởi động
            base.SetVisibleCore(false);
        }

        private void OnExit(object? sender, EventArgs e)
        {
            // 1. Dọn dẹp Icon khỏi màn hình
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
            }

            // 2. Dùng "Bàn tay sắt" ép toàn bộ ứng dụng và các luồng ngầm phải chết ngay lập tức
            Environment.Exit(0);
        }
    }
}