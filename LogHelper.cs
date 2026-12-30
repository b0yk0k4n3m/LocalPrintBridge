using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Configuration;

namespace LocalPrintBridge
{
    /// <summary>
    /// Tiện ích ghi log an toàn đa luồng (thread-safe) và tự động dọn log cũ theo RetentionDays.
    /// </summary>
    public static class LogHelper
    {
        private static readonly string[] AllowedPrefixes = { "CloudLog", "QueueError", "ErrorLog", "PagerLog", "PagerErrorLog" };
        private static readonly object _logLock = new();
        private static DateTime _lastCleanupDate = DateTime.MinValue;

        public static string[] GetAllowedPrefixes() => AllowedPrefixes.ToArray();

        public static bool IsAllowedPrefix(string? prefix)
        {
            return MatchAllowedPrefix(prefix) != null;
        }

        private static string? MatchAllowedPrefix(string? prefix)
        {
            if (string.IsNullOrWhiteSpace(prefix)) return null;
            string trimmed = prefix.Trim();
            return AllowedPrefixes.FirstOrDefault(p => p.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        public static List<string> ReadRecentLines(string prefix, int maxLines = 100)
        {
            string? canonical = MatchAllowedPrefix(prefix);
            if (canonical == null)
                throw new ArgumentException("Prefix log không hợp lệ.", nameof(prefix));

            maxLines = Math.Clamp(maxLines, 1, 500);
            var result = new List<string>();

            lock (_logLock)
            {
                try
                {
                    string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                    string logFile = Path.Combine(logDir, $"{canonical}_{DateTime.Now:yyyyMMdd}.txt");
                    if (File.Exists(logFile))
                    {
                        string[] all = File.ReadAllLines(logFile);
                        int start = Math.Max(0, all.Length - maxLines);
                        for (int i = start; i < all.Length; i++)
                            result.Add(all[i]);
                    }
                }
                catch
                {
                    // Không để lỗi đọc log làm sập luồng xử lý chính
                }
            }

            return result;
        }

        private static int GetRetentionDays()
        {
            try
            {
                var config = new ConfigurationBuilder()
                    .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                    .Build();

                int days = config.GetValue<int>("LoggingConfig:RetentionDays", 14);
                return days > 0 ? days : 14;
            }
            catch
            {
                return 14;
            }
        }

        public static void Write(string prefix, string message)
        {
            try
            {
                lock (_logLock)
                {
                    string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                    Directory.CreateDirectory(logDir);

                    string logFile = Path.Combine(logDir, $"{prefix}_{DateTime.Now:yyyyMMdd}.txt");
                    File.AppendAllText(logFile, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");

                    if (DateTime.Today > _lastCleanupDate)
                    {
                        _lastCleanupDate = DateTime.Today;
                        CleanupOldLogsInternal(logDir);
                    }
                }
            }
            catch
            {
                // Không để lỗi ghi/dọn log làm sập luồng xử lý chính
            }
        }

        public static void CleanupOldLogs()
        {
            try
            {
                lock (_logLock)
                {
                    string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                    if (!Directory.Exists(logDir)) return;

                    _lastCleanupDate = DateTime.Today;
                    CleanupOldLogsInternal(logDir);
                }
            }
            catch
            {
                // Bỏ qua lỗi dọn log
            }
        }

        private static void CleanupOldLogsInternal(string logDir)
        {
            int retentionDays = GetRetentionDays();
            DateTime cutoff = DateTime.Now.AddDays(-retentionDays);

            foreach (string file in Directory.GetFiles(logDir, "*.txt"))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < cutoff)
                    {
                        File.Delete(file);
                    }
                }
                catch
                {
                    // Bỏ qua nếu file đang bị khóa
                }
            }
        }
    }
}
