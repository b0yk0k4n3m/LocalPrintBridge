using System;
using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace LocalPrintBridge
{
    public class JobCacheInfo
    {
        public DateTime ProcessedAt { get; set; }
        public int AttemptCount { get; set; }
    }

    public class PrintQueueManager
    {
        // Quản lý riêng biệt hàng đợi cho từng máy in (dựa theo IP:Port)
        private readonly ConcurrentDictionary<string, Channel<PrintRequest>> _queues;
        private readonly PrintManager _printManager;
        private Action<string, object>? _ackHandler;
        private readonly ConcurrentDictionary<string, JobCacheInfo> _processedJobs;
        private readonly string _cacheFile;

        public PrintQueueManager()
        {
            _queues = new ConcurrentDictionary<string, Channel<PrintRequest>>();
            _printManager = new PrintManager();
            _cacheFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache.json");
            _processedJobs = LoadCache();
        }

        private ConcurrentDictionary<string, JobCacheInfo> LoadCache()
        {
            try
            {
                if (File.Exists(_cacheFile))
                {
                    string json = File.ReadAllText(_cacheFile);
                    var dict = JsonSerializer.Deserialize<ConcurrentDictionary<string, JobCacheInfo>>(json);
                    if (dict != null) return dict;
                }
            }
            catch { /* Ignore */ }
            return new ConcurrentDictionary<string, JobCacheInfo>();
        }

        private void SaveCacheAtomic()
        {
            try
            {
                string tmpFile = _cacheFile + ".tmp";
                string json = JsonSerializer.Serialize(_processedJobs);
                File.WriteAllText(tmpFile, json);
                File.Move(tmpFile, _cacheFile, true);
            }
            catch { /* Ignore */ }
        }

        public void SetAckHandler(Action<string, object> ackHandler)
        {
            _ackHandler = ackHandler;
        }

        // Đẩy lệnh in vào hàng đợi của đúng máy in đó
        public async ValueTask EnqueueAsync(PrintRequest request)
        {
            if (!string.IsNullOrEmpty(request.JobId))
            {
                // Dọn dẹp cache nếu quá lớn
                if (_processedJobs.Count > 1000)
                {
                    var oldThreshold = DateTime.Now.AddHours(-1);
                    var keysToRemove = _processedJobs.Where(k => k.Value.ProcessedAt < oldThreshold).Select(k => k.Key).ToList();
                    foreach (var k in keysToRemove) _processedJobs.TryRemove(k, out _);
                }

                if (_processedJobs.TryGetValue(request.JobId, out var cachedInfo))
                {
                    // If the incoming attempt count is less than or equal to what we've already processed, it's a duplicate.
                    if (request.AttemptCount <= cachedInfo.AttemptCount)
                    {
                        // Lệnh in trùng lặp (Idempotency) -> Bỏ qua
                        return;
                    }
                }
                
                _processedJobs[request.JobId] = new JobCacheInfo { ProcessedAt = DateTime.Now, AttemptCount = request.AttemptCount };
                SaveCacheAtomic();
            }

            var targetKey = request.Target;
            if (string.IsNullOrWhiteSpace(targetKey)) targetKey = "DEFAULT";

            var channel = _queues.GetOrAdd(targetKey, key => 
            {
                var newChannel = Channel.CreateUnbounded<PrintRequest>();
                // Tự động khởi chạy 1 công nhân độc lập cho hàng đợi này
                StartProcessingChannel(key, newChannel);
                return newChannel;
            });

            await channel.Writer.WriteAsync(request);

            if (!string.IsNullOrEmpty(request.JobId))
            {
                _ackHandler?.Invoke("print_job_received", new { printJobId = request.JobId, attemptCount = request.AttemptCount });
            }
        }

        // Xử lý hàng đợi cho một máy in cụ thể (Tuần tự cho 1 máy, Song song cho nhiều máy)
        private void StartProcessingChannel(string targetKey, Channel<PrintRequest> channel)
        {
            Task.Run(async () =>
            {
                await foreach (var req in channel.Reader.ReadAllAsync())
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(req.JobId))
                        {
                            _ackHandler?.Invoke("print_job_started", new { printJobId = req.JobId, attemptCount = req.AttemptCount });
                        }

                        byte[] escPosData = Convert.FromBase64String(req.Base64Data);

                        if (req.Type.Equals("LAN", StringComparison.OrdinalIgnoreCase))
                        {
                            _printManager.PrintViaIp(req.Target, escPosData, req.PrinterLanguage);
                        }
                        else
                        {
                            _printManager.PrintViaDriver(req.Target, escPosData);
                        }

                        if (!string.IsNullOrEmpty(req.JobId))
                        {
                            _ackHandler?.Invoke("print_job_success", new { printJobId = req.JobId, attemptCount = req.AttemptCount });
                        }

                        // Nghỉ 50ms giữa 2 lệnh in liên tiếp.
                        await Task.Delay(50);
                    }
                    catch (Exception ex)
                    {
                        LogError(req.Target, ex.Message);
                        if (!string.IsNullOrEmpty(req.JobId))
                        {
                            _ackHandler?.Invoke("print_job_failed", new { printJobId = req.JobId, attemptCount = req.AttemptCount, errorMessage = ex.Message });
                        }

                        // Xóa toàn bộ hàng đợi của máy in này để tránh in dồn cục các bill lỗi khi máy in khởi động lại
                        while (channel.Reader.TryRead(out var pendingReq))
                        {
                            if (!string.IsNullOrEmpty(pendingReq.JobId))
                            {
                                _ackHandler?.Invoke("print_job_failed", new { printJobId = pendingReq.JobId, attemptCount = pendingReq.AttemptCount, errorMessage = "Hủy do máy in đang offline hoặc gặp sự cố." });
                            }
                        }
                    }
                }
            });
        }

        public void StartProcessing()
        {
            // Không cần làm gì ở đây nữa do Worker được khởi tạo tự động lúc Enqueue
        }

        private void LogError(string target, string error)
        {
            try
            {
                string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                Directory.CreateDirectory(logDir);
                string logFile = Path.Combine(logDir, $"QueueError_{DateTime.Now:yyyyMMdd}.txt");
                File.AppendAllText(logFile, $"[{DateTime.Now:HH:mm:ss}] Lỗi in tới {target}: {error}\n");
            }
            catch { /* Bỏ qua lỗi ghi log */ }
        }
    }
}