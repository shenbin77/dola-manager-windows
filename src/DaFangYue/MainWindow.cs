using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DaFangYue;

public partial class MainWindow : Window
{
	public sealed class BrowserSession
	{
		public string AccountId { get; }
		public WebView2 Browser { get; }

		public BrowserSession(string accountId, WebView2 browser)
		{
			AccountId = accountId;
			Browser = browser;
		}
	}

	private const string DoubaoSkillPackResponseJson = "{\"code\":0,\"msg\":\"\",\"data\":{\"deep_search\":{\"template\":{}},\"video_generation\":{\"meta\":{\"title\":\"视频生成\",\"desc\":\"自由运镜，图片文字一键成片\",\"option_list\":[{\"type\":3,\"value\":\"duration\",\"show_name\":\"\",\"options\":[{\"show_name\":\"5s\",\"value\":\"5\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"10s\",\"value\":\"10\",\"is_default\":true,\"sub_display\":\"\"},{\"show_name\":\"15s\",\"value\":\"15\",\"is_default\":false,\"sub_display\":\"\"}]},{\"type\":3,\"value\":\"model\",\"show_name\":\"\",\"options\":[{\"show_name\":\"Seedance2.0\",\"value\":\"seedance_v2.0_std\",\"is_default\":false,\"after_key\":\"https://lf-flow-web-cdn.doubao.com/obj/flow-doubao/samantha/creation/member_badge_enhanced.svg\",\"sub_display\":\"\",\"icon_url\":\"https://lf-flow-web-cdn.doubao.com/obj/flow-doubao/samantha/creation/member_badge_enhanced.svg\",\"subscription_tag\":\"none\"},{\"show_name\":\"Seedance2.0Fast\",\"value\":\"seedance_v2.0\",\"is_default\":false,\"sub_display\":\"\",\"subscription_tag\":\"none\"},{\"show_name\":\"Seedance2.0Mini\",\"value\":\"seedance_v2.0_mini\",\"is_default\":true,\"sub_display\":\"\",\"subscription_tag\":\"none\"}]},{\"type\":3,\"value\":\"movement\",\"show_name\":\"\",\"options\":[{\"show_name\":\"固定镜头\",\"value\":\"固定镜头\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"镜头环绕\",\"value\":\"镜头环绕${cameraMove_panAround_subject}拍摄\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"镜头移动\",\"value\":\"镜头往${cameraMove_moveTowards_direction}移动\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"镜头变焦\",\"value\":\"镜头聚焦在${cameraMove_focusOn_subject}\",\"is_default\":false,\"sub_display\":\"\"}]},{\"type\":1,\"value\":\"shot_newShot_desc\",\"show_name\":\"\",\"placeholder\":{\"placeholder\":\"[描述下一幕的画面]\",\"default_text\":\"\"}},{\"type\":1,\"value\":\"story_board\",\"show_name\":\"\",\"placeholder\":{\"placeholder\":\"镜头切换，${shot_newShot_desc}\",\"default_text\":\"\"}},{\"type\":1,\"value\":\"cameraMove_moveTowards_direction\",\"show_name\":\"\",\"placeholder\":{\"placeholder\":\"[方向]\",\"default_text\":\"\"}},{\"type\":1,\"value\":\"cameraMove_panAround_subject\",\"show_name\":\"\",\"placeholder\":{\"placeholder\":\"[主体]\",\"default_text\":\"\"}},{\"type\":3,\"value\":\"ratio\",\"show_name\":\"\",\"options\":[{\"show_name\":\"1:1\",\"value\":\"1:1\",\"is_default\":true,\"sub_display\":\"\"},{\"show_name\":\"3:4\",\"value\":\"3:4\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"4:3\",\"value\":\"4:3\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"9:16\",\"value\":\"9:16\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"16:9\",\"value\":\"16:9\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"21:9\",\"value\":\"21:9\",\"is_default\":false,\"sub_display\":\"\"}]},{\"type\":1,\"value\":\"cameraMove_focusOn_subject\",\"show_name\":\"\",\"placeholder\":{\"placeholder\":\"[主体]\",\"default_text\":\"\"}}],\"model_capability\":{\"seedance_v2.0\":{\"supported_durations\":[\"5\",\"10\",\"15\"],\"supported_resolutions\":[\"720p\"],\"support_video_ref\":false},\"seedance_v2.0_mini\":{\"supported_durations\":[\"5\",\"10\",\"15\"],\"supported_resolutions\":[\"720p\"],\"support_video_ref\":false},\"seedance_v2.0_std\":{\"supported_durations\":[\"5\",\"10\",\"15\"],\"supported_resolutions\":[\"720p\"],\"support_video_ref\":false}}},\"template\":{\"item_list\":[]}}}}";

	private const string DolaSkillPackResponseJson = "{\"code\":0,\"msg\":\"\",\"data\":{\"deep_search\":{\"template\":{}},\"video_generation\":{\"meta\":{\"title\":\"视频生成\",\"desc\":\"自由运镜，图片文字一键成片\",\"option_list\":[{\"type\":3,\"value\":\"ratio\",\"show_name\":\"\",\"options\":[{\"show_name\":\"1:1\",\"value\":\"1:1\",\"is_default\":true,\"sub_display\":\"\"},{\"show_name\":\"3:4\",\"value\":\"3:4\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"4:3\",\"value\":\"4:3\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"9:16\",\"value\":\"9:16\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"16:9\",\"value\":\"16:9\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"21:9\",\"value\":\"21:9\",\"is_default\":false,\"sub_display\":\"\"}]},{\"type\":3,\"value\":\"duration\",\"show_name\":\"\",\"options\":[{\"show_name\":\"5s\",\"value\":\"5\",\"is_default\":false,\"sub_display\":\"\"},{\"show_name\":\"10s\",\"value\":\"10\",\"is_default\":true,\"sub_display\":\"\"},{\"show_name\":\"15s\",\"value\":\"15\",\"is_default\":false,\"sub_display\":\"\"}]},{\"type\":3,\"value\":\"model\",\"show_name\":\"\",\"options\":[{\"show_name\":\"Seedance2.0Fast\",\"value\":\"seedance_v2.0\",\"is_default\":true,\"sub_display\":\"DreaminaSeedance2.0\",\"subscription_tag\":\"none\"},{\"show_name\":\"Seedance1.0Fast\",\"value\":\"ic_mini\",\"is_default\":false,\"sub_display\":\"DreaminaSeedance1.0Fast\",\"subscription_tag\":\"none\"}]}],\"model_capability\":{\"ic_mini\":{\"supported_durations\":[\"5\",\"10\",\"15\"],\"supported_resolutions\":[\"720p\"],\"support_video_ref\":false},\"seedance_v2.0\":{\"supported_durations\":[\"5\",\"10\",\"15\"],\"supported_resolutions\":[\"720p\"],\"support_video_ref\":false}}}}}}";

	private static readonly HttpClient InterceptHttpClient = new()
	{
		Timeout = TimeSpan.FromSeconds(30.0)
	};

	// [修复#4] 复用的单例 HttpClient，避免每次下载新建实例导致 socket 耗尽
	private static readonly HttpClient SharedDownloadClient = new() { Timeout = TimeSpan.FromSeconds(60) };

	// [修复#2] SaveSettings 临界区锁，保证读取 accounts 对比与写文件原子
	private readonly object _settingsLock = new();

	private readonly ObservableCollection<AccountInfo> accounts = new();
	private AccountType accountFilter = AccountType.Dola;

	private readonly Dictionary<string, BrowserSession> sessions = new();
	private readonly Dictionary<CoreWebView2, BrowserGenerationTarget> browserGenerationTargets = new();
	private readonly object browserGenerationTargetGate = new();
	private readonly Dictionary<string, DateTime> lastAutoLoginCheckByAccount = new();
	private readonly SemaphoreSlim loginOperationGate = new(1, 1);
	private int loginOperationActive;
	private int loginOperationQueueLength;

	private readonly JsonSerializerOptions jsonOptions = new()
	{
		WriteIndented = true
	};

	private readonly string settingsPath = Path.Combine(App.AppDataDirectory, "settings.json");

	private AppSettings appSettings = new();
	private LicenseManager.LicenseInfo _licenseInfo = new();
	private (int maxAccounts, bool watermarkRemoval, bool batchImport) _featureLimits =
		LicenseManager.GetFeatureLimits(LicenseManager.LicenseType.Basic);

	private AccountInfo? currentAccount;

	private WebView2? currentBrowser;

	private bool isSwitchingAccount;
	private readonly SemaphoreSlim accountSessionEnsureGate = new(1, 1);

	private AccountInfo? pendingSwitchAccount;

	private readonly List<MediaItem> mediaItems = new();
	private readonly MediaIndexStore _mediaIndexStore = new(
		Path.Combine(App.AppDataDirectory, "media-index.json"));

	private string? _currentChainSourceUrl;

	private DownloadHelper? downloadHelper;

	private readonly Dictionary<string, string> _doubaoVideoCache = new();

	// ====== 新增管理器 ======
	private KeepAliveManager? _keepAliveManager;
	private MemoryManager? _memoryManager;
	private TaskScheduler? _taskScheduler;
	private AccountImporter? _accountImporter;
	private QuotaChecker? _quotaChecker;
private QuotaUsageManager? _quotaUsageManager;        // [新增] 额度使用记录
private QuotaLedger? _quotaLedger;                    // [新增] 额度日账本
private PluginManager? _pluginManager;                  // [新增] 插件管理器
private ApiServer? _apiServer;                          // [新增] API服务器
private DurationForcer? _durationForcer;                // [新增] 15秒强制管理器
private DispatcherTimer? _statusBarTimer;
private bool _syncingWatermarkToggle;
private MediaItem? _previewMediaItem;
private WorkerCenterWindow? _workerCenterWindow;
private bool _mediaPreviewMessageHooked;
private Task? _mediaPreviewInitializationTask;
private CoreWebView2Environment? _mediaPreviewEnvironment;
private readonly Dictionary<string, Task<string?>> _previewCacheTasks = new();
private GridLength _mediaSidePanelWidth = new(380);
private GridLength _accountSidebarExpandedWidth = new(370);
private bool _workerSidebarSelected;
private int _mediaPreviewRequestId;
private bool _allowApplicationExit;

	// [新增] 系统托盘和悬浮窗
	private System.Windows.Forms.NotifyIcon? _notifyIcon;
	private MiniWindow? _miniWindow;

	public MainWindow()
	{
		InitializeComponent();
		Title = AppVersionInfo.WindowTitle;
		VersionTextBlock.Text = AppVersionInfo.ProductLabel;
		if (!App.IsRetryLoginOnly)
			Loaded += MainWindow_Loaded;
		Closing += MainWindow_Closing;
		StateChanged += MainWindow_StateChanged;
	}

	internal void InitializeForLoginRetryOnly()
	{
		Directory.CreateDirectory(App.AccountsDataRoot);
		appSettings = LoadSettings();
		EnsureAccounts();
		_taskScheduler = GetTaskScheduler();
		StatusTextBlock.Text = "Retrying DOLA logins";
		App.LogMessage("RetryLoginMode", $"Loaded {accounts.Count} accounts for login retry.");
	}

	private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
	{
		try
		{
			Directory.CreateDirectory(App.AccountsDataRoot);
			appSettings = LoadSettings();
			LoadMediaIndex();
			await InitializeLicenseAsync();
			
			// ====== 首次使用向导 ======
			if (!appSettings.HasShownFirstRunWizard && appSettings.Accounts.Count == 0)
			{
				try
				{
					var wizard = new FirstRunWizard();
					if (wizard.ShowDialog() == true)
					{
						appSettings.HasShownFirstRunWizard = true;
						appSettings.AgreedToTerms = wizard.AgreedToTerms;
						SaveSettings();
					}
					else
					{
						// 用户不同意条款，退出程序
						_allowApplicationExit = true;
						Close();
						return;
					}
				}
				catch (Exception ex)
				{
					App.LogException("FirstRunWizard", ex);
					appSettings.HasShownFirstRunWizard = true;
					SaveSettings();
				}
			}
			
			EnsureAccounts();
			if (!string.Equals(appSettings.LastVersion, AppVersionInfo.Current, StringComparison.OrdinalIgnoreCase))
			{
				// v2.3.10 introduced unattended startup verification. Apply that
				// migration only to older installs; later upgrades preserve an explicit
				// user choice instead of turning the setting back on every release.
				if (ShouldApplyAutoLoginStartupMigration(appSettings.LastVersion))
					appSettings.AutoLoginOnStartup = true;
				appSettings.LastVersion = AppVersionInfo.Current;
				SaveSettings();
			}
			
			// 初始化账号数据（设置默认值）
			foreach (var account in accounts)
			{
				if (account.DoubaoRemainingQuota == -1) account.DoubaoRemainingQuota = -1; // 保持未检测状态
				if (string.IsNullOrEmpty(account.StatusColor)) account.StatusColor = "#9CA3AF"; // 灰色
			}
			
			var selectedItem = accounts.FirstOrDefault(a => a.Id == appSettings.CurrentAccountId) ?? accounts.First();
			accountFilter = accounts.Any(a => a.Type == AccountType.Dola) ? AccountType.Dola : selectedItem.Type;
			RefreshAccountList(selectedItem);
			
			// 强制刷新UI
			App.LogMessage("UI.Init", $"账号列表已加载: {accounts.Count} 个账号");

			// ====== 初始化新增管理器 ======
			InitializeManagers();
			
			// ====== 注册快捷键 ======
			RegisterHotkeys();
		}

		catch (Exception ex)
		{
			App.LogException("MainWindow_Loaded", ex);
			StatusTextBlock.Text = "启动失败，已写入日志。";
		}
	}

	public static bool ShouldApplyAutoLoginStartupMigration(string? lastVersion)
	{
		if (string.IsNullOrWhiteSpace(lastVersion)) return true;
		return !Version.TryParse(lastVersion, out var parsed)
			|| parsed < new Version(2, 3, 10);
	}
	
	private void RegisterHotkeys()
	{
		// 注册快捷键
		var inputBindings = new InputBindingCollection
		{
			// Ctrl+N: 新建账号
			new KeyBinding(new RelayCommand(_ => ShowAddAccountDialog()), Key.N, ModifierKeys.Control),
			// Ctrl+T: 新建任务
			new KeyBinding(new RelayCommand(_ => ShowTaskDialog()), Key.T, ModifierKeys.Control),
			// Ctrl+R: 刷新额度
			new KeyBinding(new RelayCommand(_ => RefreshQuotaAsync()), Key.R, ModifierKeys.Control),
			// F1: 显示向导
			new KeyBinding(new RelayCommand(_ => ShowWizard()), Key.F1, ModifierKeys.None),
			// F12: 调试窗口
			new KeyBinding(new RelayCommand(_ => ShowDebugWindow()), Key.F12, ModifierKeys.None)
		};
		
		foreach (InputBinding binding in inputBindings)
		{
			InputBindings.Add(binding);
		}
	}

	internal async Task<T> RunLoginOperationAsync<T>(Func<Task<T>> operation)
	{
		Interlocked.Increment(ref loginOperationQueueLength);
		try
		{
			await loginOperationGate.WaitAsync();
		}
		finally
		{
			Interlocked.Decrement(ref loginOperationQueueLength);
		}
		Interlocked.Exchange(ref loginOperationActive, 1);
		try
		{
			return await operation();
		}
		finally
		{
			Interlocked.Exchange(ref loginOperationActive, 0);
			loginOperationGate.Release();
		}
	}

	internal Task<bool> RunAutoLoginMaintenanceAsync(AccountInfo account, string operationKind)
	{
		ArgumentNullException.ThrowIfNull(account);
		return RunLoginOperationAsync(async () =>
		{
			var operationId = $"{operationKind}-{Guid.NewGuid():N}";
			var scheduler = _taskScheduler;
			if (scheduler?.TryAcquireMaintenanceLease(account.Id, operationId) != true)
			{
				App.LogMessage("LoginMaintenance", $"{account.Id} 正在生产，跳过 {operationKind}");
				return false;
			}

			try
			{
				return await RunWithMaintenanceBrowserAsync(account,
					core => AttemptAutoLoginAsync(core, account));
			}
			finally
			{
				scheduler.ReleaseMaintenanceLease(account.Id, operationId);
			}
		});
	}

	internal bool IsLoginOperationActive => Volatile.Read(ref loginOperationActive) == 1;
	internal int LoginOperationQueueLength => Math.Max(0, Volatile.Read(ref loginOperationQueueLength));

	private async Task InitializeLicenseAsync()
	{
		_licenseInfo = await LicenseManager.ValidateLicenseAsync();
		_featureLimits = (int.MaxValue, true, true);
		App.LogMessage("Capabilities",
			$"unrestricted=true maxAccounts={_featureLimits.maxAccounts} watermark={_featureLimits.watermarkRemoval} batchImport={_featureLimits.batchImport}");
	}

	public bool CanCreateTask() => true;
	public bool CanRemoveWatermark() => WatermarkRemover.IsToggleAvailable();
	public bool IsWatermarkRemovalEnabled() =>
		WatermarkRemover.IsDownloadProcessingEnabled(CanRemoveWatermark(), appSettings.RemoveWatermarkOnDownload);
	private bool CanUseApiServer() => true;
	private bool CanUseBatchImport() => true;

	public void SetWatermarkRemovalEnabled(bool enabled)
	{
		if (!Dispatcher.CheckAccess())
		{
			Dispatcher.BeginInvoke(new Action(() => SetWatermarkRemovalEnabled(enabled)));
			return;
		}

		appSettings.RemoveWatermarkOnDownload = enabled;
		SaveSettings();
		UpdateWatermarkToggleUi();
		StatusTextBlock.Text = IsWatermarkRemovalEnabled() ? "下载去水印已开启" : "下载去水印已关闭";
		if (TryGetCurrentCoreWebView2(out var core))
			_ = core.ExecuteScriptAsync(BuildWatermarkToggleStateScript());
	}

	public void NotifyWatermarkRemovalUnavailable()
	{
		if (!Dispatcher.CheckAccess())
		{
			Dispatcher.BeginInvoke(new Action(NotifyWatermarkRemovalUnavailable));
			return;
		}

		StatusTextBlock.Text = "下载去水印可直接切换；如页面未更新，请重新打开当前页面";
	}

	private bool EnsureCanAddAccounts(int additionalCount = 1)
	{
		return true;
	}
	
