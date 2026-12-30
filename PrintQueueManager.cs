using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace LocalPrintBridge
{
    public class JobCacheInfo
    {
        public DateTime ProcessedAt { get; set; }
        public int AttemptCount { get; set; }
    }

    public class PrintQueueManager
    {
        // Hàng đợi ưu tiên cho từng máy in (High > Normal > Low)
        private class PriorityPrinterQueue
        {
            private readonly ConcurrentQueue<PrintRequest> _high = new();
            private readonly ConcurrentQueue<PrintRequest> _normal = new();
            private readonly ConcurrentQueue<PrintRequest> _low = new();
            private readonly SemaphoreSlim _signal = new(0);

            public void Enqueue(PrintRequest req)
            {
                if (req == null) return;

                if (req.Priority > 0)
                    _high.Enqueue(req);
                else if (req.Priority < 0)
                    _low.Enqueue(req);
                else
                    _normal.Enqueue(req);

                _signal.Release();
            }

            public bool TryDequeue(out PrintRequest? req)
            {
                if (_high.TryDequeue(out req)) return true;
                if (_normal.TryDequeue(out req)) return true;
                if (_low.TryDequeue(out req)) return true;
                req = null;
                return false;
            }

            public async Task WaitToReadAsync(CancellationToken ct)
            {
                await _signal.WaitAsync(ct);
            }
        }

        // Quản lý riêng biệt hàng đợi cho từng máy in (dựa theo IP:Port hoặc tên máy in)
        private readonly ConcurrentDictionary<string, PriorityPrinterQueue> _queues;
        private readonly PrintManager _printManager;
        private Action<string, object>? _ackHandler;
        private readonly ConcurrentDictionary<string, JobCacheInfo> _processedJobs;
        private readonly string _cacheFile;
        private readonly object _cacheLock = new();
        private readonly CancellationTokenSource _shutdownCts = new();

        // Circuit Breaker
        private readonly ConcurrentDictionary<string, PrinterCircuitState> _circuits = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _circuitLock = new();
        private int _failureThreshold = 3;
        private int _openDurationSeconds = 30;
        private Dictionary<string, List<string>> _fallbackPrinters = new(StringComparer.OrdinalIgnoreCase);

        // Dead-Letter Queue
        private readonly DeadLetterQueueStore _dlqStore;

        // Số lượng job đang chờ/đang xử lý trong hàng đợi (dùng cho Zero-Drop Auto-Update)
        private int _pendingJobCount;

        public int ActiveQueueCount => _queues.Count;
        public int CachedJobCount => _processedJobs.Count;
        public int DeadLetterCount => _dlqStore.Count;
        public int PendingJobCount => Math.Max(0, Volatile.Read(ref _pendingJobCount));

        public PrintQueueManager(string? cacheFilePath = null, string? dlqFilePath = null)
        {
            _queues = new ConcurrentDictionary<string, PriorityPrinterQueue>();
            _printManager = new PrintManager();
            _cacheFile = cacheFilePath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache.json");
            _dlqStore = new DeadLetterQueueStore(dlqFilePath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dlq.json"));
            _processedJobs = LoadCache();
            ReloadConfig();
        }

        public void ReloadConfig()
        {
            try
            {
                var builder = new ConfigurationBuilder()
                    .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);
                var config = builder.Build();

                _failureThreshold = Math.Max(1, config.GetValue<int>("ResilienceConfig:FailureThreshold", 3));
                _openDurationSeconds = Math.Max(5, config.GetValue<int>("ResilienceConfig:OpenDurationSeconds", 30));
                int maxDlq = Math.Max(10, config.GetValue<int>("ResilienceConfig:MaxDeadLetterJobs", 100));
                _dlqStore.SetMaxJobs(maxDlq);

                var configuredFallbacks = config.GetSection("ResilienceConfig:FallbackPrinters")
                    .Get<Dictionary<string, List<string>>>();

                var fallbacks = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                if (configuredFallbacks != null)
                {
                    foreach (var kv in configuredFallbacks)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Key)) continue;

                        var items = (kv.Value ?? new List<string>())
                            .Where(v => !string.IsNullOrWhiteSpace(v))
                            .Select(v => v.Trim())
                            .ToList();
                        fallbacks[kv.Key.Trim()] = items;
                    }
                }

                _fallbackPrinters = fallbacks;
                _printManager.ReloadConfig();
            }
            catch
            {
                // Giữ cấu hình mặc định nếu appsettings.json không đọc được
            }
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
        public ValueTask EnqueueAsync(PrintRequest request)
        {
            if (_shutdownCts.IsCancellationRequested)
                return ValueTask.CompletedTask;

            if (!string.IsNullOrEmpty(request.JobId))
            {
                lock (_cacheLock)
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
                            return ValueTask.CompletedTask;
                        }
                    }

                    _processedJobs[request.JobId] = new JobCacheInfo { ProcessedAt = DateTime.Now, AttemptCount = request.AttemptCount };
                    SaveCacheAtomic();
                }
            }

            var targetKey = request.Target;
            if (string.IsNullOrWhiteSpace(targetKey)) targetKey = "DEFAULT";

            var queue = _queues.GetOrAdd(targetKey, key =>
            {
                var newQueue = new PriorityPrinterQueue();
                // Tự động khởi chạy 1 công nhân độc lập cho hàng đợi này
                StartProcessingChannel(key, newQueue);
                return newQueue;
            });

            queue.Enqueue(request);
            Interlocked.Increment(ref _pendingJobCount);

            if (!string.IsNullOrEmpty(request.JobId))
            {
                _ackHandler?.Invoke("print_job_received", new { printJobId = request.JobId, attemptCount = request.AttemptCount });
            }

            return ValueTask.CompletedTask;
        }

        // Xử lý hàng đợi cho một máy in cụ thể (Tuần tự cho 1 máy, Song song cho nhiều máy)
        private void StartProcessingChannel(string targetKey, PriorityPrinterQueue queue)
        {
            Task.Run(async () =>
            {
                try
                {
                    while (!_shutdownCts.IsCancellationRequested)
                    {
                        await queue.WaitToReadAsync(_shutdownCts.Token);

                        while (!_shutdownCts.IsCancellationRequested && queue.TryDequeue(out var req) && req != null)
                        {
                            try
                            {
                                await ProcessJobAsync(queue, req);
                            }
                            finally
                            {
                                DecrementPending();
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested)
                {
                    // Đang tắt ứng dụng, bỏ qua
                }
                catch (Exception ex)
                {
                    LogError(targetKey, ex.Message);
                }
            });
        }

        private async Task ProcessJobAsync(PriorityPrinterQueue queue, PrintRequest req)
        {
            if (!string.IsNullOrEmpty(req.JobId))
            {
                _ackHandler?.Invoke("print_job_started", new { printJobId = req.JobId, attemptCount = req.AttemptCount });
            }

            byte[]? payloadBytes = null;
            string? decodeError = null;
            try
            {
                payloadBytes = Convert.FromBase64String(req.Base64Data);
            }
            catch (Exception ex)
            {
                decodeError = ex.Message;
            }

            if (payloadBytes == null)
            {
                string error = decodeError ?? "Base64Data không hợp lệ";
                EnqueueToDlq(req, new List<string>(), error);
                LogError(req.Target, error);
                if (!string.IsNullOrEmpty(req.JobId))
                {
                    _ackHandler?.Invoke("print_job_failed", new { printJobId = req.JobId, attemptCount = req.AttemptCount, errorMessage = error });
                }
                return;
            }

            var candidates = BuildTargetCandidates(req);
            var attemptedTargets = new List<string>();
            string? lastError = null;
            string? successTarget = null;
            bool success = false;

            foreach (var (candType, candTarget) in candidates)
            {
                if (string.IsNullOrWhiteSpace(candTarget)) continue;

                if (IsCircuitOpen(candTarget, out _))
                {
                    attemptedTargets.Add($"{candTarget} (circuit open)");
                    lastError ??= $"Mạch (circuit) của máy in {candTarget} đang mở";
                    continue;
                }

                try
                {
                    _shutdownCts.Token.ThrowIfCancellationRequested();

                    byte[] payload = payloadBytes;
                    bool isFailover = !candTarget.Equals(req.Target, StringComparison.OrdinalIgnoreCase);

                    if (isFailover && string.Equals(req.PrinterLanguage, "ESCPOS", StringComparison.OrdinalIgnoreCase))
                    {
                        byte[] prefix = Encoding.ASCII.GetBytes($"[FAILOVER FROM {req.Target}]\n");
                        payload = new byte[prefix.Length + payloadBytes.Length];
                        Buffer.BlockCopy(prefix, 0, payload, 0, prefix.Length);
                        Buffer.BlockCopy(payloadBytes, 0, payload, prefix.Length, payloadBytes.Length);
                    }

                    if (candType.Equals("LAN", StringComparison.OrdinalIgnoreCase))
                    {
                        await _printManager.PrintViaIpAsync(candTarget, payload, req.PrinterLanguage, _shutdownCts.Token);
                    }
                    else
                    {
                        _printManager.PrintViaDriver(candTarget, payload);
                    }

                    RecordSuccess(candTarget);
                    attemptedTargets.Add(candTarget);
                    successTarget = candTarget;
                    success = true;
                    break;
                }
                catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    RecordFailure(candTarget, ex.Message);
                    attemptedTargets.Add(candTarget);
                    lastError = ex.Message;
                    LogError(candTarget, ex.Message);
                }
            }

            if (success)
            {
                if (!string.IsNullOrEmpty(req.JobId))
                {
                    _ackHandler?.Invoke("print_job_success", new
                    {
                        printJobId = req.JobId,
                        attemptCount = req.AttemptCount,
                        actualTarget = successTarget,
                        isFailover = !string.Equals(successTarget, req.Target, StringComparison.OrdinalIgnoreCase)
                    });
                }

                // Nghỉ 50ms giữa 2 lệnh in liên tiếp.
                await Task.Delay(50, _shutdownCts.Token);
            }
            else
            {
                string error = lastError ?? "Không có máy in khả dụng để in";
                EnqueueToDlq(req, attemptedTargets, error);
                LogError(req.Target, error);
                if (!string.IsNullOrEmpty(req.JobId))
                {
                    _ackHandler?.Invoke("print_job_failed", new { printJobId = req.JobId, attemptCount = req.AttemptCount, errorMessage = error });
                }

                // Xả các job đang chờ phía sau của máy lỗi (chỉ xả job không còn fallback khả dụng)
                DrainPendingJobs(queue);
            }
        }

        private void DrainPendingJobs(PriorityPrinterQueue queue)
        {
            var pending = new List<PrintRequest>();
            while (queue.TryDequeue(out var pendingReq))
            {
                if (pendingReq != null) pending.Add(pendingReq);
            }

            foreach (var pendingReq in pending)
            {
                if (HasUsableFallback(pendingReq))
                {
                    queue.Enqueue(pendingReq);
                    continue;
                }

                string error = "Hủy do máy in đang offline hoặc gặp sự cố.";
                EnqueueToDlq(pendingReq, new List<string>(), error);
                DecrementPending();
                if (!string.IsNullOrEmpty(pendingReq.JobId))
                {
                    _ackHandler?.Invoke("print_job_failed", new { printJobId = pendingReq.JobId, attemptCount = pendingReq.AttemptCount, errorMessage = error });
                }
            }
        }

        private bool HasUsableFallback(PrintRequest req)
        {
            var candidates = BuildTargetCandidates(req);
            for (int i = 1; i < candidates.Count; i++)
            {
                string candTarget = candidates[i].Target;
                if (string.IsNullOrWhiteSpace(candTarget)) continue;

                if (!IsTargetUnavailable(candTarget))
                {
                    return true;
                }
            }
            return false;
        }

        private List<(string Type, string Target)> BuildTargetCandidates(PrintRequest req)
        {
            var result = new List<(string Type, string Target)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string primaryTarget = req.Target ?? string.Empty;
            string primaryType = string.IsNullOrWhiteSpace(req.Type) ? InferType(primaryTarget) : req.Type;
            result.Add((primaryType, primaryTarget));
            seen.Add(primaryTarget);

            var extraTargets = new List<string>();
            if (req.FallbackTargets != null)
            {
                extraTargets.AddRange(req.FallbackTargets);
            }

            if (!string.IsNullOrWhiteSpace(primaryTarget) &&
                _fallbackPrinters.TryGetValue(primaryTarget, out var configured) &&
                configured != null)
            {
                extraTargets.AddRange(configured);
            }

            foreach (var candidate in extraTargets)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;

                string trimmed = candidate.Trim();
                if (!seen.Add(trimmed)) continue;

                result.Add((InferType(trimmed), trimmed));
            }

            return result;
        }

        private static string InferType(string target)
        {
            string trimmed = (target ?? string.Empty).Trim();
            if (trimmed.StartsWith("usb:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("com:", StringComparison.OrdinalIgnoreCase) ||
                (!trimmed.Contains('.') && !trimmed.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
            {
                return "USB";
            }
            return "LAN";
        }

        // --- Circuit Breaker ---

        private bool IsCircuitOpen(string target, out bool isHalfOpenProbe)
        {
            isHalfOpenProbe = false;
            if (string.IsNullOrWhiteSpace(target)) return false;

            lock (_circuitLock)
            {
                if (!_circuits.TryGetValue(target, out var state)) return false;
                if (!string.Equals(state.State, "Open", StringComparison.OrdinalIgnoreCase)) return false;

                if (state.OpenedUntil.HasValue && DateTimeOffset.Now < state.OpenedUntil.Value)
                {
                    return true;
                }

                state.State = "HalfOpen";
                isHalfOpenProbe = true;
                return false;
            }
        }

        private bool IsTargetUnavailable(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return false;

            lock (_circuitLock)
            {
                if (!_circuits.TryGetValue(target, out var state)) return false;
                if (!string.Equals(state.State, "Open", StringComparison.OrdinalIgnoreCase)) return false;
                return state.OpenedUntil.HasValue && DateTimeOffset.Now < state.OpenedUntil.Value;
            }
        }

        private void RecordSuccess(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return;

            lock (_circuitLock)
            {
                var state = _circuits.GetOrAdd(target, t => new PrinterCircuitState { Target = t });
                state.ConsecutiveFailures = 0;
                state.State = "Closed";
                state.OpenedUntil = null;
                state.LastError = null;
            }
        }

        private void RecordFailure(string target, string error)
        {
            if (string.IsNullOrWhiteSpace(target)) return;

            lock (_circuitLock)
            {
                var state = _circuits.GetOrAdd(target, t => new PrinterCircuitState { Target = t });
                state.ConsecutiveFailures++;
                state.LastError = error;
                state.LastFailureAt = DateTimeOffset.Now;

                bool wasHalfOpen = string.Equals(state.State, "HalfOpen", StringComparison.OrdinalIgnoreCase);
                if (wasHalfOpen || state.ConsecutiveFailures >= _failureThreshold)
                {
                    state.State = "Open";
                    state.OpenedUntil = DateTimeOffset.Now.AddSeconds(_openDurationSeconds);
                }
            }
        }

        public List<PrinterCircuitState> GetCircuitStates()
        {
            lock (_circuitLock)
            {
                return _circuits.Values
                    .OrderBy(s => s.Target, StringComparer.OrdinalIgnoreCase)
                    .Select(s => new PrinterCircuitState
                    {
                        Target = s.Target,
                        State = s.State,
                        ConsecutiveFailures = s.ConsecutiveFailures,
                        OpenedUntil = s.OpenedUntil,
                        LastError = s.LastError,
                        LastFailureAt = s.LastFailureAt
                    })
                    .ToList();
            }
        }

        public void ResetCircuit(string? target = null)
        {
            lock (_circuitLock)
            {
                if (string.IsNullOrWhiteSpace(target))
                {
                    foreach (var state in _circuits.Values)
                    {
                        ResetCircuitStateLocked(state);
                    }
                    return;
                }

                if (_circuits.TryGetValue(target.Trim(), out var existing))
                {
                    ResetCircuitStateLocked(existing);
                }
            }
        }

        private static void ResetCircuitStateLocked(PrinterCircuitState state)
        {
            state.State = "Closed";
            state.ConsecutiveFailures = 0;
            state.OpenedUntil = null;
            state.LastError = null;
        }

        // --- Dead-Letter Queue ---

        private FailedPrintJob EnqueueToDlq(PrintRequest req, List<string> attemptedTargets, string errorMessage)
        {
            var failedJob = new FailedPrintJob
            {
                Id = Guid.NewGuid().ToString("N"),
                OriginalJobId = req.JobId,
                Type = req.Type,
                Target = req.Target,
                AttemptedTargets = attemptedTargets ?? new List<string>(),
                Base64Data = req.Base64Data,
                PrinterLanguage = string.IsNullOrWhiteSpace(req.PrinterLanguage) ? "ESCPOS" : req.PrinterLanguage,
                Priority = req.Priority,
                ErrorMessage = errorMessage ?? string.Empty,
                FailedAt = DateTimeOffset.Now,
                ReprintedCount = 0
            };

            _dlqStore.Add(failedJob);
            return failedJob;
        }

        public List<FailedPrintJob> GetFailedJobs() => _dlqStore.GetAll();

        public bool DeleteFailedJob(string id) => _dlqStore.Remove(id);

        public void ClearFailedJobs() => _dlqStore.Clear();

        public async Task<bool> ReprintDeadLetterAsync(string dlqId, string? overrideType = null, string? overrideTarget = null)
        {
            if (string.IsNullOrWhiteSpace(dlqId)) return false;

            var job = _dlqStore.GetById(dlqId.Trim());
            if (job == null) return false;

            if (!_dlqStore.IncrementReprint(job.Id)) return false;

            string target = string.IsNullOrWhiteSpace(overrideTarget) ? job.Target : overrideTarget!.Trim();
            string type = string.IsNullOrWhiteSpace(overrideType) ? job.Type : overrideType!.Trim();
            if (string.IsNullOrWhiteSpace(type))
            {
                type = InferType(target);
            }

            int nextAttempt = 1;
            if (!string.IsNullOrEmpty(job.OriginalJobId) &&
                _processedJobs.TryGetValue(job.OriginalJobId, out var cachedInfo))
            {
                nextAttempt = cachedInfo.AttemptCount + 1;
            }

            var request = new PrintRequest
            {
                JobId = job.OriginalJobId,
                Type = type,
                Target = target,
                Base64Data = job.Base64Data,
                PrinterLanguage = string.IsNullOrWhiteSpace(job.PrinterLanguage) ? "ESCPOS" : job.PrinterLanguage,
                AttemptCount = nextAttempt,
                Priority = 1
            };

            try
            {
                await EnqueueAsync(request);
                return true;
            }
            catch (Exception ex)
            {
                LogError(target, ex.Message);
                return false;
            }
        }

        public void StartProcessing()
        {
            // Worker được khởi tạo tự động lúc Enqueue
        }

        public void Stop()
        {
            if (!_shutdownCts.IsCancellationRequested)
            {
                _shutdownCts.Cancel();
            }
        }

        private void DecrementPending()
        {
            int current = Volatile.Read(ref _pendingJobCount);
            while (current > 0)
            {
                int original = Interlocked.CompareExchange(ref _pendingJobCount, current - 1, current);
                if (original == current) return;
                current = original;
            }
        }

        private void LogError(string target, string error)
        {
            LogHelper.Write("QueueError", $"Lỗi in tới {target}: {error}");
        }
    }
}
