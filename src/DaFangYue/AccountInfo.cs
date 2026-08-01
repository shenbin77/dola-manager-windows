using System;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace DaFangYue;

public enum AccountType { Doubao, Dola }
public enum AccountLoginState { Unknown, LoggedIn, LoggedOut }

/// <summary>
/// 账号健康状态（脏数据/卡死账号安全标记）。
/// 仅由 AccountHealthScanner 在内存中标记，或由离线迁移脚本 migrate_dirtydata.ps1 写入 settings.json；
/// 源码层绝不在线改写设置文件。
/// </summary>
public enum AccountHealth
{
	Healthy = 0,
	Stuck2FA = 1,        // 卡在 Google 两步验证/人工验证挑战
	OfflineLong = 2,     // 长期离线（0 次成功恢复）
	Duplicate = 3,       // 归一化身份重复
	PathInjection = 4    // ID 含路径注入特征（3x.png / u002f / 路径分隔符）
}

public sealed class AccountInfo : INotifyPropertyChanged
{
	public string Id { get; set; } = Guid.NewGuid().ToString("N");
	private string _name = "";
	public string Name
	{
		get => _name;
		set
		{
			if (_name == value) return;
			_name = value;
			OnPropertyChanged(nameof(Name));
			OnPropertyChanged(nameof(StatusSummary));
		}
	}
	private AccountType _type = AccountType.Doubao;
	public AccountType Type
	{
		get => _type;
		set
		{
			if (_type == value) return;
			_type = value;
			OnPropertyChanged(nameof(Type));
			OnPropertyChanged(nameof(TypeDisplay));
			OnPropertyChanged(nameof(TypeColor));
			OnPropertyChanged(nameof(PlatformQuotaText));
			OnPropertyChanged(nameof(PlatformQuotaBackground));
			OnPropertyChanged(nameof(PlatformQuotaForeground));
			UpdateStatusColor();
		}
	}
	private string _lastUrl = "https://www.doubao.com";
	public string LastUrl
	{
		get => _lastUrl;
		set
		{
			if (_lastUrl == value) return;
			_lastUrl = value;
			OnPropertyChanged(nameof(LastUrl));
		}
	}
	public string DataFolder { get; set; } = "";

	/// <summary>
	/// WebView2 profile 的永久目录键。公开账号 Id 可以规范化，但该键一经建立就不改变。
	/// </summary>
	[JsonPropertyName("pk")]
	public string ProfileKey { get; set; } = "";

	[JsonIgnore]
	public string EffectiveProfileKey => string.IsNullOrWhiteSpace(ProfileKey) ? Id : ProfileKey;

	private string _encryptedPassword = "";

	/// <summary>加密存储的密码（用于自动登录辅助）</summary>
	[JsonPropertyName("ep")]
	public string EncryptedPassword
	{
		get => _encryptedPassword;
		set
		{
			_encryptedPassword = value;
			OnPropertyChanged(nameof(HasPassword));
			OnPropertyChanged(nameof(LifecycleClassification));
			OnPropertyChanged(nameof(StatusSummary));
		}
	}

	[JsonIgnore]
	public bool HasPassword => !string.IsNullOrWhiteSpace(_encryptedPassword);

	private string _verificationUrl = "";

	/// <summary>验证码/OAuth授权链接（用于自动登录）</summary>
	[JsonPropertyName("vu")]
	public string VerificationUrl
	{
		get => _verificationUrl;
		set
		{
			_verificationUrl = value;
			OnPropertyChanged(nameof(HasVerificationUrl));
			OnPropertyChanged(nameof(LifecycleClassification));
			OnPropertyChanged(nameof(StatusSummary));
		}
	}

	[JsonIgnore]
	public bool HasVerificationUrl => !string.IsNullOrWhiteSpace(_verificationUrl);

	private string _recoveryEmail = "";

