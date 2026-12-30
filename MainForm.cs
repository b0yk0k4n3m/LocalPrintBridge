using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocalPrintBridge
{
    public partial class MainForm : Form
    {
        private readonly NotifyIcon trayIcon;
        private readonly ContextMenuStrip trayMenu;
        private readonly ApiServer apiServer;
        private readonly ToolStripMenuItem cloudStatusMenuItem;
        private readonly ToolStripMenuItem autoStartMenuItem;
        private readonly ConcurrentDictionary<string, DateTime> _lastAlertUtc = new(StringComparer.OrdinalIgnoreCase);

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
                MessageBox.Show(
                    $"Không thể khởi động LocalPrintBridge!\n\nChi tiết: {ex.Message}\n\nVui lòng kiểm tra cấu hình hoặc Task Manager để đảm bảo không có xung đột tiến trình.",
                    "Lỗi khởi động",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Environment.Exit(1);
            }

            trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add($"Trạng thái: Đang chạy (Port {apiServer.CurrentPort})").Enabled = false;

            cloudStatusMenuItem = new ToolStripMenuItem(FormatCloudStatus(apiServer.IsCloudConfigured, apiServer.IsCloudConnected))
            {
                Enabled = false
            };
            trayMenu.Items.Add(cloudStatusMenuItem);
            trayMenu.Items.Add("-");

            // Mở Mini Web Dashboard trên trình duyệt mặc định
            trayMenu.Items.Add("Mở Bảng điều khiển (Web Dashboard)", null, OnOpenDashboard);

            // Thêm nút Khởi động cùng Windows
            autoStartMenuItem = new ToolStripMenuItem("Khởi động cùng Windows", null, OnAutoStartToggle)
            {
                Checked = IsAutoStartEnabled()
            };
            trayMenu.Items.Add(autoStartMenuItem);

            trayMenu.Items.Add("Mở file appsettings.json (Notepad)", null, OnOpenConfig);
            trayMenu.Items.Add("Kiểm tra cập nhật", null, OnCheckForUpdates);
            trayMenu.Items.Add("-");
            trayMenu.Items.Add("Thoát phần mềm", null, OnExit);

            trayIcon = new NotifyIcon
            {
                Text = "WebPOS Print Bridge v3.0"
            };

            // Sử dụng icon của ứng dụng thay vì icon mặc định Windows
            try
            {
                string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico");
                trayIcon.Icon = File.Exists(iconPath) ? new Icon(iconPath) : SystemIcons.Application;
            }
            catch
            {
                trayIcon.Icon = SystemIcons.Application;
            }

            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.DoubleClick += OnOpenDashboard;
            trayIcon.Visible = true;

            this.WindowState = FormWindowState.Minimized;
            this.ShowInTaskbar = false;

            // Đảm bảo Form có handle để BeginInvoke hoạt động dù cửa sổ luôn ẩn (SetVisibleCore(false))
            CreateHandle();
            apiServer.CloudConnectionStatusChanged += OnCloudConnectionStatusChanged;
            apiServer.PrinterStatusChanged += OnPrinterStatusChanged;
            apiServer.UpdateAvailable += OnUpdateAvailable;
            apiServer.OnShutdownRequested = () =>
            {
                if (IsDisposed || !IsHandleCreated) return;

                try
                {
                    BeginInvoke(new Action(() => OnExit(null, EventArgs.Empty)));
                }
                catch
                {
                    // Bỏ qua nếu handle đang đóng khi thoát app
                }
            };
            UpdateCloudStatusUI(apiServer.IsCloudConfigured, apiServer.IsCloudConnected);
        }

        private static string FormatCloudStatus(bool configured, bool connected)
        {
            if (!configured) return "Cloud: Chưa cấu hình (Chỉ chạy Local)";
            return connected ? "Cloud: Đã kết nối" : "Cloud: Đang kết nối / Mất kết nối";
        }

        private void OnCloudConnectionStatusChanged(bool connected)
        {
            if (IsDisposed || !IsHandleCreated) return;

            try
            {
                BeginInvoke(new Action(() => UpdateCloudStatusUI(apiServer.IsCloudConfigured, connected)));
            }
            catch
            {
                // Bỏ qua nếu handle đang đóng khi thoát app
            }
        }

        private void UpdateCloudStatusUI(bool configured, bool connected)
        {
            if (IsDisposed) return;
            cloudStatusMenuItem.Text = FormatCloudStatus(configured, connected);
        }

        private void OnPrinterStatusChanged(PrinterHealthStatus status)
        {
            if (status == null) return;

            bool isWarning = !status.IsOnline || status.IsPaperOut || status.IsCoverOpen || status.IsCutterError;
            if (!isWarning) return;

            string alertKey = $"{status.Target}|{status.Message}";
            DateTime now = DateTime.UtcNow;
            if (_lastAlertUtc.TryGetValue(alertKey, out DateTime lastAlert) &&
                (now - lastAlert).TotalSeconds < 60)
            {
                return;
            }
            _lastAlertUtc[alertKey] = now;

            if (IsDisposed || !IsHandleCreated) return;

            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    trayIcon.ShowBalloonTip(5000, $"Cảnh báo máy in: {status.Target}", status.Message, ToolTipIcon.Warning);
                }));
            }
            catch
            {
                // Bỏ qua nếu handle đang đóng khi thoát app
            }
        }

        private void OnUpdateAvailable(UpdateCheckResult result)
        {
            if (result == null) return;
            if (IsDisposed || !IsHandleCreated) return;

            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    trayIcon.ShowBalloonTip(
                        5000,
                        "Có bản cập nhật mới",
                        $"Phiên bản {result.LatestVersion} đã sẵn sàng (hiện tại {result.CurrentVersion}).",
                        ToolTipIcon.Info);
                }));
            }
            catch
            {
                // Bỏ qua nếu handle đang đóng khi thoát app
            }
        }

        private async void OnCheckForUpdates(object? sender, EventArgs e)
        {
            try
            {
                UpdateCheckResult result = await apiServer.CheckForUpdateAsync();
                if (IsDisposed) return;

                if (!string.IsNullOrWhiteSpace(result.Error))
                {
                    MessageBox.Show(
                        $"Không kiểm tra được bản cập nhật!\n{result.Error}",
                        "Kiểm tra cập nhật",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                if (!result.UpdateAvailable)
                {
                    MessageBox.Show(
                        $"Bạn đang sử dụng phiên bản mới nhất ({result.CurrentVersion}).",
                        "Kiểm tra cập nhật",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                DialogResult answer = MessageBox.Show(
                    $"Có phiên bản mới {result.LatestVersion} (phiên bản hiện tại {result.CurrentVersion}).\nBạn có muốn cập nhật ngay không?",
                    "Cập nhật phần mềm",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (answer != DialogResult.Yes) return;

                await apiServer.ApplyUpdateAsync();
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    MessageBox.Show(
                        $"Lỗi cập nhật phần mềm!\n{ex.Message}",
                        "Cập nhật phần mềm",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            }
        }

        private void EnsureAutoStartOnFirstRun()
        {
            try
            {
                // Tạo một thư mục riêng của app trong Registry để lưu trạng thái
                using RegistryKey appKey = Registry.CurrentUser.CreateSubKey("SOFTWARE\\WebPOS_PrintBridge_Settings");

                // Nếu chưa có biến "FirstRunDone", nghĩa là app mới tinh vừa tải về
                if (appKey.GetValue("FirstRunDone") == null)
                {
                    // Mở Registry quản lý khởi động của Windows
                    using RegistryKey? startupKey = Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", true);

                    // Ghi đường dẫn file .exe (bọc ngoặc kép để an toàn với khoảng trắng)
                    startupKey?.SetValue("WebPOS_PrintBridge", $"\"{Application.ExecutablePath}\"");

                    // Đánh dấu là đã xử lý xong lần đầu, các lần bật máy sau sẽ không chạy vào if này nữa
                    appKey.SetValue("FirstRunDone", "1");
                }
            }
            catch
            {
                // Bỏ qua lỗi nếu hệ điều hành bảo mật quá cao không cho ghi Registry ngầm
            }
        }

        // --- CÁC HÀM XỬ LÝ AUTO START ---
        private bool IsAutoStartEnabled()
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", false);
            return key?.GetValue("WebPOS_PrintBridge") != null;
        }

        private void OnAutoStartToggle(object? sender, EventArgs e)
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", true);
            if (key == null) return;

            if (autoStartMenuItem.Checked)
            {
                // Nếu đang bật -> Tắt đi
                key.DeleteValue("WebPOS_PrintBridge", false);
                autoStartMenuItem.Checked = false;
            }
            else
            {
                // Nếu đang tắt -> Bật lên (bọc ngoặc kép đường dẫn file .exe)
                key.SetValue("WebPOS_PrintBridge", $"\"{Application.ExecutablePath}\"");
                autoStartMenuItem.Checked = true;
            }
        }

        // Hàm mở file cấu hình cho khách
        private void OnOpenConfig(object? sender, EventArgs e)
        {
            try
            {
                string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json");
                Process.Start(new ProcessStartInfo("notepad.exe", configPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Không tìm thấy file cấu hình!\n{ex.Message}", "Lỗi");
            }
        }

        // Mở bảng điều khiển Web Dashboard cục bộ
        private void OnOpenDashboard(object? sender, EventArgs e)
        {
            try
            {
                string url = $"http://127.0.0.1:{apiServer.CurrentPort}/";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Không thể mở trình duyệt!\n{ex.Message}", "Lỗi");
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
            trayIcon.Visible = false;
            trayIcon.Dispose();

            // 2. Dừng sạch Queue, Cloud Socket, Serial COM và Kestrel HTTP
            try { apiServer.Stop(); } catch { }

            // 3. Thoát message loop để Program.Main() giải phóng Mutex sạch sẽ
            Application.Exit();
        }
    }
}
