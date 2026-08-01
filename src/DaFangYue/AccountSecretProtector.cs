using System;
using System.Security.Cryptography;
using System.Text;

namespace DaFangYue;

public static class AccountSecretProtector
{
	private const string CurrentPrefix = "dpapi:";
	private static readonly byte[] Entropy = SHA256.HashData(Encoding.UTF8.GetBytes("DaFangYue.AccountPassword.v2"));

	public static string Protect(string password)
	{
		if (string.IsNullOrWhiteSpace(password)) return "";

		var plainBytes = Encoding.UTF8.GetBytes(password);
		var protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
		return CurrentPrefix + Convert.ToBase64String(protectedBytes);
	}

	public static string Unprotect(string protectedPassword)
	{
		if (string.IsNullOrWhiteSpace(protectedPassword)) return "";

		if (protectedPassword.StartsWith(CurrentPrefix, StringComparison.Ordinal))
		{
			try
			{
				var protectedBytes = Convert.FromBase64String(protectedPassword[CurrentPrefix.Length..]);
				var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
				return Encoding.UTF8.GetString(plainBytes);
			}
			catch (Exception ex)
			{
				App.LogMessage("AccountSecret", $"Unprotect(dpapi) 失败(返回空): {ex.Message}");
				return "";
			}
		}

		return UnprotectLegacyMachineAes(protectedPassword);
	}

	public static bool TryMigrateLegacyToDpapi(string protectedPassword, out string migratedPassword)
	{
		migratedPassword = protectedPassword ?? "";
		if (string.IsNullOrWhiteSpace(protectedPassword)
			|| protectedPassword.StartsWith(CurrentPrefix, StringComparison.Ordinal))
			return false;

		var plainText = UnprotectLegacyMachineAes(protectedPassword);
		if (string.IsNullOrEmpty(plainText))
			return false;

		migratedPassword = Protect(plainText);
		return true;
	}

	private static string UnprotectLegacyMachineAes(string encryptedPassword)
	{
		try
		{
			var (key, iv) = GetLegacyEncryptionKeyAndIv();
			using var aes = Aes.Create();
			aes.Key = key;
			aes.IV = iv;

			var encryptedBytes = Convert.FromBase64String(encryptedPassword);
			using var decryptor = aes.CreateDecryptor();
			var decryptedBytes = decryptor.TransformFinalBlock(encryptedBytes, 0, encryptedBytes.Length);
			return Encoding.UTF8.GetString(decryptedBytes);
		}
		catch (Exception ex)
		{
			// [修复#5a] 不再无痕吞掉异常；保留返回 "" 不变（不改签名/算法）
			App.LogMessage("AccountSecret", $"UnprotectLegacyMachineAes 失败(返回空): {ex.Message}");
			return "";
		}
	}

	private static (byte[] key, byte[] iv) GetLegacyEncryptionKeyAndIv()
	{
		var machineInfo = $"{Environment.MachineName}_{Environment.UserName}_{Environment.OSVersion.Version}";
		var hash = SHA256.HashData(Encoding.UTF8.GetBytes(machineInfo));
		return (hash[0..32], hash[16..32]);
	}
}