	/// <summary>辅助邮箱（用于 Google 账号恢复/风控校验备注）</summary>
	[JsonPropertyName("re")]
	public string RecoveryEmail
	{
		get => _recoveryEmail;
		set { _recoveryEmail = value; OnPropertyChanged(nameof(HasRecoveryEmail)); }
	}

	[JsonIgnore]
	public bool HasRecoveryEmail => !string.IsNullOrWhiteSpace(_recoveryEmail);

	private string _autoLoginBlockedReason = "";
	private DateTime? _autoLoginBlockedAt;
	private DateTime? _autoLoginCooldownUntil;
	public static readonly TimeSpan DefaultAutoLoginBlockCooldown = TimeSpan.FromHours(2);

	/// <summary>自动登录被 Google 风控/二步验证阻断时记录原因，避免反复重试同一坏账号。</summary>
	[JsonPropertyName("albr")]
	public string AutoLoginBlockedReason
	{
		get => _autoLoginBlockedReason;
		set
		{
			if (_autoLoginBlockedReason == value) return;
			_autoLoginBlockedReason = value;
			OnPropertyChanged(nameof(AutoLoginBlockedReason));
			OnPropertyChanged(nameof(IsAutoLoginBlocked));
			OnPropertyChanged(nameof(LifecycleClassification));
			OnPropertyChanged(nameof(StatusSummary));
		}
	}

	/// <summary>Google challenge was last observed at this local time.</summary>
	[JsonPropertyName("alba")]
	public DateTime? AutoLoginBlockedAt
	{
		get => _autoLoginBlockedAt;
		set
		{
			if (_autoLoginBlockedAt == value) return;
			_autoLoginBlockedAt = value;
			OnPropertyChanged(nameof(AutoLoginBlockedAt));
			OnPropertyChanged(nameof(IsAutoLoginBlocked));
		}
	}

	/// <summary>
	/// Earliest time at which unattended login may retry this account.  The
	/// deadline is independent from the video-quota day boundary.
	/// </summary>
	[JsonPropertyName("alcu")]
	public DateTime? AutoLoginCooldownUntil
	{
		get => _autoLoginCooldownUntil;
		set
		{
			if (_autoLoginCooldownUntil == value) return;
			_autoLoginCooldownUntil = value;
			OnPropertyChanged(nameof(AutoLoginCooldownUntil));
			OnPropertyChanged(nameof(IsAutoLoginBlocked));
			OnPropertyChanged(nameof(LifecycleClassification));
			OnPropertyChanged(nameof(StatusSummary));
		}
	}

	[JsonIgnore]
	public bool IsAutoLoginBlocked => ShouldSkipAutoLogin(DateTime.Now);

	public void MarkAutoLoginBlocked(string reason, DateTime? observedAt = null, TimeSpan? cooldown = null)
	{
		var now = observedAt ?? DateTime.Now;
		AutoLoginBlockedAt = now;
		AutoLoginCooldownUntil = ComputeAutoLoginCooldownUntil(now, cooldown ?? DefaultAutoLoginBlockCooldown);
		AutoLoginBlockedReason = string.IsNullOrWhiteSpace(reason) ? "automation_blocked" : reason.Trim();
	}

	public void ClearAutoLoginBlock()
	{
		AutoLoginBlockedReason = "";
		AutoLoginBlockedAt = null;
		AutoLoginCooldownUntil = null;
	}

	/// <summary>
	/// Migrates legacy reason-only blocks into a bounded cooldown and clears a
	/// block as soon as its fixed cooldown deadline is reached.
	/// Returns true only when persisted state changed.
	/// </summary>
	public bool ClearExpiredAutoLoginBlock(DateTime now)
	{
		if (string.IsNullOrWhiteSpace(_autoLoginBlockedReason))
		{
			if (!_autoLoginBlockedAt.HasValue && !_autoLoginCooldownUntil.HasValue) return false;
			ClearAutoLoginBlock();
			return true;
		}

		if (!_autoLoginBlockedAt.HasValue || !_autoLoginCooldownUntil.HasValue)
		{
			AutoLoginBlockedAt = now;
			AutoLoginCooldownUntil = ComputeAutoLoginCooldownUntil(now, DefaultAutoLoginBlockCooldown);
			return true;
		}

		if (now >= _autoLoginCooldownUntil.Value)
		{
			ClearAutoLoginBlock();
			return true;
		}

		return false;
	}

