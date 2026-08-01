using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace DaFangYue;

/// <summary>
/// 功能开关提供器。
/// 授权体系已从运行链路中移除；保留这个类型只是兼容现有调用点。
/// </summary>
public class LicenseManager
{
    public class LicenseInfo
    {
        public string LicenseKey { get; set; } = "UNRESTRICTED";
        public string MachineCode { get; set; } = "";
        public LicenseType Type { get; set; } = LicenseType.Enterprise;
        public DateTime? ExpireDate { get; set; } = DateTime.MaxValue;
        public DateTime? ActivatedAt { get; set; } = DateTime.Now;
        public bool IsValid { get; set; } = true;
        public bool GraceMode { get; set; } = false;
        public string? Message { get; set; } = "unrestricted";
        public int MaxAccounts { get; set; } = int.MaxValue;
        public bool EnableWatermarkRemoval { get; set; } = true;
        public bool EnableBatchImport { get; set; } = true;
    }

    public enum LicenseType
    {
        Basic,
        Pro,
        Enterprise
    }

    public static bool IsSelfUseEdition() => true;

    public static Task<LicenseInfo> ValidateLicenseAsync(string? licenseKey = null) =>
        Task.FromResult(CreateUnrestrictedInfo());

    public static (int maxAccounts, bool watermarkRemoval, bool batchImport) GetFeatureLimits(LicenseType type) =>
        (int.MaxValue, true, true);

    public static string GenerateMachineCode()
    {
        var combined = $"{Environment.MachineName}-{Environment.UserName}-{Environment.OSVersion.Version}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(combined));
        return Convert.ToHexString(hash)[..16];
    }

    private static LicenseInfo CreateUnrestrictedInfo() =>
        new()
        {
            MachineCode = GenerateMachineCode()
        };
}
