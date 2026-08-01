using System;
using System.Security.Cryptography;
using System.Text;

namespace DaFangYue;

public static class LocalSecretStore
{
    private const string CurrentPrefix = "dpapi:";
    private static readonly byte[] Entropy = SHA256.HashData(Encoding.UTF8.GetBytes("DaFangYue.LocalSecretStore.v1"));

    public static string Protect(string secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) return "";

        var plainBytes = Encoding.UTF8.GetBytes(secret);
        var protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
        return CurrentPrefix + Convert.ToBase64String(protectedBytes);
    }

    public static string Unprotect(string storedSecret, out bool needsRewrite)
    {
        needsRewrite = false;
        if (string.IsNullOrWhiteSpace(storedSecret)) return "";

        if (!storedSecret.StartsWith(CurrentPrefix, StringComparison.Ordinal))
        {
            // [修复#5b] 未知格式（无 dpapi: 前缀）按明文返回并标记需重写；
            // 该分支假设存储的是未加密的明文，便于排查，不改变返回值。
            App.LogMessage("LocalSecretStore", "Unprotect 遇到未知格式(无 dpapi: 前缀)，按明文返回并标记 needsRewrite=true");
            needsRewrite = true;
            return storedSecret.Trim();
        }

        try
        {
            var protectedBytes = Convert.FromBase64String(storedSecret[CurrentPrefix.Length..]);
            var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (Exception ex)
        {
            App.LogException("LocalSecretStore.Unprotect", ex);
            return "";
        }
    }
}
