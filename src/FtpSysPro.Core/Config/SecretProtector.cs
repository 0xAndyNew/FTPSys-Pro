using System;
using System.Security.Cryptography;
using System.Text;

namespace FtpSysPro.Core.Config
{
    public static class SecretProtector
    {
        // Entropy specific to FtpSysPro
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FtpSysPro-Secret-Entropy-2026-v1");

        public static string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
                return string.Empty;

            byte[] plainBytes = null;
            try
            {
                plainBytes = Encoding.UTF8.GetBytes(plainText);
                byte[] cipherBytes = ProtectedData.Protect(
                    plainBytes,
                    Entropy,
                    DataProtectionScope.LocalMachine);
                return Convert.ToBase64String(cipherBytes);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to protect secret data: " + ex.Message, ex);
            }
            finally
            {
                if (plainBytes != null)
                {
                    Array.Clear(plainBytes, 0, plainBytes.Length);
                }
            }
        }

        public static bool TryUnprotect(string cipherBase64, out string plainText, out Exception error)
        {
            plainText = string.Empty;
            error = null;

            if (string.IsNullOrEmpty(cipherBase64))
                return true;

            byte[] plainBytes = null;
            try
            {
                byte[] cipherBytes = Convert.FromBase64String(cipherBase64);
                plainBytes = ProtectedData.Unprotect(
                    cipherBytes,
                    Entropy,
                    DataProtectionScope.LocalMachine);
                plainText = Encoding.UTF8.GetString(plainBytes);
                return true;
            }
            catch (Exception ex)
            {
                error = ex;
                plainText = string.Empty;
                return false;
            }
            finally
            {
                if (plainBytes != null)
                {
                    Array.Clear(plainBytes, 0, plainBytes.Length);
                }
            }
        }

        public static string Unprotect(string cipherBase64)
        {
            if (TryUnprotect(cipherBase64, out var plainText, out var error))
                return plainText;

            try
            {
                Serilog.Log.Warning("[SecretProtector] Failed to decrypt protected secret (possibly migrated from another machine or corrupted): {Error}", error?.Message);
            }
            catch { }

            return string.Empty;
        }
    }
}
