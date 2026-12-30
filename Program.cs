using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace LocalPrintBridge
{
    internal static class Program
    {
        private const string MutexName = "WebPOS_PrintBridge_Unique_App";

        [STAThread]
        static void Main()
        {
            // Quan trọng: Đặt lại thư mục gốc khi khởi động cùng Windows (mặc định là C:\Windows\System32)
            Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);

            using var mutex = new Mutex(false, MutexName);
            bool hasHandle = false;
            try
            {
                try
                {
                    hasHandle = mutex.WaitOne(TimeSpan.Zero, false);
                }
                catch (AbandonedMutexException)
                {
                    hasHandle = true;
                }

                if (!hasHandle)
                {
                    MessageBox.Show("Phần mềm Print Bridge đang chạy!",
                                    "Thông báo",
                                    MessageBoxButtons.OK,
                                    MessageBoxIcon.Information);
                    return;
                }

                ApplicationConfiguration.Initialize();
                Application.Run(new MainForm());
            }
            finally
            {
                if (hasHandle)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }
    }
}