	public bool ShouldSkipAutoLogin(DateTime now)
	{
		if (string.IsNullOrWhiteSpace(_autoLoginBlockedReason)) return false;
		// Legacy reason-only records remain blocked until the caller normalizes
		// them with ClearExpiredAutoLoginBlock; that operation bounds them to 2h.
		if (!_autoLoginBlockedAt.HasValue || !_autoLoginCooldownUntil.HasValue) return true;
		return now < _autoLoginCooldownUntil.Value;
	}

	public static DateTime ComputeAutoLoginCooldownUntil(DateTime observedAt, TimeSpan cooldown)
	{
		var boundedCooldown = cooldown < TimeSpan.Zero ? TimeSpan.Zero : cooldown;
		return observedAt.Add(boundedCooldown);
	}

	private DateTime? _lastCheckedAt;
	private DateTime? _lastLoginVerifiedAt;
	private int _quotaPresentationRemaining = int.MinValue;
	private string _quotaPresentationSource = "unknown";
	private DateTime? _quotaPresentationCheckedAt;
	private DateTime? _quotaPresentationNextRetryAfter;
	private bool? _lastFreshnessPresentation;

	/// <summary>最后一次 refresh-session 真实检测时间</summary>
	[JsonPropertyName("lca")]
	public DateTime? LastCheckedAt
	{
		get => _lastCheckedAt;
		set
		{
			if (_lastCheckedAt == value) return;
			_lastCheckedAt = value;
			OnPropertyChanged(nameof(LastCheckedAt));
		}
	}

	/// <summary>最近一次明确的登录成功证据；失败、未知和人工验证状态不得刷新此时间。</summary>
	[JsonPropertyName("lva")]
	public DateTime? LastLoginVerifiedAt
	{
		get => _lastLoginVerifiedAt;
		set
		{
			if (_lastLoginVerifiedAt == value) return;
			_lastLoginVerifiedAt = value;
			OnPropertyChanged(nameof(LastLoginVerifiedAt));
			OnPropertyChanged(nameof(HasFreshLoginEvidence));
			OnPropertyChanged(nameof(LoginStateText));
			OnPropertyChanged(nameof(LoginStateBackground));
			OnPropertyChanged(nameof(LoginStateForeground));
			UpdateStatusColor();
		}
	}

	[JsonIgnore]
	public bool HasFreshLoginEvidence => HasFreshLoginEvidenceAt(DateTime.Now);

	public bool HasFreshLoginEvidenceAt(DateTime now)
	{
		if (LoginState != AccountLoginState.LoggedIn || LastLoginVerifiedAt is not { } verifiedAt)
			return false;
		var age = now - verifiedAt;
		return age >= TimeSpan.Zero && age <= TimeSpan.FromMinutes(15);
	}

	public void MarkLoginVerified(DateTime verifiedAt)
	{
		LoginState = AccountLoginState.LoggedIn;
		LastCheckedAt = verifiedAt;
		LastLoginVerifiedAt = verifiedAt;
	}

	public void RefreshLoginFreshnessDisplay()
	{
		var current = HasFreshLoginEvidence;
		if (_lastFreshnessPresentation == current) return;
		_lastFreshnessPresentation = current;
		OnPropertyChanged(nameof(HasFreshLoginEvidence));
		OnPropertyChanged(nameof(LoginStateText));
		OnPropertyChanged(nameof(LoginStateBackground));
		OnPropertyChanged(nameof(LoginStateForeground));
		OnPropertyChanged(nameof(StatusSummary));
		UpdateStatusColor();
	}

