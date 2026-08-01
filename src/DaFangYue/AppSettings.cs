using System.Collections.Generic;

namespace DaFangYue;

public sealed class AppSettings
{
	public string DefaultHomeUrl { get; set; } = AppConfig.DoubaoHomeUrl;
	public string DoubaoProxyServer { get; set; } = "";
	public string DolaProxyServer { get; set; } = "";
	public string DoubaoProxyBypassList { get; set; } = "";
	public string DolaProxyBypassList { get; set; } = "";
	public string CurrentAccountId { get; set; } = "";
	public List<AccountInfo> Accounts { get; set; } = new List<AccountInfo>();
	
	// ====== 首次运行相关 ======
	public bool HasShownFirstRunWizard { get; set; }
	public bool AgreedToTerms { get; set; }
	public string? LastVersion { get; set; }
	
	// ====== 功能开关 ======
	public bool Force15Seconds { get; set; } = false;  // 15秒强制开关
	public bool RemoveWatermarkOnDownload { get; set; } = true;
	public bool PreserveDolaSessions { get; set; } = true;
	public bool AutoLoginImportedAccounts { get; set; } = true;
	public bool AutoLoginOnStartup { get; set; } = true;
	public string FactoryRootDirectory { get; set; } = "";
	public TaskExecutionConfig TaskExecution { get; set; } = new();
	public TaskExecutionRiskState TaskExecutionRisk { get; set; } = new();
}
