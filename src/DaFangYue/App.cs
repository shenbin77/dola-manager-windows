using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace DaFangYue;

public partial class App : Application
{
	public const string AppDataRootEnvironmentVariable = "DAFANGYUE_APPDATA_ROOT";

	// Tests and diagnostic tools must never write to the operator's production
	// profile.  A process-scoped override keeps every storage consumer on one
	// isolated root while production retains the original path by default.
	public static string AppDataDirectory
	{
		get
		{
			var configured = Environment.GetEnvironmentVariable(AppDataRootEnvironmentVariable);
			return string.IsNullOrWhiteSpace(configured)
				? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DaFangYue")
				: Path.GetFullPath(configured);
		}
	}

	public static string AccountsDataRoot => Path.Combine(AppDataDirectory, "WebView2", "Accounts");

	public static string LogPath => Path.Combine(AppDataDirectory, "app.log");
	private const long MaxLogFileBytes = 10L * 1024 * 1024;
	private const int MaxLogBackups = 4;

	// [新增] 单实例互斥体
	private static Mutex? _mutex;
	private static bool _ownsMutex;
	public const string MutexName = @"Global\DaFangYue_SingleInstance_Mutex";
	internal static bool IsRetryLoginOnly { get; private set; }

	protected override void OnStartup(StartupEventArgs e)
	{
		// [新增] 检查是否已有实例在运行
		if (e.Args.Any(arg => string.Equals(arg, "--retry-dola-logins", StringComparison.OrdinalIgnoreCase)))
		{
			IsRetryLoginOnly = true;
			ShutdownMode = ShutdownMode.OnExplicitShutdown;
			Directory.CreateDirectory(AppDataDirectory);
			Directory.CreateDirectory(AccountsDataRoot);
			base.OnStartup(e);
			_ = Dispatcher.InvokeAsync(async () =>
			{
				var exitCode = await RunDolaLoginRetryModeAsync(e.Args);
				Shutdown(exitCode);
			});
			return;
		}

		_mutex = new Mutex(true, MutexName, out bool createdNew);
		if (!createdNew)
		{
			// 已有实例在运行，激活已有实例并退出
			_mutex.Dispose();
			_mutex = null;
			MessageBox.Show("豆包DOLA多开管理器已经在运行中！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
			Shutdown();
			return;
		}
		_ownsMutex = true;

		Directory.CreateDirectory(AppDataDirectory);
		Directory.CreateDirectory(AccountsDataRoot);

		base.DispatcherUnhandledException += (_, args) =>
		{
			LogException("DispatcherUnhandledException", args.Exception);
			args.Handled = true;
		};

		AppDomain.CurrentDomain.UnhandledException += (_, args) =>
		{
			if (args.ExceptionObject is Exception ex) LogException("UnhandledException", ex);
		};

		System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
		{
			LogException("UnobservedTaskException", args.Exception);
			args.SetObserved();
		};

		base.OnStartup(e);
	}

	private static async Task<int> RunDolaLoginRetryModeAsync(string[] args)
	{
		var ids = args
			.SkipWhile(arg => !string.Equals(arg, "--retry-dola-logins", StringComparison.OrdinalIgnoreCase))
			.Skip(1)
			.Where(arg => !string.IsNullOrWhiteSpace(arg))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

		if (ids.Count == 0)
		{
			LogMessage("RetryLoginMode", "No account ids supplied.");
			return 64;
		}

		MainWindow? window = null;
		try
		{
			window = new MainWindow
			{
				ShowInTaskbar = false,
				WindowStartupLocation = WindowStartupLocation.Manual,
				Left = -20000,
				Top = -20000,
				Width = 1280,
				Height = 900
			};
			window.Show();
			await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
			window.InitializeForLoginRetryOnly();

			var accounts = window.GetAccountsList()
				.Where(account => ids.Contains(account.Id, StringComparer.OrdinalIgnoreCase))
				.ToList();
			var missing = ids.Except(accounts.Select(account => account.Id), StringComparer.OrdinalIgnoreCase).ToList();
			if (missing.Count > 0)
				LogMessage("RetryLoginMode", "Missing accounts: " + string.Join(", ", missing));

			var entries = accounts.Select(account => (
				account.Type,
				IdentifierForRetry(account),
				password: "",
				verificationUrl: "",
				recoveryEmail: account.RecoveryEmail
			)).ToList();

			LogMessage("RetryLoginMode", $"Starting retry login for {entries.Count}/{ids.Count} accounts.");
			var summary = await window.BatchLoginImportedAccountsAsync(
				entries,
				showSummaryDialog: false,
				progress: (completed, total) => LogMessage("RetryLoginMode", $"Progress {completed}/{total}"));
			LogMessage("RetryLoginMode", $"Finished retry login: success={summary.LoginSucceeded} failed={summary.LoginFailed} total={summary.Total}");
			return summary.LoginFailed == 0 && missing.Count == 0 ? 0 : 2;
		}
		catch (Exception ex)
		{
			LogException("RetryLoginMode", ex);
			return 1;
		}
		finally
		{
			try { window?.Close(); } catch { }
		}
	}

	private static string IdentifierForRetry(AccountInfo account)
	{
		var name = account.Name?.Trim() ?? "";
		var marker = " - ";
		var markerIndex = name.LastIndexOf(marker, StringComparison.Ordinal);
		if (markerIndex >= 0)
		{
			var candidate = name[(markerIndex + marker.Length)..].Trim();
			if (candidate.Contains('@')) return candidate;
		}
		if (name.Contains('@')) return name;

		const string prefix = "dola-";
		const string suffix = "-com";
		if (account.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
			&& account.Id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
		{
			var body = account.Id[prefix.Length..^suffix.Length];
			var firstDash = body.IndexOf('-');
			if (firstDash > 0 && firstDash < body.Length - 1)
				return body[..firstDash] + "@" + body[(firstDash + 1)..].Replace('-', '.') + ".com";
		}

		return account.Id;
	}

	protected override void OnExit(ExitEventArgs e)
	{
		// [新增] 释放互斥体
		if (_ownsMutex)
		{
			_mutex?.ReleaseMutex();
			_ownsMutex = false;
		}
		_mutex?.Dispose();
		_mutex = null;
		base.OnExit(e);
	}

	public static void LogException(string context, Exception ex) => LogMessage(context, ex.ToString());

	public static void LogMessage(string context, string message)
	{
		try
		{
			var safeMessage = SensitiveLogPolicy.Redact(message);
			var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}{Environment.NewLine}{safeMessage}{Environment.NewLine}{new string('-', 80)}{Environment.NewLine}";
			RollingLogFile.Append(LogPath, entry, MaxLogFileBytes, MaxLogBackups);
		}
		catch (Exception ex) 
		{ 
			// 日志写入失败时静默处理，避免递归
			System.Diagnostics.Debug.WriteLine($"Log write failed: {ex.Message}");
		}
	}
}
