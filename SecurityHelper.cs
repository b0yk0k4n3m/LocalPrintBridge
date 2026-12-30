using System;
using System.Security.Cryptography;
using System.Text;

namespace LocalPrintBridge
{
    /// <summary>
    /// Tiện ích bảo mật: mã hóa bí mật bằng Windows DPAPI và kiểm tra API key hằng thời gian.
    /// </summary>
    public static class SecurityHelper
    {
        private const string DpapiPrefix = "dpapi:";

        public static string ProtectSecret(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
                return string.Empty;

            if (plainText.StartsWith(DpapiPrefix, StringComparison.Ordinal))
                return plainText;

            byte[] encrypted = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(plainText),
                null,
                DataProtectionScope.CurrentUser);

            return DpapiPrefix + Convert.ToBase64String(encrypted);
        }

        public static string UnprotectSecret(string? storedValue)
        {
            if (string.IsNullOrEmpty(storedValue))
                return string.Empty;

            if (!storedValue.StartsWith(DpapiPrefix, StringComparison.Ordinal))
                return storedValue;

            try
            {
                byte[] encrypted = Convert.FromBase64String(storedValue.Substring(DpapiPrefix.Length));
                byte[] decrypted = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(decrypted);
            }
            catch (CryptographicException ex)
            {
                LogHelper.Write("CloudLog", $"Không thể giải mã bí mật DPAPI: {ex.Message}");
                return string.Empty;
            }
            catch (FormatException ex)
            {
                LogHelper.Write("CloudLog", $"Dữ liệu bí mật DPAPI không hợp lệ: {ex.Message}");
                return string.Empty;
            }
        }

        public static bool VerifyApiKey(string? providedKey, string? expectedKey)
        {
            if (string.IsNullOrEmpty(expectedKey))
                return true;

            if (string.IsNullOrEmpty(providedKey))
                return false;

            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(providedKey),
                Encoding.UTF8.GetBytes(expectedKey));
        }
    }
}
