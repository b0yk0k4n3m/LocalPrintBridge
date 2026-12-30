using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalPrintBridge
{
    /// <summary>
    /// Quản lý cấu hình appsettings.json an toàn đa luồng: đọc, che bí mật, cập nhật nguyên tử và phát sự kiện hot-reload.
    /// </summary>
    public class ConfigManager
    {
        private readonly object _lock = new();
        private readonly string _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json");

        private static readonly string[] MergeSections =
        {
            "ServerConfig", "CloudConfig", "PrinterConfig", "PagerConfig",
            "ResilienceConfig", "UpdateConfig", "SecurityConfig", "LoggingConfig"
        };

        private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

        public event Action? ConfigReloaded;

        public JsonObject ReadRawConfig()
        {
            lock (_lock)
            {
                return ReadRawConfigInternal();
            }
        }

        private JsonObject ReadRawConfigInternal()
        {
            try
            {
                if (!File.Exists(_configPath)) return new JsonObject();
                string json = File.ReadAllText(_configPath);
                if (string.IsNullOrWhiteSpace(json)) return new JsonObject();
                return JsonNode.Parse(json) as JsonObject ?? new JsonObject();
            }
            catch
            {
                return new JsonObject();
            }
        }

        public string GetBranchToken()
        {
            lock (_lock)
            {
                var raw = ReadRawConfigInternal();
                string stored = GetString(raw["CloudConfig"]?["BranchToken"]) ?? string.Empty;
                return SecurityHelper.UnprotectSecret(stored);
            }
        }

        public string GetLocalApiKey()
        {
            lock (_lock)
            {
                var raw = ReadRawConfigInternal();
                string stored = GetString(raw["SecurityConfig"]?["LocalApiKey"]) ?? string.Empty;
                return SecurityHelper.UnprotectSecret(stored);
            }
        }

        public JsonObject GetMaskedConfig()
        {
            lock (_lock)
            {
                var raw = ReadRawConfigInternal();
                JsonObject masked = JsonNode.Parse(raw.ToJsonString()) as JsonObject ?? new JsonObject();

                string rawToken = GetString(raw["CloudConfig"]?["BranchToken"]) ?? string.Empty;
                var cloud = EnsureObject(masked, "CloudConfig");
                cloud["BranchToken"] = string.Empty;
                cloud["hasBranchToken"] = !string.IsNullOrWhiteSpace(rawToken);

                string rawApiKey = GetString(raw["SecurityConfig"]?["LocalApiKey"]) ?? string.Empty;
                var security = EnsureObject(masked, "SecurityConfig");
                security["LocalApiKey"] = string.Empty;
                security["hasLocalApiKey"] = !string.IsNullOrWhiteSpace(rawApiKey);

                return masked;
            }
        }

        public (bool Saved, bool RequiresRestart, string? Error) UpdateConfig(JsonObject incoming)
        {
            (bool Saved, bool RequiresRestart, string? Error) result;

            lock (_lock)
            {
                var current = ReadRawConfigInternal();
                int oldPort = GetInt(current["ServerConfig"]?["Port"], 1234);

                var serverIncoming = incoming["ServerConfig"] as JsonObject;
                if (serverIncoming?["Port"] != null)
                {
                    if (!TryGetInt(serverIncoming["Port"]!, out int incomingPort) ||
                        incomingPort < 1024 || incomingPort > 65535)
                    {
                        return (false, false, "ServerConfig.Port phải nằm trong khoảng 1024..65535.");
                    }
                }

                var printerIncoming = incoming["PrinterConfig"] as JsonObject;
                if (printerIncoming != null)
                {
                    foreach (string field in new[] { "ConnectTimeoutMs", "SendTimeoutMs", "ReceiveTimeoutMs" })
                    {
                        if (printerIncoming[field] != null)
                        {
                            if (!TryGetInt(printerIncoming[field]!, out int v) || v <= 0)
                                return (false, false, $"PrinterConfig.{field} phải lớn hơn 0.");
                        }
                    }

                    if (printerIncoming["MaxRetries"] != null)
                    {
                        if (!TryGetInt(printerIncoming["MaxRetries"]!, out int v) || v < 1)
                            return (false, false, "PrinterConfig.MaxRetries phải lớn hơn hoặc bằng 1.");
                    }
                }

                var loggingIncoming = incoming["LoggingConfig"] as JsonObject;
                if (loggingIncoming?["RetentionDays"] != null)
                {
                    if (!TryGetInt(loggingIncoming["RetentionDays"]!, out int v) || v < 1)
                        return (false, false, "LoggingConfig.RetentionDays phải lớn hơn hoặc bằng 1.");
                }

                bool clearBranchToken = GetBoolFlag(incoming, "clearBranchToken") ||
                                        GetBoolFlag(incoming["CloudConfig"] as JsonObject, "clearBranchToken");
                bool clearLocalApiKey = GetBoolFlag(incoming, "clearLocalApiKey") ||
                                        GetBoolFlag(incoming["SecurityConfig"] as JsonObject, "clearLocalApiKey");
                bool encryptBranchToken = TryGetBool(incoming["SecurityConfig"] as JsonObject, "EncryptBranchToken")
                                          ?? TryGetBool(current["SecurityConfig"] as JsonObject, "EncryptBranchToken")
                                          ?? true;

                foreach (string sectionName in MergeSections)
                {
                    if (incoming[sectionName] is not JsonObject incomingSection)
                        continue;

                    var targetSection = EnsureObject(current, sectionName);
                    foreach (var kv in incomingSection)
                    {
                        if (kv.Key.Equals("clearBranchToken", StringComparison.OrdinalIgnoreCase) ||
                            kv.Key.Equals("clearLocalApiKey", StringComparison.OrdinalIgnoreCase) ||
                            kv.Key.Equals("hasBranchToken", StringComparison.OrdinalIgnoreCase) ||
                            kv.Key.Equals("hasLocalApiKey", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (sectionName == "CloudConfig" &&
                            kv.Key.Equals("BranchToken", StringComparison.OrdinalIgnoreCase))
                        {
                            string? newToken = GetString(kv.Value);
                            if (clearBranchToken)
                            {
                                targetSection[kv.Key] = string.Empty;
                            }
                            else if (!string.IsNullOrWhiteSpace(newToken) && !IsMaskedValue(newToken))
                            {
                                string trimmedToken = newToken.Trim();
                                targetSection[kv.Key] = encryptBranchToken
                                    ? SecurityHelper.ProtectSecret(trimmedToken)
                                    : trimmedToken;
                            }
                            continue;
                        }

                        if (sectionName == "SecurityConfig" &&
                            kv.Key.Equals("LocalApiKey", StringComparison.OrdinalIgnoreCase))
                        {
                            string? newKey = GetString(kv.Value);
                            if (clearLocalApiKey)
                            {
                                targetSection[kv.Key] = string.Empty;
                            }
                            else if (!string.IsNullOrWhiteSpace(newKey) && !IsMaskedValue(newKey))
                            {
                                targetSection[kv.Key] = newKey.Trim();
                            }
                            continue;
                        }

                        targetSection[kv.Key] = kv.Value == null ? null : JsonNode.Parse(kv.Value.ToJsonString());
                    }
                }

                if (clearBranchToken)
                {
                    EnsureObject(current, "CloudConfig")["BranchToken"] = string.Empty;
                }
                if (clearLocalApiKey)
                {
                    EnsureObject(current, "SecurityConfig")["LocalApiKey"] = string.Empty;
                }

                int newPort = GetInt(current["ServerConfig"]?["Port"], oldPort);

                string tmpPath = _configPath + ".tmp";
                string json = current.ToJsonString(WriteOptions);
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, _configPath, true);

                result = (true, oldPort != newPort, null);
            }

            if (result.Saved)
            {
                ConfigReloaded?.Invoke();
            }

            return result;
        }

        private static JsonObject EnsureObject(JsonObject root, string key)
        {
            if (root[key] is JsonObject existing)
                return existing;

            var created = new JsonObject();
            root[key] = created;
            return created;
        }

        private static bool IsMaskedValue(string value)
        {
            string trimmed = value.Trim();
            return trimmed.Length > 0 && trimmed.All(c => c == '*');
        }

        private static string? GetString(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out string? s))
                return s;
            return null;
        }

        private static int GetInt(JsonNode? node, int fallback)
        {
            return TryGetInt(node, out int value) ? value : fallback;
        }

        private static bool TryGetInt(JsonNode? node, out int value)
        {
            value = 0;
            if (node is not JsonValue jsonValue)
                return false;

            if (jsonValue.TryGetValue<int>(out value))
                return true;
            if (jsonValue.TryGetValue<long>(out long l) && l >= int.MinValue && l <= int.MaxValue)
            {
                value = (int)l;
                return true;
            }
            if (jsonValue.TryGetValue<double>(out double d) && !double.IsNaN(d) && !double.IsInfinity(d) &&
                d == Math.Floor(d) && d >= int.MinValue && d <= int.MaxValue)
            {
                value = (int)d;
                return true;
            }
            if (jsonValue.TryGetValue<string>(out string? s) && int.TryParse(s, out int parsed))
            {
                value = parsed;
                return true;
            }

            return false;
        }

        private static bool GetBoolFlag(JsonObject? obj, string key)
        {
            if (obj?[key] is not JsonValue value) return false;
            if (value.TryGetValue<bool>(out bool b)) return b;
            if (value.TryGetValue<string>(out string? s)) return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
            return false;
        }

        private static bool? TryGetBool(JsonObject? obj, string key)
        {
            if (obj?[key] is not JsonValue value) return null;
            if (value.TryGetValue<bool>(out bool b)) return b;
            if (value.TryGetValue<string>(out string? s)) return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
            return null;
        }
    }
}