	[JsonPropertyName("dqs")]
	public string DolaQuotaSource { get; set; } = "unknown";

	[JsonPropertyName("dqca")]
	public DateTime? DolaQuotaConfirmedAt { get; set; }
	
	// ====== 数据安全 / 健康检查（脏数据迁移标记，仅内存标记，不在线改写设置） ======

	/// <summary>账号健康状态（脏数据/卡死检测标记）。枚举值见 AccountHealth。</summary>
	public AccountHealth Health { get; set; } = AccountHealth.Healthy;

	/// <summary>最后一次成功完成任务的本地时间；用于"长期离线"检测。由任务调度器在成功时写入。</summary>
	public DateTime? LastSuccessfulTaskAt { get; set; }

	/// <summary>是否已被标记为需人工复核（脏数据/卡死/重复等）。</summary>
	public bool MarkedForReview { get; set; }

	// 根据类型返回显示名称
	[JsonIgnore]
	public string TypeDisplay => Type == AccountType.Doubao ? "豆包" : "DOLA";
	[JsonIgnore]
	public string TypeColor => Type == AccountType.Doubao ? "#3B82F6" : "#8B5CF6"; // 蓝色=豆包 紫色=DOLA
	[JsonIgnore]
	public int PlatformRemainingQuota => Type == AccountType.Doubao ? _doubaoRemaining : _dolaRemaining;
	[JsonIgnore]
	public int EffectiveDisplayRemainingQuota => _quotaPresentationRemaining == int.MinValue
		? PlatformRemainingQuota
		: _quotaPresentationRemaining;
	[JsonIgnore]
	public int GenerationSlotsRemaining => Type == AccountType.Dola && EffectiveDisplayRemainingQuota >= 0
		? EffectiveDisplayRemainingQuota / QuotaConfig.UnitCostPerGeneration
		: -1;
	[JsonIgnore]
	public string GenerationSlotsText => GenerationSlotsRemaining < 0
		? "未知"
		: GenerationSlotsRemaining == 0 && EffectiveDisplayRemainingQuota > 0
			? "不足一段"
			: $"{GenerationSlotsRemaining}段";
	[JsonIgnore]
	public string PlatformQuotaText => Type == AccountType.Dola && IsUnknownQuotaSource(_quotaPresentationSource)
		? $"{TypeDisplay} 未确认"
		: EffectiveDisplayRemainingQuota < 0
		? $"{TypeDisplay} 未确认"
		: Type == AccountType.Dola && IsQuotaExhaustedPresentation
			? $"{TypeDisplay} 今日用完"
		: Type == AccountType.Dola && IsReferenceQuotaSource(_quotaPresentationSource)
			? $"{TypeDisplay} 参考 {EffectiveDisplayRemainingQuota} · {GenerationSlotsText}"
		: Type == AccountType.Dola
			? $"{TypeDisplay} {EffectiveDisplayRemainingQuota} · {GenerationSlotsText}"
			: $"{TypeDisplay} {EffectiveDisplayRemainingQuota}";
	[JsonIgnore]
	public string PlatformQuotaDetailText
	{
		get
		{
			var source = QuotaSourceDisplayName(_quotaPresentationSource);
			if (IsQuotaExhaustedPresentation)
				return QuotaResetCountdownText;
			return _quotaPresentationCheckedAt.HasValue
				? $"{source} · {_quotaPresentationCheckedAt:HH:mm:ss} · {FormatCheckedElapsed(_quotaPresentationCheckedAt.Value)}"
				: source;
		}
	}
	[JsonIgnore]
	public string PlatformQuotaToolTip
	{
		get
		{
			var remaining = EffectiveDisplayRemainingQuota < 0 ? "未知" : EffectiveDisplayRemainingQuota.ToString();
			var slots = GenerationSlotsRemaining < 0 ? "未知" : GenerationSlotsRemaining.ToString();
			var checkedAt = _quotaPresentationCheckedAt?.ToString("yyyy-MM-dd HH:mm") ?? "无平台检测时间";
			var nextRetry = ResolveQuotaResetTime()?.ToString("yyyy-MM-dd HH:mm") ?? "明日自动恢复";
			var note = _quotaPresentationSource == "daily_baseline_estimate" || _quotaPresentationSource == "unknown"
				? "；没有平台实测余额，不显示为可用额度"
				: IsReferenceQuotaSource(_quotaPresentationSource)
					? "；这是缓存/本地扣减参考，不等于当前平台实时余额；点刷新状态可重新复查平台"
				: IsQuotaExhaustedPresentation
					? $"；DOLA 页面已提示今日生成次数/额度达到上限；预计恢复：{nextRetry}；{QuotaResetCountdownText}；点刷新状态可重新复查平台"
				: "";
			return $"剩余额度单位：{remaining}；可生成10秒片段：{slots}；来源：{QuotaSourceDisplayName(_quotaPresentationSource)}；时间：{checkedAt}{note}";
		}
	}
	[JsonIgnore]
	public string PlatformQuotaBackground => Type == AccountType.Doubao ? "#DBEAFE" : "#EDE9FE";
	[JsonIgnore]
	public string PlatformQuotaForeground => IsQuotaExhaustedPresentation
		? "#B91C1C"
		: Type == AccountType.Doubao ? "#1E40AF" : "#5B21B6";
	[JsonIgnore]
	public string PlatformQuotaDetailForeground => IsQuotaExhaustedPresentation ? "#DC2626" : "#6B7280";
	[JsonIgnore]
	public string LifecycleClassification
	{
		get
		{
			if (LoginState == AccountLoginState.LoggedIn)
				return AccountStorageProtection.IsSessionOnly(this) ? "session_only" : "session_alive";
			if (IsAutoLoginBlocked || HasVerificationUrl) return "manual_required";
			if (HasPassword) return "reloginable";
			return "dead";
		}
	}
	[JsonIgnore]
	public string StatusSummary
	{
		get
		{
			if (LoginState == AccountLoginState.LoggedIn && AccountStorageProtection.IsSessionOnly(this))
				return "会话资产（不可自动重登）";
			if (LoginState == AccountLoginState.LoggedOut && IsAutoLoginBlocked) return "未登录，需人工验证";
			if (LoginState == AccountLoginState.LoggedOut && HasPassword) return "未登录，可自动重登";
			if (LoginState == AccountLoginState.LoggedOut && HasVerificationUrl) return "未登录，需人工处理";
			if (LoginState == AccountLoginState.LoggedOut) return "未登录，无登录材料";
			if (LoginState == AccountLoginState.Unknown) return $"{TypeDisplay}登录未检测";
			if (IsQuotaExhaustedPresentation) return $"{TypeDisplay}今日额度已用完，{QuotaResetCountdownText}";
			return EffectiveDisplayRemainingQuota switch
			{
				< 0 => $"{TypeDisplay}额度未检测",
				<= 2 => $"{TypeDisplay}额度不足：{EffectiveDisplayRemainingQuota}",
				_ => $"{TypeDisplay}在线，额度：{EffectiveDisplayRemainingQuota}"
			};
		}
	}

