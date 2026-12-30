using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace LocalPrintBridge
{
    public class PrinterCircuitState
    {
        public string Target { get; set; } = string.Empty;
        public string State { get; set; } = "Closed";
        public int ConsecutiveFailures { get; set; }
        public DateTimeOffset? OpenedUntil { get; set; }
        public string? LastError { get; set; }
        public DateTimeOffset? LastFailureAt { get; set; }
    }

    public class FailedPrintJob
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string? OriginalJobId { get; set; }
        public string Type { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public List<string> AttemptedTargets { get; set; } = new();
        public string Base64Data { get; set; } = string.Empty;
        public string PrinterLanguage { get; set; } = "ESCPOS";
        public int Priority { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
        public DateTimeOffset FailedAt { get; set; } = DateTimeOffset.Now;
        public int ReprintedCount { get; set; }
    }

    public class DeadLetterQueueStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        private readonly object _lock = new();
        private readonly string _filePath;
        private List<FailedPrintJob> _jobs = new();
        private int _maxJobs;

        public DeadLetterQueueStore(string? filePath = null, int maxJobs = 100)
        {
            _filePath = filePath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dlq.json");
            _maxJobs = maxJobs < 1 ? 1 : maxJobs;
            Load();
        }

        public int MaxJobs
        {
            get
            {
                lock (_lock)
                {
                    return _maxJobs;
                }
            }
        }

        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _jobs.Count;
                }
            }
        }

        public void SetMaxJobs(int maxJobs)
        {
            lock (_lock)
            {
                _maxJobs = maxJobs < 1 ? 1 : maxJobs;
                if (TrimLocked())
                {
                    SaveLocked();
                }
            }
        }

        public void Add(FailedPrintJob job)
        {
            if (job == null) return;

            lock (_lock)
            {
                _jobs.Add(job);
                TrimLocked();
                SaveLocked();
            }
        }

        public List<FailedPrintJob> GetAll()
        {
            lock (_lock)
            {
                return _jobs.OrderByDescending(j => j.FailedAt).ToList();
            }
        }

        public FailedPrintJob? GetById(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;

            lock (_lock)
            {
                return _jobs.FirstOrDefault(j => string.Equals(j.Id, id, StringComparison.OrdinalIgnoreCase));
            }
        }

        public bool IncrementReprint(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            lock (_lock)
            {
                var job = _jobs.FirstOrDefault(j => string.Equals(j.Id, id, StringComparison.OrdinalIgnoreCase));
                if (job == null) return false;

                job.ReprintedCount++;
                SaveLocked();
                return true;
            }
        }

        public bool Remove(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            lock (_lock)
            {
                int index = _jobs.FindIndex(j => string.Equals(j.Id, id, StringComparison.OrdinalIgnoreCase));
                if (index < 0) return false;

                _jobs.RemoveAt(index);
                SaveLocked();
                return true;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _jobs.Clear();
                SaveLocked();
            }
        }

        private bool TrimLocked()
        {
            bool trimmed = false;
            while (_jobs.Count > _maxJobs)
            {
                int oldestIndex = 0;
                for (int i = 1; i < _jobs.Count; i++)
                {
                    if (_jobs[i].FailedAt < _jobs[oldestIndex].FailedAt)
                    {
                        oldestIndex = i;
                    }
                }
                _jobs.RemoveAt(oldestIndex);
                trimmed = true;
            }
            return trimmed;
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_filePath)) return;

                string json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json)) return;

                var loaded = JsonSerializer.Deserialize<List<FailedPrintJob>>(json);
                if (loaded != null)
                {
                    _jobs = loaded.Where(j => j != null).ToList();
                    TrimLocked();
                }
            }
            catch
            {
                _jobs = new List<FailedPrintJob>();
            }
        }

        private void SaveLocked()
        {
            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tmpPath = _filePath + ".tmp";
                string json = JsonSerializer.Serialize(_jobs, JsonOptions);
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, _filePath, true);
            }
            catch
            {
                // Bỏ qua lỗi ghi đĩa để không chặn luồng in
            }
        }
    }
}
