using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace LocalPrintBridge
{
    public record UpdateCheckResult(
        bool UpdateAvailable,
        string CurrentVersion,
        string LatestVersion,
        string? ZipDownloadUrl,
        string? ChecksumsDownloadUrl,
        string? ReleaseUrl,
        string? Error);

    /// <summary>
    /// Tự động kiểm tra và áp dụng bản cập nhật từ GitHub Releases (xác thực SHA256, script thuần cmd.exe).
    /// </summary>
    public class AutoUpdateService
    {
        private const string ZipAssetName = "LocalPrintBridge-win-x64.zip";
        private const string ChecksumsAssetName = "SHA256SUMS.txt";
        private const string DefaultGitHubRepo = "b0yk0k4n3m/LocalPrintBridge";

        private static readonly HttpClient Http = CreateHttpClient();

        private readonly object _lifecycleLock = new();
        private CancellationTokenSource? _loopCts;
        private Task? _loopTask;

        private bool _enabled = true;
        private string _repo = DefaultGitHubRepo;
        private int _checkIntervalMinutes = 360;
        private bool _autoInstall;

        public event Action<UpdateCheckResult>? UpdateAvailable;

        public bool Enabled => _enabled;
        public string Repository => _repo;
        public int CheckIntervalMinutes => _checkIntervalMinutes;
        public bool AutoInstall => _autoInstall;

        public AutoUpdateService()
        {
            ReloadConfig();
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("LocalPrintBridge");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        public void ReloadConfig()
        {
            try
            {
                var config = new ConfigurationBuilder()
                    .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                    .Build();

                _enabled = config.GetValue<bool>("UpdateConfig:Enabled", true);

                string repo = config.GetValue<string>("UpdateConfig:GitHubRepo") ?? string.Empty;
                _repo = string.IsNullOrWhiteSpace(repo)
                    ? DefaultGitHubRepo
                    : repo.Trim().Trim('/');

                _checkIntervalMinutes = Math.Clamp(
                    config.GetValue<int>("UpdateConfig:CheckIntervalMinutes", 360),
                    15,
                    10080);

                _autoInstall = config.GetValue<bool>("UpdateConfig:AutoInstall", false);
            }
            catch
            {
                // Giữ cấu hình mặc định nếu appsettings.json không đọc được
            }
        }

        public void Start(Func<int> getPendingJobs, Action requestAppShutdown)
        {
            lock (_lifecycleLock)
            {
                if (!_enabled || _loopCts != null) return;

                var cts = new CancellationTokenSource();
                _loopCts = cts;
                _loopTask = Task.Run(() => RunLoopAsync(getPendingJobs, requestAppShutdown, cts.Token));
            }
        }

        public void Stop()
        {
            CancellationTokenSource? cts;
            Task? task;

            lock (_lifecycleLock)
            {
                cts = _loopCts;
                task = _loopTask;
                _loopCts = null;
                _loopTask = null;
            }

            if (cts == null) return;

            try { cts.Cancel(); } catch { }

            if (task != null)
            {
                _ = task.ContinueWith(_ => cts.Dispose(), TaskScheduler.Default);
            }
            else
            {
                try { cts.Dispose(); } catch { }
            }
        }

        private async Task RunLoopAsync(Func<int> getPendingJobs, Action requestAppShutdown, CancellationToken ct)
        {
            try
            {
                // Trì hoãn 30 giây sau khi ứng dụng khởi động để tránh tranh chấp tài nguyên lúc boot
                await Task.Delay(TimeSpan.FromSeconds(30), ct);

                using var timer = new PeriodicTimer(TimeSpan.FromMinutes(_checkIntervalMinutes));
                do
                {
                    try
                    {
                        var result = await CheckForUpdateAsync(ct);
                        if (result.UpdateAvailable)
                        {
                            UpdateAvailable?.Invoke(result);

                            if (_autoInstall)
                            {
                                await ApplyUpdateAsync(getPendingJobs, requestAppShutdown, ct);
                                break;
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        LogHelper.Write("ErrorLog", $"Lỗi kiểm tra cập nhật: {ex.Message}");
                    }
                } while (await timer.WaitForNextTickAsync(ct));
            }
            catch (OperationCanceledException)
            {
                // Dừng theo yêu cầu
            }
            catch (Exception ex)
            {
                LogHelper.Write("ErrorLog", $"Vòng lặp kiểm tra cập nhật dừng: {ex.Message}");
            }
        }

        public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
        {
            string currentVersion = GetCurrentVersion();

            try
            {
                string url = $"https://api.github.com/repos/{_repo}/releases/latest";
                using var response = await Http.GetAsync(url, ct);
                if (!response.IsSuccessStatusCode)
                {
                    return new UpdateCheckResult(
                        false, currentVersion, string.Empty, null, null, null,
                        $"GitHub API trả mã {(int)response.StatusCode}");
                }

                string json = await response.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
                string releaseUrl = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString() ?? string.Empty : string.Empty;

                string? zipUrl = null;
                string? checksumsUrl = null;

                if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assetsEl.EnumerateArray())
                    {
                        string? name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                        string? downloadUrl = asset.TryGetProperty("browser_download_url", out var urlEl) ? urlEl.GetString() : null;

                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(downloadUrl)) continue;

                        if (name.Equals(ZipAssetName, StringComparison.OrdinalIgnoreCase))
                            zipUrl = downloadUrl;
                        else if (name.Equals(ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                            checksumsUrl = downloadUrl;
                    }
                }

                string latestVersion = NormalizeVersion(tagName);
                bool available = IsVersionNewer(latestVersion, currentVersion);

                return new UpdateCheckResult(
                    available,
                    currentVersion,
                    string.IsNullOrEmpty(latestVersion) ? tagName : latestVersion,
                    zipUrl,
                    checksumsUrl,
                    string.IsNullOrEmpty(releaseUrl) ? null : releaseUrl,
                    null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult(false, currentVersion, string.Empty, null, null, null, ex.Message);
            }
        }

        public async Task ApplyUpdateAsync(Func<int> getPendingJobs, Action requestAppShutdown, CancellationToken ct = default)
        {
            var check = await CheckForUpdateAsync(ct);

            if (!string.IsNullOrWhiteSpace(check.Error))
                throw new InvalidOperationException($"Không kiểm tra được bản cập nhật: {check.Error}");

            if (!check.UpdateAvailable)
                throw new InvalidOperationException("Không có bản cập nhật mới để áp dụng.");

            if (string.IsNullOrWhiteSpace(check.ZipDownloadUrl) || string.IsNullOrWhiteSpace(check.ChecksumsDownloadUrl))
                throw new InvalidOperationException("Bản phát hành thiếu file cập nhật hoặc file checksum.");

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string updatesDir = Path.Combine(baseDir, "updates");
            Directory.CreateDirectory(updatesDir);

            string zipPath = Path.Combine(updatesDir, ZipAssetName);
            string checksumsPath = Path.Combine(updatesDir, ChecksumsAssetName);
            string stagingDir = Path.Combine(updatesDir, "staging");
            string cmdPath = Path.Combine(updatesDir, "apply_update.cmd");
            string tempZip = zipPath + ".download";
            string tempChecksums = checksumsPath + ".download";

            try
            {
                await DownloadFileAsync(check.ZipDownloadUrl, tempZip, ct);
                await DownloadFileAsync(check.ChecksumsDownloadUrl, tempChecksums, ct);

                string? expectedHash = await FindExpectedSha256Async(tempChecksums, ZipAssetName);
                string actualHash = await ComputeSha256HexAsync(tempZip, ct);

                if (string.IsNullOrWhiteSpace(expectedHash) ||
                    !string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(tempZip);
                    TryDelete(tempChecksums);
                    TryDelete(zipPath);
                    throw new InvalidOperationException("Xác thực SHA256 thất bại. Đã hủy áp dụng bản cập nhật.");
                }

                File.Move(tempZip, zipPath, true);
                File.Move(tempChecksums, checksumsPath, true);
            }
            catch
            {
                TryDelete(tempZip);
                TryDelete(tempChecksums);
                throw;
            }

            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, true); } catch { }
            }
            Directory.CreateDirectory(stagingDir);
            ZipFile.ExtractToDirectory(zipPath, stagingDir, overwriteFiles: true);

            // Bảo toàn cấu hình cửa hàng: không ghi đè appsettings.json hiện có
            TryDelete(Path.Combine(stagingDir, "appsettings.json"));

            // Zero-Drop Wait: chờ mọi job đang chờ/đang xử lý hoàn tất (tối đa 30 giây)
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (getPendingJobs() > 0 && DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(500, ct);
            }

            string script = BuildUpdateScript(Process.GetCurrentProcess().Id, baseDir, stagingDir);
            File.WriteAllText(cmdPath, script, new UTF8Encoding(false));

            var startInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = updatesDir
            };
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add(cmdPath);

            try
            {
                Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Không thể khởi chạy script cập nhật: {ex.Message}", ex);
            }

            requestAppShutdown();
        }

        private static async Task DownloadFileAsync(string url, string destinationPath, CancellationToken ct)
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            await using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
            await response.Content.CopyToAsync(fs, ct);
        }

        private static async Task<string?> FindExpectedSha256Async(string checksumsPath, string assetName)
        {
            string content = await File.ReadAllTextAsync(checksumsPath);
            foreach (string rawLine in content.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;

                int separator = line.IndexOfAny(new[] { ' ', '\t' });
                if (separator <= 0) continue;

                string hash = line.Substring(0, separator).Trim();
                string fileName = line.Substring(separator).Trim().TrimStart('*').Trim();

                int slash = fileName.LastIndexOfAny(new[] { '/', '\\' });
                if (slash >= 0) fileName = fileName.Substring(slash + 1);

                if (fileName.Equals(assetName, StringComparison.OrdinalIgnoreCase))
                    return hash;
            }
            return null;
        }

        private static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken ct)
        {
            await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] hash = await SHA256.HashDataAsync(fs, ct);
            return Convert.ToHexString(hash);
        }

        private static string BuildUpdateScript(int currentPid, string baseDir, string stagingDir)
        {
            string appDir = baseDir.TrimEnd('\\', '/');
            string staging = stagingDir.TrimEnd('\\', '/');

            var sb = new StringBuilder();
            sb.Append("@echo off\r\n");
            sb.Append("setlocal\r\n");
            sb.Append($"set \"PID_TO_WAIT={currentPid}\"\r\n");
            sb.Append($"set \"APP_DIR={appDir}\"\r\n");
            sb.Append($"set \"STAGING_DIR={staging}\"\r\n");
            sb.Append(":wait_loop\r\n");
            sb.Append("tasklist /FI \"PID eq %PID_TO_WAIT%\" 2>NUL | find \"%PID_TO_WAIT%\" >NUL\r\n");
            sb.Append("if not errorlevel 1 (\r\n");
            sb.Append("    ping 127.0.0.1 -n 2 >NUL\r\n");
            sb.Append("    goto wait_loop\r\n");
            sb.Append(")\r\n");
            sb.Append("if exist \"%APP_DIR%\\LocalPrintBridge.exe\" copy /Y \"%APP_DIR%\\LocalPrintBridge.exe\" \"%APP_DIR%\\LocalPrintBridge.exe.bak\" >NUL\r\n");
            sb.Append("xcopy /E /Y /I \"%STAGING_DIR%\\*\" \"%APP_DIR%\\\" >NUL\r\n");
            sb.Append("start \"\" \"%APP_DIR%\\LocalPrintBridge.exe\"\r\n");
            sb.Append("endlocal\r\n");
            sb.Append("exit /b 0\r\n");
            return sb.ToString();
        }

        private static string GetCurrentVersion()
        {
            string raw = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? string.Empty;
            return NormalizeVersion(raw);
        }

        private static string NormalizeVersion(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            string trimmed = raw.Trim();
            if (trimmed[0] == 'v' || trimmed[0] == 'V') trimmed = trimmed.Substring(1);

            int dashIndex = trimmed.IndexOf('-');
            if (dashIndex >= 0) trimmed = trimmed.Substring(0, dashIndex);

            int plusIndex = trimmed.IndexOf('+');
            if (plusIndex >= 0) trimmed = trimmed.Substring(0, plusIndex);

            return trimmed.Trim();
        }

        private static bool IsVersionNewer(string latestVersion, string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(latestVersion)) return false;

            Version? latest = ParseVersion(latestVersion);
            if (latest != null)
            {
                Version? current = ParseVersion(currentVersion);
                if (current != null) return latest > current;
                return !string.Equals(latestVersion, currentVersion, StringComparison.OrdinalIgnoreCase);
            }

            return !string.IsNullOrWhiteSpace(currentVersion) &&
                   !string.Equals(latestVersion, currentVersion, StringComparison.OrdinalIgnoreCase);
        }

        private static Version? ParseVersion(string value)
        {
            if (!Version.TryParse(value, out var parsed)) return null;
            return new Version(
                parsed.Major,
                parsed.Minor,
                Math.Max(0, parsed.Build),
                Math.Max(0, parsed.Revision));
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
    }
}