	public void SetQuotaPresentation(int remaining, string source, DateTime? checkedAt, DateTime? nextRetryAfter = null)
	{
		_quotaPresentationRemaining = remaining;
		_quotaPresentationSource = string.IsNullOrWhiteSpace(source) ? "unknown" : source;
		_quotaPresentationCheckedAt = checkedAt;
		_quotaPresentationNextRetryAfter = nextRetryAfter;
		OnPropertyChanged(nameof(EffectiveDisplayRemainingQuota));
		OnPropertyChanged(nameof(GenerationSlotsRemaining));
		OnPropertyChanged(nameof(GenerationSlotsText));
		OnPropertyChanged(nameof(PlatformQuotaText));
		OnPropertyChanged(nameof(PlatformQuotaDetailText));
		OnPropertyChanged(nameof(PlatformQuotaToolTip));
		OnPropertyChanged(nameof(PlatformQuotaForeground));
		OnPropertyChanged(nameof(PlatformQuotaDetailForeground));
		OnPropertyChanged(nameof(StatusSummary));
		UpdateStatusColor();
	}

	public void RefreshQuotaCountdownDisplay()
	{
		if (!IsQuotaExhaustedPresentation && !_quotaPresentationCheckedAt.HasValue) return;
		OnPropertyChanged(nameof(PlatformQuotaDetailText));
		OnPropertyChanged(nameof(PlatformQuotaToolTip));
		OnPropertyChanged(nameof(PlatformQuotaDetailForeground));
		OnPropertyChanged(nameof(StatusSummary));
	}

