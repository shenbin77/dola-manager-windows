namespace DaFangYue;

/// <summary>
/// 登录状态判定策略。
/// 负责把「检测到的在线/掉线信号」翻译成「是否应判定为真实掉线」。
/// </summary>
public static class LoginStatePolicy
{
	// [Cluster B] 掉线确认阈值：连续失败必须跨过的最小时间窗（秒）。
	// 仅看连续失败次数是不够的——07-09 深夜 youngkstsd 集体 1/6→6/6 误报即源于无时间窗保护。
	public const int MinConfirmSeconds = 90;

	// [Cluster B] 判定真实掉线所需的连续失败次数（与 KeepAliveManager.MaxFailedChecksBeforeAlert 对齐）。
	public const int ConsecutiveConfirmations = 6;

	/// <summary>
	/// 登录状态判定上下文。[Cluster B] 由旧的单次调用重构为上下文对象，
	/// 以便传入时间窗与群体翻转抑制信号，且不破坏既有调用方。
	/// </summary>
	public sealed class LoginStateContext
	{
		public bool HadPrevious;
		public bool WasOnline;
		public bool DetectedOnline;
		public int ConsecutiveFailures;
		public int MaxFailedChecksBeforeAlert = ConsecutiveConfirmations;
		/// <summary>确认掉线所需的最小时间窗（秒）。&lt;=0 表示不启用时间窗（向后兼容）。</summary>
		public int WindowSec = MinConfirmSeconds;
		/// <summary>从首次失败到当前已过去的秒数。</summary>
		public int ElapsedSec;
		/// <summary>群体翻转/网络闪断抑制：为 true 时一律视为仍在线，不判掉线。</summary>
		public bool FleetSuppress;
	}

	public static AccountLoginState ResolveDetectedState(AccountLoginState current, bool? detected)
	{
		if (detected == true) return AccountLoginState.LoggedIn;
		if (detected == false) return AccountLoginState.LoggedOut;
		return current == AccountLoginState.LoggedIn ? AccountLoginState.LoggedIn : AccountLoginState.Unknown;
	}

	/// <summary>
	/// [Cluster B] 新签名：接收上下文对象。
	/// 语义：连续失败必须「跨越 WindowSec 时间窗」且「达到 MaxFailedChecksBeforeAlert 次数」，
	/// 且未被 FleetSuppress 抑制，才判定为真实掉线；否则视为瞬态（仍在线）。
	/// 返回 true 表示「仍视为在线（瞬态失败，忽略）」。
	/// </summary>
	public static bool IsTransientLoggedOut(LoginStateContext ctx)
	{
		// 群体翻转/网络闪断：抑制掉线判定，保持在线，避免误报重登。
		if (ctx.FleetSuppress) return true;

		// 检测到在线：非掉线（防御性，调用方通常已先行处理）。
		if (ctx.DetectedOnline) return false;

		// 无历史基线（首次检测或从未在线）不足以判掉线。
		if (!ctx.HadPrevious || !ctx.WasOnline) return false;

		int threshold = System.Math.Max(1, ctx.MaxFailedChecksBeforeAlert);
		bool reachedCount = ctx.ConsecutiveFailures >= threshold;
		bool passedWindow = ctx.WindowSec <= 0 || ctx.ElapsedSec >= ctx.WindowSec;

		// 必须同时满足次数与时间窗，才判定为真实掉线。
		bool isRealLogout = reachedCount && passedWindow;
		return !isRealLogout;
	}

	/// <summary>
	/// [Cluster B] 向后兼容重载：不启用时间窗与群体抑制（保持旧调用方既有行为）。
	/// </summary>
	public static bool IsTransientLoggedOut(bool hadPrevious, bool wasOnline, bool detectedOnline,
		int consecutiveFailures, int maxFailedChecksBeforeAlert)
	{
		return IsTransientLoggedOut(new LoginStateContext
		{
			HadPrevious = hadPrevious,
			WasOnline = wasOnline,
			DetectedOnline = detectedOnline,
			ConsecutiveFailures = consecutiveFailures,
			MaxFailedChecksBeforeAlert = maxFailedChecksBeforeAlert,
			WindowSec = 0,
			ElapsedSec = 0,
			FleetSuppress = false
		});
	}
}
