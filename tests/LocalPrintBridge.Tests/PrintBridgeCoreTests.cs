using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using LocalPrintBridge;
using Xunit;

namespace LocalPrintBridge.Tests
{
    public class PrintBridgeCoreTests
    {
        private static string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "LocalPrintBridgeTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void SafeDelete(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
            }
            catch
            {
                // Bỏ qua dọn thư mục tạm
            }
        }

        // --- SecurityHelper ---

        [Fact]
        public void SecurityHelper_ProtectAndUnprotect_Roundtrip()
        {
            string protectedValue = SecurityHelper.ProtectSecret("branch-token-test-123");

            Assert.StartsWith("dpapi:", protectedValue);
            Assert.Equal("branch-token-test-123", SecurityHelper.UnprotectSecret(protectedValue));
        }

        [Fact]
        public void SecurityHelper_UnprotectSecret_PlaintextBackwardCompatible()
        {
            Assert.Equal("plain-token", SecurityHelper.UnprotectSecret("plain-token"));
            Assert.Equal(string.Empty, SecurityHelper.UnprotectSecret(null));
            Assert.Equal(string.Empty, SecurityHelper.UnprotectSecret(string.Empty));
        }

        [Fact]
        public void SecurityHelper_ProtectSecret_DoesNotDoubleEncrypt()
        {
            string first = SecurityHelper.ProtectSecret("secret-value");
            string second = SecurityHelper.ProtectSecret(first);

            Assert.Equal(first, second);
            Assert.Equal("secret-value", SecurityHelper.UnprotectSecret(second));
        }

        [Fact]
        public void SecurityHelper_ProtectSecret_EmptyReturnsEmpty()
        {
            Assert.Equal(string.Empty, SecurityHelper.ProtectSecret(string.Empty));
        }

        [Fact]
        public void SecurityHelper_VerifyApiKey_Cases()
        {
            Assert.True(SecurityHelper.VerifyApiKey(null, null));
            Assert.True(SecurityHelper.VerifyApiKey("anything", string.Empty));
            Assert.False(SecurityHelper.VerifyApiKey(null, "expected-key"));
            Assert.False(SecurityHelper.VerifyApiKey(string.Empty, "expected-key"));
            Assert.True(SecurityHelper.VerifyApiKey("expected-key", "expected-key"));
            Assert.False(SecurityHelper.VerifyApiKey("wrong-key", "expected-key"));
        }

        // --- PrinterStatusService ---

        [Fact]
        public void PrinterStatusService_TryDecodeEscPosStatus_OnlineFrame()
        {
            var status = new PrinterHealthStatus();
            bool decoded = PrinterStatusService.TryDecodeEscPosStatus(0x12, null, null, null, status);

            Assert.True(decoded);
            Assert.True(status.IsOnline);
            Assert.False(status.IsPaperOut);
            Assert.False(status.IsCoverOpen);
            Assert.False(status.IsCutterError);
        }

        [Fact]
        public void PrinterStatusService_TryDecodeEscPosStatus_OfflineFrame()
        {
            var status = new PrinterHealthStatus { IsOnline = true };
            bool decoded = PrinterStatusService.TryDecodeEscPosStatus(0x1A, null, null, null, status);

            Assert.True(decoded);
            Assert.False(status.IsOnline);
        }

        [Fact]
        public void PrinterStatusService_TryDecodeEscPosStatus_CoverOpenFrame()
        {
            var status = new PrinterHealthStatus();
            bool decoded = PrinterStatusService.TryDecodeEscPosStatus(0x12, 0x16, null, null, status);

            Assert.True(decoded);
            Assert.True(status.IsCoverOpen);
        }

        [Fact]
        public void PrinterStatusService_TryDecodeEscPosStatus_PaperNearEndFrame()
        {
            var status = new PrinterHealthStatus();
            bool decoded = PrinterStatusService.TryDecodeEscPosStatus(0x12, null, null, 0x1E, status);

            Assert.True(decoded);
            Assert.True(status.IsPaperNearEnd);
            Assert.False(status.IsPaperOut);
        }

        [Fact]
        public void PrinterStatusService_TryDecodeEscPosStatus_PaperOutFrames()
        {
            var statusFromN2 = new PrinterHealthStatus();
            bool decoded2 = PrinterStatusService.TryDecodeEscPosStatus(0x12, 0x32, null, null, statusFromN2);
            Assert.True(decoded2);
            Assert.True(statusFromN2.IsPaperOut);

            var statusFromN4 = new PrinterHealthStatus();
            bool decoded4 = PrinterStatusService.TryDecodeEscPosStatus(0x12, null, null, 0x72, statusFromN4);
            Assert.True(decoded4);
            Assert.True(statusFromN4.IsPaperOut);
        }

        [Fact]
        public void PrinterStatusService_TryDecodeEscPosStatus_CutterErrorFrame()
        {
            var status = new PrinterHealthStatus();
            bool decoded = PrinterStatusService.TryDecodeEscPosStatus(0x12, null, 0x1A, null, status);

            Assert.True(decoded);
            Assert.True(status.IsCutterError);
        }

        [Fact]
        public void PrinterStatusService_TryDecodeEscPosStatus_InvalidFrames()
        {
            var status = new PrinterHealthStatus();
            bool decoded = PrinterStatusService.TryDecodeEscPosStatus(0x00, 0x00, 0x00, 0x00, status);
            Assert.False(decoded);

            var statusNull = new PrinterHealthStatus();
            bool decodedNull = PrinterStatusService.TryDecodeEscPosStatus(null, null, null, null, statusNull);
            Assert.False(decodedNull);
        }

        [Fact]
        public void PrinterStatusService_DecodeWin32PrinterStatus_Paused()
        {
            var status = PrinterStatusService.DecodeWin32PrinterStatus("usb:TestPrinter", true, 0x1, 0);

            Assert.True(status.IsPaused);
            Assert.True(status.IsOnline);
            Assert.Contains("Đang tạm dừng", status.Message);
        }

        [Fact]
        public void PrinterStatusService_DecodeWin32PrinterStatus_PaperOut()
        {
            var status = PrinterStatusService.DecodeWin32PrinterStatus("TestPrinter", true, 0x10, 0);

            Assert.True(status.IsPaperOut);
            Assert.Contains("Hết giấy", status.Message);
        }

        [Fact]
        public void PrinterStatusService_DecodeWin32PrinterStatus_DoorOpen()
        {
            var status = PrinterStatusService.DecodeWin32PrinterStatus("TestPrinter", true, 0x400000, 0);

            Assert.True(status.IsCoverOpen);
            Assert.Contains("Mở nắp máy in", status.Message);
        }

        [Fact]
        public void PrinterStatusService_DecodeWin32PrinterStatus_Offline()
        {
            var status = PrinterStatusService.DecodeWin32PrinterStatus("TestPrinter", true, 0x80, 0);

            Assert.False(status.IsOnline);
            Assert.Contains("Offline", status.Message);
        }

        [Fact]
        public void PrinterStatusService_DecodeWin32PrinterStatus_NotOpened()
        {
            var status = PrinterStatusService.DecodeWin32PrinterStatus("TestPrinter", false, 0, 5);

            Assert.False(status.IsOnline);
            Assert.True(status.IsError);
            Assert.Contains("Không mở được máy in", status.Message);
            Assert.Contains("5", status.Message);
        }

        [Fact]
        public void PrinterStatusService_DecodeWin32PrinterStatus_Ready()
        {
            var status = PrinterStatusService.DecodeWin32PrinterStatus("TestPrinter", true, 0, 0);

            Assert.True(status.IsOnline);
            Assert.False(status.IsError);
            Assert.Equal("Sẵn sàng", status.Message);
        }

        // --- DeviceDiscoveryService ---

        [Theory]
        [InlineData("USB Serial Port", "USB\\VID_1A86&PID_7523 CH340", true)]
        [InlineData("CP2102 USB to UART Bridge", "USB\\VID_10C4&PID_EA60", true)]
        [InlineData("USB Serial Converter", "FTDI", true)]
        [InlineData("Prolific USB-to-Serial Comm Port", "PL2303", true)]
        [InlineData("Generic Printer", "USB\\VID_0000&PID_0000", false)]
        [InlineData("Random Device", "SILICON LABS CP210x", true)]
        public void DeviceDiscoveryService_IsLikelyPagerHardware(string friendlyName, string hardwareId, bool expected)
        {
            Assert.Equal(expected, DeviceDiscoveryService.IsLikelyPagerHardware(friendlyName, hardwareId));
        }

        [Fact]
        public void DeviceDiscoveryService_ResolveComPortFromList_PrefersExplicitPort()
        {
            var ports = new List<SerialPortInfo>
            {
                new("COM1", "USB Serial", "USB\\VID_1A86", true)
            };

            Assert.Equal("COM5", DeviceDiscoveryService.ResolveComPortFromList(ports, "  COM5  "));
        }

        [Fact]
        public void DeviceDiscoveryService_ResolveComPortFromList_ThrowsWhenEmpty()
        {
            var ports = new List<SerialPortInfo>();
            Assert.Throws<Exception>(() => DeviceDiscoveryService.ResolveComPortFromList(ports, null));
        }

        [Fact]
        public void DeviceDiscoveryService_ResolveComPortFromList_PrefersHardwareId()
        {
            var ports = new List<SerialPortInfo>
            {
                new("COM1", "Printer", "USB\\VID_0403", false),
                new("COM2", "USB Serial", "USB\\VID_1A86&PID_7523", true)
            };

            Assert.Equal("COM2", DeviceDiscoveryService.ResolveComPortFromList(ports, null, "VID_1a86"));
        }

        [Fact]
        public void DeviceDiscoveryService_ResolveComPortFromList_FallsBackToLikelyPager()
        {
            var ports = new List<SerialPortInfo>
            {
                new("COM1", "Printer", "USB\\VID_0403", false),
                new("COM3", "USB Serial", "USB\\VID_1A86", true)
            };

            Assert.Equal("COM3", DeviceDiscoveryService.ResolveComPortFromList(ports, null));
        }

        [Fact]
        public void DeviceDiscoveryService_ResolveComPortFromList_FallsBackToFirstPort()
        {
            var ports = new List<SerialPortInfo>
            {
                new("COM1", "Printer A", "USB\\VID_0001", false),
                new("COM2", "Printer B", "USB\\VID_0002", false)
            };

            Assert.Equal("COM1", DeviceDiscoveryService.ResolveComPortFromList(ports, null));
        }

        // --- DeadLetterQueueStore ---

        [Fact]
        public void DeadLetterQueueStore_RespectsMaxJobsAndOperations()
        {
            string tempDir = CreateTempDir();
            try
            {
                string dlqPath = Path.Combine(tempDir, "dlq.json");
                var store = new DeadLetterQueueStore(dlqPath, maxJobs: 2);
                DateTimeOffset now = DateTimeOffset.Now;

                store.Add(new FailedPrintJob { Id = "oldest", Target = "A", FailedAt = now.AddMinutes(-3) });
                store.Add(new FailedPrintJob { Id = "middle", Target = "B", FailedAt = now.AddMinutes(-2) });
                store.Add(new FailedPrintJob { Id = "newest", Target = "C", FailedAt = now.AddMinutes(-1) });

                Assert.Equal(2, store.Count);
                Assert.Null(store.GetById("oldest"));
                Assert.NotNull(store.GetById("middle"));
                Assert.Equal("newest", store.GetAll()[0].Id);

                Assert.True(store.IncrementReprint("middle"));
                Assert.Equal(1, store.GetById("middle")!.ReprintedCount);
                Assert.False(store.IncrementReprint("missing"));

                Assert.True(File.Exists(dlqPath));
                Assert.False(File.Exists(dlqPath + ".tmp"));

                var reloaded = new DeadLetterQueueStore(dlqPath, maxJobs: 2);
                Assert.Equal(2, reloaded.Count);
                Assert.Equal(1, reloaded.GetById("middle")!.ReprintedCount);

                Assert.True(store.Remove("middle"));
                Assert.False(store.Remove("middle"));
                Assert.Equal(1, store.Count);

                store.Clear();
                Assert.Equal(0, store.Count);
                Assert.True(File.Exists(dlqPath));
            }
            finally
            {
                SafeDelete(tempDir);
            }
        }

        [Fact]
        public void DeadLetterQueueStore_SetMaxJobsTrimsOldest()
        {
            string tempDir = CreateTempDir();
            try
            {
                string dlqPath = Path.Combine(tempDir, "dlq.json");
                var store = new DeadLetterQueueStore(dlqPath, maxJobs: 5);
                DateTimeOffset now = DateTimeOffset.Now;

                for (int i = 0; i < 5; i++)
                {
                    store.Add(new FailedPrintJob { Id = $"job-{i}", FailedAt = now.AddSeconds(-i) });
                }
                Assert.Equal(5, store.Count);

                store.SetMaxJobs(2);
                Assert.Equal(2, store.Count);
                Assert.NotNull(store.GetById("job-0"));
                Assert.NotNull(store.GetById("job-1"));
                Assert.Null(store.GetById("job-4"));
            }
            finally
            {
                SafeDelete(tempDir);
            }
        }

        // --- PrintQueueManager ---

        [Fact]
        public void PrintQueueManager_UsesIsolatedTempFilesAndResetCircuit()
        {
            string tempDir = CreateTempDir();
            var manager = new PrintQueueManager(
                Path.Combine(tempDir, "cache.json"),
                Path.Combine(tempDir, "dlq.json"));
            try
            {
                manager.ResetCircuit();
                Assert.Empty(manager.GetCircuitStates());
                Assert.Equal(0, manager.DeadLetterCount);
                Assert.Empty(manager.GetFailedJobs());
                Assert.Equal(0, manager.PendingJobCount);
            }
            finally
            {
                manager.Stop();
                SafeDelete(tempDir);
            }
        }

        [Fact]
        public async Task PrintQueueManager_InvalidBase64JobLandsInDlq()
        {
            string tempDir = CreateTempDir();
            var manager = new PrintQueueManager(
                Path.Combine(tempDir, "cache.json"),
                Path.Combine(tempDir, "dlq.json"));
            try
            {
                await manager.EnqueueAsync(new PrintRequest
                {
                    JobId = null,
                    Type = "USB",
                    Target = "usb:LBP_TEST_FAKE_PRINTER",
                    Base64Data = "!!!khong-phai-base64!!!",
                    PrinterLanguage = "ESCPOS"
                });

                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (manager.DeadLetterCount < 1 && DateTime.UtcNow < deadline)
                    await Task.Delay(25);

                Assert.Equal(1, manager.DeadLetterCount);
                List<FailedPrintJob> jobs = manager.GetFailedJobs();
                Assert.Single(jobs);
                Assert.Equal("usb:LBP_TEST_FAKE_PRINTER", jobs[0].Target);
                Assert.True(manager.DeleteFailedJob(jobs[0].Id));
                Assert.Equal(0, manager.DeadLetterCount);
            }
            finally
            {
                manager.Stop();
                SafeDelete(tempDir);
            }
        }

        // --- LogHelper ---

        [Theory]
        [InlineData("CloudLog", true)]
        [InlineData("cloudlog", true)]
        [InlineData("QueueError", true)]
        [InlineData("ErrorLog", true)]
        [InlineData("PagerLog", true)]
        [InlineData("PagerErrorLog", true)]
        [InlineData("../appsettings", false)]
        [InlineData("..\\CloudLog", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void LogHelper_IsAllowedPrefix(string? prefix, bool expected)
        {
            Assert.Equal(expected, LogHelper.IsAllowedPrefix(prefix));
        }

        [Theory]
        [InlineData("../appsettings")]
        [InlineData("..\\CloudLog")]
        [InlineData("UnknownPrefix")]
        public void LogHelper_ReadRecentLines_ThrowsOnInvalidPrefix(string prefix)
        {
            Assert.Throws<ArgumentException>(() => LogHelper.ReadRecentLines(prefix, 10));
        }

        [Fact]
        public void LogHelper_ReadRecentLines_ValidPrefixDoesNotThrow()
        {
            List<string> lines = LogHelper.ReadRecentLines("CloudLog", 5);
            Assert.NotNull(lines);
            Assert.True(lines.Count <= 5);
        }

        // --- Regression: PrinterStatusService DLE EOT offline & PrintManager ReloadConfig ---

        [Fact]
        public async Task PrinterStatusService_CheckLanStatusAsync_DleEotOfflineFrame()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            Task serverTask = Task.Run(async () =>
            {
                try
                {
                    using TcpClient server = await listener.AcceptTcpClientAsync();
                    using NetworkStream stream = server.GetStream();
                    var requestBuffer = new byte[3];

                    for (int n = 1; n <= 4; n++)
                    {
                        int readTotal = 0;
                        while (readTotal < 3)
                        {
                            int read = await stream.ReadAsync(requestBuffer.AsMemory(readTotal, 3 - readTotal));
                            if (read <= 0) return;
                            readTotal += read;
                        }

                        byte response = n == 1 ? (byte)0x1A : (byte)0x12;
                        await stream.WriteAsync(new[] { response });
                        await stream.FlushAsync();
                    }
                }
                catch
                {
                    // Bỏ qua lỗi socket khi test kết thúc
                }
            });

            try
            {
                var service = new PrinterStatusService();
                PrinterHealthStatus status = await service.CheckLanStatusAsync($"127.0.0.1:{port}", 1500);

                Assert.False(status.IsOnline);
                Assert.True(status.SensorSupported);
                Assert.Contains("Offline", status.Message);
            }
            finally
            {
                listener.Stop();
                await Task.WhenAny(serverTask, Task.Delay(3000));
            }
        }

        [Fact]
        public void PrintManager_ReloadConfig_DoesNotThrow()
        {
            var manager = new PrintManager();
            manager.ReloadConfig();
        }
    }
}