	[JsonIgnore]
	private bool IsQuotaExhaustedPresentation =>
		Type == AccountType.Dola
		&& EffectiveDisplayRemainingQuota == 0
		&& _quotaPresentationSource is "quota_event" or "quota_event_unconfirmed";

	[JsonIgnore]
	private string QuotaResetCountdownText
	{
		get
		{
			var reset = ResolveQuotaResetTime();
			if (!reset.HasValue) return "待复查";
			var remaining = reset.Value - DateTime.Now;
			if (remaining <= TimeSpan.Zero) return "待复查";
			return $"恢复倒计时 {Math.Max(0, (int)Math.Floor(remaining.TotalHours)):00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
		}
	}

	private DateTime? ResolveQuotaResetTime() =>
		_quotaPresentationNextRetryAfter ?? DateTime.Today.AddDays(1);

	private static string QuotaSourceDisplayName(string source) => source switch
	{
		"quota_event" => "今日已用完",
		"quota_event_unconfirmed" => "额度提示待复查",
		"platform_reconciled" or "api" or "page" => "平台实测",
		"platform_reconciled_cached" or "platform_cached" => "平台缓存需复查",
		"local_success_ledger" => "本地扣减参考",
		"daily_baseline_estimate" => "未确认",
		_ => "额度未确认"
	};

	private static bool IsReferenceQuotaSource(string source) =>
		source is "platform_reconciled_cached" or "platform_cached" or "local_success_ledger";

	private static bool IsUnknownQuotaSource(string source) =>
		source is "daily_baseline_estimate" or "unknown";

	private static string FormatCheckedElapsed(DateTime checkedAt)
	{
		var elapsed = DateTime.Now - checkedAt;
		if (elapsed <= TimeSpan.Zero) return "刚刚";
		if (elapsed.TotalSeconds < 60) return $"{Math.Max(1, (int)Math.Floor(elapsed.TotalSeconds))}秒前";
		if (elapsed.TotalMinutes < 60) return $"{(int)Math.Floor(elapsed.TotalMinutes)}分钟前";
		return $"{(int)Math.Floor(elapsed.TotalHours)}小时前";
	}

	// ====== 额度显示（实时更新） ======
	private int _doubaoRemaining = -1;
	private int _dolaRemaining = -1;
	private string _statusColor = "#9CA3AF"; // 灰=未检测 绿=正常 黄=额度低 红=掉线
	private AccountLoginState _loginState = AccountLoginState.Unknown;
	private bool _isCurrent;

	public int DoubaoRemainingQuota
	{
		get => _doubaoRemaining;
		set
		{
			_doubaoRemaining = value;
			OnPropertyChanged(nameof(DoubaoRemainingQuota));
			OnPropertyChanged(nameof(PlatformRemainingQuota));
			OnPropertyChanged(nameof(PlatformQuotaText));
			OnPropertyChanged(nameof(StatusSummary));
			UpdateStatusColor();
		}
	}