	private void ShowAddAccountDialog() => AddAccountButton_Click(null, null);
	private void ShowImportDialog() => ImportAccountButton_Click(null, null);
	private void ShowTaskDialog()
	{
		var dialog = new TextInputDialog("新建生成任务", "请输入视频生成提示词：") { Owner = this };
		if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value)) return;

		GetTaskScheduler().AddTask(new VideoTask { Prompt = dialog.Value });
		StatusTextBlock.Text = $"已加入任务中心：{dialog.Value[..Math.Min(24, dialog.Value.Length)]}";
	}
	private async void RefreshQuotaAsync()
	{
		try
		{
			if (_quotaChecker != null) await _quotaChecker.CheckAllAccountsAsync();
		}
		catch (Exception ex)
		{
			App.LogException("MainWindow.RefreshQuotaAsync", ex);
		}
	}
	private void ShowWizard()
	{
		var wizard = new FirstRunWizard();
		wizard.ShowDialog();
	}
	
	private void ShowDebugWindow()
	{
		var debug = new DebugWindow(this);
		debug.Show();
	}

	private void DolaTabButton_Click(object sender, RoutedEventArgs e)
	{
		accountFilter = AccountType.Dola;
		RefreshAccountList();
	}

	private void DoubaoTabButton_Click(object sender, RoutedEventArgs e)
	{
		accountFilter = AccountType.Doubao;
		RefreshAccountList();
	}

	private async void RefreshAccountsButton_Click(object sender, RoutedEventArgs e)
	{
		var selected = AccountsListBox.SelectedItem as AccountInfo;
		RefreshAccountsButton.IsEnabled = false;
		RefreshAccountsButton.Content = "检测中...";
		StatusTextBlock.Text = "正在检测当前平台账号状态和额度...";
		try
		{
			var targets = accounts.Where(a => a.Type == accountFilter).ToList();
			var quotaChecked = 0;
			var quotaKnown = 0;
			foreach (var account in targets)
			{
				var result = await RefreshSingleAccountStatusAndQuotaAsync(account);
				if (result.quotaChecked) quotaChecked++;
				if (result.quotaKnown) quotaKnown++;
			}
			RefreshAccountList(selected);
			StatusTextBlock.Text = $"账号状态已复查：{targets.Count} 个，额度有效 {quotaKnown}/{quotaChecked}，{DateTime.Now:HH:mm:ss}";
		}
		catch (Exception ex)
		{
			App.LogException("MainWindow.RefreshAccountsButton", ex);
			StatusTextBlock.Text = "账号状态刷新失败，请查看日志";
		}
		finally
		{
			RefreshAccountsButton.Content = "刷新状态";
			RefreshAccountsButton.IsEnabled = true;
		}
	}

	private async Task<(bool? loginState, bool quotaChecked, bool quotaKnown)> RefreshSingleAccountStatusAndQuotaAsync(AccountInfo account)
	{
		if (TryGetSessionCoreWebView2(account.Id, out var activeCore))
		{
			if (!TryGetCoreSource(activeCore, out var source) || !IsUrlForAccountType(source, account.Type))
				await NavigateAndWaitAsync(activeCore, GetDefaultHomeUrl(account.Type));
			var login = await CheckLoginStatusWithRetriesAsync(account, activeCore);
			var quota = _quotaChecker != null ? await _quotaChecker.CheckSingleAccountAsync(account.Id, activeCore) : null;
			return (login, quota != null, IsKnownQuota(account, quota));
		}

		var browser = new WebView2
		{
			Width = 1280,
			Height = 900,
			IsHitTestVisible = false
		};

		HiddenBrowserHost.Width = 1280;
		HiddenBrowserHost.Height = 900;
		HiddenBrowserHost.Children.Clear();
		HiddenBrowserHost.Children.Add(browser);
		try
		{
			account.DataFolder = GetAccountDataFolder(account);
			Directory.CreateDirectory(account.DataFolder);
			var environmentOptions = CreateEnvironmentOptions(account);
			await browser.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, account.DataFolder, environmentOptions));
			browser.CoreWebView2.NewWindowRequested += CoreWebView2_NewWindowRequested;
			await NavigateAndWaitAsync(browser.CoreWebView2, GetDefaultHomeUrl(account.Type));
			var login = await CheckLoginStatusWithRetriesAsync(account, browser.CoreWebView2);
			var quota = _quotaChecker != null ? await _quotaChecker.CheckSingleAccountAsync(account.Id, browser.CoreWebView2) : null;
			return (login, quota != null, IsKnownQuota(account, quota));
		}
		finally
		{
			HiddenBrowserHost.Children.Remove(browser);
			browser.Dispose();
		}
	}

	private static bool IsKnownQuota(AccountInfo account, QuotaInfo? quota)
	{
		if (quota == null) return false;
		return account.Type == AccountType.Dola
			? quota.DolaRemainingQuota >= 0
			: quota.DoubaoRemainingQuota >= 0;
	}

	private void RefreshAccountList(AccountInfo? preferredSelection = null)
	{
		RefreshQuotaPresentations();
		UpdateCurrentAccountFlags(currentAccount);
		var filtered = accounts.Where(a => a.Type == accountFilter).ToList();
		AccountsListBox.ItemsSource = filtered;
		UpdateAccountTabButtons();

		var selected = preferredSelection != null && filtered.Any(a => a.Id == preferredSelection.Id)
			? preferredSelection
			: currentAccount != null && filtered.Any(a => a.Id == currentAccount.Id)
				? currentAccount
				: filtered.FirstOrDefault();

		if (AccountsListBox.SelectedItem != selected)
			AccountsListBox.SelectedItem = selected;
	}

	private void RefreshAccountCards()
	{
		RefreshQuotaPresentations();
		UpdateCurrentAccountFlags(currentAccount);
		UpdateAccountTabButtons();
	}

	internal void RefreshAccountCardsForApi() => RefreshAccountCards();

	private void RefreshQuotaPresentations()
	{
		var ledger = GetQuotaLedger();

		foreach (var account in accounts)
		{
			if (account.Type != AccountType.Dola)
			{
				account.SetQuotaPresentation(
					account.PlatformRemainingQuota,
					account.PlatformRemainingQuota >= 0 ? "platform_cached" : "unknown",
					null,
					null);
				continue;
			}

			var snapshot = ledger.ResolvePresentationSnapshot(account.Id, account.PlatformRemainingQuota, account.DolaQuotaConfirmedAt, account.DolaQuotaSource);
			account.SetQuotaPresentation(snapshot.Remaining, snapshot.Source, snapshot.CheckedAt, snapshot.NextRetryAfter);
		}
	}

	private void RefreshQuotaCountdownDisplays()
	{
		foreach (var account in accounts)
		{
			account.RefreshQuotaCountdownDisplay();
			account.RefreshLoginFreshnessDisplay();
		}
	}

	private void UpdateCurrentAccountFlags(AccountInfo? activeAccount)
	{
		foreach (var account in accounts)
			account.IsCurrent = activeAccount != null && account.Id == activeAccount.Id;
	}

	private void UpdateAccountTabButtons()
	{
		DolaTabButton.Content = $"DOLA ({accounts.Count(a => a.Type == AccountType.Dola)})";
		DoubaoTabButton.Content = $"豆包 ({accounts.Count(a => a.Type == AccountType.Doubao)})";
		ApplyAccountTabStyle(DolaTabButton, accountFilter == AccountType.Dola, "#8B5CF6");
		ApplyAccountTabStyle(DoubaoTabButton, accountFilter == AccountType.Doubao, "#3B82F6");
	}

	private static void ApplyAccountTabStyle(Button button, bool active, string activeColor)
	{
		button.Background = BrushFrom(active ? activeColor : "#F3F4F6");
		button.Foreground = BrushFrom(active ? "#FFFFFF" : "#374151");
		button.BorderBrush = BrushFrom(active ? activeColor : "#D1D5DB");
	}

	private static Brush BrushFrom(string color)
	{
		var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
		brush.Freeze();
		return brush;
	}
	
	private void MainWindow_Closing(object? sender, CancelEventArgs e)
	{
		try
		{
			if (!_allowApplicationExit && (_notifyIcon != null || _miniWindow != null))
			{
				e.Cancel = true;
				_ = PauseAllSessionMediaAsync("close-to-tray");
				Hide();
				ShowMiniWindow();
				_notifyIcon?.ShowBalloonTip(1500, "豆包DOLA", "已缩小到右下角，右键托盘图标可退出", System.Windows.Forms.ToolTipIcon.Info);
				return;
			}

			_ = PauseAllSessionMediaAsync("closing");
			PersistCurrentAddress();
			SaveSettings();

			// 停止所有管理器
			_keepAliveManager?.Dispose();
			_keepAliveManager = null;
			_memoryManager?.Dispose();
			_memoryManager = null;
			_quotaChecker?.Dispose();
			_quotaChecker = null;
			_apiServer?.Dispose();
			_apiServer = null;
			_taskScheduler?.Dispose();
			_taskScheduler = null;
			if (_statusBarTimer != null)
			{
				_statusBarTimer.Stop();
				_statusBarTimer.Tick -= StatusBarTimer_Tick;
				_statusBarTimer = null;
			}

			// [新增] 释放托盘图标和悬浮窗
			CleanupTrayIcon();
			_miniWindow?.Close();
			_miniWindow = null;

			foreach (var session in sessions.Values) DisposeSession(session);
			sessions.Clear();
		}
		catch (Exception ex)
		{
			App.LogException("MainWindow_Closing", ex);
		}
	}

	internal async Task SwitchAccountAsync(AccountInfo account)
	{
		if (isSwitchingAccount)
		{
			pendingSwitchAccount = account;
			return;
		}
		while (true)
		{
			pendingSwitchAccount = null;
			isSwitchingAccount = true;
			try { await SwitchAccountCoreAsync(account); }
			catch (Exception ex)
			{
				App.LogException("SwitchAccountAsync", ex);
				StatusTextBlock.Text = "切换账号失败，已写入日志。";
			}
			finally { isSwitchingAccount = false; }

			if (pendingSwitchAccount != null && pendingSwitchAccount != account)
			{ account = pendingSwitchAccount; continue; }
			break;
		}
	}

	private async Task SwitchAccountCoreAsync(AccountInfo account)
	{
		if (currentAccount != null && currentAccount.Id != account.Id)
			await PauseCurrentSessionMediaAsync("switch-account");
		PersistCurrentAddress();
		BrowserHost.Content = null;
		currentAccount = account;
		_memoryManager?.MarkAccountActive(account.Id);
		appSettings.CurrentAccountId = account.Id;
		UpdateCurrentAccountFlags(account);
		account.DataFolder = GetAccountDataFolder(account);
		Directory.CreateDirectory(account.DataFolder);

		if (sessions.TryGetValue(account.Id, out var existingSession)
			&& !TryGetSessionCoreWebView2(existingSession, out _))
		{
			if (currentBrowser == existingSession.Browser)
			{
				BrowserHost.Content = null;
				currentBrowser = null;
			}
			sessions.Remove(account.Id);
			DisposeSession(existingSession);
			App.LogMessage("Session.Recreate", $"{account.Name}: 旧 WebView2 已失效，切换时重建会话");
		}

		if (!sessions.TryGetValue(account.Id, out var session))
		{
			session = await CreateSessionAsync(account);
			sessions[account.Id] = session;
		}
		currentBrowser = session.Browser;
		BrowserHost.Content = currentBrowser;
		var expectedUrl = NormalizeUrlForAccount(account.LastUrl, account.Type);
		var sourceUrl = currentBrowser.Source?.ToString() ?? "";
		if (!IsUrlForAccountType(sourceUrl, account.Type) && TryGetCurrentCoreWebView2(out var core))
		{
			core.Navigate(expectedUrl);
			account.LastUrl = expectedUrl;
			sourceUrl = expectedUrl;
		}
		UrlTextBox.Text = string.IsNullOrWhiteSpace(sourceUrl) ? expectedUrl : sourceUrl;
		StatusTextBlock.Text = "使用 " + account.Name;
		SaveSettings();
		_currentChainSourceUrl = null;
		_doubaoVideoCache.Clear();
		UpdateRuntimeStatusBar();
		if (TryGetCurrentCoreWebView2(out var activeCore))
		{
			BrowserMediaSilencer.TrySetMuted(activeCore, false, "active-account");
			await UpdateMediaPanelAsync(activeCore);
			QueueAutoLoginCheck(activeCore, force: true);
		}
	}

	private async Task<BrowserSession> CreateSessionAsync(AccountInfo account)
	{
		var browser = new WebView2();
		BrowserHost.Content = browser;
		try
		{
			var environmentOptions = CreateEnvironmentOptions(account);
			await browser.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, account.DataFolder, environmentOptions));
			downloadHelper = new DownloadHelper(this);
			browser.CoreWebView2.AddHostObjectToScript("downloadHelper", downloadHelper);
			AddRequestFilters(browser.CoreWebView2);
			browser.CoreWebView2.WebResourceRequested += CoreWebView2_WebResourceRequested;
			browser.CoreWebView2.WebResourceResponseReceived += CoreWebView2_WebResourceResponseReceived;
			browser.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
			browser.CoreWebView2.SourceChanged += CoreWebView2_SourceChanged;
			browser.CoreWebView2.NavigationCompleted += CoreWebView2_NavigationCompleted;
			browser.CoreWebView2.ProcessFailed += CoreWebView2_ProcessFailedHandler;
			browser.CoreWebView2.DownloadStarting += CoreWebView2_DownloadStarting;
			browser.CoreWebView2.NewWindowRequested += CoreWebView2_NewWindowRequested;
			var url = NormalizeUrlForAccount(account.LastUrl, account.Type);
			browser.Source = new Uri(url);
			account.LastUrl = url;
			return new BrowserSession(account.Id, browser);
		}
		catch
		{
			if (BrowserHost.Content == browser) BrowserHost.Content = null;
			browser.Dispose();
			throw;
		}
	}

	private void CoreWebView2_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
	{
		if (sender is not CoreWebView2 core || string.IsNullOrWhiteSpace(e.Uri)) return;
		e.Handled = true;
		core.Navigate(e.Uri);
		App.LogMessage("WebView.NewWindow", $"已在当前 WebView 打开新窗口: {e.Uri}");
	}

	private CoreWebView2EnvironmentOptions CreateEnvironmentOptions(AccountInfo account)
	{
		var proxySource = "none";
		var systemProxyArguments = account.Type == AccountType.Dola
			? DetectSystemProxyArguments(out proxySource)
			: new List<string>();
		if (account.Type == AccountType.Dola && string.IsNullOrWhiteSpace(appSettings.DolaProxyServer))
			App.LogMessage("Proxy", $"{account.Name}(DOLA) auto proxy source={proxySource}");

		var browserArguments = ProxyPolicy.BuildBrowserArguments(
			account.Type,
			appSettings.DolaProxyServer,
			appSettings.DolaProxyBypassList,
			systemProxyArguments);

		// 为每个账号分配唯一的CDP调试端口（基础端口18790 + 账号索引）
		var cdpPort = 18790 + accounts.IndexOf(account);
		var cdpArg = $"--remote-debugging-port={cdpPort}";
		browserArguments = string.IsNullOrWhiteSpace(browserArguments)
			? cdpArg
			: $"{browserArguments} {cdpArg}";

		var options = new CoreWebView2EnvironmentOptions
		{
			// [优化] 允许跨域Cookie，增强OAuth登录兼容性
			AllowSingleSignOnUsingOSPrimaryAccount = true,
			// [优化] 启用持久化Cookie存储
			ExclusiveUserDataFolderAccess = false,
		};
		
		// [优化] 添加Chrome启动参数增强Cookie持久化
		var enhancedArgs = new List<string>();
		if (!string.IsNullOrWhiteSpace(browserArguments))
			enhancedArgs.Add(browserArguments);
		
		// 保持后台运行，不要自动清理Cookie
		enhancedArgs.Add("--disable-background-timer-throttling");
		enhancedArgs.Add("--disable-backgrounding-occluded-windows");
		// 延长Cookie有效期
		enhancedArgs.Add("--enable-features=CookieSameSiteConsidersRedirectChain");
		// 禁用自动清理
		enhancedArgs.Add("--disable-features=ClearDataOnExit");
		enhancedArgs.Add("--autoplay-policy=no-user-gesture-required");
		
		options.AdditionalBrowserArguments = string.Join(" ", enhancedArgs);
		
		App.LogMessage("Proxy", $"{account.Name}({account.TypeDisplay}) args={options.AdditionalBrowserArguments} CDP={cdpPort}");
		return options;
	}

	private static List<string> DetectSystemProxyArguments(out string source)
	{
		source = "none";
		var args = new List<string>();
		try
		{
			using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
			var proxyEnabled = key?.GetValue("ProxyEnable") is int enabled && enabled != 0;
			var proxyServer = key?.GetValue("ProxyServer") as string;
			var autoConfigUrl = key?.GetValue("AutoConfigURL") as string;

		if (proxyEnabled && !string.IsNullOrWhiteSpace(proxyServer))
		{
			// 确保代理地址有 http:// 前缀
			var proxyValue = proxyServer.Trim();
			if (!proxyValue.StartsWith("http://") && !proxyValue.StartsWith("https://") && !proxyValue.StartsWith("socks5://"))
				proxyValue = "http://" + proxyValue;
			args.Add("--proxy-server=" + ProxyPolicy.QuoteBrowserArgument(proxyValue));
			source = "windows-proxy";
			return args;
		}

			if (!string.IsNullOrWhiteSpace(autoConfigUrl))
			{
				args.Add("--proxy-pac-url=" + ProxyPolicy.QuoteBrowserArgument(autoConfigUrl.Trim()));
				source = "windows-pac";
				return args;
			}
		}
		catch (Exception ex)
		{
			App.LogException("Proxy.DetectWindows", ex);
		}

		var envProxy = Environment.GetEnvironmentVariable("HTTPS_PROXY")
			?? Environment.GetEnvironmentVariable("https_proxy")
			?? Environment.GetEnvironmentVariable("HTTP_PROXY")
			?? Environment.GetEnvironmentVariable("http_proxy");
		if (!string.IsNullOrWhiteSpace(envProxy))
		{
			args.Add("--proxy-server=" + ProxyPolicy.QuoteBrowserArgument(envProxy.Trim()));
			source = "env";
		}

		return args;
	}

	private static void AddRequestFilters(CoreWebView2 core)
	{
		core.AddWebResourceRequestedFilter("*doubao.com/samantha/skill/pack*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
		core.AddWebResourceRequestedFilter("*dola.com/samantha/skill/pack*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
		core.AddWebResourceRequestedFilter("*doubao.com/alice/slot/action_bar_v3/get_item_conf*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
		core.AddWebResourceRequestedFilter("*dola.com/alice/slot/action_bar_v3/get_item_conf*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
		core.AddWebResourceRequestedFilter("*doubao.com/im/chain/single*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
		core.AddWebResourceRequestedFilter("*dola.com/im/chain/single*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
		core.AddWebResourceRequestedFilter("*doubao.com/*chat/completion*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
		core.AddWebResourceRequestedFilter("*dola.com/*chat/completion*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
		core.AddWebResourceRequestedFilter("*doubao.com/*generate*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
		core.AddWebResourceRequestedFilter("*dola.com/*generate*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
	}

	private async void CoreWebView2_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
	{
		try
		{
			if (sender is not CoreWebView2 core) return;
			string uri = e.Request.Uri ?? "";
			string? skillPackJson = _durationForcer?.IsEnabled == true ? GetSkillPackResponseJson(uri) : null;
			var env = core.Environment;

			if (skillPackJson != null)
			{
				e.Response = e.Request.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase)
					? CreateTextResponse(env, "", 204, "No Content", "text/plain; charset=utf-8")
					: CreateTextResponse(env, skillPackJson, 200, "OK", "application/json; charset=utf-8");
				return;
			}

			if (_durationForcer?.IsEnabled == true
				&& uri.Contains(".com/alice/slot/action_bar_v3/get_item_conf", StringComparison.OrdinalIgnoreCase))
			{
				var deferral = e.GetDeferral();
				try { e.Response = await RewriteActionBarResponseAsync(core, env, e); }
				finally { CompleteDeferral(deferral, "ActionBar"); }
				return;
			}

			var requestForcer = GetGenerationRequestForcer(core, out var requestTarget);
			if (requestForcer?.ShouldPatchRequests == true && DurationForcer.IsGenerationSubmitRequest(uri, e.Request.Method))
			{
				// P0-2: a read-only capture binding for this attempt suppresses
				// request patching so the chat page is mirrored without mutating
				// the outbound generation submit.
				if (ReconciliationWiring.ShouldSuppressRequestPatch(core)
					|| ReconciliationWiring.ShouldSuppressRequestPatch(requestTarget?.AttemptIdentity))
				{
					App.LogMessage("MainWindow.ReadOnlyCapture",
						$"read-only capture active | skipping request patch for {requestTarget?.AttemptIdentity ?? ""}");
					return;
				}
				var body = ReadRequestBody(e.Request);
				if (body.Length > 0)
				{
					var originalBody = Encoding.UTF8.GetString(body);
					var patchedBody = requestForcer.PatchRequestBody(originalBody);
					var effectiveBody = string.Equals(originalBody, patchedBody, StringComparison.Ordinal) ? originalBody : patchedBody;
					e.Request.Content = new MemoryStream(Encoding.UTF8.GetBytes(effectiveBody), writable: false);
					var path = Uri.TryCreate(uri, UriKind.Absolute, out var parsedUri) ? parsedUri.AbsolutePath : uri;
					var result = string.Equals(originalBody, patchedBody, StringComparison.Ordinal) ? "unchanged_or_unrecognized" : "patched_in_place";
					App.LogMessage("GenerationSpec.Request",
						$"{requestTarget?.AttemptIdentity ?? "legacy"} | {result} | {requestForcer.TargetDuration}s / {requestForcer.TargetRatio} | {path}");
					return;
				}
			}

			if (!uri.Contains("doubao.com/im/chain/single", StringComparison.OrdinalIgnoreCase)
			 && !uri.Contains("dola.com/im/chain/single", StringComparison.OrdinalIgnoreCase)) return;

			var d = e.GetDeferral();
			try { e.Response = await RewriteChainSingleResponseAsync(core, env, e); }
			finally { CompleteDeferral(d, "ChainSingle"); }
		}
		catch (Exception ex) { App.LogException("CoreWebView2_WebResourceRequested", ex); }
	}

	private async void CoreWebView2_WebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
	{
		try
		{
			var url = e.Request?.Uri ?? "";
			var contentType = "";
			try { contentType = e.Response?.Headers?.GetHeader("Content-Type") ?? ""; }
			catch { }
			if (!MediaResponsePolicy.IsVideoCandidate(url, contentType)) return;

			var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();
			var core = sender as CoreWebView2;
			var account = core == null ? null : GetAccountForCore(core);
			BrowserGenerationTarget? generationTarget = null;
			if (core != null)
				_ = GetGenerationRequestForcer(core, out generationTarget);
			var readOnlyAttempt = core != null
				&& ReconciliationWiring.TryGetReadOnlyAttemptForCore(core, out var boundAttempt)
					? boundAttempt
					: null;
			var captureAttempt = ReconciliationWiring.ResolveEffectiveCaptureAttemptIdentity(
				readOnlyAttempt, generationTarget?.AttemptIdentity);
			if (string.IsNullOrWhiteSpace(captureAttempt))
			{
				App.LogMessage("MediaResponse", $"skip unscoped historical video candidate | url={url}");
				return;
			}
			await RegisterMediaItemAsync(new MediaItem
			{
				Type = "视频",
				Url = url,
				Thumbnail = "",
				AddedTime = DateTime.Now,
				UniqueKey = BuildTaskScopedMediaKey("vid_response_", digest, captureAttempt),
				Vid = "",
				TaskId = captureAttempt,
				AccountId = account?.Id,
				Platform = account?.TypeDisplay
			});
		}
		catch (Exception ex)
		{
			App.LogException("CoreWebView2_WebResourceResponseReceived", ex);
		}
	}

	private static string? GetSkillPackResponseJson(string uri)
	{
		if (uri.Contains("doubao.com/samantha/skill/pack", StringComparison.OrdinalIgnoreCase)) return PatchActionBarDuration(DoubaoSkillPackResponseJson);
		if (uri.Contains("dola.com/samantha/skill/pack", StringComparison.OrdinalIgnoreCase)) return PatchActionBarDuration(DolaSkillPackResponseJson);
		return null;
	}

	private async Task<CoreWebView2WebResourceResponse> RewriteActionBarResponseAsync(CoreWebView2 core, CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e)
	{
		try
		{
			using var msg = new HttpRequestMessage(new HttpMethod(e.Request.Method), e.Request.Uri);
			var body = ReadRequestBody(e.Request);
			if (body.Length > 0) msg.Content = new ByteArrayContent(body);
			CopyRequestHeaders(e.Request, msg);
			await AddWebViewCookiesAsync(core, e.Request.Uri, msg);
			using var resp = await InterceptHttpClient.SendAsync(msg);
			var text = await resp.Content.ReadAsStringAsync();
			App.LogMessage("ActionBar Original", text.Length > 300 ? text[..300] + "..." : text);
			var patched = PatchActionBarDuration(text);
			if (text != patched) App.LogMessage("ActionBar Patched", "已动态插入 15s 选项");
			else App.LogMessage("ActionBar Patched", "未检测到需要插入 15s");
			return CreateTextResponse(env, patched, (int)resp.StatusCode, resp.ReasonPhrase ?? "OK", GetContentType(resp, "application/json; charset=utf-8"));
		}
		catch (Exception ex)
		{
			App.LogException("RewriteActionBarResponseAsync", ex);
			return CreateTextResponse(env, $"{{\"code\":500,\"msg\":\"{EscapeJson(ex.Message)}\"}}", 500, "Internal Server Error", "application/json; charset=utf-8");
		}
	}

	private static string PatchActionBarDuration(string json)
	{
		try
		{
			var node = JsonNode.Parse(json);
			if (node == null) return json;
			bool changed = false;
			PatchDurationNode(node, ref changed);
			return changed ? node.ToJsonString(new() { WriteIndented = false }) : json;
		}
		catch (Exception ex) { App.LogException("PatchActionBarDuration", ex); return json; }
	}

	private static void PatchDurationNode(JsonNode node, ref bool changed)
	{
		if (node == null) return;
		if (node is JsonObject obj)
		{
			// 查找 action bar 中 label="时长" 的 option_list，并把 15s 设为默认。
			if (obj.TryGetPropertyValue("label", out var lbl) && lbl?.GetValue<string>() == "时长"
				&& obj.TryGetPropertyValue("option_list", out var ol) && ol is JsonArray arr)
			{
				ForceDurationOptionsTo15(arr, ref changed);
			}
			// 查找 skill pack 中 value="duration" 的 options，并把 15s 设为默认。
			if (obj.TryGetPropertyValue("value", out var value) && value?.GetValue<string>() == "duration"
				&& obj.TryGetPropertyValue("options", out var options) && options is JsonArray skillOptions)
			{
				ForceDurationOptionsTo15(skillOptions, ref changed);
			}
			if (obj.TryGetPropertyValue("label", out var ratioLabel) && ratioLabel?.GetValue<string>() == "比例"
				&& obj.TryGetPropertyValue("option_list", out var ratioOptionList) && ratioOptionList is JsonArray ratioOptions)
			{
				ForceRatioOptionsTo9x16(ratioOptions, ref changed);
			}
			if (obj.TryGetPropertyValue("value", out var ratioValue)
				&& IsRatioControlValue(ratioValue)
				&& obj.TryGetPropertyValue("options", out var ratioSkillOptions) && ratioSkillOptions is JsonArray ratioSkillArray)
			{
				ForceRatioOptionsTo9x16(ratioSkillArray, ref changed);
			}
			foreach (var kv in obj.ToList())
			{
				if (kv.Value is JsonValue jv && jv.TryGetValue<string>(out var sv) && !string.IsNullOrEmpty(sv)
					&& sv.TrimStart().StartsWith("{"))
				{
					try
					{
						var inner = JsonNode.Parse(sv);
						if (inner != null) { bool c2 = false; PatchDurationNode(inner, ref c2); if (c2) { obj[kv.Key] = JsonValue.Create(inner.ToJsonString(new() { WriteIndented = false })); changed = true; } }
					}
					catch (Exception ex) { App.LogException("MainWindow.PatchDurationNode", ex); }
				}
				else if (kv.Value != null) PatchDurationNode(kv.Value, ref changed);
			}
			return;
		}
		if (node is JsonArray a2) foreach (var item in a2) if (item != null) PatchDurationNode(item, ref changed);
	}

	private static void ForceDurationOptionsTo15(JsonArray arr, ref bool changed)
	{
		if (!arr.Any(item => item is JsonObject option && IsDuration15Option(option)))
		{
			var idx = arr.Count;
			for (var i = 0; i < arr.Count; i++)
				if (arr[i] is JsonObject option && IsDuration10Option(option)) { idx = i + 1; break; }
			arr.Insert(idx, new JsonObject
			{
				["display_text"] = "15s",
				["show_name"] = "15s",
				["option_key"] = "15",
				["value"] = "15",
				["is_default"] = true,
				["sub_display"] = ""
			});
			changed = true;
			App.LogMessage("ActionBar", "已插入 15s 选项");
		}

		foreach (var item in arr)
		{
			if (item is not JsonObject option) continue;
			var shouldDefault = IsDuration15Option(option);
			SetJsonBool(option, "is_default", shouldDefault, ref changed);
			SetJsonBool(option, "selected", shouldDefault, ref changed);
			SetJsonBool(option, "is_selected", shouldDefault, ref changed);
		}
	}

	private static bool IsDuration15Option(JsonObject option) => IsDurationOption(option, "15", "15s");
	private static bool IsDuration10Option(JsonObject option) => IsDurationOption(option, "10", "10s");

	private static void ForceRatioOptionsTo9x16(JsonArray arr, ref bool changed)
	{
		if (!arr.Any(item => item is JsonObject option && IsRatio9x16Option(option)))
		{
			var idx = arr.Count;
			for (var i = 0; i < arr.Count; i++)
				if (arr[i] is JsonObject option && IsRatio16x9Option(option)) { idx = i + 1; break; }
			arr.Insert(idx, new JsonObject
			{
				["display_text"] = "9:16",
				["show_name"] = "9:16",
				["option_key"] = "9:16",
				["value"] = "9:16",
				["is_default"] = true,
				["sub_display"] = ""
			});
			changed = true;
			App.LogMessage("ActionBar", "已插入 9:16 选项");
		}

		foreach (var item in arr)
		{
			if (item is not JsonObject option) continue;
			var shouldDefault = IsRatio9x16Option(option);
			SetJsonBool(option, "is_default", shouldDefault, ref changed);
			SetJsonBool(option, "selected", shouldDefault, ref changed);
			SetJsonBool(option, "is_selected", shouldDefault, ref changed);
		}
	}

	private static bool IsRatioControlValue(JsonNode? value)
	{
		return value is JsonValue jsonValue
			&& jsonValue.TryGetValue<string>(out var text)
			&& (string.Equals(text, "ratio", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(text, "aspect_ratio", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(text, "aspectRatio", StringComparison.OrdinalIgnoreCase));
	}

	private static bool IsRatio9x16Option(JsonObject option) => IsRatioOption(option, "9:16");
	private static bool IsRatio16x9Option(JsonObject option) => IsRatioOption(option, "16:9");

	private static bool IsRatioOption(JsonObject option, string ratio)
	{
		return string.Equals(TryGetJsonString(option, "option_key"), ratio, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(TryGetJsonString(option, "value"), ratio, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(TryGetJsonString(option, "display_text"), ratio, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(TryGetJsonString(option, "show_name"), ratio, StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsDurationOption(JsonObject option, string key, string label)
	{
		return TryGetJsonString(option, "option_key") == key
			|| TryGetJsonString(option, "value") == key
			|| string.Equals(TryGetJsonString(option, "display_text"), label, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(TryGetJsonString(option, "show_name"), label, StringComparison.OrdinalIgnoreCase);
	}

	private static string? TryGetJsonString(JsonObject obj, string name)
	{
		return obj.TryGetPropertyValue(name, out var value) && value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text)
			? text
			: null;
	}

	private static void SetJsonBool(JsonObject obj, string name, bool value, ref bool changed)
	{
		if (obj.TryGetPropertyValue(name, out var existing)
			&& existing is JsonValue existingValue
			&& existingValue.TryGetValue<bool>(out var current)
			&& current == value)
			return;
		obj[name] = value;
		changed = true;
	}

	private async Task<CoreWebView2WebResourceResponse> RewriteDurationSubmitRequestAsync(
		CoreWebView2 core,
		CoreWebView2Environment env,
		CoreWebView2WebResourceRequestedEventArgs e,
		byte[] patchedBody)
	{
		try
		{
			using var msg = new HttpRequestMessage(new HttpMethod(e.Request.Method), e.Request.Uri);
			msg.Content = new ByteArrayContent(patchedBody);
			CopyRequestHeaders(e.Request, msg);
			await AddWebViewCookiesAsync(core, e.Request.Uri, msg);
			App.LogMessage("DurationForcer", $"请求体已代理强制为 {_durationForcer?.TargetDuration}s / {_durationForcer?.TargetRatio} | {e.Request.Uri}");
			using var resp = await InterceptHttpClient.SendAsync(msg);
			var bytes = await resp.Content.ReadAsByteArrayAsync();
			return CreateBytesResponse(env, bytes, (int)resp.StatusCode, resp.ReasonPhrase ?? "OK", GetContentType(resp, "application/json; charset=utf-8"));
		}
		catch (Exception ex)
		{
			App.LogException("RewriteDurationSubmitRequestAsync", ex);
			return CreateTextResponse(env, $"{{\"code\":500,\"msg\":\"{EscapeJson(ex.Message)}\"}}", 500, "Internal Server Error", "application/json; charset=utf-8");
		}
	}

	private async Task<CoreWebView2WebResourceResponse> RewriteChainSingleResponseAsync(CoreWebView2 core, CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e)
	{
		try
		{
			using var msg = new HttpRequestMessage(new HttpMethod(e.Request.Method), e.Request.Uri);
			var body = ReadRequestBody(e.Request);
			if (body.Length > 0) msg.Content = new ByteArrayContent(body);
			CopyRequestHeaders(e.Request, msg);
			await AddWebViewCookiesAsync(core, e.Request.Uri, msg);
			using var resp = await InterceptHttpClient.SendAsync(msg);
			var originalBody = await resp.Content.ReadAsStringAsync();
			var uri = e.Request.Uri ?? "";
			var domain = new Uri(uri).Host.ToLower();

			if (uri != _currentChainSourceUrl)
			{
				_currentChainSourceUrl = uri;
				_doubaoVideoCache.Clear();
				Dispatcher.Invoke(UpdateRuntimeStatusBar);
				App.LogMessage("MediaList", "切换页面，保留已捕获媒体列表");
			}

			var list = ExtractMediaItems(originalBody, domain);
			if (list.Count > 0)
			{
				App.LogMessage("ExtractMedia", $"提取到 {list.Count} 个媒体项");
				var existingKeys = new HashSet<string>(mediaItems.Select(m => m.UniqueKey));
				var addedItems = new List<MediaItem>();
				var account = GetAccountForCore(core);
				var generationTarget = GetBrowserGenerationTarget(core);
				var readOnlyAttempt = ReconciliationWiring.TryGetReadOnlyAttemptForCore(core, out var boundAttempt)
					? boundAttempt
					: null;
				var captureAttempt = ReconciliationWiring.ResolveEffectiveCaptureAttemptIdentity(
					readOnlyAttempt, generationTarget?.AttemptIdentity);
				if (string.IsNullOrWhiteSpace(captureAttempt))
				{
					App.LogMessage("ExtractMedia", $"skip {list.Count} unscoped historical media items");
					return CreateTextResponse(env, originalBody, (int)resp.StatusCode, resp.ReasonPhrase ?? "OK", GetContentType(resp, "application/json; charset=utf-8"));
				}
				foreach (var item in list)
				{
					item.AccountId = account?.Id;
					item.Platform = account?.TypeDisplay;
					item.TaskId = captureAttempt;
					item.UniqueKey = BuildTaskScopedMediaKey("chain_", item.UniqueKey, captureAttempt);
					if (domain.Contains("doubao.com") && item.Type == "视频" && !string.IsNullOrEmpty(item.Vid))
					{
						if (!_doubaoVideoCache.TryGetValue(item.Vid, out var vurl))
						{
							vurl = await ResolveDoubaoVideoUrlAsync(core, item.Vid);
							if (!string.IsNullOrEmpty(vurl)) _doubaoVideoCache[item.Vid] = vurl;
							else vurl = item.Url;
						}
						item.Url = vurl;
					}
					if (existingKeys.Add(item.UniqueKey))
					{
						mediaItems.Add(item);
						addedItems.Add(item);
						App.LogMessage("MediaAdded", $"新增: {item.UniqueKey} -> {item.Url}");
					}
				}
				if (addedItems.Count > 0)
					_mediaIndexStore.Upsert(addedItems);
				Dispatcher.Invoke(UpdateRuntimeStatusBar);
				await UpdateMediaPanelAsync(core);
			}
			return CreateTextResponse(env, originalBody, (int)resp.StatusCode, resp.ReasonPhrase ?? "OK", GetContentType(resp, "application/json; charset=utf-8"));
		}
		catch (Exception ex)
		{
			App.LogException("RewriteChainSingleResponseAsync", ex);
			return CreateTextResponse(env, $"{{\"code\":500,\"msg\":\"{EscapeJson(ex.Message)}\"}}", 500, "Internal Server Error", "application/json; charset=utf-8");
		}
	}

	private async Task<string?> ResolveDoubaoVideoUrlAsync(CoreWebView2 core, string vid)
	{
		try
		{
			var cookies = string.Join("; ", (await core.CookieManager.GetCookiesAsync("https://www.doubao.com")).Select(c => $"{c.Name}={c.Value}"));
			using var req = new HttpRequestMessage(HttpMethod.Post,
				"https://www.doubao.com/samantha/media/get_play_info?aid=497858&device_platform=web&samantha_web=1&use-olympus-account=1&version_code=20800&pkg_type=release_version")
			{
				Content = new StringContent(JsonSerializer.Serialize(new { key = vid, type = "video" }), Encoding.UTF8, "application/json")
			};
			req.Headers.Add("Accept", "application/json");
			if (!string.IsNullOrEmpty(cookies)) req.Headers.Add("Cookie", cookies);
			req.Headers.Add("Origin", "https://www.doubao.com");
			req.Headers.Add("Referer", "https://www.doubao.com/");
			using var resp = await InterceptHttpClient.SendAsync(req);
			if (!resp.IsSuccessStatusCode) return null;
			using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
			var root = doc.RootElement;
			if (root.TryGetProperty("code", out var codeEl) && codeEl.GetInt32() == 0 && root.TryGetProperty("data", out var dataEl))
			{
				static string FixWatermark(string u) =>
					!u.Contains("lr=") ? u + (u.Contains("?") ? "&" : "?") + "lr=video_gen_no_watermark"
					: Regex.Replace(u, "lr=[^&]+", "lr=video_gen_no_watermark");

				if (dataEl.TryGetProperty("original_media_info", out var orig) && orig.ValueKind == JsonValueKind.Object
					&& orig.TryGetProperty("main_url", out var mu) && mu.ValueKind == JsonValueKind.String)
				{
					var url = mu.GetString(); if (!string.IsNullOrEmpty(url)) return FixWatermark(url);
				}
				if (dataEl.TryGetProperty("play_infos", out var pi) && pi.ValueKind == JsonValueKind.Array && pi.GetArrayLength() > 0
					&& pi[0].TryGetProperty("main", out var pm) && pm.ValueKind == JsonValueKind.String)
				{
					var url2 = pm.GetString(); if (!string.IsNullOrEmpty(url2)) return FixWatermark(url2);
				}
			}
			return null;
		}
		catch (Exception ex) { App.LogException("ResolveDoubaoVideoUrlAsync", ex); return null; }
	}

	private static List<MediaItem> ExtractMediaItems(string json, string domain)
	{
		var list = new List<MediaItem>();
		try { ExtractMediaRecursive(JsonDocument.Parse(json).RootElement, list, domain); } catch (Exception ex) { App.LogException("MainWindow.ExtractMediaItems", ex); }
		return list;
	}

	private static void ExtractMediaRecursive(JsonElement el, List<MediaItem> items, string domain)
	{
		if (el.ValueKind == JsonValueKind.Object)
		{
			if (el.TryGetProperty("video", out var vel) && vel.ValueKind == JsonValueKind.Object)
			{
				string vid = vel.TryGetProperty("vid", out var ve) && ve.ValueKind == JsonValueKind.String ? ve.GetString() ?? "" : "";
				string thumb = "";
				if (vel.TryGetProperty("cover", out var cel) && cel.ValueKind == JsonValueKind.Object)
				{
					if (cel.TryGetProperty("image_thumb", out var ite) && ite.ValueKind == JsonValueKind.Object && ite.TryGetProperty("url", out var iteu) && iteu.ValueKind == JsonValueKind.String) thumb = iteu.GetString() ?? "";
					if (string.IsNullOrEmpty(thumb) && cel.TryGetProperty("image_preview", out var ipe) && ipe.ValueKind == JsonValueKind.Object && ipe.TryGetProperty("url", out var ipeu) && ipeu.ValueKind == JsonValueKind.String) thumb = ipeu.GetString() ?? "";
					if (string.IsNullOrEmpty(thumb) && cel.TryGetProperty("url", out var ceu) && ceu.ValueKind == JsonValueKind.String) thumb = ceu.GetString() ?? "";
				}
				ExtractMediaRecursive(vel, items, thumb, vid, domain);
			}
			if (el.TryGetProperty("image_ori_raw", out var imgEl) && imgEl.ValueKind == JsonValueKind.Object && imgEl.TryGetProperty("url", out var imgU) && imgU.ValueKind == JsonValueKind.String)
			{
				var imgUrl = imgU.GetString() ?? "";
				if (IsHttpUrl(imgUrl))
				{
					var ik = el.TryGetProperty("id", out var idE) && idE.ValueKind == JsonValueKind.String ? idE.GetString() ?? ""
						: (!imgEl.TryGetProperty("key", out var kE) || kE.ValueKind != JsonValueKind.String ? imgUrl : kE.GetString() ?? "");
					items.Add(new MediaItem { Type = "图片", Url = imgUrl, Thumbnail = imgUrl, AddedTime = DateTime.Now, UniqueKey = "img_" + ik });
				}
			}
			foreach (var p in el.EnumerateObject()) if (p.Name != "video") ExtractMediaRecursive(p.Value, items, domain);
			return;
		}
		if (el.ValueKind == JsonValueKind.Array) foreach (var item in el.EnumerateArray()) ExtractMediaRecursive(item, items, domain);
		else if (el.ValueKind == JsonValueKind.String)
		{
			var s = el.GetString() ?? "";
			if (s.StartsWith("{") && s.EndsWith("}")) try { ExtractMediaRecursive(JsonDocument.Parse(s).RootElement, items, domain); } catch (Exception ex) { App.LogException("MainWindow.ExtractMediaRecursive", ex); }
		}
	}

	private static void ExtractMediaRecursive(JsonElement el, List<MediaItem> items, string inheritedThumb, string vid, string domain)
	{
		if (el.ValueKind == JsonValueKind.Object)
		{
			if (el.TryGetProperty("main_url", out var mue) && mue.ValueKind == JsonValueKind.String)
			{
				var url = DecodeBase64Url(mue.GetString() ?? "");
				if (IsHttpUrl(url))
				{
					var thumb = inheritedThumb;
					if (string.IsNullOrEmpty(thumb) && el.TryGetProperty("cover", out var cel) && cel.ValueKind == JsonValueKind.Object)
					{
						if (cel.TryGetProperty("image_thumb", out var ite) && ite.ValueKind == JsonValueKind.Object && ite.TryGetProperty("url", out var itu) && itu.ValueKind == JsonValueKind.String) thumb = itu.GetString() ?? "";
						if (string.IsNullOrEmpty(thumb) && cel.TryGetProperty("url", out var cu) && cu.ValueKind == JsonValueKind.String) thumb = cu.GetString() ?? "";
					}
					items.Add(new MediaItem { Type = "视频", Url = url, Thumbnail = thumb, AddedTime = DateTime.Now, Vid = vid, UniqueKey = "vid_" + (string.IsNullOrEmpty(vid) ? Guid.NewGuid().ToString() : vid) });
				}
			}
			foreach (var p in el.EnumerateObject()) ExtractMediaRecursive(p.Value, items, inheritedThumb, vid, domain);
			return;
		}
		if (el.ValueKind == JsonValueKind.Array) foreach (var item in el.EnumerateArray()) ExtractMediaRecursive(item, items, inheritedThumb, vid, domain);
		else if (el.ValueKind == JsonValueKind.String)
		{
			var s = el.GetString() ?? "";
			if (s.StartsWith("{") && s.EndsWith("}")) try { ExtractMediaRecursive(JsonDocument.Parse(s).RootElement, items, inheritedThumb, vid, domain); } catch (Exception ex) { App.LogException("MainWindow.ExtractMediaRecursive2", ex); }
		}
	}

	private static string DecodeBase64Url(string b64)
	{
		try
		{
			var s = b64.Replace('-', '+').Replace('_', '/');
			var pad = (4 - s.Length % 4) % 4;
			return Encoding.UTF8.GetString(Convert.FromBase64String(s.PadRight(s.Length + pad, '=')));
		}
		catch (Exception ex) { App.LogException("MainWindow.DecodeBase64Url", ex); return b64; }
	}

	private static bool IsHttpUrl(string url) => !string.IsNullOrEmpty(url) && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

	private static bool IsDolaOrDoubaoDownload(string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
		var host = uri.Host.ToLowerInvariant();
		var path = uri.AbsolutePath.ToLowerInvariant();
		return (host.Contains("dola.com") || host.Contains("doubao.com") || host.Contains("byteimg.com") || host.Contains("bytedance"))
			&& (path.EndsWith(".mp4") || path.EndsWith(".mov") || path.EndsWith(".webm") || path.EndsWith(".jpg") || path.EndsWith(".jpeg") || path.EndsWith(".png") || url.Contains("mime_type=video", StringComparison.OrdinalIgnoreCase));
	}

	private MediaItem CreateMediaItemFromBrowserDownload(string url, CoreWebView2DownloadStartingEventArgs e, CoreWebView2? sourceCore)
	{
		var mime = e.DownloadOperation?.MimeType ?? "";
		var resultPath = e.ResultFilePath ?? "";
		var extension = Path.GetExtension(resultPath).ToLowerInvariant();
		var isVideo = mime.Contains("video", StringComparison.OrdinalIgnoreCase)
			|| extension is ".mp4" or ".mov" or ".webm" or ".mkv"
			|| url.Contains("mime_type=video", StringComparison.OrdinalIgnoreCase);
		var keySource = string.IsNullOrWhiteSpace(url) ? resultPath : url;
		var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keySource)))[..16].ToLowerInvariant();
		var account = sourceCore != null ? GetAccountForCore(sourceCore) : currentAccount;
		var taskId = sourceCore == null ? null : GetBrowserGenerationTarget(sourceCore)?.AttemptIdentity;
		return new MediaItem
		{
			Type = isVideo ? "视频" : "图片",
			Url = url,
			Thumbnail = "",
			AddedTime = DateTime.Now,
			UniqueKey = BuildTaskScopedMediaKey("wvdl_", key, taskId),
			TaskId = taskId,
			AccountId = account?.Id,
			Platform = account?.TypeDisplay
		};
	}

	private async Task UpdateMediaPanelAsync(CoreWebView2 cwv)
	{
		await cwv.ExecuteScriptAsync("(function(){var p=document.getElementById('dola-media-panel');if(p)p.remove();})()");
		await InjectDolaVideoClickBridgeAsync(cwv);
		await InjectDolaPassiveVideoCaptureAsync(cwv);
		UpdateRuntimeStatusBar();
	}

	private async Task UpdateMediaPanelSafeAsync(CoreWebView2 cwv)
	{
		try
		{
			await UpdateMediaPanelAsync(cwv);
		}
		catch (Exception ex)
		{
			App.LogException("UpdateMediaPanel", ex);
		}
	}

	private static async Task InjectDolaVideoClickBridgeAsync(CoreWebView2 cwv)
	{
		await cwv.ExecuteScriptAsync("""
(function(){
  if (window.__codexDolaVideoClickBridgeInstalled) return;
  window.__codexDolaVideoClickBridgeInstalled = true;
  const looksVideoUrl = value => /blob:|v\d+-dola\.dola\.com|mime_type=video|video\/tos|\/video\/|\.mp4(?:[?#]|$)/i.test(String(value || ''));
  const visible = el => {
    if (!el) return false;
    const rect = el.getBoundingClientRect();
    const style = getComputedStyle(el);
    return rect.width > 24 && rect.height > 24 && style.display !== 'none' && style.visibility !== 'hidden';
  };
  const hasVideoSignal = root => {
    let el = root;
    for (let i = 0; el && i < 8; i++, el = el.parentElement) {
      if (el.matches?.('input,textarea,[contenteditable="true"],#dola-media-panel,.watermark-toggle')) return false;
      const text = [el.getAttribute?.('aria-label'), el.getAttribute?.('title'), el.className, el.id].join(' ');
      if (/播放|视频|video|play|player/i.test(text)) return true;
      const media = el.querySelectorAll?.('video,source,img,[data-url],[data-src],[data-video-url],[data-download-url]') || [];
      for (const node of media) {
        const value = node.currentSrc || node.src || node.getAttribute?.('src') || node.getAttribute?.('data-url') || node.getAttribute?.('data-src') || node.getAttribute?.('data-video-url') || node.getAttribute?.('data-download-url') || '';
        if (looksVideoUrl(value)) return true;
      }
    }
    return false;
  };
  const collectUrls = () => Array.from(document.querySelectorAll('video,source,[data-url],[data-src],[data-video-url],[data-download-url]'))
    .map(node => node.currentSrc || node.src || node.getAttribute?.('src') || node.getAttribute?.('data-url') || node.getAttribute?.('data-src') || node.getAttribute?.('data-video-url') || node.getAttribute?.('data-download-url') || '')
    .filter(looksVideoUrl)
    .slice(0, 12);
  document.addEventListener('click', event => {
    const target = event.target;
    if (!target || !hasVideoSignal(target)) return;
    setTimeout(() => {
      try {
        const urls = collectUrls();
        const binding = window.__codexTaskBinding || {};
        window.chrome?.webview?.postMessage({
          type: 'dola-video-click',
          urls,
          pageUrl: location.href,
          taskId: binding.taskId || '',
          attemptIdentity: binding.attemptIdentity || ''
        });
      } catch (_) {}
    }, 250);
  }, true);
})();
""");
	}

	private static async Task InjectDolaPassiveVideoCaptureAsync(CoreWebView2 cwv)
	{
		await cwv.ExecuteScriptAsync("""
(function(){
  if (window.__codexDolaPassiveVideoCaptureInstalled) return;
  window.__codexDolaPassiveVideoCaptureInstalled = true;
  const seen = new Set();
  const looksVideoUrl = value => {
    const url = String(value || '').trim();
    if (!url || url.startsWith('data:')) return false;
    if (/logo|icon|favicon|sprite|avatar|placeholder|loading|empty|default|banner|background|\.css|\.js|\.map/i.test(url)) return false;
    return /^blob:/i.test(url)
      || /\.(mp4|webm|mov|m4v)(?:[?#]|$)/i.test(url)
      || (/^https?:/i.test(url) && /(v\d+-dola\.dola\.com|video\/tos|mime_type=video|\/video\/|vod|play|stream|media)/i.test(url));
  };
  const cleanUrl = value => {
    if (!value || typeof value !== 'string') return '';
    try { return new URL(value.trim(), location.href).href; } catch (_) { return ''; }
  };
  const isLikelyGeneratedVideoNode = node => {
    if (!node || node === document.body || node === document.documentElement) return false;
    const root = node.closest?.('[class*="card"],[class*="creation"],[class*="generated"],[class*="media"],[class*="video"],[class*="asset"],[class*="work"],article,main') || node;
    const rect = root.getBoundingClientRect?.();
    const text = [root.innerText, root.className, node.className, node.getAttribute?.('aria-label'), node.getAttribute?.('title')].join(' ');
    if (rect && ((rect.width && rect.width < 80) || (rect.height && rect.height < 80))) return false;
    return /播放|视频|生成|下载|video|media|creation|generated|asset|work/i.test(text);
  };
  const collectUrlCandidates = node => {
    const values = [];
    if (!node || node.nodeType !== 1) return values;
    for (const attr of Array.from(node.attributes || [])) {
      const name = attr.name.toLowerCase();
      if (/src|href|url|video|play|media|poster|cover|origin|download|data/.test(name)) {
        values.push({ value: attr.value || '', tagName: node.tagName || '', attrName: name });
      }
    }
    if (node.currentSrc) values.push({ value: node.currentSrc, tagName: node.tagName || '', attrName: 'currentSrc' });
    if (node.src) values.push({ value: node.src, tagName: node.tagName || '', attrName: 'src' });
    if (node.poster) values.push({ value: node.poster, tagName: node.tagName || '', attrName: 'poster' });
    return values
      .map(item => ({ ...item, url: cleanUrl(item.value) }))
      .filter(item => item.url);
  };
  const publish = (candidate, title) => {
    const url = candidate && candidate.url ? candidate.url : '';
    if (!looksVideoUrl(url) || seen.has(url)) return;
    if (/^blob:/i.test(url) && !/^(VIDEO|SOURCE)$/i.test(candidate.tagName || '')) return;
    seen.add(url);
    try {
      window.chrome?.webview?.postMessage({
        type: 'dola-resource-captured',
        mediaType: 'video',
        url,
        sourceTag: candidate.tagName || '',
        sourceAttr: candidate.attrName || '',
        title: String(title || document.title || '').slice(0, 120),
        pageUrl: location.href,
        taskId: (window.__codexTaskBinding && window.__codexTaskBinding.taskId) || '',
        attemptIdentity: (window.__codexTaskBinding && window.__codexTaskBinding.attemptIdentity) || ''
      });
    } catch (_) {}
  };
  const scan = () => {
    if (!/(^|\.)dola\.com$/i.test(location.hostname)) return;
    const selectors = 'video,source,a[href],[src],[data-src],[data-url],[data-video-url],[data-play-url],[data-download-url],[class*="video"],[class*="media"],[class*="creation"],[class*="asset"],[class*="work"]';
    for (const node of document.querySelectorAll(selectors)) {
      if (!isLikelyGeneratedVideoNode(node)) continue;
      const scope = node.closest?.('[class*="card"],[class*="creation"],[class*="generated"],[class*="media"],[class*="video"],[class*="asset"],[class*="work"],article,main') || node;
      const candidates = [
        ...collectUrlCandidates(node),
        ...collectUrlCandidates(scope),
        ...Array.from(scope.querySelectorAll?.('video,source,a[href],[src],[data-src],[data-url],[data-video-url],[data-play-url],[data-download-url]') || []).flatMap(collectUrlCandidates)
      ];
      const title = (scope.innerText || document.title || '').replace(/\s+/g, ' ').trim();
      for (const candidate of candidates) publish(candidate, title);
    }
  };
  const observer = new MutationObserver(() => {
    clearTimeout(observer._timer);
    observer._timer = setTimeout(scan, 500);
  });
  observer.observe(document.documentElement || document.body, {
    childList: true,
    subtree: true,
    attributes: true,
    attributeFilter: ['src', 'href', 'data-src', 'data-url', 'data-video-url', 'data-play-url', 'data-download-url', 'poster']
  });
  window.addEventListener('loadedmetadata', event => { if (event.target?.tagName === 'VIDEO') scan(); }, true);
  window.addEventListener('play', event => { if (event.target?.tagName === 'VIDEO') scan(); }, true);
  scan();
  setInterval(scan, 5000);
})();
""");
	}

	private void CoreWebView2_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
	{
		if (sender is not CoreWebView2 core) return;
		var acct = GetAccountForCore(core);
		if (!TryGetCoreSource(core, out var src)) return;
		if (acct != null && !string.IsNullOrWhiteSpace(src)) { acct.LastUrl = src; SaveSettings(); }
		if (IsCurrentCore(core)) UrlTextBox.Text = src;
	}

	private void CoreWebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
	{
		if (sender is not CoreWebView2 wv || !IsCurrentCore(wv)) return;
		StatusTextBlock.Text = e.IsSuccess ? "准备就绪" : $"加载失败: {e.WebErrorStatus}";
		if (!e.IsSuccess) return;
		CoreWebView2_NavigationCompleted_Impl(wv);
	}

	private void CoreWebView2_ProcessFailedHandler(object? sender, CoreWebView2ProcessFailedEventArgs e)
	{
		App.LogMessage("ProcessFailed", $"Kind={e.ProcessFailedKind}; ExitCode={e.ExitCode}");
		if (sender is CoreWebView2 core && IsCurrentCore(core))
			StatusTextBlock.Text = "浏览器内核进程异常，切换账号时会自动重建会话。";
	}

	private async void CoreWebView2_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
	{
		try
		{
			var url = e.DownloadOperation?.Uri ?? "";
			var sourceCore = sender as CoreWebView2;
			if (!IsManagedBrowserDownload(sourceCore, url, e)) return;

			e.Handled = true;

			var item = CreateMediaItemFromBrowserDownload(url, e, sourceCore);
			item.Status = DownloadStatus.Downloading;
			await RegisterMediaItemAsync(item);

			if (BlobVideoExtractor.IsBlobUrl(url) && item.Type == "视频")
			{
				e.Cancel = true;
				var outputPath = BuildBrowserDownloadOutputPath(e, item);
				item.LocalPath = outputPath;
				_ = (downloadHelper ??= new DownloadHelper(this)).DownloadMediaToFileAsync(item, outputPath, sourceCore: sourceCore);
				StatusTextBlock.Text = "已接管网页临时视频下载，正在读取 blob 数据";
			}
			else if (IsHttpUrl(url) && item.Type == "视频" && IsWatermarkRemovalEnabled())
			{
				e.Cancel = true;
				var outputPath = BuildBrowserDownloadOutputPath(e, item);
				item.LocalPath = outputPath;
				_ = (downloadHelper ??= new DownloadHelper(this)).DownloadMediaToFileAsync(item, outputPath, sourceCore: sourceCore);
				StatusTextBlock.Text = "已接管网页视频下载，正在媒体下载中去水印";
			}
			else
			{
				var outputPath = BuildBrowserDownloadOutputPath(e, item);
				e.ResultFilePath = outputPath;
				TrackBrowserDownload(e, item, outputPath);
				StatusTextBlock.Text = "已接管网页下载，正在保存到媒体下载";
			}

			ShowMediaDownloadPanel(forceOpen: true);
			App.LogMessage("MediaDownload", $"拦截网页下载并加入媒体列表: {url}");
		}
		catch (Exception ex)
		{
			App.LogException("CoreWebView2_DownloadStarting", ex);
		}
	}

	private bool IsManagedBrowserDownload(CoreWebView2? core, string url, CoreWebView2DownloadStartingEventArgs e)
	{
		if (IsDolaOrDoubaoDownload(url)) return true;
		if (core == null || !TryGetCoreSource(core, out var source) || !IsDolaOrDoubaoPage(source)) return false;
		var mime = e.DownloadOperation?.MimeType ?? "";
		var resultPath = e.ResultFilePath ?? "";
		var extension = Path.GetExtension(resultPath).ToLowerInvariant();
		return mime.Contains("video", StringComparison.OrdinalIgnoreCase)
			|| mime.Contains("image", StringComparison.OrdinalIgnoreCase)
			|| extension is ".mp4" or ".mov" or ".webm" or ".mkv" or ".jpg" or ".jpeg" or ".png" or ".webp";
	}

	private static bool IsDolaOrDoubaoPage(string url) =>
		url.Contains("dola.com", StringComparison.OrdinalIgnoreCase)
		|| url.Contains("doubao.com", StringComparison.OrdinalIgnoreCase);

	private static string BuildBrowserDownloadOutputPath(CoreWebView2DownloadStartingEventArgs e, MediaItem item)
	{
		var fileName = Path.GetFileName(e.ResultFilePath);
		if (string.IsNullOrWhiteSpace(fileName))
		{
			var ext = item.Type == "视频" ? ".mp4" : ".png";
			fileName = $"{DateTime.Now:yyyyMMdd_HHmmss}_{item.UniqueKey}{ext}";
		}
		foreach (var ch in Path.GetInvalidFileNameChars())
			fileName = fileName.Replace(ch, '_');
		var dir = Path.Combine(App.AppDataDirectory, "outputs");
		Directory.CreateDirectory(dir);
		var outputPath = Path.Combine(dir, fileName);
		if (!File.Exists(outputPath)) return outputPath;
		return Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(fileName)}_{DateTime.Now:HHmmss}{Path.GetExtension(fileName)}");
	}

	private void TrackBrowserDownload(CoreWebView2DownloadStartingEventArgs e, MediaItem item, string outputPath)
	{
		item.LocalPath = outputPath;
		e.DownloadOperation.StateChanged += (_, _) =>
		{
			Dispatcher.Invoke(() =>
			{
				if (e.DownloadOperation.State == CoreWebView2DownloadState.Completed && File.Exists(outputPath))
				{
					var info = new FileInfo(outputPath);
					item.DownloadedTime = DateTime.Now;
					item.FileSize = info.Length;
					item.Status = DownloadStatus.Completed;
					item.ErrorMessage = null;
					item.IsWatermarkRemoved = WatermarkRemover.IsKnownUnwatermarkedUrl(item.Url);
					item.CleanPath = item.IsWatermarkRemoved ? outputPath : null;
					StatusTextBlock.Text = $"下载完成：{Path.GetFileName(outputPath)}";
					QueueMediaThumbnailRefresh(item);
				}
				else if (e.DownloadOperation.State == CoreWebView2DownloadState.Interrupted)
				{
					item.Status = DownloadStatus.Failed;
					item.ErrorMessage = e.DownloadOperation.InterruptReason.ToString();
					StatusTextBlock.Text = $"下载失败：{Path.GetFileName(outputPath)}";
				}
				RefreshMediaDownloadPanelIfVisible();
				UpdateRuntimeStatusBar();
			});
		};
	}

	private void CoreWebView2_NavigationCompleted_Impl(CoreWebView2 wv)
	{
		if (!TryGetCoreSource(wv, out var src)) return;
		if (!src.Contains("doubao.com") && !src.Contains("dola.com")) return;

		_ = _durationForcer?.InjectScriptAsync(wv);
		_ = Dispatcher.InvokeAsync(async () =>
		{
			await Task.Delay(1000);
			try { await UpdateMediaPanelAsync(wv); }
			catch (Exception ex) { App.LogException("MainWindow.UpdateMediaPanel", ex); }
		});
		QueueAutoLoginCheck(wv);
	}

	private void QueueAutoLoginCheck(CoreWebView2 wv, bool force = false)
	{
		var account = GetAccountForCore(wv);
		if (account == null || !TryGetCoreSource(wv, out var startSource) || !IsUrlForAccountType(startSource, account.Type)) return;

		var now = DateTime.UtcNow;
		if (!force && lastAutoLoginCheckByAccount.TryGetValue(account.Id, out var last) && now - last < TimeSpan.FromSeconds(4))
			return;
		lastAutoLoginCheckByAccount[account.Id] = now;

		_ = Dispatcher.InvokeAsync(async () =>
		{
			await Task.Delay(1200);
			if (!TryGetSessionCoreWebView2(account.Id, out var activeCore) || activeCore != wv)
				return;
			if (!TryGetCoreSource(activeCore, out var source) || !IsUrlForAccountType(source, account.Type))
				return;

			try
			{
				for (var attempt = 1; attempt <= 5; attempt++)
				{
					var status = await CheckLoginStatusForAccountAsync(account.Id);
					TryGetCoreSource(activeCore, out source);
					App.LogMessage("AutoLoginCheck", $"{account.Name}: {(status.HasValue ? status.Value.ToString() : "unknown")} attempt={attempt} @ {source}");
					if (status.HasValue) break;
					await Task.Delay(1500);
					if (!TryGetSessionCoreWebView2(account.Id, out activeCore) || activeCore != wv
						|| !TryGetCoreSource(activeCore, out source) || !IsUrlForAccountType(source, account.Type))
						break;
				}
			}
			catch (Exception ex)
			{
				App.LogException("AutoLoginCheck", ex);
			}
		});
	}

	private void QueueLoadedSessionsLoginChecks()
	{
		_ = Dispatcher.InvokeAsync(async () =>
		{
			await Task.Delay(1500);
			QueueAllLoadedSessionLoginChecks("startup-pass-1");
			await Task.Delay(4000);
			QueueAllLoadedSessionLoginChecks("startup-pass-2");
		});
	}

	private void QueueAllLoadedSessionLoginChecks(string reason)
	{
		foreach (var session in sessions.Values.ToList())
		{
			if (!TryGetSessionCoreWebView2(session, out var core))
				continue;
			var account = accounts.FirstOrDefault(a => a.Id == session.AccountId);
			if (account == null || !TryGetCoreSource(core, out var source) || !IsUrlForAccountType(source, account.Type))
				continue;
			App.LogMessage("AutoLoginCheck.Queue", $"{reason}: {account.Name} @ {source}");
			QueueAutoLoginCheck(core, force: true);
		}
	}

	private string BuildMediaPanelInjectScript()
	{
		var script = @"(function(){
window.__DOLA_WATERMARK_AVAILABLE__=__WATERMARK_AVAILABLE__;
window.__DOLA_WATERMARK_ENABLED__=__WATERMARK_ENABLED__;
if(document.getElementById('dola-media-panel')){
	if(window.__DOLA_RENDER_WATERMARK_TOGGLE__)window.__DOLA_RENDER_WATERMARK_TOGGLE__();
	return;
}
var panel=document.createElement('div');
panel.id='dola-media-panel';
panel.style.cssText='position:fixed;right:24px;bottom:116px;z-index:2147483647;width:270px;max-height:420px;background:#fff;border-radius:12px;box-shadow:0 8px 32px rgba(0,0,0,.2);border:1px solid #e8ecf0;font-family:-apple-system,BlinkMacSystemFont,""Segoe UI"",Roboto,sans-serif;display:flex;flex-direction:column;overflow:hidden;';
var header=document.createElement('div');
header.id='panel-header';
header.style.cssText='display:flex;align-items:center;justify-content:space-between;padding:12px 14px;background:#f7f8fa;border-bottom:1px solid #e8ecf0;user-select:none;gap:10px;';
header.innerHTML='<span style=""font-weight:600;font-size:14px;color:#1a1a2e;white-space:nowrap;"">媒体下载</span><span style=""display:flex;align-items:center;gap:7px;""><button id=""watermark-toggle"" class=""watermark-toggle off"" type=""button""><span class=""watermark-label"">去水印 关</span><span class=""watermark-thumb""></span></button><span class=""media-count"" style=""background:#246bfe;color:#fff;border-radius:50%;padding:0 8px;font-size:12px;line-height:20px;min-width:20px;text-align:center;"">0</span><span id=""panel-toggle"" style=""font-size:14px;color:#555;cursor:pointer;font-weight:700;"">+</span></span>';
panel.appendChild(header);
var list=document.createElement('div');
list.className='media-list';
list.style.cssText='flex:1;overflow-y:auto;padding:8px 12px;max-height:400px;cursor:default;display:none;';
list.innerHTML='<div style=""padding:20px;text-align:center;color:#999;font-size:13px;"">等待捕获媒体...</div>';
panel.appendChild(list);
var style=document.createElement('style');
style.textContent='.watermark-toggle{position:relative;height:24px;min-width:84px;border:none;border-radius:999px;padding:0 9px 0 25px;font-size:11px;font-weight:700;cursor:pointer;line-height:24px;text-align:center;background:#e5e7eb;color:#374151}.watermark-label{position:relative;z-index:1}.watermark-thumb{position:absolute;top:4px;left:4px;width:16px;height:16px;background:#fff;border-radius:50%;box-shadow:0 1px 2px rgba(0,0,0,.18)}.watermark-toggle.on{background:#10b981;color:#fff;padding:0 25px 0 9px}.watermark-toggle.on .watermark-thumb{left:auto;right:4px}.media-item{display:flex;align-items:center;gap:10px;padding:8px 10px;margin-bottom:6px;background:#f8f9fb;border-radius:8px;border:1px solid #eef0f4;transition:background .2s}.media-item:hover{background:#f0f2f7}.media-tag{font-size:11px;font-weight:600;padding:2px 8px;border-radius:12px;color:#fff;flex-shrink:0}.media-tag.video{background:#7c3aed}.media-tag.image{background:#0f766e}.media-url{font-size:12px;color:#333;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;display:block}.media-download{background:#246bfe;color:#fff;border:none;border-radius:6px;padding:4px 12px;font-size:12px;cursor:pointer;flex-shrink:0}.media-download:hover{background:#1a56d9}';
panel.appendChild(style);
document.body.appendChild(panel);
window.__DOLA_RENDER_WATERMARK_TOGGLE__=function(){
	var btn=document.getElementById('watermark-toggle');
	if(!btn)return;
	var enabled=!!window.__DOLA_WATERMARK_ENABLED__;
	btn.className='watermark-toggle '+(enabled?'on':'off');
	var label=btn.querySelector('.watermark-label');
	if(label)label.textContent=enabled?'去水印 开':'去水印 关';
	btn.title=enabled?'下载视频时自动尝试去水印':'下载视频时保留原始文件';
};
window.__DOLA_RENDER_WATERMARK_TOGGLE__();
document.getElementById('watermark-toggle').addEventListener('click',function(e){
	e.stopPropagation();
	window.__DOLA_WATERMARK_ENABLED__=!window.__DOLA_WATERMARK_ENABLED__;
	window.__DOLA_RENDER_WATERMARK_TOGGLE__();
	try{window.chrome.webview.hostObjects.downloadHelper.SetWatermarkRemovalEnabled(window.__DOLA_WATERMARK_ENABLED__);}catch(err){}
});
document.getElementById('panel-toggle').addEventListener('click',function(e){e.stopPropagation();var l=panel.querySelector('.media-list');if(l.style.display==='none'){panel.style.width='390px';l.style.display='';this.textContent='−'}else{l.style.display='none';panel.style.width='270px';this.textContent='+'}});
})()";
		return script
			.Replace("__WATERMARK_AVAILABLE__", CanRemoveWatermark() ? "true" : "false")
			.Replace("__WATERMARK_ENABLED__", IsWatermarkRemovalEnabled() ? "true" : "false");
	}

	private string BuildWatermarkToggleStateScript()
	{
		var script = @"(function(){
window.__DOLA_WATERMARK_AVAILABLE__=__WATERMARK_AVAILABLE__;
window.__DOLA_WATERMARK_ENABLED__=__WATERMARK_ENABLED__;
if(window.__DOLA_RENDER_WATERMARK_TOGGLE__)window.__DOLA_RENDER_WATERMARK_TOGGLE__();
})()";
		return script
			.Replace("__WATERMARK_AVAILABLE__", CanRemoveWatermark() ? "true" : "false")
			.Replace("__WATERMARK_ENABLED__", IsWatermarkRemovalEnabled() ? "true" : "false");
	}

	private AccountInfo? GetAccountForCore(CoreWebView2 core)
	{
		foreach (var session in sessions.Values.ToList())
		{
			if (TryGetSessionCoreWebView2(session, out var activeCore) && activeCore == core)
				return accounts.FirstOrDefault(a => a.Id == session.AccountId);
		}
		return null;
	}

	private CoreWebView2WebResourceResponse CreateTextResponse(CoreWebView2Environment env, string text, int status, string reason, string ct) =>
		CreateBytesResponse(env, Encoding.UTF8.GetBytes(text), status, reason, ct);

	private CoreWebView2WebResourceResponse CreateBytesResponse(CoreWebView2Environment env, byte[] bytes, int status, string reason, string ct)
	{
		var ms = new MemoryStream(bytes);
		var headers = $"Content-Type: {ct}\r\nAccess-Control-Allow-Origin: *\r\nAccess-Control-Allow-Credentials: true\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\nAccess-Control-Allow-Headers: *\r\nCache-Control: no-store";
		return env.CreateWebResourceResponse(ms, status, reason, headers);
	}

	private static byte[] ReadRequestBody(CoreWebView2WebResourceRequest req)
	{
		if (req.Content == null) return Array.Empty<byte>();
		using var ms = new MemoryStream();
		if (req.Content.CanSeek) req.Content.Position = 0;
		req.Content.CopyTo(ms);
		if (req.Content.CanSeek) req.Content.Position = 0;
		return ms.ToArray();
	}

	private static void CopyRequestHeaders(CoreWebView2WebResourceRequest req, HttpRequestMessage msg)
	{
		var iter = req.Headers.GetEnumerator();
		try
		{
			while (iter.MoveNext())
			{
				var (k, v) = iter.Current;
				if (string.IsNullOrWhiteSpace(k)) continue;
				var kl = k.ToLowerInvariant();
				if (kl is "host" or "content-length" or "connection" or "accept-encoding" or "transfer-encoding") continue;
				if (!msg.Headers.TryAddWithoutValidation(k, v))
					msg.Content?.Headers.TryAddWithoutValidation(k, v);
			}
		}
		finally { (iter as IDisposable)?.Dispose(); }
	}

	private static async Task AddWebViewCookiesAsync(CoreWebView2 core, string uri, HttpRequestMessage msg)
	{
		var cookies = await core.CookieManager.GetCookiesAsync(uri);
		if (cookies.Count > 0)
		{
			var cv = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
			if (!string.IsNullOrWhiteSpace(cv)) { msg.Headers.Remove("Cookie"); msg.Headers.TryAddWithoutValidation("Cookie", cv); }
		}
	}

	private static string GetContentType(HttpResponseMessage resp, string fallback) => resp.Content.Headers.ContentType?.ToString() ?? fallback;
	private static string EscapeJson(string v) => v.Replace("\\", "\\\\").Replace("\"", "\\\"");

	// ---- UI Event Handlers (bound from XAML x:Name / Click handlers) ----

	private async void AccountsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		try
		{
			if (AccountsListBox.SelectedItems.Count == 1 && AccountsListBox.SelectedItem is AccountInfo acct)
				await SwitchAccountAsync(acct);
		}
		catch (Exception ex)
		{
			App.LogException("MainWindow.AccountsListBox_SelectionChanged", ex);
		}
	}

	private void AccountNameTextBlock_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (e.ClickCount < 2 || sender is not FrameworkElement { DataContext: AccountInfo account }) return;
		CopyAccountIdentifier(account);
		e.Handled = true;
	}

	private async void AddAccountButton_Click(object? sender, RoutedEventArgs? e)
	{
		try
		{
			if (!EnsureCanAddAccounts()) return;

			// 选择账号类型
			var typeDlg = new Window
			{
				Title = "选择账号类型",
				Width = 300,
				Height = 180,
				WindowStartupLocation = WindowStartupLocation.CenterOwner,
				Owner = this,
				ResizeMode = ResizeMode.NoResize
			};
			
			var panel = new StackPanel { Margin = new Thickness(20) };
			panel.Children.Add(new TextBlock { Text = "请选择要添加的账号类型：", FontSize = 14, Margin = new Thickness(0,0,0,15) });
			
			var btnDoubao = new Button 
			{ 
				Content = "🤖 豆包 (Doubao)", 
				Padding = new Thickness(15,10,15,10), 
				Margin = new Thickness(0,0,0,10),
				Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3B82F6")),
				Foreground = System.Windows.Media.Brushes.White,
				FontWeight = FontWeights.Bold
			};
			var btnDola = new Button 
			{ 
				Content = "🎬 DOLA", 
				Padding = new Thickness(15,10,15,10),
				Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#8B5CF6")),
				Foreground = System.Windows.Media.Brushes.White,
				FontWeight = FontWeights.Bold
			};
			
			AccountType? selectedType = null;
			btnDoubao.Click += (_, _) => { selectedType = AccountType.Doubao; typeDlg.Close(); };
			btnDola.Click += (_, _) => { selectedType = AccountType.Dola; typeDlg.Close(); };
			
			panel.Children.Add(btnDoubao);
			panel.Children.Add(btnDola);
			typeDlg.Content = panel;
			typeDlg.ShowDialog();
			
			if (selectedType == null) return;
			
			// 输入账号名称
			var dlg = new TextInputDialog("新增账号", "请输入账号名称", $"{(selectedType == AccountType.Doubao ? "豆包" : "DOLA")}账号 {accounts.Count + 1}") { Owner = this };
			if (dlg.ShowDialog() == true)
			{
				var name = string.IsNullOrWhiteSpace(dlg.Value) ? $"账号 {accounts.Count + 1}" : dlg.Value;
				var defaultUrl = GetDefaultHomeUrl(selectedType.Value);
				var acct = new AccountInfo { Name = name, Type = selectedType.Value, LastUrl = defaultUrl };
				acct.DataFolder = GetAccountDataFolder(acct);
				Directory.CreateDirectory(acct.DataFolder);
				accounts.Add(acct);
				appSettings.Accounts.Add(acct);
				accountFilter = selectedType.Value;
				RefreshAccountList(acct);
				SaveSettings();
				await SwitchAccountAsync(acct);
			}
		}
		catch (Exception ex)
		{
			App.LogException("MainWindow.AddAccountButton_Click", ex);
			MessageBox.Show(this, $"添加账号时出错：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
		}
	}

	private void DeleteAccountButton_Click(object sender, RoutedEventArgs e)
	{
		var selectedAccounts = GetSelectedAccountsForAction();
		if (selectedAccounts.Count == 0) { MessageBox.Show(this, "请先选择要删除的账号。", "提示", MessageBoxButton.OK, MessageBoxImage.Asterisk); return; }
		if (accounts.Count - selectedAccounts.Count < 1) { MessageBox.Show(this, "至少保留一个账号。", "提示", MessageBoxButton.OK, MessageBoxImage.Asterisk); return; }
		var protectedAccounts = selectedAccounts.Where(AccountStorageProtection.IsSessionOnly).ToList();
		if (protectedAccounts.Count > 0)
		{
			MessageBox.Show(this,
				$"所选账号中有 {protectedAccounts.Count} 个 session_only 会话资产。它们没有可重登密码，已禁止删除元数据。",
				"会话资产保护",
				MessageBoxButton.OK,
				MessageBoxImage.Warning);
			return;
		}

		var preview = string.Join("\n", selectedAccounts.Take(8).Select(a => $"• {a.Name}"));
		if (selectedAccounts.Count > 8) preview += $"\n… 另 {selectedAccounts.Count - 8} 个";
		if (MessageBox.Show(this,
			$"确定从列表移除 {selectedAccounts.Count} 个账号？\n\n{preview}\n\nWebView2 profile、Cookie 和 Session 将完整保留。",
			"移除账号元数据",
			MessageBoxButton.YesNo,
			MessageBoxImage.Question) != MessageBoxResult.Yes) return;

		foreach (var acct in selectedAccounts)
			DeleteAccountCore(acct);

		RefreshAccountList(accounts.FirstOrDefault(a => a.Type == accountFilter) ?? accounts.FirstOrDefault());
		SaveSettings(allowAccountListShrink: true);
	}

	private List<AccountInfo> GetSelectedAccountsForAction()
	{
		var selected = AccountsListBox.SelectedItems.Cast<AccountInfo>().DistinctBy(a => a.Id).ToList();
		if (selected.Count > 0) return selected;
		return currentAccount != null ? new List<AccountInfo> { currentAccount } : new List<AccountInfo>();
	}

	private void DeleteAccountCore(AccountInfo acct)
	{
		if (sessions.Remove(acct.Id, out var bs))
		{
			if (currentBrowser == bs.Browser || currentAccount?.Id == acct.Id)
			{
				BrowserHost.Content = null;
				currentBrowser = null;
				currentAccount = null;
				appSettings.CurrentAccountId = "";
			}
			DisposeSession(bs);
		}
		accounts.Remove(acct);
		appSettings.Accounts.RemoveAll(a => a.Id == acct.Id);
		App.LogMessage("Account.RemoveMetadata", $"{acct.Id} 已从列表移除，profile={acct.EffectiveProfileKey} 保留");
	}

	private void HomeButton_Click(object sender, RoutedEventArgs e)
	{
		if (currentAccount == null) return;
		Navigate(GetDefaultHomeUrl(currentAccount.Type));
		StatusTextBlock.Text = $"已打开{currentAccount.TypeDisplay}首页";
	}

	private void MaterialLibraryButton_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			var window = new MaterialLibraryWindow(this);
			window.Show();
			StatusTextBlock.Text = "已打开素材库";
		}
		catch (Exception ex)
		{
			App.LogException("MaterialLibrary.Open", ex);
			MessageBox.Show(this, "打开素材库失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
		}
	}

	private void ProxySettingsButton_Click(object sender, RoutedEventArgs e)
	{
		var dialog = new Window
		{
			Title = "代理设置",
			Width = 520,
			Height = 240,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Owner = this,
			ResizeMode = ResizeMode.NoResize
		};

		var panel = new Grid { Margin = new Thickness(18) };
		panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
		panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

		var dolaBox = new TextBox { Text = appSettings.DolaProxyServer, Height = 30, Margin = new Thickness(0, 0, 0, 10), VerticalContentAlignment = VerticalAlignment.Center };
		var bypassBox = new TextBox { Text = appSettings.DolaProxyBypassList, Height = 30, Margin = new Thickness(0, 0, 0, 12), VerticalContentAlignment = VerticalAlignment.Center };
		AddProxyRow(panel, 0, "DOLA国外代理", dolaBox);
		AddProxyRow(panel, 1, "绕过列表", bypassBox);

		var hint = new TextBlock
		{
			Text = "DOLA 默认走国外：留空自动读取 Windows 系统代理；豆包固定国内直连，不走代理。修改后需要关闭并重新打开对应账号会话才会生效。",
			Foreground = BrushFrom("#6B7280"),
			FontSize = 12,
			TextWrapping = TextWrapping.Wrap,
			Margin = new Thickness(0, 0, 0, 12)
		};
		Grid.SetRow(hint, 2);
		Grid.SetColumnSpan(hint, 2);
		panel.Children.Add(hint);

		var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
		var saveButton = new Button { Content = "保存", Width = 80, Height = 32, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
		var cancelButton = new Button { Content = "取消", Width = 80, Height = 32, IsCancel = true };
		buttons.Children.Add(saveButton);
		buttons.Children.Add(cancelButton);
		Grid.SetRow(buttons, 3);
		Grid.SetColumnSpan(buttons, 2);
		panel.Children.Add(buttons);

		saveButton.Click += (_, _) =>
		{
			appSettings.DolaProxyServer = dolaBox.Text.Trim();
			appSettings.DolaProxyBypassList = bypassBox.Text.Trim();
			appSettings.DoubaoProxyServer = "";
			appSettings.DoubaoProxyBypassList = "";
			SaveSettings();
			StatusTextBlock.Text = "代理设置已保存，重启账号会话后生效";
			dialog.DialogResult = true;
			dialog.Close();
		};

		dialog.Content = panel;
		dialog.ShowDialog();
	}

	private static void AddProxyRow(Grid panel, int row, string label, TextBox box)
	{
		var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 10) };
		Grid.SetRow(text, row);
		Grid.SetColumn(text, 0);
		Grid.SetRow(box, row);
		Grid.SetColumn(box, 1);
		panel.Children.Add(text);
		panel.Children.Add(box);
	}

	private async Task<bool?> CheckLoginStatusSilentlyAsync(AccountInfo account)
	{
		if (TryGetSessionCoreWebView2(account.Id, out var core))
		{
			if (!TryGetCoreSource(core, out var source) || !IsUrlForAccountType(source, account.Type))
				await NavigateAndWaitAsync(core, GetDefaultHomeUrl(account.Type));
			return await CheckLoginStatusWithRetriesAsync(account, core);
		}

		var browser = new WebView2
		{
			Width = 1280,
			Height = 900,
			IsHitTestVisible = false
		};

		HiddenBrowserHost.Width = 1280;
		HiddenBrowserHost.Height = 900;
		HiddenBrowserHost.Children.Clear();
		HiddenBrowserHost.Children.Add(browser);
		try
		{
			account.DataFolder = GetAccountDataFolder(account);
			Directory.CreateDirectory(account.DataFolder);
			var environmentOptions = CreateEnvironmentOptions(account);
			await browser.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, account.DataFolder, environmentOptions));
			browser.CoreWebView2.NewWindowRequested += CoreWebView2_NewWindowRequested;
			await NavigateAndWaitAsync(browser.CoreWebView2, GetDefaultHomeUrl(account.Type));
			return await CheckLoginStatusWithRetriesAsync(account, browser.CoreWebView2);
		}
		finally
		{
			HiddenBrowserHost.Children.Remove(browser);
			browser.Dispose();
		}
	}

	private static async Task NavigateAndWaitAsync(CoreWebView2 core, string url)
	{
		var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		void Handler(object? sender, CoreWebView2NavigationCompletedEventArgs e) => tcs.TrySetResult();
		core.NavigationCompleted += Handler;
		try
		{
			core.Navigate(url);
			await Task.WhenAny(tcs.Task, Task.Delay(10000));
			await Task.Delay(1200);
		}
		finally
		{
			core.NavigationCompleted -= Handler;
		}
	}

	internal async Task<T> RunWithMaintenanceBrowserAsync<T>(
		AccountInfo account,
		Func<CoreWebView2, Task<T>> operation)
	{
		if (TryGetSessionCoreWebView2(account.Id, out var existingCore))
			return await operation(existingCore);

		var browser = new WebView2
		{
			Width = 1280,
			Height = 900,
			IsHitTestVisible = false
		};

		MaintenanceBrowserHost.Width = 1280;
		MaintenanceBrowserHost.Height = 900;
		MaintenanceBrowserHost.Children.Clear();
		MaintenanceBrowserHost.Children.Add(browser);
		try
		{
			account.DataFolder = GetAccountDataFolder(account);
			Directory.CreateDirectory(account.DataFolder);
			var environmentOptions = CreateEnvironmentOptions(account);
			var environment = await CoreWebView2Environment.CreateAsync(null, account.DataFolder, environmentOptions);
			await browser.EnsureCoreWebView2Async(environment);
			browser.CoreWebView2.NewWindowRequested += CoreWebView2_NewWindowRequested;
			await NavigateAndWaitAsync(browser.CoreWebView2, GetDefaultHomeUrl(account.Type));
			return await operation(browser.CoreWebView2);
		}
		finally
		{
			MaintenanceBrowserHost.Children.Remove(browser);
			browser.Dispose();
		}
	}

	/// <summary>
	/// Always creates and disposes a new WebView2 for the account profile. Login
	/// truth must be checked here after the OAuth WebView has already been closed.
	/// </summary>
	internal async Task<T> RunWithFreshMaintenanceBrowserAsync<T>(
		AccountInfo account,
		Func<CoreWebView2, Task<T>> operation)
	{
		var browser = new WebView2
		{
			Width = 1280,
			Height = 900,
			IsHitTestVisible = false
		};

		MaintenanceBrowserHost.Width = 1280;
		MaintenanceBrowserHost.Height = 900;
		MaintenanceBrowserHost.Children.Clear();
		MaintenanceBrowserHost.Children.Add(browser);
		try
		{
			account.DataFolder = GetAccountDataFolder(account);
			Directory.CreateDirectory(account.DataFolder);
			var environmentOptions = CreateEnvironmentOptions(account);
			var environment = await CoreWebView2Environment.CreateAsync(null, account.DataFolder, environmentOptions);
			await browser.EnsureCoreWebView2Async(environment);
			browser.CoreWebView2.NewWindowRequested += CoreWebView2_NewWindowRequested;
			await NavigateAndWaitAsync(browser.CoreWebView2, GetDefaultHomeUrl(account.Type));
			return await operation(browser.CoreWebView2);
		}
		finally
		{
			MaintenanceBrowserHost.Children.Remove(browser);
			browser.Dispose();
		}
	}

	internal async Task<DolaSessionResult> VerifyFreshDolaSessionAsync(AccountInfo account)
	{
		await Task.Delay(1500);
		return await RunWithFreshMaintenanceBrowserAsync(
			account,
			DolaSessionDetector.CheckDolaSessionStableAsync);
	}
	private async Task<bool?> CheckLoginStatusWithRetriesAsync(AccountInfo account, CoreWebView2? core = null)
	{
		for (var attempt = 1; attempt <= 6; attempt++)
		{
			var status = core == null
				? await CheckLoginStatusForAccountAsync(account.Id)
				: await CheckLoginStatusForAccountAsync(account, core);
			App.LogMessage("LoginAudit.Check", $"{account.Name}: {(status.HasValue ? status.Value.ToString() : "unknown")} attempt={attempt}");
			if (status.HasValue) return status;
			await Task.Delay(1500);
		}
		return null;
	}

	private void BackButton_Click(object sender, RoutedEventArgs e) { if (currentBrowser?.CanGoBack == true) currentBrowser.GoBack(); }
	private void ForwardButton_Click(object sender, RoutedEventArgs e) { if (currentBrowser?.CanGoForward == true) currentBrowser.GoForward(); }
	private void OpenUrlButton_Click(object sender, RoutedEventArgs e) { Navigate(UrlTextBox.Text); }
	private void UrlTextBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { Navigate(UrlTextBox.Text); e.Handled = true; } }
	private void NewTaskMenuItem_Click(object sender, RoutedEventArgs e) => ShowTaskDialog();
	private void ToolbarMenuButton_Click(object sender, RoutedEventArgs e)
	{
		if (sender is not Button button || button.ContextMenu == null) return;
		button.ContextMenu.PlacementTarget = button;
		button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
		button.ContextMenu.IsOpen = true;
	}

	private void Navigate(string url)
	{
		if (currentBrowser == null || currentAccount == null) return;
		var normalized = NormalizeUrlForAccount(url, currentAccount.Type);
		UrlTextBox.Text = normalized;
		currentAccount.LastUrl = normalized;
		SaveSettings();
		RefreshAccountList();
		if (!TryGetCurrentCoreWebView2(out var core))
		{
			StatusTextBlock.Text = "当前浏览器会话已失效，正在重建...";
			_ = SwitchAccountAsync(currentAccount);
			return;
		}
		core.Navigate(normalized);
		_currentChainSourceUrl = null;
		_doubaoVideoCache.Clear();
		UpdateRuntimeStatusBar();
		_ = UpdateMediaPanelSafeAsync(core);
	}

	private async Task ResetLoginCacheAsync(AccountInfo account, bool confirm)
	{
		if (AccountStorageProtection.IsSessionOnly(account))
		{
			MessageBox.Show(this,
				$"[{account.Name}] 是 session_only 会话资产，没有可重登密码。为避免永久丢失 DOLA 会话，已禁止清理 Cookie/Profile。",
				"会话资产保护",
				MessageBoxButton.OK,
				MessageBoxImage.Warning);
			return;
		}
		if (confirm)
		{
			var answer = MessageBox.Show(this,
				$"将只清理 [{account.Name}] 这个账号容器里的浏览器磁盘缓存，并重新打开页面。\n\n不会清理 Cookie、站点数据、Profile 或 Session。",
				"刷新浏览器缓存",
				MessageBoxButton.YesNo,
				MessageBoxImage.Warning);
			if (answer != MessageBoxResult.Yes) return;
		}

		await SwitchAccountAsync(account);
		if (!TryGetCurrentCoreWebView2(out var core)) return;

		try
		{
			StatusTextBlock.Text = $"正在刷新 [{account.Name}] 浏览器缓存...";
			var kinds = CoreWebView2BrowsingDataKinds.DiskCache
				| CoreWebView2BrowsingDataKinds.GeneralAutofill;
			await core.Profile.ClearBrowsingDataAsync(kinds);
			account.LastUrl = GetDefaultHomeUrl(account.Type);
			SaveSettings();
			RefreshAccountCards();
			core.Navigate(account.LastUrl);
			UrlTextBox.Text = account.LastUrl;
			_currentChainSourceUrl = null;
			_doubaoVideoCache.Clear();
			UpdateRuntimeStatusBar();
			StatusTextBlock.Text = $"[{account.Name}] 浏览器缓存已刷新，Cookie/Profile/Session 已保留。";
		}
		catch (Exception ex)
		{
			App.LogException("ResetLoginCache", ex);
			StatusTextBlock.Text = $"[{account.Name}] 登录缓存重置失败，已写入日志";
		}
	}

	private void EnsureAccounts()
	{
		if (appSettings.Accounts.Count == 0)
			appSettings.Accounts.Add(new AccountInfo { Name = "豆包账号 1", Type = AccountType.Doubao, LastUrl = "https://www.doubao.com" });
		accounts.Clear();
		var settingsChanged = false;
		var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var acct in appSettings.Accounts)
		{
			if (AccountSecretProtector.TryMigrateLegacyToDpapi(acct.EncryptedPassword, out var migratedPassword))
			{
				acct.EncryptedPassword = migratedPassword;
				settingsChanged = true;
				App.LogMessage("AccountSecret.Migrate", $"{acct.Id}: legacy password migrated to DPAPI");
			}
			var originalId = acct.Id;
			var migration = AccountIdentityHelper.BuildIdentityMigration(
				acct.Type,
				acct.Id,
				acct.Name,
				acct.ProfileKey);
			var canonicalId = migration.Id;
			if (!usedIds.Add(canonicalId))
			{
				var suffixSource = Regex.Replace(migration.ProfileKey.ToLowerInvariant(), "[^a-z0-9]", "");
				if (string.IsNullOrWhiteSpace(suffixSource)) suffixSource = Guid.NewGuid().ToString("N");
				canonicalId = $"{canonicalId}-profile-{suffixSource[..Math.Min(8, suffixSource.Length)]}";
				usedIds.Add(canonicalId);
			}
			acct.ProfileKey = migration.ProfileKey;
			acct.Id = canonicalId;
			acct.Name = migration.Name;
			if (!string.Equals(originalId, acct.Id, StringComparison.OrdinalIgnoreCase))
			{
				if (string.Equals(appSettings.CurrentAccountId, originalId, StringComparison.OrdinalIgnoreCase))
					appSettings.CurrentAccountId = acct.Id;
				GetQuotaLedger().MigrateAccountId(originalId, acct.Id);
				App.LogMessage("AccountIdentity.Migrate", $"{originalId} -> {acct.Id} | profile={acct.ProfileKey}");
			}
			if (migration.Changed || !string.Equals(originalId, acct.Id, StringComparison.Ordinal))
				settingsChanged = true;

			acct.DataFolder = GetAccountDataFolder(acct);
			Directory.CreateDirectory(acct.DataFolder);
			var normalizedUrl = NormalizeUrlForAccount(acct.LastUrl, acct.Type);
			if (!string.Equals(acct.LastUrl, normalizedUrl, StringComparison.Ordinal))
			{
				App.LogMessage("Account.UrlSync", $"{acct.Name}: {acct.LastUrl} -> {normalizedUrl}");
				acct.LastUrl = normalizedUrl;
				settingsChanged = true;
			}
			if (ShouldAutoRenameAccount(acct))
			{
				var identifier = NormalizeAccountIdentity(acct.Type, acct.Name);
				if (string.IsNullOrWhiteSpace(identifier))
					identifier = TryFindAccountIdentifierInLocalProfile(acct);
				if (!string.IsNullOrWhiteSpace(identifier))
				{
					var newName = FormatAccountName(acct.Type, identifier);
					if (acct.Name != newName)
					{
						App.LogMessage("AccountNameSync.Profile", $"{acct.Name} -> {newName}");
						acct.Name = newName;
						settingsChanged = true;
					}
				}
			}
			accounts.Add(acct);
			App.LogMessage("Account", $"加载账号: {acct.Name}, 登录={acct.LoginState}, 状态={acct.StatusColor}, 豆包={acct.DoubaoRemainingQuota}");
		}
		if (NormalizeDailyQuotaStates(saveChanges: false)) settingsChanged = true;
		if (settingsChanged) SaveSettings();
		UpdateAccountTabButtons();
	}

	private AppSettings LoadSettings()
	{
		return TryLoadSettingsFile(settingsPath)
			?? TryLoadLatestSettingsBackup()
			?? new AppSettings();
	}

	internal void SaveSettings(bool allowAccountListShrink = false)
	{
		try
		{
			Directory.CreateDirectory(App.AppDataDirectory);
			lock (_settingsLock)
			{
				appSettings.Accounts = accounts.ToList();
				var existingSettings = TryLoadSettingsFile(settingsPath, logFailure: false);
				if (existingSettings != null && existingSettings.Accounts.Count > appSettings.Accounts.Count)
				{
					var backupPath = BackupSettingsFile("shrink");
					App.LogMessage("SettingsGuard", $"账号数量从 {existingSettings.Accounts.Count} 降到 {appSettings.Accounts.Count}，已备份: {backupPath}");
					if (!allowAccountListShrink)
					{
						App.LogMessage("SettingsGuard", "阻止未经显式授权的账号列表缩水覆盖。");
						StatusTextBlock.Text = "检测到账号配置异常缩水，已阻止覆盖并保留备份。";
						return;
					}
				}
				// [修复#2] 临时文件 + 原子 Move，避免写过程被中断留下半截文件
				var tmp = settingsPath + ".tmp";
				File.WriteAllText(tmp, JsonSerializer.Serialize(appSettings, jsonOptions), Encoding.UTF8);
				File.Move(tmp, settingsPath, overwrite: true);
			}
		}
		catch (Exception ex) { App.LogException("SaveSettings", ex); }
	}

	private AppSettings? TryLoadSettingsFile(string path, bool logFailure = true)
	{
		if (!File.Exists(path)) return null;
		try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path, Encoding.UTF8)); }
		catch (Exception ex)
		{
			if (logFailure) App.LogException($"LoadSettingsFile:{Path.GetFileName(path)}", ex);
			return null;
		}
	}

	private AppSettings? TryLoadLatestSettingsBackup()
	{
		try
		{
			var directory = Path.GetDirectoryName(settingsPath);
			if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return null;
			foreach (var backup in Directory.EnumerateFiles(directory, "settings*.json*")
				.Where(path => !string.Equals(path, settingsPath, StringComparison.OrdinalIgnoreCase))
				.Where(path => !Path.GetFileName(path).Contains("broken", StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(File.GetLastWriteTimeUtc))
			{
				var settings = TryLoadSettingsFile(backup);
				if (settings != null && settings.Accounts.Count > 0)
				{
					App.LogMessage("SettingsGuard", $"主配置不可用，使用备份: {backup}");
					return settings;
				}
			}
		}
		catch (Exception ex) { App.LogException("LoadSettingsBackup", ex); }
		return null;
	}

	private string BackupSettingsFile(string reason)
	{
		var backupPath = Path.Combine(App.AppDataDirectory, $"settings.json.backup-{reason}-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
		File.Copy(settingsPath, backupPath, overwrite: false);
		return backupPath;
	}

	private void PersistCurrentAddress()
	{
		if (currentAccount != null && currentBrowser?.Source != null)
		{
			var source = currentBrowser.Source.ToString();
			if (AccountNavigationPolicy.ShouldPersistUrlForAccount(source, currentAccount.Type))
				currentAccount.LastUrl = source;
		}
	}

	private static string NormalizeUrl(string value)
	{
		var t = value.Trim();
		if (string.IsNullOrWhiteSpace(t)) return AppConfig.DoubaoHomeUrl;
		return t.Contains("://") ? t : "https://" + t;
	}

	private static string GetDefaultHomeUrl(AccountType type) =>
		AccountNavigationPolicy.GetDefaultHomeUrl(type);

	private static string NormalizeUrlForAccount(string value, AccountType type)
	{
		return AccountNavigationPolicy.NormalizeUrlForAccount(value, type);
	}

	private static bool IsUrlForAccountType(string? url, AccountType type) =>
		AccountNavigationPolicy.ShouldPersistUrlForAccount(url, type);

	private static string GetAccountDataFolder(AccountInfo acct)
	{
		var id = acct.EffectiveProfileKey ?? "";
		var safeId = Regex.IsMatch(id, @"^[A-Za-z0-9_-]{1,64}$")
			? id
			: "acct_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..16].ToLowerInvariant();
		var fullPath = Path.GetFullPath(Path.Combine(App.AccountsDataRoot, safeId));
		EnsurePathUnderAccountsRoot(fullPath);
		return fullPath;
	}

	private void DisposeSession(BrowserSession session)
	{
		try
		{
			if (TryGetSessionCoreWebView2(session, out var core))
			{
				BrowserMediaSilencer.TrySetMuted(core, true, "dispose-session");
				core.WebResourceRequested -= CoreWebView2_WebResourceRequested;
				core.WebResourceResponseReceived -= CoreWebView2_WebResourceResponseReceived;
				core.WebMessageReceived -= CoreWebView2_WebMessageReceived;
				core.SourceChanged -= CoreWebView2_SourceChanged;
				core.NavigationCompleted -= CoreWebView2_NavigationCompleted;
				core.ProcessFailed -= CoreWebView2_ProcessFailedHandler;
				core.DownloadStarting -= CoreWebView2_DownloadStarting;
			}
			session.Browser.Dispose();
		}
		catch (Exception ex) { App.LogException("DisposeSession", ex); }
	}

	private static void EnsurePathUnderAccountsRoot(string path)
	{
		var root = Path.GetFullPath(App.AccountsDataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
			+ Path.DirectorySeparatorChar;
		var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
			+ Path.DirectorySeparatorChar;
		if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException("账号数据目录越界，已拒绝访问。");
	}

	// ═══════════════════════════════════════════
	//  新增功能：初始化 + 公开API方法
	// ═══════════════════════════════════════════

	/// <summary>初始化所有新增管理器</summary>
	private void InitializeManagers()
	{
		try
		{
			// P0: 保活管理器
			_keepAliveManager = new KeepAliveManager(this);
			_keepAliveManager.LoginStatusChanged += (accountId, isOnline) =>
			{
				if (!Dispatcher.CheckAccess())
				{
					Dispatcher.BeginInvoke(() => ApplyLoginStatusChange(accountId, isOnline));
					return;
				}
				ApplyLoginStatusChange(accountId, isOnline);
			};
			_ = StartKeepAliveAndLoginSweepAsync();

			// P1: 内存管理器
			_memoryManager = new MemoryManager(this);
			_memoryManager.Start();
			StartStatusBarTimer();

			// P2: 任务调度器
			_taskScheduler = new TaskScheduler(this);
			_taskScheduler.TaskStarted += (task) =>
				App.LogMessage("Task", $"开始: {task.Prompt[..Math.Min(30, task.Prompt.Length)]}");
			_taskScheduler.TaskCompleted += (task, success) =>
				App.LogMessage("Task", $"{(success ? "✅" : "❌")}: {task.Id}");
			_taskScheduler.QueueUpdated += (reason) =>
				App.LogMessage("Task", $"队列更新: {reason}");
			RebuildMediaIndexFromExistingMaterialsIfNeeded();

			// 账号导入器
			_accountImporter = new AccountImporter(this);
			_accountImporter.AccountsImported += (count) =>
				StatusTextBlock.Text = $"已导入 {count} 个账号";

			// 额度检测器
			_quotaChecker = new QuotaChecker(this);
			_quotaChecker.QuotaUpdated += (accountId, info) =>
			{
				var account = accounts.FirstOrDefault(a => a.Id == accountId);
				if (account != null)
				{
					App.LogMessage("UI.Update", $"更新账号 {account.Name} 额度: 豆包={info.DoubaoRemainingQuota}, DOLA={info.DolaRemainingQuota}");
					ApplyQuotaObservation(account, info);
					if (!info.IsAvailable && (info.StatusMessage?.Contains("未登录", StringComparison.OrdinalIgnoreCase) == true ||
						info.StatusMessage?.Contains("无Cookie", StringComparison.OrdinalIgnoreCase) == true))
					{
						account.LoginState = AccountLoginState.LoggedOut;
					}
					else if (account.Type != AccountType.Dola && info.IsAvailable &&
						(account.PlatformRemainingQuota >= 0 || info.QuotaSource is "api" or "page"))
					{
						account.LoginState = AccountLoginState.LoggedIn;
					}

					SaveSettings();
					Dispatcher.Invoke(RefreshAccountCards);
				}
			};

			// [新增] 额度使用记录管理器
			_quotaUsageManager = new QuotaUsageManager();
			_quotaLedger = new QuotaLedger();

			// [新增] 插件管理器
			_pluginManager = new PluginManager();
			var loadedPlugins = _pluginManager.GetPluginInfos();
			if (loadedPlugins.Count > 0)
			{
				App.LogMessage("Plugin", $"已加载 {loadedPlugins.Count} 个插件: {string.Join(", ", loadedPlugins.Select(p => p.Name))}");
			}

			// [新增] API服务器
			if (CanUseApiServer())
			{
				_apiServer = new ApiServer(this, _taskScheduler);
				_apiServer.Start();
				App.LogMessage("ApiServer", $"API服务器已启动，端口: {_apiServer.Port}");
			}
			else
			{
				App.LogMessage("ApiServer", "本地 API 服务不可用，API服务器未启动。");
			}

			// [新增] 15秒强制管理器
			_durationForcer = new DurationForcer();
			if (appSettings.Force15Seconds)
			{
				appSettings.Force15Seconds = false;
				SaveSettings();
			}
			_durationForcer.IsEnabled = false;
			App.LogMessage("DurationForcer", "15秒强制: 已隐藏并禁用");

			// 初始化UI开关状态
			if (Duration15sToggle != null)
			{
				Duration15sToggle.IsChecked = false;
				UpdateDuration15sToggleUi(false);
			}

			// 延迟启动额度检测，等待浏览器初始化
			Task.Run(async () =>
			{
				await Task.Delay(5000); // 等待5秒
				Dispatcher.Invoke(() => _quotaChecker?.Start());
			});

			App.LogMessage("Init", "所有管理器初始化完成");
			StatusTextBlock.Text = "就绪 | 保活/内存管理已启动";
			UpdateRuntimeStatusBar();
			QueueLoadedSessionsLoginChecks();

			// [新增] 初始化系统托盘和悬浮窗
			InitializeTrayIcon();
			InitializeMiniWindow();

			// [Cluster B / Insert-1] 启动脏数据/卡死账号安全扫描（由 Data-migration 集群 D 提供 AccountHealthScanner.ScanAndFlag）
			AccountHealthScanner.ScanAndFlag(this);
		}
		catch (Exception ex)
		{
			App.LogException("InitializeManagers", ex);
			StatusTextBlock.Text = "部分管理器启动失败，查看日志";
		}
	}

	private void ApplyLoginStatusChange(string accountId, bool isOnline)
	{
		var account = accounts.FirstOrDefault(a => a.Id == accountId);
		if (account != null)
		{
			App.LogMessage("UI.Update", $"更新账号 {account.Name} 在线状态: {isOnline}");
			account.LoginState = isOnline ? AccountLoginState.LoggedIn : AccountLoginState.LoggedOut;
			SaveSettings();
			RefreshAccountCards();
		}

		StatusTextBlock.Text = isOnline
			? $"✅ 账号 [{accountId}] 已恢复在线"
			: $"⚠️ 账号 [{accountId}] 可能掉线！";
	}

	private async Task StartKeepAliveAndLoginSweepAsync()
	{
		try
		{
			await Task.Delay(3000);
			_keepAliveManager?.Start();
			await Task.Delay(2000);
			if (_keepAliveManager != null && appSettings.AutoLoginOnStartup)
				await _keepAliveManager.RunStartupLoginSweepAsync();
			else
				App.LogMessage("KeepAlive.StartupSweep", "启动期仅执行会话检测，不盲目批量重登");
		}
		catch (Exception ex)
		{
			App.LogException("KeepAlive.Startup", ex);
		}
	}

	/// <summary>
	/// [新增] 初始化系统托盘图标
	/// </summary>
	private void InitializeTrayIcon()
	{
		CleanupTrayIcon();

		_notifyIcon = new System.Windows.Forms.NotifyIcon
		{
			Icon = LoadNotifyIcon(),
			Text = "豆包DOLA多开管理器",
			Visible = true
		};

		// 创建右键菜单
		var contextMenu = new System.Windows.Forms.ContextMenuStrip();
		contextMenu.Items.Add("显示主窗口", null, (_, _) => ShowMainWindow());
		contextMenu.Items.Add("显示悬浮窗", null, (_, _) => ShowMiniWindow());
		contextMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
		contextMenu.Items.Add("退出", null, (_, _) => ExitApplication());
		_notifyIcon.ContextMenuStrip = contextMenu;

		// 单击显示主窗口
		_notifyIcon.Click += (_, e) =>
		{
			if (e is System.Windows.Forms.MouseEventArgs me && me.Button == System.Windows.Forms.MouseButtons.Left)
			{
				ShowMainWindow();
			}
		};
	}

	private void CleanupTrayIcon()
	{
		if (_notifyIcon == null) return;
		try
		{
			_notifyIcon.Visible = false;
			_notifyIcon.ContextMenuStrip?.Dispose();
			_notifyIcon.ContextMenuStrip = null;
			_notifyIcon.Dispose();
		}
		catch (Exception ex)
		{
			App.LogException("TrayIcon.Cleanup", ex);
		}
		finally
		{
			_notifyIcon = null;
		}
	}

	private static System.Drawing.Icon LoadNotifyIcon()
	{
		try
		{
			var exePath = Environment.ProcessPath;
			if (!string.IsNullOrWhiteSpace(exePath))
			{
				var icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
				if (icon != null) return icon;
			}
		}
		catch (Exception ex)
		{
			App.LogException("TrayIcon.Load", ex);
		}

		return System.Drawing.SystemIcons.Application;
	}

	/// <summary>
	/// [新增] 初始化悬浮窗
	/// </summary>
	private void InitializeMiniWindow()
	{
		if (_miniWindow != null)
		{
			_miniWindow.Close();
			_miniWindow = null;
		}
		_miniWindow = new MiniWindow();
		_miniWindow.SetMainWindow(this);
	}

	/// <summary>
	/// [新增] 显示主窗口
	/// </summary>
	internal void ShowMainWindow()
	{
		WindowPresentation.Restore(this);
		_miniWindow?.Hide();
		if (TryGetCurrentCoreWebView2(out var core))
			BrowserMediaSilencer.TrySetMuted(core, false, "show-main-window");
	}

	private void ExitApplication()
	{
		_allowApplicationExit = true;
		Close();
	}

	/// <summary>
	/// [新增] 显示悬浮窗
	/// </summary>
	private void ShowMiniWindow()
	{
		_miniWindow?.Show();
		_miniWindow?.UpdateDisplay();
	}

	/// <summary>
	/// [新增] 窗口状态改变事件
	/// </summary>
	private void MainWindow_StateChanged(object? sender, EventArgs e)
	{
		if (WindowState == WindowState.Minimized)
		{
			_ = PauseAllSessionMediaAsync("minimize");
			// 最小化时隐藏主窗口，显示悬浮窗
			Hide();
			ShowMiniWindow();
			_notifyIcon?.ShowBalloonTip(2000, "豆包DOLA", "已最小化到悬浮窗", System.Windows.Forms.ToolTipIcon.Info);
		}
	}

	// ====== 供外部调用的公开方法 ======

	public IReadOnlyDictionary<string, BrowserSession> GetSessions() => sessions;
	public List<AccountInfo> GetAccountsList() => accounts.ToList();
	public string GetCurrentAccountId() => currentAccount?.Id ?? "";
	public IReadOnlyList<MediaItem> GetMediaItems() => mediaItems.AsReadOnly();
	public TaskExecutionConfig GetTaskExecutionConfig() => appSettings.TaskExecution ??= new TaskExecutionConfig();
	public TaskExecutionRiskState GetTaskExecutionRiskState() => appSettings.TaskExecutionRisk ??= new TaskExecutionRiskState();
	public string GetFactoryRootDirectory() => appSettings.FactoryRootDirectory ?? "";
	public void PersistTaskExecutionState() => SaveSettings();
	public TaskScheduler GetTaskScheduler() => _taskScheduler ??= new TaskScheduler(this);

	/// <summary>
	/// API调用：添加账号到列表
	/// </summary>
	public void AddAccountToList(AccountInfo account)
	{
		accounts.Add(account);
		RefreshAccountList(account);
		App.LogMessage("MainWindow.AddAccount", $"API添加账号: {account.Id}");
	}

	/// <summary>
	/// API调用：从列表中移除账号
	/// </summary>
	public void RemoveAccountFromList(AccountInfo account)
	{
		var removingCurrent = currentAccount?.Id == account.Id;
		if (removingCurrent)
		{
			BrowserHost.Content = null;
			currentAccount = null;
			currentBrowser = null;
			appSettings.CurrentAccountId = "";
		}
		accounts.Remove(account);
		if (sessions.Remove(account.Id, out var session))
		{
			if (currentBrowser == session.Browser)
			{
				BrowserHost.Content = null;
				currentBrowser = null;
			}
			DisposeSession(session);
		}
		RefreshAccountList(accounts.FirstOrDefault());
		App.LogMessage("MainWindow.RemoveAccount", $"API删除账号: {account.Id}");
	}

	internal void CloseAccountSessionForCleanup(string accountId)
	{
		if (!sessions.Remove(accountId, out var session)) return;
		if (currentBrowser == session.Browser || currentAccount?.Id == accountId)
		{
			BrowserHost.Content = null;
			currentAccount = null;
			currentBrowser = null;
			appSettings.CurrentAccountId = "";
		}
		DisposeSession(session);
	}

	public bool TryGetSessionCoreWebView2(string accountId, [NotNullWhen(true)] out CoreWebView2? core)
	{
		core = null;
		return sessions.TryGetValue(accountId, out var session)
			&& TryGetSessionCoreWebView2(session, out core);
	}

	/// <summary>
	/// Ensures the exact account profile has a live, persistent WebView2 session.
	/// Historical recovery must not silently return an empty capture merely
	/// because that account has not yet been opened since process startup.
	/// </summary>
	internal async Task<CoreWebView2?> EnsureAccountSessionCoreWebView2Async(string accountId)
	{
		if (TryGetSessionCoreWebView2(accountId, out var existingCore))
			return existingCore;

		await accountSessionEnsureGate.WaitAsync();
		try
		{
			if (TryGetSessionCoreWebView2(accountId, out existingCore))
				return existingCore;
			var account = accounts.FirstOrDefault(a =>
				string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
			if (account == null) return null;

			await SwitchAccountAsync(account);
			// SwitchAccountAsync coalesces concurrent UI switches through
			// pendingSwitchAccount. If another switch was already active it can
			// return before this account's session is materialized, so wait for the
			// queued switch instead of reporting a false no_video_response.
			for (var attempt = 0; attempt < 60; attempt++)
			{
				if (TryGetSessionCoreWebView2(accountId, out var createdCore))
					return createdCore;
				await Task.Delay(250);
			}
			return null;
		}
		finally
		{
			accountSessionEnsureGate.Release();
		}
	}

	internal bool TryGetCurrentCoreWebView2([NotNullWhen(true)] out CoreWebView2? core)
	{
		core = null;
		return currentBrowser != null
			&& TryGetBrowserCoreWebView2(currentBrowser, currentAccount?.Id ?? "current", out core);
	}

	private static bool TryGetSessionCoreWebView2(BrowserSession session, [NotNullWhen(true)] out CoreWebView2? core) =>
		TryGetBrowserCoreWebView2(session.Browser, session.AccountId, out core);

	private static bool TryGetBrowserCoreWebView2(WebView2? browser, string context, [NotNullWhen(true)] out CoreWebView2? core)
	{
		core = null;
		if (browser == null) return false;
		try
		{
			core = browser.CoreWebView2;
			return core != null;
		}
		catch (Exception ex) when (WebView2AccessPolicy.IsTransientAccessException(ex))
		{
			App.LogMessage("WebView2.Stale", $"{context}: {ex.Message}");
			return false;
		}
	}

	private static bool TryGetCoreSource(CoreWebView2? core, out string source)
	{
		source = "";
		if (core == null) return false;
		try
		{
			source = core.Source ?? "";
			return true;
		}
		catch (Exception ex) when (WebView2AccessPolicy.IsTransientAccessException(ex))
		{
			App.LogMessage("WebView2.Source.Stale", ex.Message);
			return false;
		}
	}

	private async Task PauseCurrentSessionMediaAsync(string context)
	{
		if (TryGetCurrentCoreWebView2(out var core))
			await BrowserMediaSilencer.PauseAndMuteAsync(core, context);
	}

	private async Task PauseAllSessionMediaAsync(string context)
	{
		var cores = sessions.Values
			.Select(session => TryGetSessionCoreWebView2(session, out var core) ? core : null)
			.Where(core => core != null)
			.ToList();
		foreach (var core in cores)
			await BrowserMediaSilencer.PauseAndMuteAsync(core, context);
	}

	private bool IsCurrentCore(CoreWebView2? core) =>
		core != null && TryGetCurrentCoreWebView2(out var currentCore) && currentCore == core;

	private static void CompleteDeferral(CoreWebView2Deferral deferral, string context)
	{
		try { deferral.Complete(); }
		catch (Exception ex) when (WebView2AccessPolicy.IsTransientAccessException(ex))
		{
			App.LogMessage("WebView2.Deferral.Stale", $"{context}: {ex.Message}");
		}
	}

	// [新增] 公开管理器访问方法
public QuotaUsageManager GetQuotaUsageManager() => _quotaUsageManager ??= new QuotaUsageManager();
public QuotaLedger GetQuotaLedger() => _quotaLedger ??= new QuotaLedger();
public PluginManager GetPluginManager() => _pluginManager ??= new PluginManager();
	public ApiServer GetApiServer() => _apiServer!;

	public bool NormalizeDailyQuotaStates(bool saveChanges = true)
	{
		var changed = false;
		var ledger = GetQuotaLedger();
		foreach (var account in accounts.Where(a => a.Type == AccountType.Dola))
		{
			var exhausted = ledger.IsExhaustedToday(account.Id);
			var raw = QuotaObservationPolicy.ResolveRawPlatformRemaining(
				account.DolaRemainingQuota,
				account.DolaQuotaConfirmedAt,
				exhausted,
				DateTime.Now);
			if (account.DolaRemainingQuota == raw) continue;
			account.DolaRemainingQuota = raw;
			account.DolaQuotaSource = exhausted ? "quota_event" : "unknown";
			changed = true;
		}
		if (changed && saveChanges)
		{
			SaveSettings();
			RefreshAccountCards();
		}
		return changed;
	}

	private void ApplyQuotaObservation(AccountInfo account, QuotaInfo info)
	{
		account.DoubaoRemainingQuota = info.DoubaoRemainingQuota;
		if (account.Type != AccountType.Dola)
		{
			account.DolaRemainingQuota = info.DolaRemainingQuota;
			return;
		}

		if (info.DolaRemainingQuota >= 0 && info.QuotaSource is "api" or "page")
		{
			account.DolaRemainingQuota = info.DolaRemainingQuota;
			account.DolaQuotaSource = info.QuotaSource;
			account.DolaQuotaConfirmedAt = info.LastCheckTime;
			return;
		}

		var exhausted = GetQuotaLedger().IsExhaustedToday(account.Id);
		account.DolaRemainingQuota = QuotaObservationPolicy.ResolveRawPlatformRemaining(
			account.DolaRemainingQuota,
			account.DolaQuotaConfirmedAt,
			exhausted,
			DateTime.Now);
		if (account.DolaRemainingQuota < 0)
			account.DolaQuotaSource = "unknown";
	}

	/// <summary>
	/// 允许 TaskScheduler 注册捕获到的媒体项到媒体面板，
	/// 确保 CDP API 下载和页面扫描捕获的视频也显示在媒体面板中。
	/// </summary>
	public async Task RegisterMediaItemAsync(MediaItem item)
	{
		if (item == null || string.IsNullOrWhiteSpace(item.Url)) return;
		MediaItem persistedItem = item;
		var mergedExisting = false;
		void RegisterInMemory()
		{
			var existing = mediaItems.FirstOrDefault(m => CanMergeMediaItems(m, item));
			if (existing != null)
			{
				MergeMediaItem(existing, item);
				persistedItem = existing;
				mergedExisting = true;
			}
			else
			{
				mediaItems.Add(item);
			}
		}

		if (Dispatcher.CheckAccess()) RegisterInMemory();
		else Dispatcher.Invoke(RegisterInMemory);
		_mediaIndexStore.Upsert(new[] { persistedItem });

		if (!mergedExisting)
			App.LogMessage("MediaAdded", $"注册: {item.UniqueKey} -> {item.Url}");
		Dispatcher.Invoke(() =>
		{
			UpdateRuntimeStatusBar();
			if (MediaListPanel.Visibility == Visibility.Visible)
				ShowMediaDownloadPanel(forceOpen: true);
		});
		if (!mergedExisting && TryGetCurrentCoreWebView2(out var core))
			await UpdateMediaPanelAsync(core);
	}

	private void LoadMediaIndex()
	{
		try
		{
			var loaded = _mediaIndexStore.Load();
			foreach (var item in loaded
				.Where(item => !string.IsNullOrWhiteSpace(item.Url) || (!string.IsNullOrWhiteSpace(item.LocalPath) && File.Exists(item.LocalPath)))
				.OrderBy(item => item.AddedTime))
			{
				if (!string.IsNullOrWhiteSpace(item.LocalPath) && !File.Exists(item.LocalPath))
				{
					item.LocalPath = null;
					item.CleanPath = null;
					item.FileSize = null;
					if (item.Status is DownloadStatus.Completed or DownloadStatus.WatermarkRemoved)
						item.Status = DownloadStatus.Pending;
				}
				mediaItems.Add(item);
			}
			App.LogMessage("MediaIndex", $"启动恢复媒体索引 {mediaItems.Count} 条");
		}
		catch (Exception ex)
		{
			App.LogException("MediaIndex.Load", ex);
		}
	}

	public void PersistMediaIndex()
	{
		try
		{
			_mediaIndexStore.Upsert(mediaItems.ToArray());
		}
		catch (Exception ex)
		{
			App.LogException("MediaIndex.Save", ex);
		}
	}

	private void RebuildMediaIndexFromExistingMaterialsIfNeeded()
	{
		if (mediaItems.Count > 0 || _taskScheduler == null) return;
		try
		{
			var recovered = new MaterialLibraryScanner().Scan(this)
				.Where(item => string.Equals(item.Type, "video", StringComparison.OrdinalIgnoreCase)
					&& item.FileExists
					&& item.LooksLikeMp4
					&& !string.IsNullOrWhiteSpace(item.FilePath))
				.Select(item => new MediaItem
				{
					Type = "视频",
					Url = !string.IsNullOrWhiteSpace(item.MediaUrl)
						? item.MediaUrl
						: new Uri(Path.GetFullPath(item.FilePath)).AbsoluteUri,
					LocalPath = Path.GetFullPath(item.FilePath),
					FileSize = item.FileSize,
					AddedTime = item.ProductionTime ?? item.FileModifiedTime ?? DateTime.Now,
					DownloadedTime = item.ProductionTime ?? item.FileModifiedTime,
					UniqueKey = $"material_{item.Key}",
					TaskId = item.AttemptIdentity,
					AccountId = item.AccountId,
					Platform = item.Platform,
					Status = DownloadStatus.Completed
				})
				.ToList();
			if (recovered.Count == 0) return;
			mediaItems.AddRange(recovered);
			_mediaIndexStore.Replace(mediaItems);
			App.LogMessage("MediaIndex", $"从任务回执/素材库恢复历史视频 {recovered.Count} 条");
		}
		catch (Exception ex)
		{
			App.LogException("MediaIndex.Rebuild", ex);
		}
	}

	private static void MergeMediaItem(MediaItem target, MediaItem incoming)
	{
		if (string.IsNullOrWhiteSpace(target.Type)) target.Type = incoming.Type;
		if (string.IsNullOrWhiteSpace(target.Thumbnail)) target.Thumbnail = incoming.Thumbnail;
		if (string.IsNullOrWhiteSpace(target.Vid)) target.Vid = incoming.Vid;
		if (string.IsNullOrWhiteSpace(target.TaskId)) target.TaskId = incoming.TaskId;
		if (string.IsNullOrWhiteSpace(target.AccountId)) target.AccountId = incoming.AccountId;
		if (string.IsNullOrWhiteSpace(target.Platform)) target.Platform = incoming.Platform;
		if (string.IsNullOrWhiteSpace(target.LocalPath)) target.LocalPath = incoming.LocalPath;
		if (!target.FileSize.HasValue || target.FileSize <= 0) target.FileSize = incoming.FileSize;
		target.IsWatermarkRemoved |= incoming.IsWatermarkRemoved;
		if (string.IsNullOrWhiteSpace(target.CleanPath)) target.CleanPath = incoming.CleanPath;
		if (!target.DownloadedTime.HasValue) target.DownloadedTime = incoming.DownloadedTime;
		if (incoming.Status != DownloadStatus.Pending || target.Status == DownloadStatus.Pending)
		{
			target.Status = incoming.Status;
		}
	}

	private static bool CanMergeMediaItems(MediaItem existing, MediaItem incoming)
	{
		if (!IsSameTaskScope(existing.TaskId, incoming.TaskId))
			return false;

		return (!string.IsNullOrWhiteSpace(existing.UniqueKey)
				&& !string.IsNullOrWhiteSpace(incoming.UniqueKey)
				&& string.Equals(existing.UniqueKey, incoming.UniqueKey, StringComparison.OrdinalIgnoreCase))
			|| string.Equals(existing.Url, incoming.Url, StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsSameTaskScope(string? existingTaskId, string? incomingTaskId)
	{
		var left = NormalizeTaskIdentity(existingTaskId);
		var right = NormalizeTaskIdentity(incomingTaskId);
		if (left == null || right == null)
			return left == null && right == null;
		return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
	}

	private static string? NormalizeTaskIdentity(string? taskId) =>
		string.IsNullOrWhiteSpace(taskId) ? null : taskId.Trim();

	public async Task<BrowserSession?> EnsureSessionForAccountAsync(string accountId)
	{
		var account = accounts.FirstOrDefault(a => a.Id == accountId);
		if (account == null) return null;
		await SwitchAccountAsync(account);
		return sessions.TryGetValue(accountId, out var session) ? session : null;
	}

	public void MarkTaskQuotaConsumed(string accountId, AccountType platform)
	{
		var account = accounts.FirstOrDefault(a => a.Id == accountId);
		if (account == null) return;
		if (platform == AccountType.Dola)
		{
			account.DolaRemainingQuota = -1;
			account.DolaQuotaSource = "local_success_ledger";
			account.DolaQuotaConfirmedAt = null;
		}
		else if (platform == AccountType.Doubao && account.DoubaoRemainingQuota > 0)
			account.DoubaoRemainingQuota -= 1;
		SaveSettings();
		RefreshAccountCards();
	}

	public void MarkAccountQuotaUnavailable(string accountId, AccountType platform, string? pageText = null)
	{
		var account = accounts.FirstOrDefault(a => a.Id == accountId);
		if (account == null) return;
		if (platform == AccountType.Dola)
		{
			account.DolaRemainingQuota = 0;
			account.DolaQuotaSource = "quota_event";
			account.DolaQuotaConfirmedAt = DateTime.Now;
		}
		else
			account.DoubaoRemainingQuota = 0;

		// 联动 QuotaLedger：标记额度耗尽 + 设置次日重试
		try
		{
			GetQuotaLedger().MarkExhausted(accountId, pageText ?? "任务运行中检测到额度耗尽");
		}
		catch (Exception ex)
		{
			App.LogException("MarkAccountQuotaUnavailable.Ledger", ex);
		}

		App.LogMessage("Quota", $"额度耗尽: {accountId} | {platform} | pageText={(pageText ?? "(null)")}");
		SaveSettings();
		RefreshAccountCards();
	}

	public void RecordQuotaUnavailableEvent(string accountId, AccountType platform, string taskId, string reason)
	{
		var account = accounts.FirstOrDefault(a => a.Id == accountId);
		if (account == null) return;
		try
		{
			GetQuotaLedger().MarkExhausted(account.Id, reason);
		}
		catch (Exception ex)
		{
			App.LogException("RecordQuotaUnavailableEvent.Ledger", ex);
		}
		GetQuotaUsageManager().RecordQuotaUnavailable(
			account.Id,
			account.Name,
			platform.ToString(),
			taskId,
			reason);
	}

	public bool IsKeepAliveActive() => _keepAliveManager?.IsRunning == true;
	public bool IsMemoryManagerActive() => _memoryManager != null;
	public bool ShouldPreserveDolaSessions() => appSettings.PreserveDolaSessions;
	public bool IsForce15SecondsEnabled() => _durationForcer?.IsEnabled == true || appSettings.Force15Seconds;

	/// <summary>
	/// 设置时长强制目标值（供API任务动态指定时长使用）
	/// </summary>
	public void SetDurationForceTarget(string duration)
	{
		SetGenerationForceTarget(duration, null);
	}

	/// <summary>
	/// 设置生成请求补丁目标值（供API任务动态指定时长和比例使用）
	/// </summary>
	public void SetGenerationForceTarget(string duration, string? ratio)
	{
		if (_durationForcer != null)
		{
			_durationForcer.TargetDuration = duration;
			if (!string.IsNullOrWhiteSpace(ratio))
				_durationForcer.TargetRatio = ratio;
			App.LogMessage("DurationForcer", $"API任务指定时长/比例: {duration}s / {_durationForcer.TargetRatio}");
		}
	}

	public void SetBrowserGenerationTarget(CoreWebView2 core, string duration, string ratio, string attemptIdentity)
	{
		ArgumentNullException.ThrowIfNull(core);
		var target = new BrowserGenerationTarget(
			GenerationSpec.RequireDuration(duration),
			GenerationSpec.RequireRatio(ratio),
			attemptIdentity);
		lock (browserGenerationTargetGate)
			browserGenerationTargets[core] = target;
		_ = BindBrowserGenerationTargetMetadataAsync(core, target);
		App.LogMessage("GenerationSpec.Bind", $"{attemptIdentity} | {target.Duration}s / {target.Ratio}");
	}

	public void ClearBrowserGenerationTarget(CoreWebView2 core, string attemptIdentity)
	{
		lock (browserGenerationTargetGate)
		{
			if (browserGenerationTargets.TryGetValue(core, out var target)
				&& string.Equals(target.AttemptIdentity, attemptIdentity, StringComparison.Ordinal))
				browserGenerationTargets.Remove(core);
		}
		_ = ClearBrowserGenerationTargetMetadataAsync(core, attemptIdentity);
	}

	public async Task<bool> RefreshDolaCaptureForAwaitingTaskAsync(CoreWebView2 core, string attemptIdentity)
	{
		var target = GetBrowserGenerationTarget(core);
		if (target == null || !string.Equals(target.AttemptIdentity, attemptIdentity, StringComparison.Ordinal))
			return false;

		var source = core.Source?.ToString() ?? "";
		if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)
			|| !uri.Host.EndsWith("dola.com", StringComparison.OrdinalIgnoreCase))
			return false;

		// Reload only replays the account's existing page/response stream. It does
		// not click Generate, submit a prompt, or adopt DOM media without identity.
		core.Reload();
		await Task.Delay(2500);
		await BindBrowserGenerationTargetMetadataAsync(core, target);
		await UpdateMediaPanelSafeAsync(core);
		return true;
	}

	public sealed class VideoCandidateDownload
	{
		public string LocalPath { get; set; } = "";
		public string Sha256 { get; set; } = "";
		public long Bytes { get; set; }
		public bool IsWatermarkRemoved { get; set; }
		public string WatermarkOutcome { get; set; } = "not_requested";
	}

	/// <summary>
	/// Download a candidate video using the live WebView2 cookie store for the
	/// supplied account. Returns null on failure so callers can mark the task
	/// skipped/failed rather than transitioning to Completed.
	/// </summary>
	public async Task<VideoCandidateDownload?> DownloadVideoCandidateAsync(
		string accountId, string mediaUrl, CoreWebView2 core, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(mediaUrl)) return null;
		if (core == null) return null;
		// P0-6: classify the URL. blob: URLs cannot be represented as a Uri and
		// were previously rejected; now they are downloaded from the live page
		// context. Unsupported schemes return null so the caller tries the next
		// candidate.
		if (!ReconciliationWiring.TryParseMediaUrl(mediaUrl, out var kind, out var uri))
			return null;
		var removeWatermark = IsWatermarkRemovalEnabled();

		var tempRoot = Path.Combine(Path.GetTempPath(), "dola-recon-downloads");
		Directory.CreateDirectory(tempRoot);
		var tempFile = Path.Combine(tempRoot, $"dl_{accountId}_{Guid.NewGuid():N}.mp4");

		try
		{
			if (kind == ReconciliationWiring.MediaUrlKind.Blob)
			{
				// blob: downloads must go through the live WebView2 page context.
				var blob = await BlobVideoExtractor.SaveBlobVideoToFileAsync(core, mediaUrl, tempFile)
					.ConfigureAwait(false);
				if (!blob.Success)
				{
					TryDeleteTempCandidate(tempFile);
					return null; // blob fetch failed -> try next candidate
				}
			}
			else
			{
				// Read COM-affine WebView2 properties before yielding to background
				// HTTP work. Accessing core.Settings after ConfigureAwait(false) is
				// an intermittent cross-thread COM failure.
				var userAgent = core.Settings?.UserAgent
					?? "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";
				// CoreWebView2Cookie is a COM-affine wrapper.  Do not let those
				// objects escape across ConfigureAwait(false): materialize the
				// ordinary header string while the continuation is still on the
				// WebView/UI context, then hand only that string to HttpClient.
			var cookieHeader = await GetCookieHeaderForUrlAsync(core, mediaUrl);

			// [修复#4] 复用共享 HttpClient（不再每次下载新建实例导致 socket 耗尽）。
			// Cookie/UserAgent 改为 per-request 设置，避免污染共享实例的 DefaultRequestHeaders。
			var client = SharedDownloadClient;

			var request = new HttpRequestMessage(HttpMethod.Get, uri!);
			request.Headers.UserAgent.ParseAdd(userAgent);
			if (!string.IsNullOrEmpty(cookieHeader))
				request.Headers.Add("Cookie", cookieHeader);

			HttpResponseMessage response = await client.SendAsync(
				request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
			// Signed DOLA CDN URLs are normally public.  A stale or domain-mismatched
			// profile cookie can make the CDN reject an otherwise valid signed URL,
			// so retry exactly once without Cookie before declaring download failure.
			if (response.StatusCode != System.Net.HttpStatusCode.OK && !string.IsNullOrEmpty(cookieHeader))
			{
				App.LogMessage("MainWindow.DownloadCandidate",
					$"HTTP {(int)response.StatusCode} with profile cookies; retrying signed CDN URL without cookies | url={mediaUrl}");
				response.Dispose();
				request = new HttpRequestMessage(HttpMethod.Get, uri!);
				request.Headers.UserAgent.ParseAdd(userAgent);
				response = await client.SendAsync(
					request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
			}
				using (response)
				{
					if (response.StatusCode != System.Net.HttpStatusCode.OK)
					{
						App.LogMessage("MainWindow.DownloadCandidate",
							$"HTTP download rejected | status={(int)response.StatusCode} {response.ReasonPhrase} | url={mediaUrl}");
						TryDeleteTempCandidate(tempFile);
						return null;
					}
					using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
					using var output = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.Read);
					var buffer = new byte[64 * 1024];
					int read;
					while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
						await output.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
				}
			}

			// Validate the downloaded bytes: >= 1024 bytes and a valid MP4 ftyp
			// box. On any failure delete the temp file and return null so the
			// caller tries the next candidate instead of silently keeping it.
			var verdict = ReconciliationWiring.ValidateDownloadedCandidate(tempFile);
			if (!verdict.Valid)
			{
				App.LogMessage("MainWindow.DownloadCandidate",
					$"candidate rejected | reason={verdict.Reason} | bytes={verdict.Bytes} | url={mediaUrl}");
				TryDeleteTempCandidate(tempFile);
				return null;
			}

			var watermarkOutcome = "not_requested";
			var isWatermarkRemoved = false;
			if (removeWatermark)
			{
				if (WatermarkRemover.IsKnownUnwatermarkedUrl(mediaUrl))
				{
					watermarkOutcome = "source_declared_clean";
					isWatermarkRemoved = true;
					App.LogMessage("MainWindow.DownloadCandidate", "历史收片源明确标记为无水印，跳过本地处理");
				}
				else
				{
					var cleanFile = tempFile + ".clean.mp4";
					var watermarkResult = await new WatermarkRemover()
						.ProcessWithFFmpegAsync(tempFile, cleanFile, mediaUrl, AccountType.Dola.ToString())
						.ConfigureAwait(false);
					if (!watermarkResult.Success || !VideoFileValidator.LooksLikeMp4(cleanFile))
					{
						App.LogMessage("MainWindow.DownloadCandidate",
							$"historical watermark removal failed | reason={watermarkResult.ErrorMessage ?? "invalid_clean_output"}");
						TryDeleteTempCandidate(cleanFile);
						TryDeleteTempCandidate(tempFile);
						return null;
					}
					File.Move(cleanFile, tempFile, overwrite: true);
					watermarkOutcome = "ffmpeg_delogo";
					isWatermarkRemoved = true;
				}
			}

			var info = new FileInfo(tempFile);
			var sha = await ComputeSha256Async(tempFile, cancellationToken).ConfigureAwait(false);
			return new VideoCandidateDownload
			{
				LocalPath = tempFile,
				Sha256 = sha,
				Bytes = info.Length,
				IsWatermarkRemoved = isWatermarkRemoved,
				WatermarkOutcome = watermarkOutcome
			};
		}
		catch (Exception ex)
		{
			App.LogException("MainWindow.DownloadCandidate", ex);
			TryDeleteTempCandidate(tempFile);
			return null;
		}
	}

	private static void TryDeleteTempCandidate(string tempFile)
	{
		try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
	}

	private static async System.Threading.Tasks.Task<string>
		GetCookieHeaderForUrlAsync(CoreWebView2 core, string url)
	{
		if (core == null || core.CookieManager == null) return "";
		try
		{
			var cookies = await core.CookieManager.GetCookiesAsync(url);
			if (cookies == null) return "";
			var parts = new System.Collections.Generic.List<string>();
			foreach (var cookie in cookies)
			{
				var name = cookie.Name;
				var value = cookie.Value;
				if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(value))
					parts.Add($"{name}={value}");
			}
			return string.Join("; ", parts);
		}
		catch (Exception ex)
		{
			App.LogException("MainWindow.DownloadCandidate.CookieHeader", ex);
			return "";
		}
	}

	private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
	{
		using var stream = File.OpenRead(path);
		using var sha = System.Security.Cryptography.SHA256.Create();
		var bytes = await sha.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
		return Convert.ToHexString(bytes).ToLowerInvariant();
	}

	/// <summary>
	/// Returns true if any candidate file on disk (for any account) already
	/// has the supplied sha256. Used to dedup without overwriting primary.
	/// </summary>
	public async Task<bool> IsSha256AlreadyUsedAsync(string sha256, string accountId)
	{
		if (string.IsNullOrWhiteSpace(sha256)) return false;
		var roots = new[]
		{
			Path.Combine(AppContext.BaseDirectory, "CandidateVideos"),
			Path.Combine(Path.GetTempPath(), "dola-recon-downloads"),
			Path.Combine(AppContext.BaseDirectory, "Downloads"),
			// P0-7: candidates now live under the configured reconciliation
			// output directory; include it so dedup finds them.
			Path.Combine(ReconciliationWiring.ReconciliationOutputRoot, "reconciliation-candidates")
		};
		foreach (var root in roots)
		{
			if (!Directory.Exists(root)) continue;
			// P0-7: candidate file names carry the full 64-char SHA, but legacy
			// files used a 16-char prefix. Match both so dedup stays correct.
			var needles = new[]
			{
				"_" + sha256.ToLowerInvariant() + ".mp4",
				"_" + sha256.Substring(0, Math.Min(16, sha256.Length)).ToLowerInvariant() + ".mp4"
			};
			try
			{
				foreach (var needle in needles)
				{
					var hits = Directory.EnumerateFiles(root, "*" + needle, SearchOption.AllDirectories);
					foreach (var hit in hits)
						if (!string.Equals(Path.GetDirectoryName(hit) ?? "",
							Path.Combine(root, string.IsNullOrWhiteSpace(accountId) ? "_no_account" : accountId),
							StringComparison.OrdinalIgnoreCase))
							return true;
				}
			}
			catch { /* access denied etc. */ }
		}
		// No hit.
		_ = accountId;
		await Task.CompletedTask;
		return false;
	}

	private DurationForcer? GetGenerationRequestForcer(CoreWebView2 core, out BrowserGenerationTarget? target)
	{
		lock (browserGenerationTargetGate)
			browserGenerationTargets.TryGetValue(core, out target);
		if (target == null) return _durationForcer;
		return new DurationForcer
		{
			TargetDuration = target.Duration,
			TargetRatio = target.Ratio
		};
	}

	private BrowserGenerationTarget? GetBrowserGenerationTarget(CoreWebView2 core)
	{
		lock (browserGenerationTargetGate)
			return browserGenerationTargets.TryGetValue(core, out var target) ? target : null;
	}

	private string? ResolveMessageTaskId(JsonElement message, CoreWebView2? sourceCore)
	{
		var attemptIdentity = ReadMessageString(message, "attemptIdentity");
		if (!string.IsNullOrWhiteSpace(attemptIdentity))
			return attemptIdentity;

		var taskId = ReadMessageString(message, "taskId");
		if (!string.IsNullOrWhiteSpace(taskId))
			return taskId;

		return sourceCore == null ? null : GetBrowserGenerationTarget(sourceCore)?.AttemptIdentity;
	}

	private static string? ReadMessageString(JsonElement message, params string[] names)
	{
		foreach (var name in names)
		{
			if (!message.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
				continue;

			var value = element.GetString();
			if (!string.IsNullOrWhiteSpace(value))
				return value;
		}

		return null;
	}

	private static string BuildTaskScopedMediaKey(string prefix, string key, string? taskId)
	{
		if (string.IsNullOrWhiteSpace(taskId))
			return prefix + key;

		var taskDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(taskId)))[..10].ToLowerInvariant();
		return prefix + taskDigest + "_" + key;
	}

	private static Task BindBrowserGenerationTargetMetadataAsync(CoreWebView2 core, BrowserGenerationTarget target)
	{
		var payload = JsonSerializer.Serialize(new
		{
			taskId = target.AttemptIdentity,
			attemptIdentity = target.AttemptIdentity
		});
		return core.ExecuteScriptAsync($@"window.__codexTaskBinding = {payload};");
	}

	private static Task ClearBrowserGenerationTargetMetadataAsync(CoreWebView2 core, string attemptIdentity)
	{
		var expected = JsonSerializer.Serialize(attemptIdentity);
		return core.ExecuteScriptAsync($@"
(function() {{
  if (!window.__codexTaskBinding) return;
  const current = window.__codexTaskBinding.attemptIdentity || window.__codexTaskBinding.taskId || '';
  if (current === {expected}) delete window.__codexTaskBinding;
}})();");
	}

	private sealed record BrowserGenerationTarget(string Duration, string Ratio, string AttemptIdentity);

	public async Task RefreshQuotaForAccountAsync(string accountId)
	{
		if (_quotaChecker == null) return;
		if (!TryGetSessionCoreWebView2(accountId, out var core)) return;
		await _quotaChecker.CheckSingleAccountAsync(accountId, core);
	}

	public bool? GetLoginStatusForAccount(string accountId) => _keepAliveManager?.GetLoginStatus(accountId);
	public void SetAccountLoginState(string accountId, AccountLoginState state)
	{
		var account = accounts.FirstOrDefault(a => a.Id == accountId);
		if (account == null) return;
		account.LoginState = LoginStatePolicy.ResolveDetectedState(account.LoginState, state switch
		{
			AccountLoginState.LoggedIn => true,
			AccountLoginState.LoggedOut => false,
			_ => null
		});
		SaveSettings();
		RefreshAccountCards();
	}

	public async Task<bool?> CheckLoginStatusForAccountAsync(string accountId)
	{
		if (_keepAliveManager == null) return null;
		if (!sessions.TryGetValue(accountId, out var session))
			return null;
		var account = accounts.FirstOrDefault(a => a.Id == accountId);
		if (account == null) return null;
		return await CheckLoginStatusForAccountAsync(account,
			TryGetSessionCoreWebView2(session, out var core) ? core : null);
	}

	public async Task<bool?> CheckLoginStatusForAccountAsync(AccountInfo account, CoreWebView2? core)
	{
		if (_keepAliveManager == null) return null;
		// [Cluster B] 熔断透传：记录阻断原因，本次登录检查不触发自动重登（下游 CheckSingleAccountLoginAsync 仍会尊重该标志）
		if (account.IsAutoLoginBlocked)
		{
			App.LogMessage("KeepAlive.CircuitBreaker",
				$"[{account.Name}] 处于熔断阻断状态（{account.AutoLoginBlockedReason}），本次登录检查不触发自动重登");
		}
		if (account.Type == AccountType.Dola && core != null && AccountNavigationPolicy.IsBlockedDolaRegionUrl(core.Source))
		{
			account.LoginState = AccountLoginState.LoggedOut;
			SaveSettings();
			RefreshAccountCards();
			App.LogMessage("LoginStatus", $"{account.Name}: DOLA 区域受限页，判定为不可用");
			return false;
		}
		var online = await _keepAliveManager.CheckSingleAccountLoginAsync(account.Id, core);
		// Fresh evidence wins over a stale cached green state.
		var status = online ?? _keepAliveManager.GetLoginStatus(account.Id);
		if (account != null)
		{
			if (status.HasValue)
			{
				account.LoginState = LoginStatePolicy.ResolveDetectedState(account.LoginState, status);
				if (status.Value)
					await TrySyncAccountDisplayNameAsync(account, core);
			}
			else
			{
				account.LoginState = account.Type == AccountType.Dola
					? AccountLoginState.Unknown
					: LoginStatePolicy.ResolveDetectedState(account.LoginState, null);
				App.LogMessage("LoginStatus", $"{account.Name}: 页面状态未能可靠判断，当前状态 {account.LoginState}");
			}
			SaveSettings();
			RefreshAccountCards();
		}
		return status;
	}

	private async Task TrySyncAccountDisplayNameAsync(AccountInfo account, CoreWebView2? core)
	{
		if (core == null || !ShouldAutoRenameAccount(account)) return;
		try
		{
			var script = @"
(function(){
    var preferPhone = __PREFER_PHONE__;
    function clean(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
    function findEmail(s) {
        var m = clean(s).match(/[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}/i);
        return m ? m[0] : '';
    }
    function findPhone(s) {
        var m = clean(s).match(/(^|[^\d])(1\d{10})(?!\d)/);
        return m ? m[2] : '';
    }
    function findIdentity(s) {
        return preferPhone ? findPhone(s) : findEmail(s);
    }
    var nodes = Array.from(document.querySelectorAll('input,textarea,button,a,[role=""button""],[aria-label],[title],[data-email],[data-testid],div,span'));
    for (var i = 0; i < nodes.length; i++) {
        var el = nodes[i];
        var values = [
            el.value, el.innerText, el.textContent,
            el.getAttribute && el.getAttribute('aria-label'),
            el.getAttribute && el.getAttribute('title'),
            el.getAttribute && el.getAttribute('data-email'),
            el.getAttribute && el.getAttribute('data-testid')
        ];
        for (var j = 0; j < values.length; j++) {
            var identity = findIdentity(values[j]);
            if (identity) return identity;
        }
    }
    var bodyIdentity = findIdentity(document.body && (document.body.innerText || document.body.textContent));
    if (bodyIdentity) return bodyIdentity;
    return '';
})()".Replace("__PREFER_PHONE__", account.Type == AccountType.Doubao ? "true" : "false");
			var result = await core.ExecuteScriptAsync(script);
			var identity = JsonSerializer.Deserialize<string>(result) ?? "";
			identity = NormalizeAccountIdentity(account.Type, identity);
			if (string.IsNullOrWhiteSpace(identity))
				identity = TryFindAccountIdentifierInLocalProfile(account);
			if (string.IsNullOrWhiteSpace(identity)) return;

			var newName = FormatAccountName(account.Type, identity);
			if (account.Name == newName) return;
			App.LogMessage("AccountNameSync", $"{account.Name} -> {newName}");
			account.Name = newName;
			SaveSettings();
			RefreshAccountCards();
		}
		catch (Exception ex)
		{
			App.LogException("TrySyncAccountDisplayName", ex);
		}
	}

	private static bool ShouldAutoRenameAccount(AccountInfo account)
	{
		var name = account.Name ?? "";
		if (account.Type == AccountType.Dola)
		{
			var email = ExtractEmailIdentity(name);
			return string.IsNullOrWhiteSpace(email) ||
				!string.Equals(name, FormatAccountName(account.Type, email), StringComparison.OrdinalIgnoreCase);
		}
		var phone = ExtractPhoneIdentity(name);
		return string.IsNullOrWhiteSpace(phone) ||
			!string.Equals(name, FormatAccountName(account.Type, phone), StringComparison.OrdinalIgnoreCase);
	}

	private static string NormalizeAccountIdentity(AccountType type, string value)
	{
		return AccountIdentityHelper.ExtractIdentifier(type, value);
	}

	private static string ExtractEmailIdentity(string value) => AccountIdentityHelper.ExtractIdentifier(AccountType.Dola, value);

	private static string ExtractPhoneIdentity(string value) => AccountIdentityHelper.ExtractIdentifier(AccountType.Doubao, value);

	private static string TryFindAccountIdentifierInLocalProfile(AccountInfo account)
	{
		if (string.IsNullOrWhiteSpace(account.DataFolder) || !Directory.Exists(account.DataFolder))
			return "";

		var candidateFiles = new[]
		{
			Path.Combine(account.DataFolder, "EBWebView", "Default", "Web Data"),
			Path.Combine(account.DataFolder, "EBWebView", "Default", "Preferences"),
			Path.Combine(account.DataFolder, "EBWebView", "Local State")
		};

		foreach (var file in candidateFiles.Where(File.Exists))
		{
			try
			{
				using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				if (stream.Length > 32 * 1024 * 1024) continue;
				var bytes = new byte[stream.Length];
				var read = stream.Read(bytes, 0, bytes.Length);
				var text = Encoding.UTF8.GetString(bytes, 0, read);
				var identifier = NormalizeAccountIdentity(account.Type, text);
				if (!string.IsNullOrWhiteSpace(identifier)) return identifier;
			}
			catch (Exception ex)
			{
				App.LogException("TryFindAccountIdentifierInLocalProfile", ex);
			}
		}
		return "";
	}

	public QuotaInfo? GetQuotaForAccount(string accountId)
	{
		if (_quotaChecker == null) return null;
		return _quotaChecker.AllQuotas.TryGetValue(accountId, out var q) ? q : null;
	}

	public string GetQuotaReport() => _quotaChecker?.GenerateReport() ?? "额度检测未初始化";
	public string GetMemoryReport() => _memoryManager?.GetMemoryReport() ?? "内存管理未初始化";

	private string BuildReadinessReport()
	{
		var scheduler = GetTaskScheduler();
		var sb = new StringBuilder();
		sb.AppendLine($"生成前检查：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
		sb.AppendLine(new string('-', 40));
		AppendPlatformReadiness(sb, AccountType.Dola);
		sb.AppendLine();
		AppendPlatformReadiness(sb, AccountType.Doubao);
		sb.AppendLine();
		sb.AppendLine("代理");
		sb.AppendLine($"DOLA：{DescribeProxy(AccountType.Dola)}");
		sb.AppendLine($"豆包：{DescribeProxy(AccountType.Doubao)}");
		sb.AppendLine();
		sb.AppendLine("后台服务");
		sb.AppendLine($"保活：{(IsKeepAliveActive() ? "已启动" : "未启动")}");
		sb.AppendLine($"内存管理：{(IsMemoryManagerActive() ? "已启动" : "未启动")}");
		sb.AppendLine(ApiServer.FormatServiceStatus(CanUseApiServer(), _apiServer?.IsRunning == true, _apiServer?.Port));
		sb.AppendLine(scheduler.GetQueueSummary());
		sb.AppendLine();
		sb.AppendLine("任务目录");
		AppendDirectoryStatus(sb, "Inbox", scheduler.InboxDirectory);
		AppendDirectoryStatus(sb, "Outbox", scheduler.OutboxDirectory);
		AppendDirectoryStatus(sb, "Archive", scheduler.ArchiveDirectory);
		AppendDirectoryStatus(sb, "Output", scheduler.OutputDirectory);
		sb.AppendLine();
		sb.AppendLine("结论");
		sb.AppendLine(BuildReadinessConclusion(AccountType.Dola));
		sb.AppendLine(BuildReadinessConclusion(AccountType.Doubao));
		sb.AppendLine("真实生成仍需先完成手动登录，并在消耗额度前做一次小样本端到端验证。");
		return sb.ToString();
	}

	private void AppendPlatformReadiness(StringBuilder sb, AccountType type)
	{
		var list = accounts.Where(a => a.Type == type).ToList();
		var loggedIn = list.Count(a => a.HasFreshLoginEvidence);
		var cachedOnly = list.Count(a => a.LoginState == AccountLoginState.LoggedIn && !a.HasFreshLoginEvidence);
		var loggedOut = list.Count(a => a.LoginState == AccountLoginState.LoggedOut);
		var unknown = list.Count(a => a.LoginState == AccountLoginState.Unknown);
		var quotaPositive = list.Count(a => a.HasFreshLoginEvidence && a.PlatformRemainingQuota > 0);
		var quotaUnknown = list.Count(a => a.HasFreshLoginEvidence && a.PlatformRemainingQuota < 0);
		sb.AppendLine($"{PlatformName(type)}账号");
		sb.AppendLine($"总数：{list.Count} | 实时已验证：{loggedIn} | 缓存待复核：{cachedOnly} | 未登录：{loggedOut} | 未确认：{unknown}");
		sb.AppendLine($"明确有额度：{quotaPositive} | 已登录但额度未检测：{quotaUnknown}");
	}

	private string BuildReadinessConclusion(AccountType type)
	{
		var list = accounts.Where(a => a.Type == type).ToList();
		if (list.Count == 0) return $"{PlatformName(type)}：没有账号，不能生成。";
		if (!list.Any(a => a.HasFreshLoginEvidence))
			return $"{PlatformName(type)}：没有15分钟内验证过的登录会话，需要先完成自动复核。";
		if (list.Any(a => a.HasFreshLoginEvidence && a.PlatformRemainingQuota > 0))
			return $"{PlatformName(type)}：有实时验证且明确有额度的账号，可以进入小样本试跑。";
		return $"{PlatformName(type)}：已有实时验证会话，但额度未确认或为 0；先检测额度或做一次小样本验证。";
	}

	private string DescribeProxy(AccountType type)
	{
		return ProxyPolicy.Describe(type, appSettings.DolaProxyServer);
	}

	private static void AppendDirectoryStatus(StringBuilder sb, string name, string path)
	{
		sb.AppendLine($"{name}：{path} | {(Directory.Exists(path) ? "存在" : "缺失")}");
	}

	private static string PlatformName(AccountType type) => type == AccountType.Dola ? "DOLA" : "豆包";

	private static string WriteReadinessReport(string report)
	{
		var dir = Path.Combine(App.AppDataDirectory, "readiness");
		Directory.CreateDirectory(dir);
		var path = Path.Combine(dir, $"readiness_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
		File.WriteAllText(path, report, Encoding.UTF8);
		return path;
	}

public async Task AddAccountAsync(string name, AccountType type = AccountType.Doubao, string encryptedPassword = "", string verificationUrl = "", string recoveryEmail = "")
{
	if (!EnsureCanAddAccounts()) return;

	var defaultUrl = GetDefaultHomeUrl(type);
	var acct = new AccountInfo { Name = name, Type = type, LastUrl = defaultUrl, EncryptedPassword = encryptedPassword, VerificationUrl = verificationUrl, RecoveryEmail = recoveryEmail };
		acct.DataFolder = GetAccountDataFolder(acct);
		Directory.CreateDirectory(acct.DataFolder);
		accounts.Add(acct);
		appSettings.Accounts.Add(acct);
		accountFilter = type;
		RefreshAccountList(acct);
		SaveSettings();
		await SwitchAccountAsync(acct);
	}

	public Task<int> RecycleIdleBrowserSessionsAsync()
	{
		int recycled = 0;
		foreach (var kv in sessions.ToList())
		{
			if (kv.Value.Browser == currentBrowser) continue;
			try
			{
				var acct = accounts.FirstOrDefault(a => a.Id == kv.Key);
				if (acct == null) continue;
				if (appSettings.PreserveDolaSessions && !RuntimeSessionSafety.CanAutomaticallyRecycle(acct)) continue;

				DisposeSession(kv.Value);
				sessions.Remove(kv.Key);
				recycled++;
			}
			catch (Exception ex) { App.LogException("Recycle", ex); }
		}
		return Task.FromResult(recycled);
	}

	// ====== UI事件处理：新按钮 ======

	private async void DolaBatchAutoLoginButton_Click(object sender, RoutedEventArgs e)
	{
		if (sender is not Button sourceButton || !sourceButton.IsEnabled) return;
		var dialog = new Window
		{
			Title = "DOLA 一键导入并登录",
			Width = 560,
			Height = 500,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Owner = this,
			ResizeMode = ResizeMode.CanResize
		};

		var panel = new Grid { Margin = new Thickness(16) };
		panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
		panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

	var hint = new TextBlock
	{
	Text = "每行一个 DOLA 账号：邮箱----密码----辅助邮箱。账号材料会加密保存；Google 登录严格逐个执行。",
	Foreground = BrushFrom("#4B5563"),
	TextWrapping = TextWrapping.Wrap,
	Margin = new Thickness(0, 0, 0, 10)
	};
		Grid.SetRow(hint, 0);
		panel.Children.Add(hint);

		var input = new TextBox
		{
			AcceptsReturn = true,
			AcceptsTab = true,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			TextWrapping = TextWrapping.NoWrap,
	FontFamily = new FontFamily("Consolas"),
	FontSize = 13,
	Text = ""
		};
		Grid.SetRow(input, 2);
		panel.Children.Add(input);

		var sourceRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
		sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		var loadFileButton = new Button { Content = "从工厂文件加载", Width = 128, Height = 30 };
		var sourceStatus = new TextBlock
		{
			Text = "可粘贴，也可选择 TXT 账号文件",
			Foreground = BrushFrom("#6B7280"),
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(10, 0, 0, 0),
			TextTrimming = TextTrimming.CharacterEllipsis
		};
		Grid.SetColumn(sourceStatus, 1);
		sourceRow.Children.Add(loadFileButton);
		sourceRow.Children.Add(sourceStatus);
		Grid.SetRow(sourceRow, 1);
		panel.Children.Add(sourceRow);

		loadFileButton.Click += (_, _) =>
		{
			var factoryFile = FactoryRootResolver.ResolveFactoryConfigFile("dola_accounts.local.txt", appSettings.FactoryRootDirectory);
			var picker = new OpenFileDialog
			{
				Title = "选择 DOLA 账号文件",
				Filter = "文本账号文件|*.txt|所有文件|*.*",
				InitialDirectory = File.Exists(factoryFile) ? Path.GetDirectoryName(factoryFile) : null,
				FileName = File.Exists(factoryFile) ? Path.GetFileName(factoryFile) : ""
			};
			if (picker.ShowDialog(dialog) != true) return;
			input.Text = File.ReadAllText(picker.FileName, Encoding.UTF8);
			var count = AccountCredentialParser.Parse(input.Text).Count;
			sourceStatus.Text = $"已加载 {Path.GetFileName(picker.FileName)}，识别 {count} 个账号";
		};

		var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
		var cancelButton = new Button { Content = "取消", Width = 84, Height = 32, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
		var importButton = new Button { Content = "一键导入并登录", Width = 132, Height = 32, IsDefault = true };
		buttons.Children.Add(cancelButton);
		buttons.Children.Add(importButton);
		Grid.SetRow(buttons, 3);
		panel.Children.Add(buttons);

		importButton.Click += (_, _) => { dialog.DialogResult = true; dialog.Close(); };
		dialog.Content = panel;
		if (dialog.ShowDialog() != true) return;

		var entries = ParsePastedAccountLines(input.Text)
			.Where(entry => entry.type == AccountType.Dola && !string.IsNullOrWhiteSpace(entry.password))
			.ToList();
		if (entries.Count == 0)
		{
			MessageBox.Show(this, "没有识别到含密码的 DOLA 账号。请使用 邮箱----密码----辅助邮箱 格式。", "无法开始", MessageBoxButton.OK, MessageBoxImage.Warning);
			return;
		}

		var result = ImportAccountsFromPastedText(input.Text);
		StatusTextBlock.Text = $"已导入 {result.Created}、更新 {result.Updated} 个账号，准备逐个登录";
		sourceButton.IsEnabled = false;
		sourceButton.Content = $"正在登录 0/{entries.Count}";
		MainLayoutGrid.IsHitTestVisible = false;
		try
		{
			var login = await BatchLoginImportedAccountsAsync(
				entries,
				showSummaryDialog: false,
				progress: (completed, total) => sourceButton.Content = $"正在登录 {completed}/{total}");

			// BatchLoginImportedAccountsAsync only increments LoginSucceeded after a
			// fresh-profile strict DOLA session check. Re-running RefreshSessionAsync
			// here repeats the same browser work for every imported account and can
			// nearly double a large one-click import. Reuse the strict result and
			// repaint the cards immediately so the front end matches persisted state.
			var confirmedOnline = login.LoginSucceeded;
			RefreshAccountCards();

			StatusTextBlock.Text = $"导入登录完成：会话确认 {confirmedOnline}/{login.Total}";
			MessageBox.Show(this,
				$"导入并登录完成。\n\n表单登录成功：{login.LoginSucceeded}\n会话确认在线：{confirmedOnline}\n需要人工处理：{login.Total - confirmedOnline}\n总计：{login.Total}",
				"DOLA 一键导入结果",
				MessageBoxButton.OK,
				confirmedOnline == login.Total ? MessageBoxImage.Information : MessageBoxImage.Warning);
		}
		finally
		{
			MainLayoutGrid.IsHitTestVisible = true;
			sourceButton.Content = "DOLA一键导入并登录";
			sourceButton.IsEnabled = true;
		}
	}

	internal AccountImportBatchResult ImportAccountsFromPastedText(string text)
	{
		var entries = ParsePastedAccountLines(text);
		int created = 0;
		int updated = 0;
		int skipped = 0;
		int withPassword = 0;
		int withVerificationUrl = 0;
		int withRecoveryEmail = 0;
		AccountInfo? firstCreated = null;
		var accountIds = new List<string>();

		foreach (var entry in entries)
		{
			var existing = FindExistingAccount(entry.type, entry.identifier);
			if (existing != null)
			{
				accountIds.Add(existing.Id);
				var changed = false;
				if (!string.IsNullOrWhiteSpace(entry.password))
				{
					existing.EncryptedPassword = EncryptPassword(entry.password);
					withPassword++;
					changed = true;
				}
				if (!string.IsNullOrWhiteSpace(entry.verificationUrl))
				{
					existing.VerificationUrl = entry.verificationUrl;
					withVerificationUrl++;
					changed = true;
				}
				if (!string.IsNullOrWhiteSpace(entry.recoveryEmail))
				{
					existing.RecoveryEmail = entry.recoveryEmail;
					withRecoveryEmail++;
					changed = true;
				}
				if (changed) updated++;
				else skipped++;
				continue;
			}

			var account = new AccountInfo
			{
				Id = StableAccountId(entry.type, entry.identifier),
				ProfileKey = StableAccountId(entry.type, entry.identifier),
				Name = FormatAccountName(entry.type, entry.identifier),
				Type = entry.type,
				LastUrl = GetDefaultHomeUrl(entry.type)
			};
			account.DataFolder = GetAccountDataFolder(account);
			Directory.CreateDirectory(account.DataFolder);

			// 如果有密码，加密保存
			if (!string.IsNullOrWhiteSpace(entry.password))
			{
				account.EncryptedPassword = EncryptPassword(entry.password);
				withPassword++;
			}

			// 如果有验证码链接，保存
			if (!string.IsNullOrWhiteSpace(entry.verificationUrl))
			{
				account.VerificationUrl = entry.verificationUrl;
				withVerificationUrl++;
			}

			if (!string.IsNullOrWhiteSpace(entry.recoveryEmail))
			{
				account.RecoveryEmail = entry.recoveryEmail;
				withRecoveryEmail++;
			}

			accounts.Add(account);
			appSettings.Accounts.Add(account);
			accountIds.Add(account.Id);
			firstCreated ??= account;
			created++;
		}

		if (created > 0 || updated > 0)
		{
			var focusAccount = firstCreated ?? entries.Select(e => FindExistingAccount(e.type, e.identifier)).FirstOrDefault(a => a != null);
			if (focusAccount != null) accountFilter = focusAccount.Type;
			RefreshAccountList(focusAccount);
			SaveSettings();

			var summary = $"✅ 成功导入 {created} 个账号，更新 {updated} 个已有账号";
			var details = new List<string>();
			if (withPassword > 0) details.Add($"{withPassword} 个含密码");
			if (withVerificationUrl > 0) details.Add($"{withVerificationUrl} 个含验证码链接");
			if (withRecoveryEmail > 0) details.Add($"{withRecoveryEmail} 个含辅助邮箱");
			
			if (details.Count > 0)
				summary += $"（{string.Join("、", details)}）";

			App.LogMessage("AccountImport", $"{summary}；跳过重复/无效：{skipped}");
		}

		skipped += entries.Count == 0 ? 1 : 0;
		return new AccountImportBatchResult
		{
			Parsed = entries.Count,
			Created = created,
			Updated = updated,
			Skipped = skipped,
			AccountIds = accountIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
		};
	}

	private static List<(AccountType type, string identifier, string password, string verificationUrl, string recoveryEmail)> ParsePastedAccountLines(string text)
	{
		return AccountCredentialParser.Parse(text)
			.Select(record => (record.Type, record.Identifier, record.Password, record.VerificationUrl, record.RecoveryEmail))
			.ToList();
	}

	private bool AccountExists(AccountType type, string identifier)
		=> FindExistingAccount(type, identifier) != null;

	private AccountInfo? FindExistingAccount(AccountType type, string identifier)
	{
		var stableId = StableAccountId(type, identifier);
		return accounts.FirstOrDefault(a =>
			a.Type == type &&
			(a.Id.Equals(stableId, StringComparison.OrdinalIgnoreCase) ||
			 a.Name.Contains(identifier, StringComparison.OrdinalIgnoreCase)));
	}

	private static string StableAccountId(AccountType type, string identifier)
	{
		var normalized = Regex.Replace(identifier.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
		return (type == AccountType.Dola ? "dola-" : "doubao-") + normalized;
	}

	private static string FormatAccountName(AccountType type, string identifier) =>
		AccountIdentityHelper.FormatName(type, identifier);

	/// <summary>导入账号按钮</summary>
	private void ImportAccountButton_Click(object? sender, RoutedEventArgs? e)
	{
		if (_accountImporter != null)
		{
			var count = _accountImporter.ImportFromFile();
			if (count > 0)
			{
				var result = MessageBox.Show(this,
					$"✅ 成功导入 {count} 个账号\n\n是否立即创建为可用账号？",
					"导入完成", MessageBoxButton.YesNo, MessageBoxImage.Question);
				if (result == MessageBoxResult.Yes)
					_ = _accountImporter.CreateAccountsFromImportAsync();
			}
			else
			{
				MessageBox.Show(this, "未导入任何账号，请检查文件格式", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
			}
		}
	}

	private void StartStatusBarTimer()
	{
		if (_statusBarTimer != null)
		{
			_statusBarTimer.Stop();
			_statusBarTimer.Tick -= StatusBarTimer_Tick;
		}
		_statusBarTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
		_statusBarTimer.Tick += StatusBarTimer_Tick;
		_statusBarTimer.Start();
		UpdateRuntimeStatusBar();
	}

	private void StatusBarTimer_Tick(object? sender, EventArgs e)
	{
		UpdateRuntimeStatusBar();
		RefreshQuotaCountdownDisplays();
	}

	public void UpdateRuntimeStatusBar()
	{
		var workerSnapshot = _taskScheduler?.GetWorkerRuntimeSnapshot(
			IsLoginOperationActive,
			LoginOperationQueueLength);

		if (MediaCountTextBlock != null)
			MediaCountTextBlock.Text = mediaItems.Count.ToString();

		if (MemoryTextBlock != null)
			MemoryTextBlock.Text = $"{MemoryManager.GetCurrentProcessMemoryMB()} MB";

		if (WorkerStatusTextBlock != null)
		{
			var running = workerSnapshot?.RunningCount ?? 0;
			var capacity = workerSnapshot?.EffectiveCapacity ?? 0;
			WorkerStatusTextBlock.Text = $"{running}/{capacity}";
			WorkerStatusTextBlock.Foreground = BrushFrom(running > 0 ? "#22C55E" : "#E5E7EB");
		}

		if (workerSnapshot != null)
			RenderSidebarWorkerSnapshot(workerSnapshot);

		if (LoginLaneStatusTextBlock != null)
		{
			var queued = LoginOperationQueueLength;
			LoginLaneStatusTextBlock.Text = IsLoginOperationActive
				? queued > 0 ? $"维护中 +{queued}" : "维护中"
				: queued > 0 ? $"等待 {queued}" : "空闲";
			LoginLaneStatusTextBlock.Foreground = BrushFrom(IsLoginOperationActive ? "#FBBF24" : "#E5E7EB");
		}

		if (KeepAliveStatusTextBlock != null)
		{
			if (_keepAliveManager?.IsRunning != true)
			{
				KeepAliveStatusTextBlock.Text = "未启动";
				KeepAliveStatusTextBlock.Foreground = BrushFrom("#FCA5A5");
			}
			else if (_keepAliveManager.LastKeepAliveTime is { } last)
			{
				KeepAliveStatusTextBlock.Text = $"{last:HH:mm} / {_keepAliveManager.LastKeepAliveAccountCount}个";
				KeepAliveStatusTextBlock.Foreground = BrushFrom("#22C55E");
			}
			else
			{
				KeepAliveStatusTextBlock.Text = "已启动";
				KeepAliveStatusTextBlock.Foreground = BrushFrom("#EAB308");
			}
		}

		UpdateWatermarkToggleUi();
	}

	private void AccountSidebarNavButton_Click(object sender, RoutedEventArgs e) => ShowSidebarPanel(showWorker: false);
	private void WorkerSidebarNavButton_Click(object sender, RoutedEventArgs e) => ShowSidebarPanel(showWorker: true);

	private void ShowSidebarPanel(bool showWorker)
	{
		_workerSidebarSelected = showWorker;
		if (AccountSidebarColumn.ActualWidth <= 50)
			ExpandAccountSidebar();

		AccountSidebarPanel.Visibility = showWorker ? Visibility.Collapsed : Visibility.Visible;
		WorkerSidebarPanel.Visibility = showWorker ? Visibility.Visible : Visibility.Collapsed;
		AccountSidebarNavButton.Background = BrushFrom(showWorker ? "#111827" : "#7C3AED");
		AccountSidebarNavButton.Foreground = BrushFrom(showWorker ? "#9CA3AF" : "#FFFFFF");
		WorkerSidebarNavButton.Background = BrushFrom(showWorker ? "#7C3AED" : "#111827");
		WorkerSidebarNavButton.Foreground = BrushFrom(showWorker ? "#FFFFFF" : "#9CA3AF");
		if (showWorker)
			UpdateRuntimeStatusBar();
	}

	private void CollapseSidebarButton_Click(object sender, RoutedEventArgs e)
	{
		if (AccountSidebarColumn.ActualWidth > 50)
		{
			_accountSidebarExpandedWidth = new GridLength(Math.Max(340, AccountSidebarColumn.ActualWidth));
			AccountSidebarPanel.Visibility = Visibility.Collapsed;
			WorkerSidebarPanel.Visibility = Visibility.Collapsed;
			AccountSidebarColumn.MinWidth = 48;
			AccountSidebarColumn.Width = new GridLength(48);
			AccountSidebarSplitterColumn.Width = new GridLength(0);
			AccountSidebarSplitter.Visibility = Visibility.Collapsed;
			CollapseSidebarButton.Content = "›";
			CollapseSidebarButton.ToolTip = "展开左栏";
			return;
		}

		ExpandAccountSidebar();
	}

	private void ExpandAccountSidebar()
	{
		AccountSidebarColumn.MinWidth = 340;
		AccountSidebarColumn.Width = _accountSidebarExpandedWidth;
		AccountSidebarSplitterColumn.Width = new GridLength(6);
		AccountSidebarSplitter.Visibility = Visibility.Visible;
		CollapseSidebarButton.Content = "‹";
		CollapseSidebarButton.ToolTip = "收起左栏";
		AccountSidebarPanel.Visibility = _workerSidebarSelected ? Visibility.Collapsed : Visibility.Visible;
		WorkerSidebarPanel.Visibility = _workerSidebarSelected ? Visibility.Visible : Visibility.Collapsed;
	}

	private void RenderSidebarWorkerSnapshot(WorkerRuntimeSnapshot snapshot)
	{
		if (WorkerSidebarPanel.Visibility != Visibility.Visible) return;

		SidebarWorkerSummaryTextBlock.Text = $"{snapshot.RunningCount} / {snapshot.EffectiveCapacity}";
		SidebarPendingTextBlock.Text = snapshot.AwaitingReconciliationCount > 0
			? $"{snapshot.PendingCount} + {snapshot.AwaitingReconciliationCount}对账"
			: snapshot.PendingCount.ToString();
		SidebarWorkerModeTextBlock.Text = snapshot.EffectiveCapacity < snapshot.ConfiguredCapacity
			? $"保护模式 · 设置 {snapshot.ConfiguredCapacity} · 生效 {snapshot.EffectiveCapacity} · 账号 {snapshot.EligibleAccountCount}"
			: $"正常模式 · 设置 {snapshot.ConfiguredCapacity} · 生效 {snapshot.EffectiveCapacity} · 账号 {snapshot.EligibleAccountCount}";
		SidebarLoginDetailTextBlock.Text = snapshot.LoginLane.Active
			? snapshot.LoginLane.QueueLength > 0 ? $"维护中 · 等待 {snapshot.LoginLane.QueueLength}" : "维护中"
			: snapshot.LoginLane.QueueLength > 0 ? $"等待 {snapshot.LoginLane.QueueLength}" : "空闲";
		SidebarLoginIndicator.Fill = BrushFrom(snapshot.LoginLane.Active ? "#F59E0B" : "#22C55E");

		SidebarWorkerRowsPanel.Children.Clear();
		foreach (var slot in snapshot.VideoSlots)
		{
			if (slot.State == "disabled") continue;
			var isRunning = slot.State == "running";
			var row = new Border
			{
				Background = BrushFrom(isRunning ? "#ECFDF5" : "#FFFFFF"),
				BorderBrush = BrushFrom(isRunning ? "#A7F3D0" : "#D1D5DB"),
				BorderThickness = new Thickness(1),
				CornerRadius = new CornerRadius(6),
				Padding = new Thickness(10, 9, 10, 9),
				Margin = new Thickness(0, 0, 0, 7),
				MinHeight = 58
			};
			var grid = new Grid();
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			var index = new TextBlock
			{
				Text = slot.Slot.ToString(),
				FontSize = 13,
				FontWeight = FontWeights.SemiBold,
				Foreground = BrushFrom(isRunning ? "#047857" : "#6B7280"),
				VerticalAlignment = VerticalAlignment.Center
			};
			grid.Children.Add(index);
			var detail = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
			var stateText = isRunning
				? string.Join(" · ", new[] { slot.Episode, slot.ShotId }.Where(value => !string.IsNullOrWhiteSpace(value)))
				: "空闲";
			detail.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(stateText) ? slot.TaskId : stateText, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = BrushFrom("#111827"), TextTrimming = TextTrimming.CharacterEllipsis });
			if (isRunning)
			{
				var accountName = accounts.FirstOrDefault(account => account.Id == slot.AccountId)?.Name ?? slot.AccountId;
				detail.Children.Add(new TextBlock { Text = accountName, FontSize = 9, Foreground = BrushFrom("#6B7280"), Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
			}
			Grid.SetColumn(detail, 1);
			grid.Children.Add(detail);
			row.Child = grid;
			SidebarWorkerRowsPanel.Children.Add(row);
		}
	}

	private void UpdateWatermarkToggleUi()
	{
		if (WatermarkRemovalToggle == null) return;
		_syncingWatermarkToggle = true;
		try
		{
			var available = CanRemoveWatermark();
			var enabled = IsWatermarkRemovalEnabled();
			WatermarkRemovalToggle.IsEnabled = available;
			WatermarkRemovalToggle.IsChecked = available && enabled;
			WatermarkRemovalToggle.Content = !available ? "去水印 不可用" : enabled ? "去水印 开" : "去水印 关";
			WatermarkRemovalToggle.ToolTip = !available
				? "当前环境未启用下载去水印"
				: enabled ? "下载视频时自动执行去水印处理" : "下载视频时保留原始文件";
		}
		finally
		{
			_syncingWatermarkToggle = false;
		}
	}

	private void WatermarkRemovalToggle_Checked(object sender, RoutedEventArgs e)
	{
		if (_syncingWatermarkToggle) return;
		SetWatermarkRemovalEnabled(true);
	}

	private void WatermarkRemovalToggle_Unchecked(object sender, RoutedEventArgs e)
	{
		if (_syncingWatermarkToggle) return;
		SetWatermarkRemovalEnabled(false);
	}

	private void MediaDownloadButton_Click(object sender, RoutedEventArgs e)
	{
		ShowMediaDownloadPanel();
	}

	private void MediaMoreButton_Click(object sender, RoutedEventArgs e)
	{
		ShowMediaDownloadPanel();
	}

	public void RefreshMediaDownloadPanelIfVisible()
	{
		if (MediaListPanel.Visibility == Visibility.Visible)
			ShowMediaDownloadPanel(forceOpen: true);
		UpdateRuntimeStatusBar();
	}

	public void QueueMediaThumbnailRefresh(MediaItem item)
	{
		if (item == null || string.IsNullOrWhiteSpace(item.LocalPath) || !File.Exists(item.LocalPath)) return;
		if (item.Type != "视频")
		{
			item.Thumbnail = item.LocalPath;
			RefreshMediaDownloadPanelIfVisible();
			return;
		}
		if (!string.IsNullOrWhiteSpace(item.Thumbnail) && File.Exists(item.Thumbnail)) return;

		var localPath = item.LocalPath;
		_ = Task.Run(() =>
		{
			var thumbnail = MaterialThumbnailService.EnsureThumbnail(localPath);
			if (string.IsNullOrWhiteSpace(thumbnail)) return;
			Dispatcher.Invoke(() =>
			{
				if (!string.Equals(item.LocalPath, localPath, StringComparison.OrdinalIgnoreCase)) return;
				item.Thumbnail = thumbnail;
				RefreshMediaDownloadPanelIfVisible();
			});
		});
	}

	private void ShowMediaDownloadPanel(bool forceOpen = false)
	{
		if (!forceOpen && MediaListPanel.Visibility == Visibility.Visible)
		{
			MediaListPanel.Visibility = Visibility.Collapsed;
			UpdateMediaSidePanelChrome();
			return;
		}

		MediaPreviewPanel.Visibility = Visibility.Collapsed;
		_previewMediaItem = null;
		var ordered = mediaItems.OrderByDescending(m => m.AddedTime).Take(50).ToList();
		var root = new Border
		{
			HorizontalAlignment = HorizontalAlignment.Stretch,
			Background = Brushes.White,
			Padding = new Thickness(12)
		};

		var layout = new Grid();
		layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
		layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		root.Child = layout;

		var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
		var title = new TextBlock
		{
			Text = $"媒体 ({mediaItems.Count})",
			FontSize = 14,
			FontWeight = FontWeights.SemiBold,
			Foreground = BrushFrom("#111827"),
			VerticalAlignment = VerticalAlignment.Center
		};
		DockPanel.SetDock(title, Dock.Left);
		header.Children.Add(title);
		var close = new Button
		{
			Content = "×",
			Width = 24,
			Height = 24,
			Background = Brushes.Transparent,
			BorderThickness = new Thickness(0),
			Foreground = BrushFrom("#6B7280"),
			FontSize = 16,
			Padding = new Thickness(0),
			Cursor = Cursors.Hand
		};
		close.Click += (_, _) =>
		{
			MediaListPanel.Visibility = Visibility.Collapsed;
			UpdateMediaSidePanelChrome();
		};
		DockPanel.SetDock(close, Dock.Right);
		header.Children.Add(close);
		Grid.SetRow(header, 0);
		layout.Children.Add(header);

		var list = new StackPanel();
		if (ordered.Count == 0)
		{
			list.Children.Add(new TextBlock
			{
				Text = "暂无捕获媒体",
				Foreground = BrushFrom("#6B7280"),
				FontSize = 13,
				HorizontalAlignment = HorizontalAlignment.Center,
				Margin = new Thickness(0, 24, 0, 24)
			});
		}
		else
		{
			foreach (var item in ordered)
			{
				var url = item.Url;
				var type = item.Type;
				var row = new Border
				{
					Background = BrushFrom("#F9FAFB"),
					BorderBrush = BrushFrom("#E5E7EB"),
					BorderThickness = new Thickness(1),
					CornerRadius = new CornerRadius(8),
					Padding = new Thickness(10, 8, 10, 8),
					Margin = new Thickness(0, 0, 0, 8)
				};
				var rowGrid = new Grid();
				rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
				rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
				rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
				row.Child = rowGrid;

				var previewFrame = new Border
				{
					Width = 58,
					Height = 78,
					Background = BrushFrom("#111827"),
					CornerRadius = new CornerRadius(6),
					Margin = new Thickness(0, 0, 10, 0),
					ClipToBounds = true
				};
				if (TryCreateMediaThumbnailImage(item.Thumbnail, out var thumbnailImage))
				{
					previewFrame.Child = thumbnailImage;
				}
				else
				{
					previewFrame.Child = new TextBlock
					{
						Text = type,
						Foreground = Brushes.White,
						FontSize = 11,
						FontWeight = FontWeights.SemiBold,
						HorizontalAlignment = HorizontalAlignment.Center,
						VerticalAlignment = VerticalAlignment.Center
					};
				}
				Grid.SetColumn(previewFrame, 0);
				rowGrid.Children.Add(previewFrame);

				var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
				var statusText = item.Status switch
				{
					DownloadStatus.WatermarkRemoved => "已去水印",
					DownloadStatus.Completed => "已下载",
					DownloadStatus.Downloading => "下载中",
					DownloadStatus.RemovingWatermark => "去水印中",
					DownloadStatus.Failed => "失败",
					_ => "待下载"
				};
				var localName = !string.IsNullOrWhiteSpace(item.LocalPath) ? Path.GetFileName(item.LocalPath) : "";
				var sizeText = item.FileSize.HasValue && item.FileSize > 0 ? $" · {item.GetFormattedFileSize()}" : "";
				info.Children.Add(new TextBlock
				{
					Text = string.IsNullOrWhiteSpace(localName)
						? $"{item.AddedTime:HH:mm:ss} · {statusText}"
						: $"{item.AddedTime:HH:mm:ss} · {statusText} · {localName}{sizeText}",
					FontSize = 12,
					Foreground = BrushFrom("#374151")
				});
				var sourceText = string.Join(" · ", new[]
				{
					string.IsNullOrWhiteSpace(item.Platform) ? "" : item.Platform,
					ResolveAccountDisplayName(item.AccountId),
					!string.IsNullOrWhiteSpace(item.LocalPath) && File.Exists(item.LocalPath) ? "本地已保存" : ""
				}.Where(part => !string.IsNullOrWhiteSpace(part)));
				if (!string.IsNullOrWhiteSpace(sourceText))
				{
					info.Children.Add(new TextBlock
					{
						Text = sourceText,
						FontSize = 11,
						Foreground = BrushFrom("#6B7280"),
						TextTrimming = TextTrimming.CharacterEllipsis,
						ToolTip = sourceText
					});
				}
				if (item.Status == DownloadStatus.Failed && !string.IsNullOrWhiteSpace(item.ErrorMessage))
				{
					info.Children.Add(new TextBlock
					{
						Text = "失败原因：" + item.ErrorMessage,
						FontSize = 11,
						Foreground = BrushFrom("#B91C1C"),
						TextTrimming = TextTrimming.CharacterEllipsis,
						ToolTip = item.ErrorMessage
					});
				}
				info.Children.Add(new TextBlock
				{
					Text = url,
					FontSize = 11,
					Foreground = BrushFrom("#6B7280"),
					TextTrimming = TextTrimming.CharacterEllipsis,
					ToolTip = url
				});
				Grid.SetColumn(info, 1);
				rowGrid.Children.Add(info);

				var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
				if (MediaPreviewPolicy.CanPreview(item))
				{
					var preview = CreateMediaActionButton("预览", "#7C3AED", Brushes.White);
					preview.Click += async (_, _) =>
					{
						MediaListPanel.Visibility = Visibility.Collapsed;
						UpdateMediaSidePanelChrome();
						await ShowMediaPreviewAsync(item);
					};
					actions.Children.Add(preview);
				}
				var download = CreateMediaActionButton("下载", "#2563EB", Brushes.White);
				download.Margin = new Thickness(actions.Children.Count > 0 ? 6 : 0, 0, 0, 0);
				download.Click += (_, _) => (downloadHelper ??= new DownloadHelper(this)).DownloadMedia(item);
				actions.Children.Add(download);

				var copy = CreateMediaActionButton("复制", "#F3F4F6", BrushFrom("#374151"));
				copy.Margin = new Thickness(6, 0, 0, 0);
				copy.Click += (_, _) =>
				{
					Clipboard.SetText(url);
					StatusTextBlock.Text = "媒体链接已复制";
				};
				actions.Children.Add(copy);

				var open = CreateMediaActionButton("打开", "#F3F4F6", BrushFrom("#374151"));
				open.Margin = new Thickness(6, 0, 0, 0);
				open.IsEnabled = !string.IsNullOrWhiteSpace(item.LocalPath) && File.Exists(item.LocalPath);
				open.Click += (_, _) => OpenLocalMediaFile(item.LocalPath);
				actions.Children.Add(open);

				Grid.SetColumn(actions, 2);
				rowGrid.Children.Add(actions);
				list.Children.Add(row);
			}
		}

		var scroll = new ScrollViewer
		{
			Content = list,
			MaxHeight = 285,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto
		};
		Grid.SetRow(scroll, 1);
		layout.Children.Add(scroll);

		var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
		var hint = new TextBlock
		{
			Text = "捕获后可直接预览，下载是独立操作",
			FontSize = 11,
			Foreground = BrushFrom("#6B7280"),
			VerticalAlignment = VerticalAlignment.Center
		};
		DockPanel.SetDock(hint, Dock.Left);
		footer.Children.Add(hint);
		var clearButton = new Button
		{
			Content = "清空",
			Width = 54,
			Height = 26,
			Background = BrushFrom("#F3F4F6"),
			BorderBrush = BrushFrom("#D1D5DB"),
			BorderThickness = new Thickness(1),
			Foreground = BrushFrom("#374151"),
			FontSize = 12,
			Cursor = Cursors.Hand
		};
		clearButton.Click += (_, _) =>
		{
			var result = MessageBox.Show(this, $"确定清空当前捕获媒体列表吗？\n这只清空面板记录，不删除已下载文件。", "清空媒体列表", MessageBoxButton.YesNo, MessageBoxImage.Question);
			if (result != MessageBoxResult.Yes) return;
			mediaItems.Clear();
			_mediaIndexStore.Replace(Array.Empty<MediaItem>());
			UpdateRuntimeStatusBar();
			MediaListPanel.Visibility = Visibility.Collapsed;
			UpdateMediaSidePanelChrome();
			StatusTextBlock.Text = "媒体列表已清空";
		};
		DockPanel.SetDock(clearButton, Dock.Right);
		footer.Children.Add(clearButton);
		Grid.SetRow(footer, 2);
		layout.Children.Add(footer);

		MediaListContent.Content = root;
		MediaListPanel.Visibility = Visibility.Visible;
		UpdateMediaSidePanelChrome();
	}

	private string ResolveAccountDisplayName(string? accountId)
	{
		if (string.IsNullOrWhiteSpace(accountId)) return "";
		var account = accounts.FirstOrDefault(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
		return account?.Name ?? accountId;
	}

	private static bool TryCreateMediaThumbnailImage(string? thumbnail, out Image image)
	{
		image = new Image { Stretch = Stretch.UniformToFill };
		if (string.IsNullOrWhiteSpace(thumbnail)) return false;
		if (!Uri.TryCreate(thumbnail, UriKind.Absolute, out var uri)) return false;
		if (uri.Scheme.Equals("blob", StringComparison.OrdinalIgnoreCase)) return false;
		if (uri.IsFile && !File.Exists(uri.LocalPath)) return false;
		try
		{
			image.Source = new System.Windows.Media.Imaging.BitmapImage(uri);
			return true;
		}
		catch (Exception ex)
		{
			App.LogException("MediaThumbnail.Render", ex);
			return false;
		}
	}

	private void UpdateMediaSidePanelChrome()
	{
		var isVisible = MediaListPanel.Visibility == Visibility.Visible || MediaPreviewPanel.Visibility == Visibility.Visible;
		MediaSidePanelSplitter.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
		if (isVisible)
		{
			MediaSidePanelSplitterColumn.Width = new GridLength(6);
			MediaSidePanelColumn.MinWidth = 300;
			if (MediaSidePanelColumn.Width.Value <= 0)
				MediaSidePanelColumn.Width = _mediaSidePanelWidth.Value > 0 ? _mediaSidePanelWidth : new GridLength(380);
		}
		else
		{
			if (MediaSidePanelColumn.ActualWidth > 0)
				_mediaSidePanelWidth = new GridLength(Math.Clamp(MediaSidePanelColumn.ActualWidth, 300, 720));
			MediaSidePanelSplitterColumn.Width = new GridLength(0);
			MediaSidePanelColumn.MinWidth = 0;
			MediaSidePanelColumn.Width = new GridLength(0);
		}
	}

	private async Task ShowMediaPreviewAsync(MediaItem item)
	{
		if (!MediaPreviewPolicy.CanPreview(item))
		{
			StatusTextBlock.Text = "该媒体不是可在线播放的视频";
			return;
		}

		_previewMediaItem = item;
		var requestId = ++_mediaPreviewRequestId;
		MediaListPanel.Visibility = Visibility.Collapsed;
		MediaPreviewPanel.Visibility = Visibility.Visible;
		UpdateMediaSidePanelChrome();
		MediaPreviewTitleTextBlock.Text = $"{item.Platform ?? "DOLA"} · {item.AddedTime:HH:mm:ss}";
		MediaPreviewStatusTextBlock.Text = "正在准备临时预览，不会保存为下载文件...";
		PreviewDownloadButton.IsEnabled = true;
		PreviewCopyLinkButton.IsEnabled = true;

		try
		{
			await EnsureMediaPreviewWebViewInitializedAsync();
			if (requestId != _mediaPreviewRequestId || !ReferenceEquals(_previewMediaItem, item))
				return;
			if (!_mediaPreviewMessageHooked)
			{
				MediaPreviewWebView.CoreWebView2.WebMessageReceived += MediaPreviewWebView_WebMessageReceived;
				_mediaPreviewMessageHooked = true;
			}
			MediaPreviewWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
			MediaPreviewWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
			var previewUrl = await ResolveMediaPreviewUrlAsync(item);
			if (requestId != _mediaPreviewRequestId || !ReferenceEquals(_previewMediaItem, item))
				return;
			if (TryBuildLocalPreviewPage(previewUrl, out var pageUrl))
				MediaPreviewWebView.CoreWebView2.Navigate(pageUrl);
			else
				MediaPreviewWebView.NavigateToString(MediaPreviewPolicy.BuildHtml(previewUrl));
		}
		catch (Exception ex)
		{
			App.LogException("MediaPreview.Initialize", ex);
			if (requestId == _mediaPreviewRequestId && ReferenceEquals(_previewMediaItem, item))
				MediaPreviewStatusTextBlock.Text = "预览初始化失败，请使用下载按钮保存后查看。";
		}
	}

	private async Task EnsureMediaPreviewWebViewInitializedAsync()
	{
		if (MediaPreviewWebView.CoreWebView2 != null)
			return;

		var initializationTask = _mediaPreviewInitializationTask;
		if (initializationTask == null)
		{
			initializationTask = InitializeMediaPreviewWebViewCoreAsync();
			_mediaPreviewInitializationTask = initializationTask;
		}

		try
		{
			await initializationTask;
		}
		catch
		{
			if (ReferenceEquals(_mediaPreviewInitializationTask, initializationTask))
				_mediaPreviewInitializationTask = null;
			throw;
		}
	}

	private async Task InitializeMediaPreviewWebViewCoreAsync()
	{
		if (MediaPreviewWebView.CoreWebView2 != null)
			return;

		var previewEnvironment = _mediaPreviewEnvironment;
		if (previewEnvironment == null)
		{
			previewEnvironment = await CoreWebView2Environment.CreateAsync(
				null,
				WebView2RuntimePathPolicy.GetPreviewUserDataFolder(App.AppDataDirectory));
			_mediaPreviewEnvironment = previewEnvironment;
		}
		if (MediaPreviewWebView.CoreWebView2 != null)
			return;

		await MediaPreviewWebView.EnsureCoreWebView2Async(previewEnvironment);
	}

	private static bool TryBuildLocalPreviewPage(string previewUrl, out string pageUrl)
	{
		pageUrl = "";
		if (!Uri.TryCreate(previewUrl, UriKind.Absolute, out var uri) || !uri.IsFile)
			return false;

		var mediaPath = uri.LocalPath;
		if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
			return false;

		var directory = Path.GetDirectoryName(mediaPath);
		if (string.IsNullOrWhiteSpace(directory))
			return false;

		var pagePath = Path.Combine(directory, Path.GetFileNameWithoutExtension(mediaPath) + ".preview.html");
		var relativeMedia = Path.GetFileName(mediaPath);
		File.WriteAllText(pagePath, MediaPreviewPolicy.BuildHtml(relativeMedia), Encoding.UTF8);
		pageUrl = new Uri(pagePath).AbsoluteUri;
		return true;
	}

	private async void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
	{
		try
		{
			var sourceCore = sender as CoreWebView2;
			using var document = JsonDocument.Parse(e.WebMessageAsJson);
			var root = document.RootElement;
			var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : "";
			if (string.Equals(type, "dola-resource-captured", StringComparison.OrdinalIgnoreCase))
			{
				await RegisterCapturedDomResourceAsync(root, sourceCore);
				return;
			}
			if (!string.Equals(type, "dola-video-click", StringComparison.OrdinalIgnoreCase)) return;

			var item = ResolveClickedVideoPreviewItem(root, sourceCore);
			if (item == null)
			{
				StatusTextBlock.Text = "已点击视频，但还没有捕获到可预览的视频链接";
				return;
			}

			StatusTextBlock.Text = "已接管网页视频预览，正在准备可显示画面的临时预览...";
			await ShowMediaPreviewAsync(item);
		}
		catch (Exception ex)
		{
			App.LogException("MainWebMessage", ex);
		}
	}

	private async Task RegisterCapturedDomResourceAsync(JsonElement message, CoreWebView2? sourceCore)
	{
		var mediaType = message.TryGetProperty("mediaType", out var mediaTypeElement) ? mediaTypeElement.GetString() : "";
		if (!string.Equals(mediaType, "video", StringComparison.OrdinalIgnoreCase)) return;
		var url = message.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? "" : "";
		if (string.IsNullOrWhiteSpace(url)) return;
		var sourceTag = message.TryGetProperty("sourceTag", out var sourceTagElement)
			? sourceTagElement.GetString() ?? ""
			: "";
		if (BlobVideoExtractor.IsBlobUrl(url)
			&& !sourceTag.Equals("VIDEO", StringComparison.OrdinalIgnoreCase)
			&& !sourceTag.Equals("SOURCE", StringComparison.OrdinalIgnoreCase))
			return;
		if (!BlobVideoExtractor.IsBlobUrl(url) && !MediaResponsePolicy.IsVideoCandidate(url, "video/mp4")) return;

		var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();
		var account = sourceCore != null ? GetAccountForCore(sourceCore) : currentAccount;
		var taskId = ResolveMessageTaskId(message, sourceCore);
		if (string.IsNullOrWhiteSpace(taskId))
		{
			App.LogMessage("ExtractMedia", "skip unscoped DOM video candidate");
			return;
		}
		await RegisterMediaItemAsync(new MediaItem
		{
			Type = "视频",
			Url = url,
			Thumbnail = "",
			AddedTime = DateTime.Now,
			UniqueKey = BuildTaskScopedMediaKey("dom_video_", key, taskId),
			TaskId = taskId,
			AccountId = account?.Id,
			Platform = account?.TypeDisplay,
			Status = DownloadStatus.Pending
		});
	}

	private MediaItem? ResolveClickedVideoPreviewItem(JsonElement message, CoreWebView2? sourceCore)
	{
		var account = sourceCore != null ? GetAccountForCore(sourceCore) : currentAccount;
		var url = "";
		var blobUrl = "";
		if (message.TryGetProperty("urls", out var urlsElement) && urlsElement.ValueKind == JsonValueKind.Array)
		{
			foreach (var element in urlsElement.EnumerateArray())
			{
				var candidate = element.GetString() ?? "";
				if (IsHttpUrl(candidate) && MediaResponsePolicy.IsVideoCandidate(candidate, "video/mp4"))
				{
					url = candidate;
					break;
				}
				if (string.IsNullOrWhiteSpace(blobUrl) && BlobVideoExtractor.IsBlobUrl(candidate))
					blobUrl = candidate;
			}
		}
		if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(blobUrl))
			url = blobUrl;

		if (!string.IsNullOrWhiteSpace(url))
		{
			var taskId = ResolveMessageTaskId(message, sourceCore);
			var existing = mediaItems
				.Where(m => m.Type == "视频"
					&& string.Equals(m.Url, url, StringComparison.OrdinalIgnoreCase)
					&& IsSameTaskScope(m.TaskId, taskId))
				.OrderByDescending(m => m.AddedTime)
				.FirstOrDefault();
			if (existing != null) return existing;

			var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();
			return new MediaItem
			{
				Type = "视频",
				Url = url,
				Thumbnail = "",
				AddedTime = DateTime.Now,
				UniqueKey = BuildTaskScopedMediaKey("click_preview_", key, taskId),
				TaskId = taskId,
				AccountId = account?.Id,
				Platform = account?.TypeDisplay
			};
		}

		return mediaItems
			.Where(MediaPreviewPolicy.CanPreview)
			.OrderByDescending(m => !string.IsNullOrWhiteSpace(account?.Id) && string.Equals(m.AccountId, account.Id, StringComparison.OrdinalIgnoreCase))
			.ThenByDescending(m => m.AddedTime)
			.FirstOrDefault();
	}

	private async Task<string> ResolveMediaPreviewUrlAsync(MediaItem item)
	{
		var directUrl = MediaPreviewPolicy.GetPreviewUrl(item);
		if (!string.IsNullOrWhiteSpace(item.LocalPath) && File.Exists(item.LocalPath))
		{
			MediaPreviewStatusTextBlock.Text = "正在播放本地文件。";
			return directUrl;
		}

		var cachePath = BuildPreviewCachePath(item);
		if (VideoFileValidator.LooksLikeMp4(cachePath))
		{
			MediaPreviewStatusTextBlock.Text = "正在播放临时预览缓存；尚未下载到本地。";
			return new Uri(cachePath).AbsoluteUri;
		}

		if (BlobVideoExtractor.IsBlobUrl(item.Url))
		{
			var sourcePath = Path.Combine(
				Path.GetDirectoryName(cachePath) ?? App.AppDataDirectory,
				Path.GetFileNameWithoutExtension(cachePath) + ".source.mp4");
			if (!VideoFileValidator.LooksLikeMp4(sourcePath))
			{
				MediaPreviewStatusTextBlock.Text = "正在从网页临时视频读取数据...";
				var core = ResolveMediaSourceCore(item);
				var blobResult = await BlobVideoExtractor.SaveBlobVideoToFileAsync(core, item.Url, sourcePath);
				if (!blobResult.Success)
				{
					MediaPreviewStatusTextBlock.Text = "读取网页临时视频失败：" + (blobResult.ErrorMessage ?? "未知错误");
					return directUrl;
				}
			}

			if (string.IsNullOrWhiteSpace(FfmpegLocator.ResolveFfmpegPath()))
			{
				MediaPreviewStatusTextBlock.Text = FfmpegLocator.MissingFfmpegMessage;
				return directUrl;
			}

			MediaPreviewStatusTextBlock.Text = "正在生成可播放的临时预览，首次需要等几秒...";
			var blobTaskKey = item.UniqueKey + ":blob";
			if (!_previewCacheTasks.TryGetValue(blobTaskKey, out var blobTask))
			{
				blobTask = CreateH264PreviewAsync(sourcePath, cachePath);
				_previewCacheTasks[blobTaskKey] = blobTask;
			}

			var blobReadyPath = await blobTask;
			if (!string.IsNullOrWhiteSpace(blobReadyPath) && VideoFileValidator.LooksLikeMp4(blobReadyPath))
			{
				MediaPreviewStatusTextBlock.Text = "临时预览已准备好；尚未下载到本地。";
				return new Uri(blobReadyPath).AbsoluteUri;
			}

			_previewCacheTasks.Remove(blobTaskKey);
			MediaPreviewStatusTextBlock.Text = "临时预览生成失败。";
			return directUrl;
		}

		if (!IsHttpUrl(item.Url))
			return directUrl;

		if (string.IsNullOrWhiteSpace(FfmpegLocator.ResolveFfmpegPath()))
		{
			MediaPreviewStatusTextBlock.Text = FfmpegLocator.MissingFfmpegMessage;
			return directUrl;
		}

		MediaPreviewStatusTextBlock.Text = "正在生成可播放的临时预览，首次需要等几秒...";
		var taskKey = item.UniqueKey;
		if (!_previewCacheTasks.TryGetValue(taskKey, out var task))
		{
			task = CreateH264PreviewAsync(item.Url, cachePath);
			_previewCacheTasks[taskKey] = task;
		}

		var readyPath = await task;
		if (!string.IsNullOrWhiteSpace(readyPath) && VideoFileValidator.LooksLikeMp4(readyPath))
		{
			MediaPreviewStatusTextBlock.Text = "临时预览已准备好；尚未下载到本地。";
			return new Uri(readyPath).AbsoluteUri;
		}

		MediaPreviewStatusTextBlock.Text = "临时预览生成失败，正在尝试原始在线播放。";
		_previewCacheTasks.Remove(taskKey);
		return directUrl;
	}

	private CoreWebView2? ResolveMediaSourceCore(MediaItem item)
	{
		if (!string.IsNullOrWhiteSpace(item.AccountId) && TryGetSessionCoreWebView2(item.AccountId, out var accountCore))
			return accountCore;
		return TryGetCurrentCoreWebView2(out var currentCore) ? currentCore : null;
	}

	private static string BuildPreviewCachePath(MediaItem item)
	{
		var source = string.IsNullOrWhiteSpace(item.UniqueKey) ? item.Url : item.UniqueKey;
		var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..16].ToLowerInvariant();
		var directory = Path.Combine(App.AppDataDirectory, "preview-cache");
		Directory.CreateDirectory(directory);
		return Path.Combine(directory, key + ".mp4");
	}

	private static async Task<string?> CreateH264PreviewAsync(string url, string outputPath)
	{
		var ffmpegPath = FfmpegLocator.ResolveFfmpegPath();
		if (string.IsNullOrWhiteSpace(ffmpegPath))
		{
			App.LogMessage("MediaPreview.Transcode", FfmpegLocator.MissingFfmpegMessage);
			return null;
		}

		var tempPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp.mp4";
		try
		{
			var psi = ProcessLaunchPolicy.CreateRedirected(
				ffmpegPath,
				"-y", "-hide_banner", "-loglevel", "error",
				"-i", url,
				"-map", "0:v:0", "-map", "0:a?",
				"-c:v", "libx264", "-preset", "veryfast", "-crf", "23",
				"-pix_fmt", "yuv420p",
				"-c:a", "aac", "-b:a", "128k",
				"-movflags", "+faststart",
				tempPath);

			using var process = System.Diagnostics.Process.Start(psi);
			if (process == null) return null;
			var stdoutTask = process.StandardOutput.ReadToEndAsync();
			var stderrTask = process.StandardError.ReadToEndAsync();
			using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(5));
			try
			{
				await process.WaitForExitAsync(timeout.Token);
			}
			catch (OperationCanceledException)
			{
				try { process.Kill(entireProcessTree: true); } catch (Exception killEx) { App.LogException("MediaPreview.KillTranscode", killEx); }
				return null;
			}

			_ = await stdoutTask;
			var error = await stderrTask;
			if (process.ExitCode != 0 || !VideoFileValidator.LooksLikeMp4(tempPath))
			{
				App.LogMessage("MediaPreview.Transcode", $"ffmpeg failed: {error[..Math.Min(300, error.Length)]}");
				return null;
			}

			File.Move(tempPath, outputPath, overwrite: true);
			return outputPath;
		}
		catch (Exception ex)
		{
			App.LogException("MediaPreview.Transcode", ex);
			return null;
		}
		finally
		{
			try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch (Exception ex) { App.LogException("MediaPreview.DeleteTemp", ex); }
		}
	}

	private void MediaPreviewWebView_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
	{
		try
		{
			using var document = JsonDocument.Parse(e.WebMessageAsJson);
			var type = document.RootElement.TryGetProperty("type", out var typeElement)
				? typeElement.GetString()
				: "";
			var detail = document.RootElement.TryGetProperty("detail", out var detailElement)
				? detailElement.GetString()
				: "";
			MediaPreviewStatusTextBlock.Text = type switch
			{
				"preview-ready" => "视频已就绪，可直接播放；尚未下载。",
				"preview-playing" => "正在在线播放；尚未下载。",
				"preview-decode-warning" => "音频已播放但画面未解码：该视频可能是 HEVC/H.265，WebView2 不支持显示。请下载后用本机播放器查看。",
				"preview-error" => string.IsNullOrWhiteSpace(detail)
					? "在线播放失败；可重新捕获或尝试下载。"
					: "在线播放失败：" + detail,
				_ => MediaPreviewStatusTextBlock.Text
			};
		}
		catch (Exception ex)
		{
			App.LogException("MediaPreview.Message", ex);
		}
	}

	private async void CloseMediaPreviewButton_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			if (MediaPreviewWebView.CoreWebView2 != null)
				await MediaPreviewWebView.ExecuteScriptAsync("document.querySelector('video')?.pause();");
		}
		catch (Exception ex) when (WebView2AccessPolicy.IsTransientAccessException(ex))
		{
			App.LogMessage("MediaPreview.Close", ex.Message);
		}
		MediaPreviewPanel.Visibility = Visibility.Collapsed;
		_previewMediaItem = null;
		_mediaPreviewRequestId++;
		UpdateMediaSidePanelChrome();
	}

	private void PreviewDownloadButton_Click(object sender, RoutedEventArgs e)
	{
		if (_previewMediaItem != null)
			(downloadHelper ??= new DownloadHelper(this)).DownloadMedia(_previewMediaItem);
	}

	private void PreviewCopyLinkButton_Click(object sender, RoutedEventArgs e)
	{
		if (_previewMediaItem == null || string.IsNullOrWhiteSpace(_previewMediaItem.Url)) return;
		Clipboard.SetText(_previewMediaItem.Url);
		StatusTextBlock.Text = "媒体链接已复制";
	}

	private static Button CreateMediaActionButton(string text, string background, Brush foreground) => new()
	{
		Content = text,
		Width = 48,
		Height = 28,
		Background = BrushFrom(background),
		Foreground = foreground,
		BorderBrush = BrushFrom("#D1D5DB"),
		BorderThickness = new Thickness(text == "下载" ? 0 : 1),
		FontSize = 12,
		FontWeight = FontWeights.SemiBold,
		Cursor = Cursors.Hand
	};

	private void OpenLocalMediaFile(string? file)
	{
		if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
		{
			StatusTextBlock.Text = "本地文件不存在";
			return;
		}
		try
		{
			System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
		}
		catch (Exception ex)
		{
			App.LogException("OpenLocalMediaFile", ex);
			StatusTextBlock.Text = "打开本地文件失败";
		}
	}

	/// <summary>显示任务中心摘要</summary>
	private void TaskSummaryButton_Click(object sender, RoutedEventArgs e)
	{
		OpenWorkerCenter();
	}

	private void WorkerStatusTextBlock_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		OpenWorkerCenter();
	}

	private void OpenWorkerCenter()
	{
		if (_workerCenterWindow?.IsLoaded == true)
		{
			_workerCenterWindow.Activate();
			return;
		}

		_workerCenterWindow = new WorkerCenterWindow(this) { Owner = this };
		_workerCenterWindow.Closed += (_, _) => _workerCenterWindow = null;
		_workerCenterWindow.Show();
	}

	private void ReadinessReportButton_Click(object sender, RoutedEventArgs e)
	{
		var readinessReport = BuildReadinessReport();
		var readinessPath = WriteReadinessReport(readinessReport);
		MessageBox.Show(this,
			$"{readinessReport}\n报告文件：{readinessPath}",
			"生成前检查",
			MessageBoxButton.OK,
			MessageBoxImage.Information);
	}

	/// <summary>账号菜单按钮（⋮）</summary>
	private void AccountMenuButton_Click(object sender, RoutedEventArgs e)
	{
		if (sender is Button btn && btn.Tag is string accountId)
		{
			var account = accounts.FirstOrDefault(a => a.Id == accountId);
			if (account == null) return;

			// 创建右键菜单
			var menu = new ContextMenu();
			
			menu.Items.Add(new MenuItem { Header = $"账号: {account.Name}", IsEnabled = false });
			menu.Items.Add(new Separator());

			var miCopyAccount = new MenuItem { Header = "复制账号" };
			miCopyAccount.Click += (_, _) => CopyAccountIdentifier(account);
			menu.Items.Add(miCopyAccount);

			var miSetIdentifier = new MenuItem { Header = account.Type == AccountType.Dola ? "设置账号邮箱" : "设置账号手机号" };
			miSetIdentifier.Click += (_, _) => SetAccountIdentifier(account);
			menu.Items.Add(miSetIdentifier);
			
			var miCheckQuota = new MenuItem { Header = "📊 检测额度" };
			miCheckQuota.Click += async (_, _) =>
			{
				if (_quotaChecker != null && TryGetSessionCoreWebView2(accountId, out var core))
				{
					StatusTextBlock.Text = $"正在检测 [{account.Name}] 额度...";
					var info = await _quotaChecker.CheckSingleAccountAsync(accountId, core);
					if (info != null)
					{
						ApplyQuotaObservation(account, info);
						StatusTextBlock.Text = $"[{account.Name}] {account.PlatformQuotaText}";
					}
				}
			};
			menu.Items.Add(miCheckQuota);

			var miKeepAlive = new MenuItem { Header = "检测登录" };
			miKeepAlive.Click += async (_, _) =>
			{
				if (_keepAliveManager != null && sessions.TryGetValue(accountId, out var session))
				{
					var status = await CheckLoginStatusForAccountAsync(accountId);
					StatusTextBlock.Text = status == true
						? $"[{account.Name}] 登录检测：已登录"
						: status == false
							? $"[{account.Name}] 登录检测：未登录"
							: $"[{account.Name}] 登录检测：未确认";
				}
			};
			menu.Items.Add(miKeepAlive);

			menu.Items.Add(new Separator());

			var miSetDola = new MenuItem { Header = "设为 DOLA 账号", IsEnabled = account.Type != AccountType.Dola };
			miSetDola.Click += async (_, _) => await SetAccountTypeAsync(account, AccountType.Dola);
			menu.Items.Add(miSetDola);

			var miSetDoubao = new MenuItem { Header = "设为豆包账号", IsEnabled = account.Type != AccountType.Doubao };
			miSetDoubao.Click += async (_, _) => await SetAccountTypeAsync(account, AccountType.Doubao);
			menu.Items.Add(miSetDoubao);

			menu.Items.Add(new Separator());

			var miSwitch = new MenuItem { Header = "🔄 切换到此账号" };
			miSwitch.Click += async (_, _) => await SwitchAccountAsync(account);
			menu.Items.Add(miSwitch);

			var miOpenLogin = new MenuItem { Header = "打开登录页" };
			miOpenLogin.Click += async (_, _) =>
			{
				await SwitchAccountAsync(account);
				Navigate(GetDefaultHomeUrl(account.Type));
				StatusTextBlock.Text = $"请在页面内完成 [{account.Name}] 登录。";
			};
			menu.Items.Add(miOpenLogin);

			// 新增：自动登录（如果有密码）
			if (account.HasPassword)
			{
				var miAutoLogin = new MenuItem { Header = "🔐 自动登录（使用保存的密码）" };
				miAutoLogin.Click += async (_, _) =>
				{
				StatusTextBlock.Text = $"🔐 正在自动登录 [{account.Name}]...";
				var success = await RunAutoLoginMaintenanceAsync(account, "interactive-login");
				StatusTextBlock.Text = success
					? $"✅ [{account.Name}] 自动登录成功"
					: $"⚠️ [{account.Name}] 正在生产或自动登录失败";
			};
				menu.Items.Add(miAutoLogin);
			}

			var miResetLogin = new MenuItem { Header = "刷新浏览器缓存" };
			miResetLogin.Click += async (_, _) => await ResetLoginCacheAsync(account, confirm: true);
			menu.Items.Add(miResetLogin);

			menu.PlacementTarget = btn;
			menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
			menu.IsOpen = true;
		}
	}

	private async Task SetAccountTypeAsync(AccountInfo account, AccountType type)
	{
		if (account.Type == type) return;
		account.Type = type;
		account.LastUrl = GetDefaultHomeUrl(type);
		account.LoginState = AccountLoginState.Unknown;
		accountFilter = type;

		if (sessions.Remove(account.Id, out var session))
		{
			if (currentBrowser == session.Browser)
			{
				BrowserHost.Content = null;
				currentBrowser = null;
			}
			DisposeSession(session);
		}

		SaveSettings();
		RefreshAccountList(account);
		StatusTextBlock.Text = $"[{account.Name}] 已设为 {account.TypeDisplay}，正在用新代理环境打开。";
		await SwitchAccountAsync(account);
	}

	private void CopyAccountIdentifier(AccountInfo account)
	{
		var identifier = ExtractAccountIdentifier(account);
		Clipboard.SetText(identifier);
		StatusTextBlock.Text = $"已复制账号：{identifier}";
	}

	private void SetAccountIdentifier(AccountInfo account)
	{
		var current = ExtractAccountIdentifier(account);
		var prompt = account.Type == AccountType.Dola ? "请输入完整 Gmail 邮箱" : "请输入豆包手机号";
		var dialog = new TextInputDialog("设置账号标识", prompt, current) { Owner = this };
		if (dialog.ShowDialog() != true) return;

		var identifier = NormalizeAccountIdentity(account.Type, dialog.Value);
		if (string.IsNullOrWhiteSpace(identifier))
		{
			MessageBox.Show(this,
				account.Type == AccountType.Dola ? "DOLA 账号名必须是完整邮箱。" : "豆包账号名必须是手机号。",
				"账号标识无效",
				MessageBoxButton.OK,
				MessageBoxImage.Warning);
			return;
		}

		account.Name = FormatAccountName(account.Type, identifier);
		SaveSettings();
		RefreshAccountCards();
		StatusTextBlock.Text = $"已设置账号：{account.Name}";
	}

	private static string ExtractAccountIdentifier(AccountInfo account)
	{
		var email = ExtractEmailIdentity(account.Name);
		if (!string.IsNullOrWhiteSpace(email)) return email;
		var phone = Regex.Match(account.Name, @"(?<!\d)1\d{10}(?!\d)");
		return phone.Success ? phone.Value : account.Name;
	}

	/// <summary>释放内存按钮</summary>
	private void MemoryCleanButton_Click(object sender, RoutedEventArgs e)
	{
		if (_memoryManager != null)
		{
			var before = MemoryManager.GetCurrentProcessMemoryMB();
			_memoryManager.PerformGarbageCollectionPublic();
			var after = MemoryManager.GetCurrentProcessMemoryMB();
			StatusTextBlock.Text = $"内存已释放: {before}MB → {after}MB";
		}

		// 更新状态栏显示
		UpdateRuntimeStatusBar();
	}

	/// <summary>15秒强制开关 - 勾选</summary>
	private void Duration15sToggle_Checked(object sender, RoutedEventArgs e)
	{
		if (_durationForcer != null)
		{
			_durationForcer.IsEnabled = true;
			appSettings.Force15Seconds = true;
			UpdateDuration15sToggleUi(true);
			SaveSettings();
			if (TryGetCurrentCoreWebView2(out var core))
				_ = _durationForcer.InjectScriptAsync(core);
			App.LogMessage("Duration15s", "✅ 15秒强制已开启");
			StatusTextBlock.Text = "15秒强制已开启";
		}
	}

	/// <summary>15秒强制开关 - 取消勾选</summary>
	private void Duration15sToggle_Unchecked(object sender, RoutedEventArgs e)
	{
		if (_durationForcer != null)
		{
			_durationForcer.IsEnabled = false;
			appSettings.Force15Seconds = false;
			UpdateDuration15sToggleUi(false);
			SaveSettings();
			App.LogMessage("Duration15s", "❌ 15秒强制已关闭");
			StatusTextBlock.Text = "15秒强制已关闭";
		}
	}

	private void UpdateDuration15sToggleUi(bool isEnabled)
	{
		if (Duration15sToggle == null) return;
		Duration15sToggle.Content = DurationForcer.GetToggleLabel(isEnabled);
		Duration15sToggle.ToolTip = isEnabled
			? "已开启：新任务会强制使用15秒"
			: "已关闭：新任务使用任务自身时长";
	}

/// <summary>
/// 批量登录导入的账号（带密码的账号）
/// </summary>
internal async Task<BatchLoginSummary> BatchLoginImportedAccountsAsync(
	List<(AccountType type, string identifier, string password, string verificationUrl, string recoveryEmail)> entries,
	bool showSummaryDialog = true,
	Action<int, int>? progress = null)
	{
		return await RunLoginOperationAsync(async () =>
		{
		App.LogMessage("BatchLogin", $"🚀 开始批量登录: {entries.Count} 个账号");
		StatusTextBlock.Text = $"🔐 批量登录中... (0/{entries.Count})";

		int successCount = 0;
		int failCount = 0;
		var accountIds = new List<string>();

		for (int i = 0; i < entries.Count; i++)
		{
			var entry = entries[i];
			var accountId = StableAccountId(entry.type, entry.identifier);
			accountIds.Add(accountId);
			var account = accounts.FirstOrDefault(a => a.Id == accountId);

			if (account == null || !account.HasPassword)
			{
				App.LogMessage("BatchLogin", $"⚠️ 跳过 [{i + 1}/{entries.Count}] {entry.identifier}: 无密码或账号不存在");
				failCount++;
				progress?.Invoke(i + 1, entries.Count);
				continue;
			}

			StatusTextBlock.Text = $"🔐 登录中... ({i + 1}/{entries.Count}) {entry.identifier}";
			var maintenanceOperationId = $"import-login-{Guid.NewGuid():N}";
			if (_taskScheduler?.TryAcquireMaintenanceLease(account.Id, maintenanceOperationId) != true)
			{
				App.LogMessage("BatchLogin", $"⏳ [{i + 1}/{entries.Count}] {entry.identifier}: 账号正在生产，延期登录");
				failCount++;
				progress?.Invoke(i + 1, entries.Count);
				continue;
			}

			try
			{
				// Phase 1: drive OAuth and all semantic DOLA post-login steps in one
				// bounded maintenance WebView.  This result is intentionally NOT success.
				var firstAttempt = await RunWithMaintenanceBrowserAsync(account, async core =>
				{
					var loginStatus = await CheckLoginStatusWithRetriesAsync(account, core);
					if (loginStatus == true)
						return (Attempted: false, InWindowPositive: true);

					var autoLoginResult = await AttemptAutoLoginAsync(core, account);
					return (Attempted: true, InWindowPositive: autoLoginResult);
				});

				// Phase 2: the OAuth WebView is now disposed.  Reopen the exact same
				// immutable profile and require the shared strict 3-sample detector.
				var freshSession = await VerifyFreshDolaSessionAsync(account);
				var freshConfirmed = freshSession.Check is DolaSessionCheck.SessionAlive or DolaSessionCheck.SessionOnly;

				// One bounded continuation is allowed for a transient callback/age/continue
				// state.  CAPTCHA/2FA/manual states are never looped.
				if (!freshConfirmed && freshSession.Check != DolaSessionCheck.ManualRequired && account.HasPassword)
				{
					App.LogMessage("BatchLogin.FreshVerify", $"[{account.Id}] fresh reopen 未通过 ({freshSession.Check}:{freshSession.Detail})，执行唯一一次续接");
					await RunWithFreshMaintenanceBrowserAsync(account, async core =>
					{
						await AttemptAutoLoginAsync(core, account);
						return true;
					});
					freshSession = await VerifyFreshDolaSessionAsync(account);
					freshConfirmed = freshSession.Check is DolaSessionCheck.SessionAlive or DolaSessionCheck.SessionOnly;
				}

				if (freshConfirmed)
				{
					account.MarkLoginVerified(DateTime.Now);
					account.ClearAutoLoginBlock();
					SaveSettings();
					var resultText = firstAttempt.Attempted ? "自动登录并经 fresh Profile 严格复核成功" : "已有会话经 fresh Profile 严格复核成功";
					App.LogMessage("BatchLogin", $"✅ [{i + 1}/{entries.Count}] {entry.identifier}: {resultText} ({freshSession.Detail})");
					successCount++;
					progress?.Invoke(i + 1, entries.Count);
					continue;
				}

				account.LoginState = freshSession.Check is DolaSessionCheck.LoggedOut or DolaSessionCheck.Dead or DolaSessionCheck.ManualRequired
					? AccountLoginState.LoggedOut
					: AccountLoginState.Unknown;
				account.LastCheckedAt = DateTime.Now;
				if (freshSession.Check == DolaSessionCheck.ManualRequired)
					account.MarkAutoLoginBlocked($"fresh_verify_manual_required:{freshSession.Detail}");
				else
					account.ClearAutoLoginBlock();
				SaveSettings();
				App.LogMessage("BatchLogin", $"❌ [{i + 1}/{entries.Count}] {entry.identifier}: fresh Profile 严格复核失败，classification={freshSession.Check}, detail={freshSession.Detail}");
				failCount++;
			}
			catch (Exception ex)
			{
				App.LogException("BatchLogin.Item", ex);
				failCount++;
			}
			finally
			{
				_taskScheduler?.ReleaseMaintenanceLease(account.Id, maintenanceOperationId);
			}
			progress?.Invoke(i + 1, entries.Count);
		}

		StatusTextBlock.Text = $"✅ 批量登录完成: 成功{successCount} 失败{failCount} 总计{entries.Count}";
		if (showSummaryDialog)
		{
			MessageBox.Show(this,
				$"批量登录完成！\n\n✅ 成功：{successCount}\n❌ 失败：{failCount}\n📊 总计：{entries.Count}\n\n失败的账号需要手动登录。",
				"批量登录结果",
				MessageBoxButton.OK,
				MessageBoxImage.Information);
		}

		App.LogMessage("BatchLogin", $"🏁 批量登录结束: 成功{successCount} 失败{failCount}");
		return new BatchLoginSummary
		{
			Total = entries.Count,
			LoginSucceeded = successCount,
			LoginFailed = failCount,
			AccountIds = accountIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
		};
		});
	}

	/// <summary>
	/// 尝试自动登录（通过填写Google OAuth表单）
	/// 使用 CDP DevTools 协议真实输入，解决 Google 拒绝 JS value setter 的问题
	/// </summary>
	public async Task<bool> AttemptAutoLoginAsync(CoreWebView2 cwv, AccountInfo account)
	{
		try
		{
			if (account.ClearExpiredAutoLoginBlock(DateTime.Now))
				SaveSettings();

			// [Cluster B] 熔断透传：被阻断（含重登死循环熔断）的账号跳过重登并记录原因
			if (account.IsAutoLoginBlocked
				&& !(account.AutoLoginBlockedReason ?? "").StartsWith("circuit_breaker:", StringComparison.OrdinalIgnoreCase))
			{
				App.LogMessage("KeepAlive.CircuitBreaker",
					$"账号 [{account.Id}] 处于阻断状态（{account.AutoLoginBlockedReason}），AttemptAutoLoginAsync 跳过重登");
				return false;
			}

			// 使用新的 CDP 登录类
			var autoLogin = new DolaGoogleAutoLogin();
			var result = await autoLogin.AttemptLoginAsync(account, cwv);
			if (result.FinalStatus == "automation_blocked")
			{
				account.LoginState = AccountLoginState.LoggedOut;
				account.MarkAutoLoginBlocked($"automation_blocked:{result.FailStage}:{result.LastChallengeText}");
				SaveSettings();
			}
			else if (!result.DolaLoggedInConfirmed)
			{
				await Task.Delay(4000);
				var settledLogin = await CheckLoginStatusForAccountAsync(account, cwv);
				if (settledLogin == true)
				{
					result.DolaLoggedInConfirmed = true;
					result.FinalStatus = "success";
					result.FailStage = "";
					result.LastChallengeText = "";
					account.ClearAutoLoginBlock();
					SaveSettings();
				}
			}
			
			// 记录审计日志
			App.LogMessage("AutoLogin.Audit", $"[{account.Id}] 最终状态: {result.FinalStatus} | Email:{result.EmailEntered} | Pwd:{result.PasswordEntered} | Recovery:{result.RecoveryEntered} | Age:{result.AgeConfirmed} | Dola:{result.DolaLoggedInConfirmed}");
			
			if (result.FinalStatus is "unknown_challenge" or "automation_blocked")
			{
				App.LogMessage("AutoLogin.Audit", $"[{account.Id}] 未知挑战: {result.LastChallengeText} | 截图: {result.ScreenshotPath}");
			}
			
			return result.FinalStatus == "success" || result.DolaLoggedInConfirmed;
		}
		catch (Exception ex)
		{
			App.LogException("AutoLogin.Attempt", ex);
			return false;
		}
	}

	/// <summary>
	/// 原有 JS 填写方法（已废弃，保留用于兼容性）
	/// </summary>
	private async Task<bool> AttemptAutoLoginLegacyAsync(CoreWebView2 cwv, AccountInfo account)
	{
		try
		{
			// 解密密码
			var password = DecryptPassword(account.EncryptedPassword);
			if (string.IsNullOrWhiteSpace(password)) return false;

			// 检测当前页面是否是Google登录页
			var currentUrl = cwv.Source ?? "";
			if (!currentUrl.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase) &&
			    !currentUrl.Contains("google.com/signin", StringComparison.OrdinalIgnoreCase))
			{
				// 如果不是登录页面，先导航到登录URL
				var loginUrl = account.Type == AccountType.Dola
					? "https://www.dola.com"
					: "https://www.doubao.com";

				cwv.Navigate(loginUrl);
				await Task.Delay(3000);

				if (account.Type == AccountType.Dola)
				{
					await cwv.ExecuteScriptAsync(@"
(function() {
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';
    };
    const clickByText = patterns => {
        const nodes = Array.from(document.querySelectorAll('button, [role=button], a, div, span')).filter(visible);
        const hit = nodes.find(el => {
            const text = (el.innerText || el.textContent || el.getAttribute('aria-label') || '').trim();
            return patterns.some(pattern => pattern.test(text));
        });
        if (hit) { hit.click(); return true; }
        return false;
    };
    clickByText([/^登录$/, /^登陆$/, /^Login$/i, /^Sign in$/i]);
})();");
					await Task.Delay(1200);
					await cwv.ExecuteScriptAsync(@"
(function() {
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';
    };
    const nodes = Array.from(document.querySelectorAll('button, [role=button], a, div, span, svg')).filter(visible);
    const google = nodes.find(el => {
        const text = (el.innerText || el.textContent || el.getAttribute('aria-label') || el.getAttribute('title') || '').trim();
        return /Google|谷歌/i.test(text);
    });
    if (google) {
        const clickable = google.closest('button, [role=button], a, div') || google;
        clickable.click();
        return;
    }

    const dialog = document.querySelector('[role=dialog]') || document.body;
    const socialButtons = Array.from(dialog.querySelectorAll('button, [role=button], a, div'))
        .filter(visible)
        .filter(el => {
            const rect = el.getBoundingClientRect();
            const cls = String(el.className || '');
            return rect.width >= 40 && rect.width <= 64
                && rect.height >= 40 && rect.height <= 64
                && rect.top > 300
                && rect.left > 100
                && /clickable|button|btn|dashed/i.test(cls);
        })
        .sort((a, b) => a.getBoundingClientRect().left - b.getBoundingClientRect().left);
    if (socialButtons.length > 0) {
        console.warn('Google provider could not be proven; legacy ordinal fallback disabled');
    }
})();");
					await Task.Delay(3000);
				}
			}

			// 尝试查找并填写邮箱/密码字段
			var identifier = ExtractAccountIdentifier(account);

			var clickScript = @"
(function() {{
    const visible = el => {{
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        return rect.width > 0 && rect.height > 0;
    }};

    const direct = document.querySelector('#identifierNext button, #passwordNext button, button[jsname=""LgbsSe""]');
    if (direct && visible(direct)) {{
        direct.click();
        return JSON.stringify({{ clicked: true, text: direct.textContent || direct.getAttribute('aria-label') || 'direct-next' }});
    }}

    const buttons = Array.from(document.querySelectorAll('button, [role=button], input[type=submit]'))
        .filter(visible)
        .filter(btn => {{
            const text = (btn.textContent || btn.value || btn.getAttribute('aria-label') || '').toLowerCase();
            return text.includes('下一步') || text.includes('登录') || text.includes('sign in') || text.includes('next') || text.includes('login');
        }});

    if (buttons.length > 0) {{
        buttons[0].click();
        return JSON.stringify({{ clicked: true, text: buttons[0].textContent }});
    }}
    return JSON.stringify({{ clicked: false }});
}})();";

			for (var attempt = 0; attempt < 4; attempt++)
			{
				var fieldPoint = await GetGoogleLoginFieldPointAsync(cwv, account.HasRecoveryEmail);
				if (fieldPoint is not { Found: true })
				{
					App.LogMessage("AutoLogin", $"未找到可填写字段[{attempt + 1}] url={cwv.Source}");
					await Task.Delay(1200);
					continue;
				}

				var value = fieldPoint.Kind switch
				{
					"email" => identifier,
					"password" => password,
					"recovery" => account.RecoveryEmail,
					_ => ""
				};
				if (string.IsNullOrWhiteSpace(value))
				{
					App.LogMessage("AutoLogin", $"字段[{fieldPoint.Kind}]没有可用值，跳过");
					await Task.Delay(1200);
					continue;
				}

				await DispatchDevToolsTextInputAsync(cwv, fieldPoint.X, fieldPoint.Y, value);
				App.LogMessage("AutoLogin", $"真实输入完成[{attempt + 1}]: field={fieldPoint.Kind}");

				await Task.Delay(600);
				var clickPoint = await GetLoginNextClickPointAsync(cwv);
				if (clickPoint is { Found: true })
				{
					await DispatchDevToolsMouseClickAsync(cwv, clickPoint.X, clickPoint.Y);
				}
				else
				{
					await cwv.ExecuteScriptAsync(clickScript);
				}
				await Task.Delay(2500);
				if (fieldPoint.Kind == "password")
				{
					return true;
				}

				var afterClickUrl = cwv.Source ?? "";
				if (!afterClickUrl.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase) &&
				    !afterClickUrl.Contains("google.com/signin", StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}

				await Task.Delay(1200);
			}

			return false;
		}
		catch (Exception ex)
		{
			App.LogException("AutoLogin.Attempt", ex);
			return false;
		}
	}

	private class LoginClickPoint
	{
		public bool Found { get; set; }
		public double X { get; set; }
		public double Y { get; set; }
	}

	private sealed class LoginFieldPoint : LoginClickPoint
	{
		public string Kind { get; set; } = "";
	}

	private static async Task<LoginFieldPoint?> GetGoogleLoginFieldPointAsync(CoreWebView2 cwv, bool hasRecoveryEmail)
	{
		var script = $@"
(function() {{
    const visible = el => {{
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none' && !el.disabled;
    }};
    const point = (kind, el) => {{
        el.scrollIntoView({{ block: 'center', inline: 'center' }});
        const rect = el.getBoundingClientRect();
        return JSON.stringify({{ found: true, kind, x: Math.round(rect.left + rect.width / 2), y: Math.round(rect.top + rect.height / 2) }});
    }};
    const pwd = Array.from(document.querySelectorAll('input[type=password], input[name=Passwd], input[autocomplete*=""current-password""]')).find(visible);
    if (pwd) return point('password', pwd);

    const bodyText = document.body?.innerText || '';
    const recoveryChallenge = /recovery email|confirm.*recovery|verify.*recovery|辅助邮箱|恢复邮箱|确认.*辅助/i.test(bodyText);
    if ({hasRecoveryEmail.ToString().ToLowerInvariant()} && recoveryChallenge) {{
        const recovery = Array.from(document.querySelectorAll('input[type=email], input[type=text]'))
            .filter(visible)
            .find(el => !/identifierId/i.test(el.id || '') && !/identifier/i.test(el.name || ''));
        if (recovery) return point('recovery', recovery);
    }}

    const email = Array.from(document.querySelectorAll('input[type=email], input[name=identifier], input#identifierId, input[autocomplete*=""username""], input[type=text]'))
        .filter(visible)
        .find(el => !recoveryChallenge || /identifierId|identifier|email|username/i.test((el.id || '') + ' ' + (el.name || '') + ' ' + (el.autocomplete || '') + ' ' + (el.getAttribute('aria-label') || '')));
    if (email) return point('email', email);
    return JSON.stringify({{ found: false }});
}})();";
		var raw = await cwv.ExecuteScriptAsync(script) ?? "";
		try
		{
			var json = JsonSerializer.Deserialize<string>(raw) ?? raw.Trim('"');
			return JsonSerializer.Deserialize<LoginFieldPoint>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
		}
		catch
		{
			return null;
		}
	}

	private static async Task<LoginClickPoint?> GetLoginNextClickPointAsync(CoreWebView2 cwv)
	{
		var script = @"
(function() {
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';
    };
    const direct = document.querySelector('#identifierNext button, #passwordNext button, button[jsname=""LgbsSe""]');
    const buttons = Array.from(document.querySelectorAll('button, [role=button], input[type=submit]'))
        .filter(visible)
        .filter(btn => {
            const text = (btn.textContent || btn.value || btn.getAttribute('aria-label') || '').toLowerCase();
            return text.includes('下一步') || text.includes('登录') || text.includes('sign in') || text.includes('next') || text.includes('login');
        });
    const target = (direct && visible(direct)) ? direct : buttons[0];
    if (!target) return JSON.stringify({ found: false });
    target.scrollIntoView({ block: 'center', inline: 'center' });
    const rect = target.getBoundingClientRect();
    return JSON.stringify({ found: true, x: Math.round(rect.left + rect.width / 2), y: Math.round(rect.top + rect.height / 2) });
})();";
		var raw = await cwv.ExecuteScriptAsync(script) ?? "";
		try
		{
			var json = JsonSerializer.Deserialize<string>(raw) ?? raw.Trim('"');
			return JsonSerializer.Deserialize<LoginClickPoint>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
		}
		catch
		{
			return null;
		}
	}

	private static async Task DispatchDevToolsMouseClickAsync(CoreWebView2 cwv, double x, double y)
	{
		var move = JsonSerializer.Serialize(new { type = "mouseMoved", x, y, button = "none" });
		var press = JsonSerializer.Serialize(new { type = "mousePressed", x, y, button = "left", clickCount = 1 });
		var release = JsonSerializer.Serialize(new { type = "mouseReleased", x, y, button = "left", clickCount = 1 });
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", move);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", press);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", release);
	}

	private static async Task DispatchDevToolsTextInputAsync(CoreWebView2 cwv, double x, double y, string text)
	{
		await DispatchDevToolsMouseClickAsync(cwv, x, y);
		await Task.Delay(150);
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key = "Control", code = "ControlLeft", windowsVirtualKeyCode = 17, nativeVirtualKeyCode = 17, modifiers = 2 }));
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key = "a", code = "KeyA", windowsVirtualKeyCode = 65, nativeVirtualKeyCode = 65, modifiers = 2 }));
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key = "a", code = "KeyA", windowsVirtualKeyCode = 65, nativeVirtualKeyCode = 65, modifiers = 2 }));
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key = "Control", code = "ControlLeft", windowsVirtualKeyCode = 17, nativeVirtualKeyCode = 17 }));
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key = "Backspace", code = "Backspace", windowsVirtualKeyCode = 8, nativeVirtualKeyCode = 8 }));
		await cwv.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key = "Backspace", code = "Backspace", windowsVirtualKeyCode = 8, nativeVirtualKeyCode = 8 }));
		await cwv.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text }));
	}

	public async Task<bool> DismissDolaAgeDialogAsync(CoreWebView2 cwv)
	{
		var script = @"
(function() {
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';
    };
    const bodyText = document.body?.innerText || '';
    if (!/确认你的年龄|已满\s*18\s*周岁|未能确认将会影响你继续体验/i.test(bodyText)) {
        return JSON.stringify({ found: false });
    }
    const dialog = Array.from(document.querySelectorAll('[role=dialog], .modal, .semi-modal, div'))
        .filter(visible)
        .find(el => /确认你的年龄|已满\s*18\s*周岁|未能确认将会影响你继续体验/i.test(el.innerText || el.textContent || '')) || document.body;
    const buttons = Array.from(dialog.querySelectorAll('button, [role=button], input[type=button], input[type=submit]'))
        .filter(visible)
        .filter(btn => {
            const text = (btn.innerText || btn.textContent || btn.value || btn.getAttribute('aria-label') || '').trim();
            return /^确认$|^Confirm$|^Yes$/i.test(text);
        });
    const target = buttons[0];
    if (!target) return JSON.stringify({ found: false });
    target.scrollIntoView({ block: 'center', inline: 'center' });
    const rect = target.getBoundingClientRect();
    return JSON.stringify({ found: true, x: Math.round(rect.left + rect.width / 2), y: Math.round(rect.top + rect.height / 2) });
})();";
		var raw = await cwv.ExecuteScriptAsync(script) ?? "";
		try
		{
			var json = JsonSerializer.Deserialize<string>(raw) ?? raw.Trim('"');
			var point = JsonSerializer.Deserialize<LoginClickPoint>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
			if (point is not { Found: true }) return false;
			await DispatchDevToolsMouseClickAsync(cwv, point.X, point.Y);
			await Task.Delay(800);
			App.LogMessage("DolaAgeDialog", "已确认年龄弹窗");
			return true;
		}
		catch (Exception ex)
		{
			App.LogException("DolaAgeDialog", ex);
			return false;
		}
	}

	public async Task ContinueAutoLoginChallengesAsync(CoreWebView2 cwv)
	{
		for (var attempt = 0; attempt < 8; attempt++)
		{
			var source = cwv.Source ?? "";
			var dismissedAgeDialog = await DismissDolaAgeDialogAsync(cwv);
			// Do not infer completion from /chat alone: post-login Continue/age dialogs can still be visible.

			var script = @"
(function() {
    const visible = el => {
        if (!el) return false;
        const rect = el.getBoundingClientRect();
        const style = window.getComputedStyle(el);
        return rect.width > 0 && rect.height > 0 && style.visibility !== 'hidden' && style.display !== 'none';
    };
    const buttons = Array.from(document.querySelectorAll('button, [role=button], input[type=submit]'))
        .filter(visible)
        .filter(btn => {
            const text = (btn.textContent || btn.value || btn.getAttribute('aria-label') || '').trim();
            return /^(我了解|继续|Continue|允许|Allow|同意|下一步|Next)$/i.test(text);
        });
    const accountRows = Array.from(document.querySelectorAll('[role=link], [role=button], li, div'))
        .filter(visible)
        .filter(el => {
            const text = (el.innerText || el.textContent || el.getAttribute('aria-label') || '').trim();
            return /[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}/i.test(text)
                && !/Use another account|使用其他账号/i.test(text);
        })
        .sort((a, b) => {
            const ar = a.getBoundingClientRect();
            const br = b.getBoundingClientRect();
            return (ar.width * ar.height) - (br.width * br.height);
        });
    const target = buttons[0] || accountRows[0];
    if (!target) return JSON.stringify({ found: false });
    target.scrollIntoView({ block: 'center', inline: 'center' });
    const rect = target.getBoundingClientRect();
    return JSON.stringify({ found: true, x: Math.round(rect.left + rect.width / 2), y: Math.round(rect.top + rect.height / 2) });
})();";
			var raw = await cwv.ExecuteScriptAsync(script) ?? "";
			LoginClickPoint? point = null;
			try
			{
				var json = JsonSerializer.Deserialize<string>(raw) ?? raw.Trim('"');
				point = JsonSerializer.Deserialize<LoginClickPoint>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
			}
			catch
			{
				point = null;
			}

			if (point is { Found: true })
			{
				await DispatchDevToolsMouseClickAsync(cwv, point.X, point.Y);
			}
			await Task.Delay(3000);
		}
	}

	/// <summary>
	/// AES解密密码 - 使用机器相关密钥
	/// </summary>
	private static string DecryptPassword(string encryptedPassword)
	{
		return AccountSecretProtector.Unprotect(encryptedPassword);
	}

	/// <summary>
	/// AES加密密码 - 使用机器相关密钥
	/// </summary>
	private static string EncryptPassword(string password)
	{
		return AccountSecretProtector.Protect(password);
	}

	// ============================================================
	// v2.3.2 historical reconciliation recovery wiring
	// ============================================================

	/// <summary>
	/// Symbolically enters read-only capture mode for the bound attempt. The
	/// request patching pipeline observes the marker and stops mutating the
	/// outbound request stream so the chat page can be safely mirrored.
	/// </summary>
	internal static bool SetBrowserReadOnlyCaptureTarget(Microsoft.Web.WebView2.Core.CoreWebView2? cwv, string attemptIdentity)
	{
		if (cwv == null || string.IsNullOrWhiteSpace(attemptIdentity)) return false;
		// P0-2: actually persist the read-only capture binding so the request
		// patching pipeline suppresses mutation for this attempt. The binding
		// is what makes the read-only capture take effect.
		var ok = ReconciliationWiring.SetBrowserReadOnlyCaptureTarget(cwv, attemptIdentity);
		App.LogMessage("MainWindow.ReadOnlyCapture", $"SetBrowserReadOnlyCaptureTarget | attempt={attemptIdentity} | ReadOnlyCapture suppresses request patching");
		return ok;
	}

	/// <summary>
	/// Tracks which maintenance WebView2 (core) instance currently owns each
	/// account so read-only reconciliation capture can rebind after a refresh
	/// without disturbing the login pipeline.
	/// </summary>
	internal static bool RegisterMaintenanceCoreBinding(string accountId, Microsoft.Web.WebView2.Core.CoreWebView2? core)
	{
		if (string.IsNullOrWhiteSpace(accountId) || core == null) return false;
		ReconciliationWiring.TryRegisterMaintenanceCore(accountId, core);
		App.LogMessage("MainWindow.MaintenanceCore", $"maintenanceCoreAccountIds[core] = accountId | account={accountId}");
		return true;
	}

	/// <summary>
	/// Read-only scan of the bound chat page for video / media URLs. Only the
	/// strict chat URL bound to the task is queried; cross-account and
	/// cross-attempt URLs are ignored downstream.
	/// </summary>
	internal static Task<IReadOnlyList<string>> ScanExactBoundDolaMediaUrlsAsync(
		Microsoft.Web.WebView2.Core.CoreWebView2? cwv,
		string expectedChatUrl,
		string taskId,
		string shotId,
		int attempt,
		string attemptIdentity,
		string accountId,
		System.Threading.CancellationToken cancellationToken = default)
	{
		if (cwv == null
			|| string.IsNullOrWhiteSpace(expectedChatUrl)
			|| string.IsNullOrWhiteSpace(taskId)
			|| string.IsNullOrWhiteSpace(shotId)
			|| string.IsNullOrWhiteSpace(accountId))
		{
			return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
		}
		return ReconciliationWiring.ScanExactBoundDolaMediaUrlsAsync(
			cwv, expectedChatUrl,
			expected => string.Equals(expected, cwv.Source ?? "", StringComparison.OrdinalIgnoreCase),
			cancellationToken);
	}
}