	public int DolaRemainingQuota
	{
		get => _dolaRemaining;
		set
		{
			_dolaRemaining = value;
			OnPropertyChanged(nameof(DolaRemainingQuota));
			OnPropertyChanged(nameof(PlatformRemainingQuota));
			OnPropertyChanged(nameof(PlatformQuotaText));
			OnPropertyChanged(nameof(StatusSummary));
			UpdateStatusColor();
		}
	}

	[JsonIgnore]
	public string StatusColor
	{
		get => _statusColor;
		set 
		{ 
			if (_statusColor != value)
			{
				_statusColor = value; 
				OnPropertyChanged(nameof(StatusColor)); 
				OnPropertyChanged(nameof(StatusSummary));
			}
		}
	}

	[JsonIgnore]
	public bool IsOnline
	{
		get => LoginState == AccountLoginState.LoggedIn;
		set => LoginState = value ? AccountLoginState.LoggedIn : AccountLoginState.LoggedOut;
	}

	[JsonPropertyName("IsOnline")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? LegacyIsOnline
	{
		get => null;
		set
		{
			if (value == true && LoginState == AccountLoginState.Unknown)
				LoginState = AccountLoginState.LoggedIn;
		}
	}

	public AccountLoginState LoginState
	{
		get => _loginState;
		set
		{
			if (_loginState == value) return;
			_loginState = value;
			OnPropertyChanged(nameof(LoginState));
			OnPropertyChanged(nameof(HasFreshLoginEvidence));
			OnPropertyChanged(nameof(LoginStateText));
			OnPropertyChanged(nameof(LoginStateBackground));
			OnPropertyChanged(nameof(LoginStateForeground));
			OnPropertyChanged(nameof(IsOnline));
			OnPropertyChanged(nameof(LifecycleClassification));
			OnPropertyChanged(nameof(StatusSummary));
			UpdateStatusColor();
		}
	}

	[JsonIgnore]
	public string LoginStateText => LoginState switch
	{
		AccountLoginState.LoggedIn => HasFreshLoginEvidence ? "已登录" : "已登录·待复核",
		AccountLoginState.LoggedOut => "未登录",
		_ => "未检测"
	};

	[JsonIgnore]
	public string LoginStateBackground => LoginState switch
	{
		AccountLoginState.LoggedIn => HasFreshLoginEvidence ? "#DCFCE7" : "#FEF3C7",
		AccountLoginState.LoggedOut => "#FEE2E2",
		_ => "#F3F4F6"
	};

	[JsonIgnore]
	public string LoginStateForeground => LoginState switch
	{
		AccountLoginState.LoggedIn => HasFreshLoginEvidence ? "#166534" : "#92400E",
		AccountLoginState.LoggedOut => "#991B1B",
		_ => "#6B7280"
	};

	[JsonIgnore]
	public bool IsCurrent
	{
		get => _isCurrent;
		set
		{
			if (_isCurrent == value) return;
			_isCurrent = value;
			OnPropertyChanged(nameof(IsCurrent));
		}
	}

	// 信号灯颜色：绿=正常在线 黄=额度低(≤2) 红=掉线 灰=未检测
	private void UpdateStatusColor()
	{
		var quota = EffectiveDisplayRemainingQuota;
		string newColor;
		if (LoginState == AccountLoginState.LoggedOut) newColor = "#EF4444"; // 红色 - 未登录
		else if (LoginState == AccountLoginState.Unknown) newColor = "#9CA3AF"; // 灰色 - 未检测
		else if (!HasFreshLoginEvidence) newColor = "#9CA3AF"; // 灰色 - 缓存会话待复核
		else if (quota >= 0 && quota <= 2) newColor = "#EAB308"; // 黄色 - 额度低
		else if (quota > 2) newColor = "#22C55E"; // 绿色 - 正常
		else newColor = "#22C55E"; // 已登录但额度未检测
		
		if (_statusColor != newColor)
		{
			StatusColor = newColor;
		}
		else
		{
			OnPropertyChanged(nameof(StatusSummary));
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged;
	private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
