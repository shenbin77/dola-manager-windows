using System;
using System.Collections.Specialized;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

/// <summary>
/// 内置HTTP API服务器 - 供视频流水线调用
/// </summary>
public class ApiServer : IDisposable
{
    private HttpListener? _listener;
    private readonly MainWindow _window;
    private readonly TaskScheduler _scheduler;
    private readonly string _apiKey;
    private bool _isRunning;
    private static readonly object VideoVerificationCacheGate = new();
    private static readonly Dictionary<string, VideoVerificationDto> VideoVerificationCache = new(StringComparer.OrdinalIgnoreCase);

    public int Port { get; set; } = 18763;
    public string ApiKey => _apiKey;
    public bool IsRunning => _isRunning;

    public static bool SecureApiKeysEqual(string? providedApiKey, string expectedApiKey)
    {
        if (providedApiKey is null || expectedApiKey is null)
            return false;

        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(providedApiKey));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expectedApiKey));
        return CryptographicOperations.FixedTimeEquals(providedHash, expectedHash);
    }

    public static string FormatServiceStatus(bool canUseApi, bool isRunning, int? port)
    {
        if (!canUseApi) return "API：未启动（本地服务不可用）";
        if (isRunning && port is > 0) return $"API：已启动（localhost:{port.Value}）";
        return "API：未启动（端口不可用或启动失败）";
    }

    public ApiServer(MainWindow window, TaskScheduler scheduler)
    {
        _window = window;
        _scheduler = scheduler;
        _apiKey = GenerateApiKey();
    }

    /// <summary>
    /// 生成API Key
    /// </summary>
    private string GenerateApiKey()
    {
        // 从配置文件读取或生成新的
        var configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DaFangYue",
            "api.config.json");

        var configDir = Path.GetDirectoryName(configPath);
        if (!string.IsNullOrEmpty(configDir)) Directory.CreateDirectory(configDir);

        if (File.Exists(configPath))
        {
            try
            {
                var config = JsonSerializer.Deserialize<ApiConfig>(
                    File.ReadAllText(configPath, Encoding.UTF8));
                if (config?.Port is > 0 and < 65536)
                    Port = config.Port;
                if (!string.IsNullOrEmpty(config?.ApiKey))
                {
                    var apiKey = LocalSecretStore.Unprotect(config.ApiKey, out var needsRewrite);
                    if (!string.IsNullOrEmpty(apiKey))
                    {
                        if (needsRewrite)
                            SaveApiConfig(configPath, apiKey);
                        return apiKey;
                    }
                }
            }
                        catch (Exception ex) 
            { 
                App.LogException("ApiServer.LoadOrCreateApiKey", ex);
            }
        }

        // 生成新的API Key
        var key = $"dfy_{Guid.NewGuid():N}";
        SaveApiConfig(configPath, key);
        
        return key;
    }

    /// <summary>
    /// 启动API服务器
    /// </summary>
    public void Start()
    {
        if (_isRunning) return;

        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://localhost:{Port}/");
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        
        try
        {
            _listener.Start();
            _isRunning = true;
            
            _ = Task.Run(ProcessRequestsAsync);
            
            App.LogMessage("ApiServer", $"API服务器已启动: http://localhost:{Port}/");
            App.LogMessage("ApiServer", "API Key已生成/加载，调用时请使用 X-API-Key 请求头。");
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.Start", ex);
        }
    }

    public void Stop()
    {
        _isRunning = false;
        _listener?.Stop();
        _listener?.Close();
        App.LogMessage("ApiServer", "API服务器已停止");
    }

    private async Task ProcessRequestsAsync()
    {
        while (_isRunning && _listener != null)
        {
            try
            {
                var context = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleRequestAsync(context));
            }
            catch (Exception ex) when (_isRunning)
            {
                App.LogException("ApiServer.Process", ex);
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;

        // CORS: keep the local API private by default. Browser clients must use an allowed local origin.
        var origin = request.Headers["Origin"];
        if (IsAllowedLocalOrigin(origin))
            response.Headers.Add("Access-Control-Allow-Origin", origin);
        response.Headers.Add("Access-Control-Allow-Methods", "GET, POST, PUT, DELETE, OPTIONS");
        response.Headers.Add("Access-Control-Allow-Headers", "Content-Type, X-API-Key");

        if (request.HttpMethod == "OPTIONS")
        {
            response.StatusCode = 200;
            response.Close();
            return;
        }

        bool responded = false;
        try
        {
            var path = request.Url?.AbsolutePath ?? "";
            var isHealthCheck = request.HttpMethod == "GET"
                && (path == "/api/v1/health" || path == "/api/v1/status");
            if (isHealthCheck)
            {
                await WriteJsonResponseAsync(response, await GetStatusAsync());
                return;
            }

            // 验证API Key
            var apiKey = request.Headers["X-API-Key"];
            if (!SecureApiKeysEqual(apiKey, _apiKey))
            {
                await WriteJsonResponseAsync(response, new { success = false, error = "无效的API Key" }, 401);
                return;
            }

            var body = await ReadRequestBodyAsync(request);

            // 解析路径参数（如 /api/v1/accounts/xxx）
            var pathSegments = path.Trim('/').Split('/');

            // 早期分支：GET /api/v1/tasks/{id}/video — 流式返回任务生成的 mp4 文件，支持 Range 请求（206）。
            // 必须早于 switch 表达式，因为该端点直接写 OutputStream 而非返回 JSON object。
            if (request.HttpMethod == "GET"
                && pathSegments.Length == 5
                && string.Equals(pathSegments[0], "api", StringComparison.OrdinalIgnoreCase)
                && string.Equals(pathSegments[1], "v1", StringComparison.OrdinalIgnoreCase)
                && string.Equals(pathSegments[2], "tasks", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(pathSegments[3])
                && string.Equals(pathSegments[4], "video", StringComparison.OrdinalIgnoreCase))
            {
                var videoTaskId = pathSegments[3];
                await GetTaskVideoAsync(videoTaskId, request, response);
                responded = true;
                return;
            }

            var isAccountsPath = path.StartsWith("/api/v1/accounts");
            var isTasksPath = path.StartsWith("/api/v1/tasks");
            // 排除已知子路由，避免把 login-audit / batch-login / auto-login / refresh-session 当成 accountId
            var knownAccountSubRoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "import", "login-audit", "batch-open", "batch-login", "auto-login", "refresh-session"
            };
            var accountIdFromPath = (isAccountsPath && pathSegments.Length >= 4 && !knownAccountSubRoutes.Contains(pathSegments[3]))
                ? pathSegments[3]
                : null;
            
            // POST 添加账号 vs GET 获取列表
            var isPostAccount = request.HttpMethod == "POST" && path == "/api/v1/accounts";
            var isPutAccount = request.HttpMethod == "PUT" && isAccountsPath && accountIdFromPath != null;
            var isDeleteAccount = request.HttpMethod == "DELETE" && isAccountsPath && accountIdFromPath != null;
            var isGetAccountDetail = request.HttpMethod == "GET" && isAccountsPath && accountIdFromPath != null && !path.EndsWith("/status");
            var isGetAccountStatus = request.HttpMethod == "GET" && isAccountsPath && accountIdFromPath != null && path.EndsWith("/status");
            var isPostTaskCancel = request.HttpMethod == "POST" && path == "/api/v1/tasks/cancel";
            var isPostTaskRetry = request.HttpMethod == "POST" && path == "/api/v1/tasks/retry";
            var isPostExecutionQualify = request.HttpMethod == "POST" && path == "/api/v1/execution/qualify";
            var isPostSystemShutdown = request.HttpMethod == "POST" && path == "/api/v1/system/shutdown";
            var isGetMaterialsList = request.HttpMethod == "GET" && path == "/api/v1/materials/list";
            var isGetMaterialsSummary = request.HttpMethod == "GET" && path == "/api/v1/materials/summary";
            var isPostMaterialMark = request.HttpMethod == "POST" && path == "/api/v1/materials/mark-regeneration";
            var isPostMaterialRequeue = request.HttpMethod == "POST" && path == "/api/v1/materials/requeue";
            var isPostMaterialHide = request.HttpMethod == "POST" && path == "/api/v1/materials/hide";
            var isPostAssetsValidate = request.HttpMethod == "POST" && path == "/api/v1/assets/validate";
            var isGetReconciliationRecoveryPreview = request.HttpMethod == "GET"
                && path == "/api/v1/tasks/reconciliation-recovery";
            var isPostReconciliationRecoveryApply = request.HttpMethod == "POST"
                && path == "/api/v1/tasks/reconciliation-recovery";
            
            var result = path switch
            {
                "/api/v1/health" => await GetStatusAsync(),
                "/api/v1/status" => await GetStatusAsync(),
                "/api/v1/accounts" when !isPostAccount => await GetAccountsAsync(),
                "/api/v1/accounts" when isPostAccount => await AddAccountAsync(body),
                "/api/v1/accounts/import" => await ImportAccountsAsync(body),
                "/api/v1/accounts/login-audit" => await GetLoginAuditAsync(),
                "/api/v1/accounts/batch-open" => await BatchOpenAsync(body),
                "/api/v1/accounts/batch-login" => await BatchLoginAsync(body),
                "/api/v1/accounts/auto-login" => await AutoLoginAsync(body),
                "/api/v1/accounts/refresh-session" => await RefreshSessionAsync(body),
                _ when isGetAccountDetail => await GetAccountDetailAsync(accountIdFromPath),
                _ when isGetAccountStatus => await GetAccountStatusAsync(accountIdFromPath),
                _ when isPutAccount => await UpdateAccountAsync(body),
                _ when isDeleteAccount => await DeleteAccountAsync(
                    accountIdFromPath!,
                    bool.TryParse(request.QueryString["deleteBrowserData"], out var deleteBrowserData) && deleteBrowserData,
					bool.TryParse(request.QueryString["allowPolicyBlocked"], out var allowPolicyBlocked) && allowPolicyBlocked),
                "/api/v1/tasks/submit" => await SubmitTaskAsync(body),
                "/api/v1/tasks/status" => await GetTaskStatusAsync(request.QueryString),
                _ when isPostTaskCancel => await CancelTaskAsync(body),
                _ when isPostTaskRetry => await RetryTaskAsync(body),
                _ when isPostExecutionQualify => await QualifyExecutionConcurrencyAsync(body),
                _ when isPostSystemShutdown => await ShutdownAsync(),
                "/api/v1/tasks/list" => await GetTaskListAsync(request.QueryString),
                "/api/v1/media/list" => await GetMediaListAsync(),
				_ when isGetReconciliationRecoveryPreview => await PreviewHistoricalReconciliationRecovery(
					ExtractExplicitTaskIds(request.QueryString)),
                _ when isPostReconciliationRecoveryApply => await ApplyHistoricalReconciliationRecovery(body),
                _ when isGetMaterialsList => await GetMaterialListAsync(request.QueryString),
                _ when isGetMaterialsSummary => await GetMaterialSummaryAsync(),
                _ when isPostMaterialMark => await MarkMaterialRegenerationAsync(body),
                _ when isPostMaterialRequeue => await RequeueMaterialAsync(body),
                _ when isPostMaterialHide => await HideMaterialsAsync(body),
                _ when isPostAssetsValidate => await ValidateAssetsAsync(body),
                "/api/v1/quota" => await GetQuotaAsync(),
                "/api/v1/quota/reset-stale-zero" => await ResetStaleQuotaZeroAsync(body),
                _ => new { success = false, error = "未知的API端点" }
            };

            await WriteJsonResponseAsync(response, result);
            responded = true;
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.Handle", ex);
            // [修复#8] 仅当尚未成功响应时才回写 500，避免对 response 二次 Close 抛异常
            // [P1-5] 错误文本必须经 JsonSafeErrorText,防止 innerException 堆栈/DOM 原文泄漏
            if (!responded)
            {
                try
                {
                    await WriteJsonResponseAsync(response, new
                    {
                        success = false,
                        error = TaskScheduler.JsonSafeErrorText(ex.Message),
                        errorStructure = BuildSafeErrorStructure(ex.Message, fallbackStep: "unhandled_exception")
                    }, 500);
                }
                catch (Exception ex2)
                {
                    App.LogException("ApiServer.Handle.ErrorResponse", ex2);
                }
            }
        }
    }

    // ========== API端点实现 ==========

    private Task<object> ShutdownAsync()
    {
        var running = _scheduler.RunningExecutionCount;
        var pending = _scheduler.PendingCount;
        var awaiting = _scheduler.AwaitingReconciliationCount;
        if (running > 0 || pending > 0 || awaiting > 0 || _window.IsLoginOperationActive)
        {
            return Task.FromResult<object>(new
            {
                success = false,
                error = "manager_busy",
                running,
                pending,
                awaiting,
                loginMaintenanceActive = _window.IsLoginOperationActive
            });
        }

        App.LogMessage("ApiServer.Shutdown", "收到本机安全关闭请求，当前无活动任务");
        _window.Dispatcher.BeginInvoke(new Action(() => System.Windows.Application.Current.Shutdown()));
        return Task.FromResult<object>(new { success = true, status = "shutting_down" });
    }

    /// <summary>
    /// 获取系统状态
    /// </summary>
    private async Task<object> GetStatusAsync()
    {
        return await _window.Dispatcher.InvokeAsync(() =>
        {
            var accounts = _window.GetAccountsList();
            var ledger = _window.GetQuotaLedger();
            var dolaAudit = accounts
                .Where(a => a.Type == AccountType.Dola)
                .Select(a => AnalyzeAccountLoginReadiness(a, ledger))
                .ToList();
            var factoryCapacity = BuildFactoryAccountCapacity(dolaAudit);
            var now = DateTime.Now;
            var tasks = _scheduler.Tasks.ToList();
            var activeTasks = tasks
                .Where(t => t.Status is TaskStatus.Pending or TaskStatus.Running or TaskStatus.Retrying or TaskStatus.AwaitingReconciliation)
                .OrderByDescending(t => t.Status == TaskStatus.Running)
                .ThenByDescending(t => t.Status == TaskStatus.Retrying)
                .ThenByDescending(t => t.Status == TaskStatus.AwaitingReconciliation)
                .ThenBy(t => t.CreatedTime)
                .Select(BuildTaskSummary)
                .ToList();

            return new
            {
                success = true,
                status = "running",
                version = GetAppVersion(),
                accounts = accounts.Count,
				onlineAccounts = accounts.Count(a => a.IsOnline),
				loginReadyAccounts = dolaAudit.Count(i => i.CachedOnline),
				schedulableAccounts = dolaAudit.Count(i => i.CanSchedule),
				freshOnlineAccounts = accounts.Count(a => a.HasFreshLoginEvidence),
				cachedOnlineAccounts = accounts.Count(a => a.IsOnline),
				staleCachedOnlineAccounts = accounts.Count(a => a.IsOnline && !a.HasFreshLoginEvidence),
                accountHealth = new
                {
                    platform = "Dola",
                    total = dolaAudit.Count,
                    loginReady = dolaAudit.Count(i => i.CachedOnline),
                    freshLogin = dolaAudit.Count(i => i.LoginEvidenceFresh),
                    quotaSchedulable = dolaAudit.Count(i => i.CanSchedule),
                    factoryConfirmedUsable = factoryCapacity.ConfirmedUsable,
                    factoryAttemptable = factoryCapacity.Attemptable,
                    factoryCapacity,
                    quotaBlocked = dolaAudit.Count(i => i.Status == "online_no_quota"),
                    quotaBlockedByLedger = dolaAudit.Count(i => i.Status == "online_no_quota" && i.LedgerExhausted),
                    quotaBlockedByPlatform = dolaAudit.Count(i => i.Status == "online_no_quota" && i.QuotaBlockedByPlatform),
                    quotaBlockedByCache = dolaAudit.Count(i => i.Status == "online_no_quota" && i.QuotaBlockedByCache),
                    quotaBlockedReasons = dolaAudit
                        .Where(i => i.Status == "online_no_quota")
                        .GroupBy(i => string.IsNullOrWhiteSpace(i.QuotaBlockedReason) ? "unknown" : i.QuotaBlockedReason)
                        .ToDictionary(g => g.Key, g => g.Count()),
                    autoLoginPossible = dolaAudit.Count(i => i.Status == "auto_login_possible")
                },
                pending = tasks.Count(t => t.Status == TaskStatus.Pending),
                running = tasks.Count(t => t.Status == TaskStatus.Running),
                retrying = tasks.Count(t => t.Status == TaskStatus.Retrying),
                awaitingReconciliation = tasks.Count(t => t.Status == TaskStatus.AwaitingReconciliation),
                activeTasks,
                completedToday = tasks.Count(t => t.Status == TaskStatus.Completed && t.CompletedTime.HasValue && t.CompletedTime.Value.Date == now.Date),
                failedToday = tasks.Count(t => t.Status == TaskStatus.Failed && t.CompletedTime.HasValue && t.CompletedTime.Value.Date == now.Date),
                pendingTasks = _scheduler.PendingCount,
                awaitingReconciliationTasks = _scheduler.AwaitingReconciliationCount,
                completedTasks = _scheduler.CompletedCount,
                execution = new
                {
                    configuredMaxConcurrency = _scheduler.MaxConcurrentTasks,
                    effectiveMaxConcurrency = _scheduler.EffectiveMaxConcurrentTasks,
                    runningCount = _scheduler.RunningExecutionCount,
                    leasedAccountCount = _scheduler.LeasedAccountCount,
                    loginMaintenanceActive = _window.IsLoginOperationActive,
                    loginConcurrency = 1,
                    loginIsolationMode = "account_lease_background_webview",
                    riskMode = _scheduler.ExecutionRiskMode,
                    downgradeReason = _scheduler.ExecutionDowngradeReason,
                    workers = _scheduler.GetWorkerRuntimeSnapshot(
                        _window.IsLoginOperationActive,
                        _window.LoginOperationQueueLength)
                }
            };
        });
    }

    /// <summary>
    /// 刷新账号会话状态：对每个 DOLA 账号执行真实页面检测，更新 LoginState
    /// </summary>
    internal Task<object> RefreshSessionAsync(string body) =>
        _window.RunLoginOperationAsync(() => RefreshSessionCoreAsync(body));

    private async Task<object> RefreshSessionCoreAsync(string body)
    {
        try
        {
            // 解析可选的 accountIds 列表
            List<string>? requestedIds = null;
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var ids = GetStringList(doc.RootElement, "accountIds", "account_ids");
                    if (ids != null && ids.Count > 0) requestedIds = ids;
                }
                catch { /* 忽略解析错误，默认检测全部 */ }
            }

            var accounts = await _window.Dispatcher.InvokeAsync(() =>
            {
                var all = _window.GetAccountsList().Where(a => a.Type == AccountType.Dola).ToList();
                if (requestedIds != null)
                    all = all.Where(a => requestedIds.Contains(a.Id)).ToList();
                return all;
            });

            var onlineCount = 0;
            var results = new List<object>();
            const string dolaChatUrl = "https://www.dola.com/chat/";

            foreach (var account in accounts)
            {
				var maintenanceOperationId = $"login-{Guid.NewGuid():N}";
				if (!_scheduler.TryAcquireMaintenanceLease(account.Id, maintenanceOperationId))
				{
					results.Add(new
					{
						accountId = account.Id,
						email = ExtractEmailFromAccount(account),
						name = account.Name,
						previousLoginState = account.LoginState.ToString(),
						realLoginState = account.LoginState.ToString(),
						classification = "deferred_production_active",
						sessionOnly = false,
						changed = false,
						reason = "account_lease_busy",
						pageUrl = "",
						pageTitle = "",
						hasPassword = account.HasPassword,
						checkedAt = ""
					});
					continue;
				}

                try
                {
                    DolaSessionResult? sessionResult = null;

                    // 注意：Dispatcher.InvokeAsync(async()=>...) 返回 DispatcherOperation<Task>，
                    // 第一次 await 得到内部 Task，需要第二次 await 才能等内部异步工作完成。
                    var innerTask = await _window.Dispatcher.InvokeAsync(() =>
						_window.RunWithMaintenanceBrowserAsync<object?>(account, async core =>
					{
                        var currentUrl = core.Source?.ToString() ?? "";
                        if (!currentUrl.Contains("dola.com/chat", StringComparison.OrdinalIgnoreCase))
                        {
                            core.Navigate(dolaChatUrl);
                            await Task.Delay(3000);
                        }

						// 3. 多次采样真实会话状态，避免 SPA 刚恢复时短暂显示登录按钮造成误判。
						var sharedSessionResult = await global::DaFangYue.DolaSessionDetector.CheckDolaSessionStableAsync(core);
						sessionResult = new DolaSessionResult((DolaSessionCheck)(int)sharedSessionResult.Check, sharedSessionResult.Detail, sharedSessionResult.PageUrl, sharedSessionResult.PageTitle);
						return null;
					}));
                    await innerTask; // 等待内部异步工作完成

                    if (sessionResult == null)
                    {
                        account.LastCheckedAt = DateTime.Now;
                        results.Add(new
                        {
                            accountId = account.Id,
                            email = ExtractEmailFromAccount(account),
                            name = account.Name,
                            previousLoginState = account.LoginState.ToString(),
                            realLoginState = account.LoginState.ToString(),
                            classification = "unknown_detect_failed",
                            sessionOnly = false,
                            changed = false,
                            reason = "core_unavailable",
                            pageUrl = "",
                            pageTitle = "",
                            hasPassword = account.HasPassword,
                            checkedAt = account.LastCheckedAt.Value.ToString("yyyy-MM-ddTHH:mm:sszzz")
                        });
                        continue;
                    }

                    var oldState = account.LoginState;
                    var hasPassword = account.HasPassword;
                    var check = sessionResult.Check;

                    // 4. 根据检测结果 + 密码信息确定最终分类
                    var classification = check switch
                    {
						DolaSessionCheck.SessionAlive or DolaSessionCheck.SessionOnly =>
							AccountStorageProtection.IsSessionOnly(account) ? "session_only" : "session_alive",
                        DolaSessionCheck.ManualRequired => "manual_required",
                        DolaSessionCheck.LoggedOut => hasPassword ? "reloginable" : "dead",
                        DolaSessionCheck.Dead => "dead",
                        _ => "unknown"
                    };

                    // 5. 更新账号登录状态（只读检测，不清 cookie/profile）
					if (check == DolaSessionCheck.SessionAlive || check == DolaSessionCheck.SessionOnly)
					{
						account.MarkLoginVerified(DateTime.Now);
                        account.ClearAutoLoginBlock();
                        onlineCount++;
                    }
                    else if (check == DolaSessionCheck.LoggedOut || check == DolaSessionCheck.Dead)
                    {
                        account.LoginState = AccountLoginState.LoggedOut;
                    }
                    // ManualRequired 和 Unknown 不改变状态

                    account.LastCheckedAt = DateTime.Now;

                    results.Add(new
                    {
                        accountId = account.Id,
                        email = ExtractEmailFromAccount(account),
                        name = account.Name,
                        previousLoginState = oldState.ToString(),
                        realLoginState = account.LoginState.ToString(),
                        classification,
                        sessionOnly = classification == "session_only",
                        changed = oldState != account.LoginState,
                        reason = sessionResult.Detail,
                        pageUrl = sessionResult.PageUrl,
                        pageTitle = sessionResult.PageTitle,
                        hasPassword,
                        checkedAt = account.LastCheckedAt.Value.ToString("yyyy-MM-ddTHH:mm:sszzz")
                    });
                }
                catch (Exception ex)
                {
                    account.LastCheckedAt = DateTime.Now;
                    results.Add(new
                    {
                        accountId = account.Id,
                        email = ExtractEmailFromAccount(account),
                        name = account.Name,
                        previousLoginState = account.LoginState.ToString(),
                        realLoginState = account.LoginState.ToString(),
                        classification = "unknown_detect_failed",
                        sessionOnly = false,
                        changed = false,
                        reason = $"error: {ex.Message}",
                        pageUrl = "",
                        pageTitle = "",
                        hasPassword = account.HasPassword,
                        checkedAt = account.LastCheckedAt.Value.ToString("yyyy-MM-ddTHH:mm:sszzz")
                    });
                }
				finally
				{
					_scheduler.ReleaseMaintenanceLease(account.Id, maintenanceOperationId);
				}
            }

            await _window.Dispatcher.InvokeAsync(() => _window.SaveSettings());

            App.LogMessage("ApiServer.RefreshSession", $"会话检测完成: {onlineCount}/{accounts.Count} 在线");

            return new
            {
                success = true,
                checkedCount = accounts.Count,
                onlineCount,
                results
            };
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.RefreshSession", ex);
            return new { success = false, error = ex.Message };
        }
    }

    /// <summary>
    /// 获取账号列表（含CDP端口和验证码链接信息）
    /// </summary>
    private async Task<object> GetAccountsAsync()
    {
        return await _window.Dispatcher.InvokeAsync(() =>
        {
            _window.NormalizeDailyQuotaStates();
            var allAccounts = _window.GetAccountsList();
            var quotaLedger = _window.GetQuotaLedger();
            var accounts = allAccounts.Select((a, idx) =>
            {
                var quotaSnapshot = a.Type == AccountType.Dola
                    ? quotaLedger.ResolvePresentationSnapshot(a.Id, a.PlatformRemainingQuota, a.DolaQuotaConfirmedAt, a.DolaQuotaSource)
                    : new QuotaPresentationSnapshot(a.PlatformRemainingQuota, "platform_cached", a.PlatformRemainingQuota >= 0 ? "stale" : "unknown", null, null);
                var readiness = a.Type == AccountType.Dola
                    ? AnalyzeAccountLoginReadiness(a, quotaLedger)
                    : null;
                return new
                {
                id = a.Id,
                name = a.Name,
                type = a.Type.ToString(),
					isOnline = a.IsOnline,
					cachedOnline = a.IsOnline,
					freshOnline = a.HasFreshLoginEvidence,
					loginEvidenceFresh = a.HasFreshLoginEvidence,
                remainingQuota = quotaSnapshot.Remaining,
                platformRemainingQuota = a.PlatformRemainingQuota,
                ledgerRemainingQuota = a.Type == AccountType.Dola
                    ? ResolveLedgerPresentationRemaining(quotaLedger, a, quotaSnapshot)
                    : -1,
                ledgerExhausted = a.Type == AccountType.Dola && quotaLedger.IsExhaustedToday(a.Id),
                quotaSource = quotaSnapshot.Source,
                quotaConfidence = quotaSnapshot.Confidence,
                quotaCheckedAt = quotaSnapshot.CheckedAt?.ToString("yyyy-MM-ddTHH:mm:sszzz") ?? "",
                factoryCanUse = readiness?.FactoryCanUse ?? false,
                factoryCanAttempt = readiness?.FactoryCanAttempt ?? false,
                factoryUseConfidence = readiness?.FactoryUseConfidence ?? "not_dola",
                factoryRequiredQuotaUnits = readiness?.FactoryRequiredQuotaUnits ?? QuotaConfig.UnitCostPerGeneration,
                generationSlotsRemaining = a.Type == AccountType.Dola
                    ? ToGenerationSlots(quotaSnapshot.Remaining)
                    : a.PlatformRemainingQuota,
                cdpPort = 18790 + idx,  // CDP调试端口
                hasPassword = a.HasPassword,
                hasVerificationUrl = a.HasVerificationUrl,
                verificationUrl = a.VerificationUrl ?? "",
                loginState = a.LoginState.ToString(),
                classification = a.LifecycleClassification,
                sessionOnly = AccountStorageProtection.IsSessionOnly(a),
                lastCheckedAt = a.LastCheckedAt?.ToString("yyyy-MM-ddTHH:mm:sszzz") ?? "",
                profileProtected = true,
                autoLoginBlockedReason = a.AutoLoginBlockedReason ?? "",
                autoLoginBlockedAt = a.AutoLoginBlockedAt?.ToString("yyyy-MM-ddTHH:mm:sszzz") ?? "",
                autoLoginCooldownUntil = a.AutoLoginCooldownUntil?.ToString("yyyy-MM-ddTHH:mm:sszzz") ?? ""
                };
            }).ToList();

            return new { success = true, accounts };
        });
    }

    private async Task<object> GetLoginAuditAsync()
    {
        return await _window.Dispatcher.InvokeAsync(() =>
        {
            var quotaLedger = _window.GetQuotaLedger();
            var items = _window.GetAccountsList()
                .Where(a => a.Type == AccountType.Dola)
                .Select(a =>
                {
	var item = AnalyzeAccountLoginReadiness(a, quotaLedger);
                    // 注入 ledger 数据
                    var snapshot = quotaLedger.ResolvePresentationSnapshot(a.Id, a.PlatformRemainingQuota, a.DolaQuotaConfirmedAt, a.DolaQuotaSource);
                    item.LedgerRemainingQuota = ResolveLedgerPresentationRemaining(quotaLedger, a, snapshot);
                    item.LedgerUsedCount = quotaLedger.GetTodayUsedCount(a.Id);
                    item.LedgerExhausted = quotaLedger.IsExhaustedToday(a.Id);
                    item.RawRemainingQuota = a.PlatformRemainingQuota;
                    item.QuotaSource = snapshot.Source;
                    item.QuotaConfidence = snapshot.Confidence;
                    item.GenerationSlotsRemaining = ToGenerationSlots(item.RemainingQuota);
                    item.ProfileProtected = true;
                    // 注入最后检测时间
                    item.LastCheckedAt = a.LastCheckedAt?.ToString("yyyy-MM-ddTHH:mm:sszzz") ?? "";
                    return item;
                })
                .ToList();
            var factoryCapacity = BuildFactoryAccountCapacity(items);

            return new
            {
                success = true,
                source = "manager",
                platform = "Dola",
                total = items.Count,
                loginReady = items.Count(i => i.CachedOnline),
                freshLogin = items.Count(i => i.LoginEvidenceFresh),
                usable = items.Count(i => i.Status == "usable_for_generation"),
				schedulable = items.Count(i => i.CanSchedule),
                quotaSchedulable = items.Count(i => i.CanSchedule),
                factoryConfirmedUsable = factoryCapacity.ConfirmedUsable,
                factoryAttemptable = factoryCapacity.Attemptable,
                factoryCapacity,
				preflightRequired = items.Count(i => i.PreflightRequired),
                onlineNoQuota = items.Count(i => i.Status == "online_no_quota"),
                quotaBlocked = items.Count(i => i.Status == "online_no_quota"),
                quotaBlockedByLedger = items.Count(i => i.Status == "online_no_quota" && i.LedgerExhausted),
                quotaBlockedByPlatform = items.Count(i => i.Status == "online_no_quota" && i.QuotaBlockedByPlatform),
                quotaBlockedByCache = items.Count(i => i.Status == "online_no_quota" && i.QuotaBlockedByCache),
                quotaBlockedReasons = items
                    .Where(i => i.Status == "online_no_quota")
                    .GroupBy(i => string.IsNullOrWhiteSpace(i.QuotaBlockedReason) ? "unknown" : i.QuotaBlockedReason)
                    .ToDictionary(g => g.Key, g => g.Count()),
                autoLoginPossible = items.Count(i => i.Status == "auto_login_possible"),
                manualLoginRequired = items.Count(i => i.Status == "manual_login_required"),
                missingLoginMaterial = items.Count(i => i.Status == "missing_login_material"),
                unknownQuota = items.Count(i => i.RemainingQuota < 0),
                items
            };
        });
    }

    private async Task<object> ResetStaleQuotaZeroAsync(string body)
    {
        return await _window.Dispatcher.InvokeAsync<object>(() =>
        {
            var dryRun = false;
            List<string>? requestedIds = null;
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    requestedIds = GetStringList(doc.RootElement, "accountIds", "account_ids", "ids");
                    if (doc.RootElement.TryGetProperty("dryRun", out var dryRunValue)
                        && dryRunValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        dryRun = dryRunValue.GetBoolean();
                }
                catch
                {
                    return new { success = false, error = "invalid_json_body" };
                }
            }

            var requested = requestedIds == null
                ? null
                : new HashSet<string>(requestedIds, StringComparer.OrdinalIgnoreCase);
            var ledger = _window.GetQuotaLedger();
            var items = new List<object>();
            var clearedCount = 0;
            var minimumAge = TimeSpan.FromHours(2);

            foreach (var account in _window.GetAccountsList().Where(a => a.Type == AccountType.Dola))
            {
                if (requested != null && !requested.Contains(account.Id)) continue;
                var snapshot = ledger.ResolvePresentationSnapshot(
                    account.Id,
                    account.PlatformRemainingQuota,
                    account.DolaQuotaConfirmedAt,
                    account.DolaQuotaSource);
                var likelyFalsePositive = ledger.CanClearLikelyFalsePositiveExhaustion(account.Id);
                var clearable = (snapshot.Remaining == 0
                        && string.Equals(snapshot.Source, "quota_event", StringComparison.OrdinalIgnoreCase)
                        && ledger.CanClearUnconfirmedExhaustion(account.Id, minimumAge))
                    || likelyFalsePositive;
                if (!clearable) continue;

                var cleared = false;
                if (!dryRun)
                {
                    cleared = ledger.ClearUnconfirmedExhaustion(
                        account.Id,
                        "api_reset_stale_zero_without_success_or_platform_evidence",
                        likelyFalsePositive ? null : minimumAge);
                    if (cleared)
                    {
                        account.DolaRemainingQuota = -1;
                        account.DolaQuotaSource = "unknown";
                        account.DolaQuotaConfirmedAt = null;
                        account.SetQuotaPresentation(-1, "unknown", null);
                        clearedCount++;
                    }
                }

                items.Add(new
                {
                    accountId = account.Id,
                    email = ExtractEmailFromAccount(account),
                    loginState = account.LoginState.ToString(),
                    cachedOnline = account.IsOnline,
                    loginEvidenceFresh = account.HasFreshLoginEvidence,
                    previousRemainingQuota = snapshot.Remaining,
                    previousQuotaSource = snapshot.Source,
                    previousQuotaConfidence = snapshot.Confidence,
                    willClear = true,
                    cleared,
                    reason = "unconfirmed_quota_event_without_success_or_platform_reconcile"
                });
            }

            if (!dryRun && clearedCount > 0)
            {
                _window.SaveSettings();
                _window.RefreshAccountCardsForApi();
						}
						return new
						{
                success = true,
                dryRun,
                candidateCount = items.Count,
                clearedCount,
                note = "Only DOLA quota_event zeroes at least 2 hours old and without success consumption or platform reconciliation evidence are cleared. Fresh quota exhaustion detected from the live DOLA page is protected.",
                items
            };
        });
    }

    public static LoginAuditItem AnalyzeAccountLoginReadiness(AccountInfo account, QuotaLedger? ledger = null)
    {
        var cachedOnline = account.LoginState == AccountLoginState.LoggedIn;
        var loginEvidenceFresh = account.HasFreshLoginEvidence;
        var online = loginEvidenceFresh;
		var rawQuota = account.PlatformRemainingQuota;
		var quotaSnapshot = account.Type == AccountType.Dola
			? ledger?.ResolvePresentationSnapshot(account.Id, rawQuota, account.DolaQuotaConfirmedAt, account.DolaQuotaSource)
			: null;
		var quota = quotaSnapshot?.Remaining ?? rawQuota;
        var email = ExtractEmailFromAccount(account);
        var platform = account.Type.ToString();
		var hasSessionOnly = cachedOnline && AccountStorageProtection.IsSessionOnly(account);
		var sessionVerified = loginEvidenceFresh;

        // 分类：session_alive / reloginable / manual_required / session_only / session_cached_unverified / dead
        string classification;
        if (cachedOnline) classification = hasSessionOnly
			? "session_only"
			: loginEvidenceFresh ? "session_alive" : "session_cached_unverified";
        else if (account.IsAutoLoginBlocked) classification = "manual_required";
        else if (account.HasPassword) classification = "reloginable";
        else if (account.HasVerificationUrl) classification = "manual_required";
        else classification = "dead";

        if (cachedOnline)
        {
			var noQuota = quota == 0;
            // 联动 QuotaLedger：即使 PlatformRemainingQuota 未知(-1)，如果 ledger 已标记耗尽也视为无额度
			var ledgerExhausted = ledger != null && ledger.IsExhaustedToday(account.Id);
            var effectiveNoQuota = noQuota || ledgerExhausted;
			var quotaSource = quotaSnapshot?.Source ?? (rawQuota >= 0 ? "platform_cached" : "unknown");
			var quotaConfidence = quotaSnapshot?.Confidence ?? (rawQuota >= 0 ? "stale" : "unknown");
			var quotaBlockedByLedger = effectiveNoQuota && ledgerExhausted;
			var quotaBlockedByPlatform = effectiveNoQuota && !quotaBlockedByLedger && quota == 0 && IsPlatformQuotaEvidence(quotaSource, quotaConfidence);
			var quotaBlockedByCache = effectiveNoQuota && !quotaBlockedByLedger && !quotaBlockedByPlatform;
			var quotaBlockedReason = effectiveNoQuota
				? ClassifyQuotaBlockedReason(quotaSource, quotaConfidence, quotaBlockedByLedger, quotaBlockedByPlatform, quotaBlockedByCache)
				: "";
            var status = effectiveNoQuota ? "online_no_quota" : "usable_for_generation";
            var reason = !loginEvidenceFresh
                ? "账号缓存为已登录；调度器会在提交前做实时只读预检，不会把待复核误当成无额度"
                : effectiveNoQuota
                    ? (ledgerExhausted
                        ? "账号已登录，但今日额度已耗尽（ledger记录）"
                        : quota == 0
                            ? "账号已登录，但额度明确为0"
                            : "账号已登录，但额度未知；可尝试生成，遇到额度不足再自动换号")
                    : "账号已登录，额度值来自管理器";
            return new LoginAuditItem
            {
                AccountId = account.Id,
                Type = platform,
                Platform = platform,
                Name = account.Name,
                Email = email,
                LoginState = account.LoginState.ToString(),
                Classification = classification,
                IsOnline = online,
                CachedOnline = true,
                LoginEvidenceFresh = loginEvidenceFresh,
				PreflightRequired = !loginEvidenceFresh,
				CanSchedule = !effectiveNoQuota,
                SessionOnly = hasSessionOnly,
				SessionVerified = sessionVerified,
                RemainingQuota = quota,
                LedgerExhausted = ledgerExhausted,
                QuotaSource = quotaSource,
                QuotaConfidence = quotaConfidence,
				QuotaBlockedReason = quotaBlockedReason,
				QuotaBlockedSource = quotaSource,
				QuotaBlockedByLedger = quotaBlockedByLedger,
				QuotaBlockedByPlatform = quotaBlockedByPlatform,
				QuotaBlockedByCache = quotaBlockedByCache,
                Status = status,
                CanAutoLogin = false,
                NeedsManualLogin = false,
                Reason = reason
            };
        }

        if (account.IsAutoLoginBlocked)
        {
            return new LoginAuditItem
            {
                AccountId = account.Id,
                Type = platform,
                Platform = platform,
                Name = account.Name,
                Email = email,
                LoginState = account.LoginState.ToString(),
                Classification = classification,
                IsOnline = false,
                SessionOnly = false,
                RemainingQuota = quota,
                QuotaSource = quotaSnapshot?.Source ?? (rawQuota >= 0 ? "platform_cached" : "unknown"),
                QuotaConfidence = quotaSnapshot?.Confidence ?? (rawQuota >= 0 ? "stale" : "unknown"),
                Status = "manual_login_required",
                CanAutoLogin = false,
                NeedsManualLogin = true,
                Reason = $"自动登录已被 Google 安全/二步验证阻断：{account.AutoLoginBlockedReason}"
            };
        }

        if (account.HasPassword)
        {
            return new LoginAuditItem
            {
                AccountId = account.Id,
                Type = platform,
                Platform = platform,
                Name = account.Name,
                Email = email,
                LoginState = account.LoginState.ToString(),
                Classification = classification,
                IsOnline = false,
                SessionOnly = false,
                RemainingQuota = quota,
                QuotaSource = quotaSnapshot?.Source ?? (rawQuota >= 0 ? "platform_cached" : "unknown"),
                QuotaConfidence = quotaSnapshot?.Confidence ?? (rawQuota >= 0 ? "stale" : "unknown"),
                Status = "auto_login_possible",
                CanAutoLogin = true,
                NeedsManualLogin = false,
                Reason = "账号保存了密码，管理器可尝试填写登录表单"
            };
        }

        if (account.HasVerificationUrl)
        {
            return new LoginAuditItem
            {
                AccountId = account.Id,
                Type = platform,
                Platform = platform,
                Name = account.Name,
                Email = email,
                LoginState = account.LoginState.ToString(),
                Classification = classification,
                IsOnline = false,
                SessionOnly = false,
                RemainingQuota = quota,
                QuotaSource = quotaSnapshot?.Source ?? (rawQuota >= 0 ? "platform_cached" : "unknown"),
                QuotaConfidence = quotaSnapshot?.Confidence ?? (rawQuota >= 0 ? "stale" : "unknown"),
                Status = "manual_login_required",
                CanAutoLogin = false,
                NeedsManualLogin = true,
                Reason = "只有邮箱验证码代收链接，没有密码；验证码链接需要先由DOLA/Google触发发信，不能单独完成登录"
            };
        }

        return new LoginAuditItem
        {
            AccountId = account.Id,
            Type = platform,
            Platform = platform,
            Name = account.Name,
            Email = email,
            LoginState = account.LoginState.ToString(),
            Classification = classification,
            IsOnline = false,
            SessionOnly = false,
            RemainingQuota = quota,
            QuotaSource = quotaSnapshot?.Source ?? (rawQuota >= 0 ? "platform_cached" : "unknown"),
            QuotaConfidence = quotaSnapshot?.Confidence ?? (rawQuota >= 0 ? "stale" : "unknown"),
            Status = "missing_login_material",
            CanAutoLogin = false,
            NeedsManualLogin = true,
            Reason = "账号未登录，且没有密码或验证码链接"
        };
    }

    private static int ToGenerationSlots(int remainingUnits) =>
        remainingUnits < 0 ? -1 : remainingUnits / Math.Max(1, QuotaConfig.UnitCostPerGeneration);

    private const int FactoryDefaultRequiredQuotaUnits = 2;

    private static FactoryAccountCapacity BuildFactoryAccountCapacity(IReadOnlyList<LoginAuditItem> items)
    {
        return new FactoryAccountCapacity
        {
            RequiredQuotaUnits = FactoryDefaultRequiredQuotaUnits,
            ManagerOwnsAccountSelection = true,
            FactoryShouldSendAccountId = false,
            ConfirmedUsable = items.Count(i => i.FactoryCanUse),
            Attemptable = items.Count(i => i.FactoryCanAttempt),
            AttemptableButUnconfirmed = items.Count(i => i.FactoryCanAttempt && !i.FactoryCanUse),
            PreflightRequired = items.Count(i => i.FactoryCanAttempt && i.PreflightRequired),
            SchedulableByManager = items.Count(i => i.CanSchedule),
            ConfirmedUsableNow = items.Count(i => i.FactoryCanUse),
            AttemptableWithManagerPreflight = items.Count(i => i.FactoryCanAttempt),
            QuotaUnknownAttemptable = items.Count(i => i.FactoryCanAttempt && i.RemainingQuota < 0),
            CachedLoginNeedsPreflight = items.Count(i => i.FactoryCanAttempt && i.PreflightRequired),
            EstimatedOrCachedQuotaAttemptable = items.Count(i =>
                i.FactoryCanAttempt
                && !i.FactoryCanUse
                && !i.PreflightRequired
                && i.RemainingQuota >= i.FactoryRequiredQuotaUnits),
            FreshLogin = items.Count(i => i.LoginEvidenceFresh),
            FreshConfirmedQuota = items.Count(i => i.LoginEvidenceFresh && i.IsFactoryQuotaConfirmed),
            FreshUnknownQuota = items.Count(i => i.LoginEvidenceFresh && i.RemainingQuota < 0),
            BlockedByQuota = items.Count(i => i.Status == "online_no_quota"),
            BlockedByLogin = items.Count(i => i.Status is "auto_login_possible" or "manual_login_required" or "missing_login_material")
        };
    }

	private static bool IsPlatformQuotaEvidence(string source, string confidence) =>
		(source is "api" or "page" or "platform_reconciled" or "quota_event")
		&& !string.Equals(confidence, "stale", StringComparison.OrdinalIgnoreCase)
		&& !string.Equals(confidence, "unknown", StringComparison.OrdinalIgnoreCase);

	private static string ClassifyQuotaBlockedReason(
		string source,
		string confidence,
		bool byLedger,
		bool byPlatform,
		bool byCache)
	{
		if (byLedger)
		{
			return string.Equals(source, "quota_event_unconfirmed", StringComparison.OrdinalIgnoreCase)
				? "ledger_unconfirmed_quota_event"
				: "ledger_exhausted_today";
		}
		if (byPlatform)
		{
			return "platform_live_zero_" + source;
		}
		if (byCache)
		{
			return "cached_or_unknown_zero_" + source + "_" + confidence;
		}
		return "";
	}

    private static int ResolveLedgerPresentationRemaining(
        QuotaLedger ledger,
        AccountInfo account,
        QuotaPresentationSnapshot snapshot)
    {
        if (account.Type != AccountType.Dola) return -1;
        if (!ledger.IsExhaustedToday(account.Id) && snapshot.Remaining < 0) return -1;
        return snapshot.Remaining >= 0
            ? snapshot.Remaining
            : ledger.GetTodayRemaining(account.Id);
    }

    private static string ExtractEmailFromAccount(AccountInfo account)
    {
        var name = account.Name ?? "";
        var match = System.Text.RegularExpressions.Regex.Match(
            name,
            @"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Value : "";
    }

    /// <summary>
    /// 批量新增或更新 DOLA 账号材料。只回传账号 ID 和数量，不回传明文密码。
    /// </summary>
    private async Task<object> ImportAccountsAsync(string body)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(body))
                return new { success = false, error = "请求体不能为空" };

            using var doc = JsonDocument.Parse(body);
            var text = GetString(doc.RootElement, "text", "Text", "accountText", "account_text") ?? "";
            if (string.IsNullOrWhiteSpace(text))
                return new { success = false, error = "账号文本不能为空" };

            var result = await _window.Dispatcher.InvokeAsync(() => _window.ImportAccountsFromPastedText(text));
            return new
            {
                success = result.Parsed > 0,
                parsed = result.Parsed,
                created = result.Created,
                updated = result.Updated,
                skipped = result.Skipped,
                accountIds = result.AccountIds,
                message = $"账号导入完成：新增 {result.Created}，更新 {result.Updated}，跳过 {result.Skipped}"
            };
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.ImportAccounts", ex);
            return new { success = false, error = ex.Message };
        }
    }

    /// <summary>
    /// 添加新账号到管理器
    /// </summary>
    private async Task<object> AddAccountAsync(string body)
    {
        try
        {
            var request = ParseAddAccountRequest(body);
            if (request == null)
                return new { success = false, error = "无效的请求数据" };
            
            if (string.IsNullOrWhiteSpace(request.Email))
                return new { success = false, error = "邮箱不能为空" };
            
            return await _window.Dispatcher.InvokeAsync(() =>
            {
                // 检查是否已存在相同邮箱的账号
                var existing = _window.GetAccountsList()
                    .FirstOrDefault(a => a.Name.EndsWith(request.Email!, StringComparison.OrdinalIgnoreCase));
                
                if (existing != null)
                    return (object)new { success = false, error = "该邮箱已存在", accountId = existing.Id };
                
                // 创建新账号
                var accountType = request.Type?.ToLowerInvariant() switch
                {
                    "doubao" or "doubao" => AccountType.Doubao,
                    _ => AccountType.Dola
                };
                
                var newAccount = new AccountInfo
                {
                    Id = $"dola-{request.Email!.Replace("@", "-").Replace(".", "-")}",
                    Name = $"DOLA - {request.Email}",
                    Type = accountType,
                    LoginState = AccountLoginState.LoggedOut,
                    EncryptedPassword = string.IsNullOrWhiteSpace(request.Password) 
                        ? "" : AccountSecretProtector.Protect(request.Password)
                };
                
                // 保存辅助邮箱（如果有）
                if (!string.IsNullOrWhiteSpace(request.RecoveryEmail))
                {
                    newAccount.RecoveryEmail = request.RecoveryEmail;
                }
                
                // 添加到管理器
                _window.AddAccountToList(newAccount);
                _window.SaveSettings();
                
                App.LogMessage("ApiServer.AddAccount", $"新账号已添加: {request.Email} ({newAccount.Id})");
                
                return (object)new
                {
                    success = true,
                    accountId = newAccount.Id,
                    email = request.Email,
                    message = "账号已添加"
                };
            });
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.AddAccount", ex);
            return new { success = false, error = ex.Message };
        }
    }

    /// <summary>
    /// 删除账号元数据（默认不删除浏览器 profile/cookie/session）
    /// 必须显式传 deleteBrowserData=true 才会清理浏览器数据
    /// </summary>
    private Task<object> DeleteAccountAsync(string accountId, bool deleteBrowserData, bool allowPolicyBlocked) =>
        _window.RunLoginOperationAsync(() => DeleteAccountCoreAsync(accountId, deleteBrowserData, allowPolicyBlocked));

    private async Task<object> DeleteAccountCoreAsync(string accountId, bool deleteBrowserData, bool allowPolicyBlocked)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            return new { success = false, error = "缺少accountId参数" };

        var preparation = await _window.Dispatcher.InvokeAsync(() =>
        {
            var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == accountId);
            if (account == null)
                return (Allowed: false, Account: (AccountInfo?)null, ProfilePath: "", Error: (object)new { success = false, error = "账号不存在" });

            // 保护规则：session_only 账号不允许删除
			var isSessionOnly = AccountStorageProtection.IsSessionOnly(account);
            if (isSessionOnly)
            {
                App.LogMessage("ApiServer.DeleteAccount",
                    $"拒绝删除 session_only 账号 {account.Id}：当前 session 有效但无密码，必须保护");
                return (Allowed: false, Account: (AccountInfo?)null, ProfilePath: "", Error: (object)new
                {
                    success = false,
                    error = "该账号为 session_only 状态（已登录但无密码），禁止删除以保护有效会话",
                    accountId = account.Id,
                    classification = "session_only"
                });
            }

			if (deleteBrowserData && !DeletedAccountCleanupPolicy.CanPurge(account, allowPolicyBlocked))
			{
				return (Allowed: false, Account: (AccountInfo?)null, ProfilePath: "", Error: (object)new
				{
					success = false,
					error = "仅允许清理已掉线且 Google 明确提示账号已删除，或经显式授权并刚完成严格复核的组织政策阻断账号",
					accountId = account.Id,
					browserDataPreserved = true
				});
			}

			var profilePath = account.DataFolder;
			if (deleteBrowserData) _window.CloseAccountSessionForCleanup(account.Id);
			return (Allowed: true, Account: (AccountInfo?)account, ProfilePath: profilePath ?? "", Error: (object)new { });
        });

		if (!preparation.Allowed) return preparation.Error;
		var targetAccount = preparation.Account!;
		var browserDataDeleted = false;
		var browserDataError = "";
		if (deleteBrowserData && !string.IsNullOrWhiteSpace(preparation.ProfilePath))
		{
			await Task.Delay(1500);
			try
			{
				if (Directory.Exists(preparation.ProfilePath)) Directory.Delete(preparation.ProfilePath, recursive: true);
				browserDataDeleted = !Directory.Exists(preparation.ProfilePath);
			}
			catch (Exception ex)
			{
				browserDataError = ex.Message;
				App.LogException("ApiServer.DeleteAccountProfile", ex);
			}

			if (!browserDataDeleted)
			{
				return new
				{
					success = false,
					accountId = targetAccount.Id,
					error = "浏览器 Profile 清理失败，账号元数据已保留",
					browserDataPreserved = true,
					browserDataDeleted = false,
					browserDataError
				};
			}
		}

		await _window.Dispatcher.InvokeAsync(() =>
		{
			_window.RemoveAccountFromList(targetAccount);
			_window.SaveSettings(allowAccountListShrink: true);
		});

        App.LogMessage("ApiServer.DeleteAccount", $"账号元数据已删除: {targetAccount.Id}");
        return new
            {
                success = true,
                accountId = targetAccount.Id,
				message = deleteBrowserData
					? "已删除失效账号及浏览器 Profile"
					: "账号元数据已删除，浏览器 profile/cookie/session 已保留",
				browserDataPreserved = !browserDataDeleted,
				browserDataDeleted,
				browserDataError
			};
    }

    /// <summary>
    /// 更新账号信息（密码、辅助邮箱等）
    /// </summary>
    private async Task<object> UpdateAccountAsync(string body)
    {
        try
        {
            var request = ParseUpdateAccountRequest(body);
            if (request == null || string.IsNullOrWhiteSpace(request.AccountId))
                return new { success = false, error = "无效的请求数据或缺少accountId" };
            
            return await _window.Dispatcher.InvokeAsync(() =>
            {
                var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == request!.AccountId);
                if (account == null)
                    return (object)new { success = false, error = "账号不存在" };
                
                // 更新密码
                if (!string.IsNullOrWhiteSpace(request.Password))
                {
                    account.EncryptedPassword = AccountSecretProtector.Protect(request.Password);
                }
                
                // 更新辅助邮箱
                if (!string.IsNullOrWhiteSpace(request.RecoveryEmail))
                {
                    account.RecoveryEmail = request.RecoveryEmail;
                }

				if (request.ClearAutoLoginBlock)
				{
					account.ClearAutoLoginBlock();
				}
                
                _window.SaveSettings();
                
                App.LogMessage("ApiServer.UpdateAccount", $"账号已更新: {request.AccountId}");
                return (object)new { success = true, accountId = request.AccountId, message = "账号已更新" };
            });
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.UpdateAccount", ex);
            return new { success = false, error = ex.Message };
        }
    }

    /// <summary>
    /// 获取单个账号详情
    /// </summary>
    private async Task<object> GetAccountDetailAsync(string? accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            return new { success = false, error = "缺少accountId参数" };
        
        return await _window.Dispatcher.InvokeAsync(() =>
        {
            var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == accountId);
            if (account == null)
                return new { success = false, error = "账号不存在" } as object;
			var ledger = _window.GetQuotaLedger();
			var quotaSnapshot = account.Type == AccountType.Dola
				? ledger.ResolvePresentationSnapshot(account.Id, account.PlatformRemainingQuota, account.DolaQuotaConfirmedAt, account.DolaQuotaSource)
				: new QuotaPresentationSnapshot(account.PlatformRemainingQuota, "platform_cached", account.PlatformRemainingQuota >= 0 ? "stale" : "unknown", null, null);
            var readiness = account.Type == AccountType.Dola
                ? AnalyzeAccountLoginReadiness(account, ledger)
                : null;
            
            return new
            {
                success = true,
                account = new
                {
                    id = account.Id,
                    name = account.Name,
                    type = account.Type.ToString(),
					isOnline = account.IsOnline,
					cachedOnline = account.IsOnline,
					freshOnline = account.HasFreshLoginEvidence,
					loginEvidenceFresh = account.HasFreshLoginEvidence,
					loginState = account.LoginState.ToString(),
					hasPassword = account.HasPassword,
					remainingQuota = quotaSnapshot.Remaining,
					platformRemainingQuota = account.PlatformRemainingQuota,
					quotaSource = quotaSnapshot.Source,
					quotaConfidence = quotaSnapshot.Confidence,
					quotaCheckedAt = quotaSnapshot.CheckedAt,
					factoryCanUse = readiness?.FactoryCanUse ?? false,
					factoryCanAttempt = readiness?.FactoryCanAttempt ?? false,
					factoryUseConfidence = readiness?.FactoryUseConfidence ?? "not_dola",
					factoryRequiredQuotaUnits = readiness?.FactoryRequiredQuotaUnits ?? QuotaConfig.UnitCostPerGeneration,
					classification = account.LifecycleClassification,
					sessionOnly = AccountStorageProtection.IsSessionOnly(account),
					lastCheckedAt = account.LastCheckedAt,
					profileProtected = true,
                    recoveryEmail = account.RecoveryEmail ?? "",
                    cdpPort = 18790 + _window.GetAccountsList().FindIndex(a => a.Id == account.Id),
                    createdAt = DateTime.Now,
					lastLoginAt = account.LastLoginVerifiedAt
                }
            };
        });
    }

    /// <summary>
    /// 获取单个账号状态（供account_provisioner使用）
    /// </summary>
    private async Task<object> GetAccountStatusAsync(string? accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            return new { success = false, error = "缺少accountId参数" };
        
        return await _window.Dispatcher.InvokeAsync(() =>
        {
            var account = _window.GetAccountsList().FirstOrDefault(a => a.Id == accountId);
            if (account == null)
                return new { success = false, error = "账号不存在" } as object;
			var ledger = _window.GetQuotaLedger();
			var quotaSnapshot = account.Type == AccountType.Dola
				? ledger.ResolvePresentationSnapshot(account.Id, account.PlatformRemainingQuota, account.DolaQuotaConfirmedAt, account.DolaQuotaSource)
				: new QuotaPresentationSnapshot(account.PlatformRemainingQuota, "platform_cached", account.PlatformRemainingQuota >= 0 ? "stale" : "unknown", null, null);
            var readiness = account.Type == AccountType.Dola
                ? AnalyzeAccountLoginReadiness(account, ledger)
                : null;
            
            return new
            {
                success = true,
                accountId = account.Id,
                status = account.LoginState.ToString(),
				isOnline = account.IsOnline,
				cachedOnline = account.IsOnline,
				freshOnline = account.HasFreshLoginEvidence,
				loginEvidenceFresh = account.HasFreshLoginEvidence,
				hasPassword = account.HasPassword,
				remainingQuota = quotaSnapshot.Remaining,
				platformRemainingQuota = account.PlatformRemainingQuota,
				quotaSource = quotaSnapshot.Source,
				quotaConfidence = quotaSnapshot.Confidence,
				quotaCheckedAt = quotaSnapshot.CheckedAt,
				classification = account.LifecycleClassification,
				sessionOnly = AccountStorageProtection.IsSessionOnly(account),
				lastCheckedAt = account.LastCheckedAt,
				canUse = readiness?.CanSchedule ?? false,
				canSchedule = readiness?.CanSchedule ?? false,
				canAttemptGeneration = readiness?.FactoryCanAttempt ?? false,
				factoryCanUse = readiness?.FactoryCanUse ?? false,
				factoryCanAttempt = readiness?.FactoryCanAttempt ?? false,
				factoryUseConfidence = readiness?.FactoryUseConfidence ?? "not_dola",
				factoryRequiredQuotaUnits = readiness?.FactoryRequiredQuotaUnits ?? QuotaConfig.UnitCostPerGeneration,
				managerOwnsAccountSelection = true,
				factoryShouldSendAccountId = false,
				preflightRequired = readiness?.PreflightRequired ?? !account.HasFreshLoginEvidence
            };
        });
    }

    /// <summary>
    /// 取消任务
    /// </summary>
    private VideoTask? FindTaskForControl(string taskId)
    {
        return _scheduler.Tasks.FirstOrDefault(t =>
                t.Id == taskId
                && t.Status is TaskStatus.Pending
                    or TaskStatus.Running
                    or TaskStatus.Retrying
                    or TaskStatus.AwaitingReconciliation)
            ?? _scheduler.Tasks.FirstOrDefault(t => t.Id == taskId);
    }

    private async Task<object> CancelTaskAsync(string body)
    {
        try
        {
            var request = ParseCancelTaskRequest(body);
            if (request == null || string.IsNullOrWhiteSpace(request.TaskId))
                return new { success = false, error = "无效的请求数据或缺少taskId" };
            
            return await _window.Dispatcher.InvokeAsync(() =>
            {
                var task = FindTaskForControl(request!.TaskId);
                if (task == null)
                    return (object)new { success = false, error = "任务不存在" };
                
                if (task.Status == TaskStatus.Completed || task.Status == TaskStatus.Failed)
                    return (object)new { success = false, error = "任务已完成或失败，无法取消" };
                
                var canceled = _scheduler.CancelTask(request.TaskId);
                if (!canceled)
                    return (object)new { success = false, error = "任务取消失败" };
                App.LogMessage("ApiServer.CancelTask", $"任务已取消: {request.TaskId}");

                // [P1-2] 取消响应也带 diagnostics,工厂据此判定 cancel 后是否仍残留 running 状态
                return (object)new
                {
                    success = true,
                    taskId = request.TaskId,
                    message = "任务已取消",
                    runningState = "canceled",
                    cancelable = false,
                    elapsedSec = task.StartTime.HasValue ? (int)Math.Max(0, (DateTime.Now - task.StartTime.Value).TotalSeconds) : 0,
                    diagnostics = BuildTaskDiagnostics(task)
                };
            });
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.CancelTask", ex);
            return new { success = false, error = ex.Message };
        }
    }

    /// <summary>
    /// 重试失败任务
    /// 行为：
    ///   - 请求体含 taskId：重置单个失败任务（原行为）
    ///   - 请求体为空或不含 taskId：批量重试所有 Failed 任务（M4 新增，委托 _scheduler.RetryFailedTasks）
    /// </summary>
    private async Task<object> RetryTaskAsync(string body)
    {
        try
        {
            var request = ParseRetryTaskRequest(body);

            // [M4] 无 taskId → 批量重试所有 Failed 任务
            if (request == null || string.IsNullOrWhiteSpace(request.TaskId))
            {
                var batchReset = await _window.Dispatcher.InvokeAsync(() => _scheduler.RetryFailedTasks());
                App.LogMessage("ApiServer.RetryTask", $"[M4] 批量后台重试 Failed 任务: 重置 {batchReset} 个");
                return new
                {
                    success = batchReset > 0,
                    mode = "batch",
                    resetCount = batchReset,
                    message = batchReset > 0
                        ? $"已重置 {batchReset} 个失败任务"
                        : "没有可重置的失败任务（可能未到退避时间或已达重试上限）"
                };
            }

            return await _window.Dispatcher.InvokeAsync(() =>
            {
                var task = FindTaskForControl(request!.TaskId);
                if (task == null)
                    return (object)new { success = false, error = "任务不存在" };

                if (!_scheduler.RetryTask(request.TaskId, out var error))
                    return (object)new { success = false, error };

                App.LogMessage("ApiServer.RetryTask", $"任务已重置重试: {request.TaskId}");
                return (object)new { success = true, taskId = request.TaskId, mode = "single", message = "任务已重置重试" };
            });
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.RetryTask", ex);
            return new { success = false, error = ex.Message };
        }
    }

    private async Task<object> QualifyExecutionConcurrencyAsync(string body)
    {
        try
        {
            var request = ParseExecutionQualificationRequest(body);
            if (request == null || !request.Concurrency.HasValue)
                return new { success = false, error = "无效的请求数据或缺少concurrency" };
            if (string.IsNullOrWhiteSpace(request.Evidence))
                return new { success = false, error = "缺少并发资格证据" };

            return await _window.Dispatcher.InvokeAsync(() =>
            {
                var qualified = _scheduler.QualifyConcurrency(request.Concurrency.Value, request.Evidence);
                var effective = _scheduler.EffectiveMaxConcurrentTasks;
                var configured = _window.GetTaskExecutionConfig().EffectiveMaxConcurrency;
                return qualified
                    ? (object)new
                    {
                        success = true,
                        configuredMaxConcurrency = configured,
                        effectiveMaxConcurrency = effective,
                        evidence = request.Evidence.Trim()
                    }
                    : new { success = false, error = "并发资格证据无效" };
            });
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.ExecutionQualify", ex);
            return new { success = false, error = ex.Message };
        }
    }

    /// <summary>
    /// 仅打开账号浏览器会话，不触发 Google/DOLA 登录。
    /// </summary>
    private Task<object> BatchOpenAsync(string body) =>
        _window.RunLoginOperationAsync(() => BatchOpenCoreAsync(body));

    private async Task<object> BatchOpenCoreAsync(string body)
    {
        var request = ParseBatchLoginRequest(body);
        if (request?.AccountIds == null || request.AccountIds.Count == 0)
            return new { success = false, error = "请提供账号ID列表", results = Array.Empty<object>() };

        var requestedIds = request.AccountIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var accounts = await _window.Dispatcher.InvokeAsync(() => _window.GetAccountsList()
            .Where(a => requestedIds.Contains(a.Id, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase));
        var results = new List<object>();

        foreach (var accountId in requestedIds)
        {
            if (!accounts.TryGetValue(accountId, out var account))
            {
                results.Add(new { accountId, opened = false, status = "not_found", error = "账号不存在" });
                continue;
            }

            try
            {
                var innerTask = await _window.Dispatcher.InvokeAsync(async () =>
                {
                    await _window.SwitchAccountAsync(account);
                    return new { accountId = account.Id, opened = true, status = "opened", error = "" } as object;
                });
                results.Add(await innerTask);
            }
            catch (Exception ex)
            {
                results.Add(new { accountId, opened = false, status = "error", error = ex.Message });
            }
        }

        var openedCount = results.Count(result => ((dynamic)result).opened == true);
        return new
        {
            success = openedCount == requestedIds.Count,
            partial_success = openedCount > 0 && openedCount < requestedIds.Count,
            opened_count = openedCount,
            total = requestedIds.Count,
            results
        };
    }

    /// <summary>
    /// 批量自动登录账号 — 全自动 CDP 输入，返回审计字段
    /// </summary>
    private Task<object> BatchLoginAsync(string body) =>
        _window.RunLoginOperationAsync(() => BatchLoginCoreAsync(body));

    private async Task<object> BatchLoginCoreAsync(string body)
    {
        try
        {
            var request = ParseBatchLoginRequest(body);
            if (request?.AccountIds == null || request.AccountIds.Count == 0)
                return new { success = false, error = "请提供账号ID列表" };

            var results = new List<object>();
            var requestedIds = request.AccountIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var accounts = await _window.Dispatcher.InvokeAsync(() => _window.GetAccountsList()
                .Where(a => requestedIds.Contains(a.Id, StringComparer.OrdinalIgnoreCase))
                .ToList());

			foreach (var missingId in requestedIds.Except(accounts.Select(a => a.Id), StringComparer.OrdinalIgnoreCase))
			{
				results.Add(new
				{
					accountId = missingId,
					name = "",
					email_entered = false,
					password_entered = false,
					recovery_entered = false,
					age_confirmed = false,
					dola_logged_in_confirmed = false,
					last_url = "",
					last_challenge_text = "账号不存在",
					screenshot_path = "",
					final_status = "not_found",
					fail_stage = "account_lookup"
				});
			}

            foreach (var account in accounts)
            {
				var maintenanceOperationId = $"login-{Guid.NewGuid():N}";
				if (!_scheduler.TryAcquireMaintenanceLease(account.Id, maintenanceOperationId))
				{
					results.Add(new
					{
						accountId = account.Id,
						name = account.Name,
						email_entered = false,
						password_entered = false,
						recovery_entered = false,
						age_confirmed = false,
						dola_logged_in_confirmed = false,
						last_url = "",
						last_challenge_text = "账号正在执行视频任务，已延期登录",
						screenshot_path = "",
						final_status = "deferred_production_active",
						fail_stage = "account_lease_busy"
					});
					continue;
				}

                try
                {
					if (account.ClearExpiredAutoLoginBlock(DateTime.Now))
						_window.SaveSettings();

					// ── session-only 资产永不进入 OAuth，但缓存状态也不是成功证据 ──
					if (AccountStorageProtection.IsSessionOnly(account))
                    {
                        var freshTask = await _window.Dispatcher.InvokeAsync(() =>
                            _window.VerifyFreshDolaSessionAsync(account));
                        var freshSession = await freshTask;
                        var freshConfirmed = freshSession.Check is global::DaFangYue.DolaSessionCheck.SessionAlive or global::DaFangYue.DolaSessionCheck.SessionOnly;
                        account.LoginState = freshConfirmed
                            ? AccountLoginState.LoggedIn
                            : freshSession.Check is global::DaFangYue.DolaSessionCheck.LoggedOut or global::DaFangYue.DolaSessionCheck.Dead
                                ? AccountLoginState.LoggedOut
                                : AccountLoginState.Unknown;
						if (freshConfirmed)
							account.ClearAutoLoginBlock();
                        _window.SaveSettings();
                        App.LogMessage("ApiServer.BatchLogin",
                            $"session_only 账号 {account.Id} fresh复核={freshSession.Check}；始终保护 Cookie/Profile，不进入OAuth");
                        results.Add(new
                        {
                            accountId = account.Id,
                            name = account.Name,
                            email_entered = false,
                            password_entered = false,
                            recovery_entered = false,
                            age_confirmed = false,
                            dola_logged_in_confirmed = freshConfirmed,
                            last_url = freshSession.PageUrl,
                            last_challenge_text = freshConfirmed ? "" : freshSession.Detail,
                            screenshot_path = "",
                            final_status = freshConfirmed ? "already_logged_in" : "session_only_profile_unconfirmed",
                            fail_stage = freshConfirmed ? "fresh_session_only_confirmed" : "fresh_session_only_unconfirmed"
                        });
                        continue;
                    }

                    // Dispatcher.InvokeAsync(async()=>...) 返回 DispatcherOperation<Task<object>>，
                    // await 一次得到 Task<object>，需要再 await 一次才能得到 object。
                    var auditTask = await _window.Dispatcher.InvokeAsync(() =>
						_window.RunWithMaintenanceBrowserAsync<object>(account, async core =>
					{
						// 独立维护浏览器不切换前台账号，也不清空生产媒体状态。
						var realLoginStatus = await CheckRealDolaLoggedInAsync(core);
						if (realLoginStatus == true)
						{
							// Do not persist LoggedIn from the in-window WebView. The account is
							// committed only after the fresh-profile verification below.
                            return new
                            {
                                accountId = account.Id,
                                name = account.Name,
                                email_entered = false,
                                password_entered = false,
                                recovery_entered = false,
                                age_confirmed = false,
                                dola_logged_in_confirmed = true,
                                last_url = "",
                                last_challenge_text = "",
                                screenshot_path = "",
                                final_status = "already_logged_in"
                            } as object;
						}

						// A persisted challenge is checked only after a fresh strict session
						// check, so a valid restored profile automatically clears stale
						// challenge evidence instead of being skipped forever.
						if (account.IsAutoLoginBlocked)
						{
							App.LogMessage("ApiServer.BatchLogin",
								$"跳过冷却中的 automation_blocked 账号 {account.Id}: {account.AutoLoginBlockedReason}");
							return new
							{
								accountId = account.Id,
								name = account.Name,
								email_entered = false,
								password_entered = false,
								recovery_entered = false,
								age_confirmed = false,
								dola_logged_in_confirmed = false,
								last_url = core.Source ?? "",
								last_challenge_text = account.AutoLoginBlockedReason,
								screenshot_path = "",
								final_status = "automation_blocked",
								fail_stage = "skipped_automation_blocked_cooldown"
							} as object;
						}

                        // 3. 尝试 CDP 全自动登录
                        if (account.HasPassword)
                        {
                            var autoLogin = new DolaGoogleAutoLogin();
                            var loginResult = await autoLogin.AttemptLoginAsync(account, core);
							if (!loginResult.DolaLoggedInConfirmed
								&& loginResult.FinalStatus != "automation_blocked")
							{
								await Task.Delay(4000);
								var settledLogin = await CheckRealDolaLoggedInAsync(core);
								if (settledLogin == true)
								{
									loginResult.DolaLoggedInConfirmed = true;
									loginResult.FinalStatus = "success";
									loginResult.FailStage = "";
									loginResult.LastChallengeText = "";
								}
							}

                            // 4. 回写账号状态
                            if (loginResult.DolaLoggedInConfirmed)
                            {
								// Defer every successful state mutation until fresh-profile
								// verification. This prevents a process exit in the gap from
								// leaving a false persisted LoggedIn state.
                            }
                            else if (loginResult.FinalStatus == "failed")
                            {
                                account.LoginState = AccountLoginState.LoggedOut;
                                if (DolaGoogleAutoLogin.IsBlockingGoogleChallengeText(loginResult.LastChallengeText))
                                    account.MarkAutoLoginBlocked(BuildAutoLoginBlockedReason(loginResult));
                            }
                            else if (loginResult.FinalStatus == "partial")
                            {
                                account.LoginState = AccountLoginState.Unknown;
                                account.ClearAutoLoginBlock();
                            }
							else if (loginResult.FinalStatus is "manual_intervention_required" or "automation_blocked")
                            {
                                account.LoginState = AccountLoginState.LoggedOut;
                                account.MarkAutoLoginBlocked(BuildAutoLoginBlockedReason(loginResult));
                            }
							if (!loginResult.DolaLoggedInConfirmed)
								_window.SaveSettings();

                            return new
                            {
                                accountId = account.Id,
                                name = account.Name,
                                email_entered = loginResult.EmailEntered,
                                password_entered = loginResult.PasswordEntered,
                                recovery_entered = loginResult.RecoveryEntered,
                                age_confirmed = loginResult.AgeConfirmed,
                                dola_logged_in_confirmed = loginResult.DolaLoggedInConfirmed,
                                last_url = loginResult.LastUrl,
                                last_challenge_text = loginResult.LastChallengeText,
                                screenshot_path = loginResult.ScreenshotPath,
                                final_status = loginResult.FinalStatus,
                                fail_stage = loginResult.FailStage
                            } as object;
                        }

                        // 5. 没有密码
                        account.LoginState = AccountLoginState.LoggedOut;
                        _window.SaveSettings();
                        return new
                        {
                            accountId = account.Id,
                            name = account.Name,
                            email_entered = false,
                            password_entered = false,
                            recovery_entered = false,
                            age_confirmed = false,
                            dola_logged_in_confirmed = false,
                            last_url = "",
                            last_challenge_text = "",
                            screenshot_path = "",
                            final_status = "no_password",
                            fail_stage = "no_password"
                        } as object;
                    }));
                    var inWindowResult = await auditTask;
                    if (((dynamic)inWindowResult).dola_logged_in_confirmed == true)
                    {
                        var freshTask = await _window.Dispatcher.InvokeAsync(() =>
                            _window.VerifyFreshDolaSessionAsync(account));
                        var freshSession = await freshTask;
                        var freshConfirmed = freshSession.Check is global::DaFangYue.DolaSessionCheck.SessionAlive or global::DaFangYue.DolaSessionCheck.SessionOnly;
                        if (freshConfirmed)
                        {
							account.MarkLoginVerified(DateTime.Now);
                            account.ClearAutoLoginBlock();
                            _window.SaveSettings();
                            results.Add(inWindowResult);
                        }
                        else
                        {
                            dynamic attempted = inWindowResult;
                            account.LoginState = freshSession.Check is global::DaFangYue.DolaSessionCheck.LoggedOut or global::DaFangYue.DolaSessionCheck.Dead or global::DaFangYue.DolaSessionCheck.ManualRequired
                                ? AccountLoginState.LoggedOut
                                : AccountLoginState.Unknown;
							account.LastCheckedAt = DateTime.Now;
							if (freshSession.Check == global::DaFangYue.DolaSessionCheck.ManualRequired)
								account.MarkAutoLoginBlocked($"fresh_verify_manual_required:{freshSession.Detail}");
							else
								account.ClearAutoLoginBlock();
                            _window.SaveSettings();
                            results.Add(new
                            {
                                accountId = account.Id,
                                name = account.Name,
                                email_entered = attempted.email_entered,
                                password_entered = attempted.password_entered,
                                recovery_entered = attempted.recovery_entered,
                                age_confirmed = attempted.age_confirmed,
                                dola_logged_in_confirmed = false,
                                last_url = freshSession.PageUrl,
                                last_challenge_text = freshSession.Detail,
                                screenshot_path = attempted.screenshot_path,
                                final_status = freshSession.Check == global::DaFangYue.DolaSessionCheck.ManualRequired
									? "automation_blocked"
                                    : "fresh_profile_unconfirmed",
                                fail_stage = $"fresh_profile_{freshSession.Check.ToString().ToLowerInvariant()}"
                            });
                        }
                    }
                    else
                    {
                        results.Add(inWindowResult);
                    }
                }
                catch (Exception ex)
                {
                    results.Add(new
                    {
                        accountId = account.Id,
                        name = account.Name,
                        email_entered = false,
                        password_entered = false,
                        recovery_entered = false,
                        age_confirmed = false,
                        dola_logged_in_confirmed = false,
                        last_url = "",
                        last_challenge_text = ex.Message,
                        screenshot_path = "",
                        final_status = "error",
                        fail_stage = "exception"
                    });
                }
				finally
				{
					_scheduler.ReleaseMaintenanceLease(account.Id, maintenanceOperationId);
				}
            }

            var successCount = results.Count(r => ((dynamic)r).dola_logged_in_confirmed == true);
            var allSucceeded = results.Count > 0 && successCount == results.Count;
            return new
            {
                success = allSucceeded,
                partial_success = successCount > 0 && !allSucceeded,
                success_count = successCount,
                total = results.Count,
                message = $"登录完成: {successCount}/{results.Count} 成功",
                results
            };
        }
        catch (Exception ex)
        {
            return new { success = false, error = ex.Message };
        }
    }

    /// <summary>
    /// 全自动登录账号 — 与 batch-login 相同的 CDP 登录，保留旧路由兼容
    /// </summary>
    private async Task<object> AutoLoginAsync(string body)
    {
        // 复用 BatchLoginAsync 的完整逻辑
        return await BatchLoginAsync(body);
    }

    // ── 真实 DOLA 会话检测结果 ──
    private enum DolaSessionCheck
    {
        Unknown,
        SessionAlive,       // 已登录，有密码，可生成
        SessionOnly,         // 已登录，无密码/不可恢复
        LoggedOut,           // 未登录，有密码 → reloginable
        Dead,                // 未登录，无密码
        ManualRequired       // 验证码/两步验证拦截
    }

    private record DolaSessionResult(DolaSessionCheck Check, string Detail, string PageUrl, string PageTitle);

    /// <summary>
    /// 在 DOLA 页面上执行真实会话检测。
    /// 调用前确保 core 已导航到 dola.com 域。
    /// </summary>
	private static async Task<DolaSessionResult> CheckDolaSessionDeepAsync(CoreWebView2 core)
    {
        try
        {
            // 等待页面稳定：检查 readyState
            for (var i = 0; i < 10; i++)
            {
                var ready = (await core.ExecuteScriptAsync("document.readyState"))?.Trim().Trim('"');
                if (ready == "complete") break;
                await Task.Delay(500);
	}

            // 额外等待 SPA 渲染
            await Task.Delay(1500);

            var script = @"
(function() {
    var url = location.href || '';
    var title = document.title || '';
    var body = document.body;
    if (!body) return JSON.stringify({check:'Unknown', detail:'no body', url:url, title:title});
    var text = (body.innerText || body.textContent || '').replace(/\s+/g, ' ').trim();

    // ── Google OAuth / 验证页面检测 ──
    if (/accounts\.google\.com/i.test(url) || /signin\/oauth|challenge/i.test(url)) {
        if (/两步验证|2-step|verify|challenge|验证码|captcha/i.test(text))
            return JSON.stringify({check:'ManualRequired', detail:'google_2fa_or_captcha', url:url, title:title});
        return JSON.stringify({check:'ManualRequired', detail:'google_oauth', url:url, title:title});
    }

    // ── DOLA 域检查 ──
    if (!/dola\.com/i.test(url))
        return JSON.stringify({check:'Unknown', detail:'not_dola_domain:' + url.substring(0,80), url:url, title:title});

    // ── 登录按钮检测 ──
    var allButtons = Array.from(document.querySelectorAll('button, [role=button], a, div[class*=login], span[class*=login]'));
    var btnTexts = allButtons.map(function(el) {
        return (el.innerText || el.textContent || el.getAttribute('aria-label') || '').trim();
    }).filter(function(t) { return t.length > 0 && t.length < 50; });

    var hasLoginButton = btnTexts.some(function(t) {
        return /^\s*登录\s*$|^\s*登陆\s*$|^Login$|^Log\s*in$|^Sign\s*in$/i.test(t);
    });
    var hasGoogleLoginButton = btnTexts.some(function(t) {
        return /Google.*登录|登录.*Google|Sign in with Google|Google\s*Login/i.test(t);
    });

    // ── 登录提示文案 ──
    var hasLoginPrompt = /登录以解锁|登录即代表|请输入手机号|使用.*Google.*登录/i.test(text);

    // ── 聊天输入框检测（已登录标志）──
    var hasChatInput = document.querySelector('textarea[class*=chat], textarea[placeholder*=""输入""], .chat-input, [contenteditable=""true""][class*=chat], [role=""textbox""][class*=chat]') !== null;
    var hasTextarea = document.querySelector('textarea') !== null;
    var hasContentEditable = document.querySelector('[contenteditable=""true""]') !== null;
    var hasTextbox = document.querySelector('[role=""textbox""]') !== null;

    // ── 用户头像/账号区域检测 ──
    var hasAvatar = document.querySelector('img[class*=avatar], img[class*=Avatar], [class*=avatar][class*=user], [class*=UserAvatar], [class*=user-avatar]') !== null;
    var hasUserMenu = document.querySelector('[class*=user-menu], [class*=UserMenu], [class*=account-menu]') !== null;

    // ── 视频生成入口检测 ──
    var hasGenerateButton = btnTexts.some(function(t) {
        return /生成|Generate|创建|Create/i.test(t);
    });

    // ── 综合判断 ──
    // Login UI is authoritative negative evidence.
    if (hasLoginButton || hasGoogleLoginButton || hasLoginPrompt) {
        return JSON.stringify({check:'LoggedOut', detail:'login_ui_visible:' + (hasGoogleLoginButton ? 'google' : 'standard'), url:url, title:title});
    }

    var isLoggedIn = false;
    var loggedReason = '';

    if (hasChatInput || hasAvatar || hasUserMenu) {
        isLoggedIn = true;
        loggedReason = 'chat_input_or_avatar';
    } else if ((hasTextarea || hasContentEditable || hasTextbox) && !hasLoginButton && !hasLoginPrompt) {
        isLoggedIn = true;
        loggedReason = 'input_without_login_ui';
    } else if (hasGenerateButton && !hasLoginButton && !hasLoginPrompt) {
        isLoggedIn = true;
        loggedReason = 'generate_btn_without_login_ui';
    }

    if (!isLoggedIn) {
        if (hasLoginButton || hasGoogleLoginButton || hasLoginPrompt) {
            return JSON.stringify({check:'LoggedOut', detail:'login_ui_visible:' + (hasGoogleLoginButton ? 'google' : 'standard'), url:url, title:title});
        }
        if (text.length < 50) {
            return JSON.stringify({check:'Unknown', detail:'page_too_empty:' + text.length, url:url, title:title});
        }
        return JSON.stringify({check:'Unknown', detail:'ambiguous:btns=' + btnTexts.length + ' text=' + text.length, url:url, title:title});
    }

    // 已登录：区分 session_alive vs session_only
    if (hasChatInput || hasGenerateButton) {
        return JSON.stringify({check:'SessionAlive', detail:loggedReason + (hasGenerateButton ? '+generate' : ''), url:url, title:title});
    }
    return JSON.stringify({check:'SessionOnly', detail:loggedReason, url:url, title:title});
})()";
            var raw = (await core.ExecuteScriptAsync(script))?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return new DolaSessionResult(DolaSessionCheck.Unknown, "empty_script_result", "", "");

            // ExecuteScriptAsync 返回 JSON 字符串（可能带引号），需要反序列化
            var json = raw.StartsWith('\"') ? System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? raw : raw;
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            var checkStr = root.GetProperty("check").GetString() ?? "Unknown";
            var detail = root.GetProperty("detail").GetString() ?? "";
            var pageUrl = root.GetProperty("url").GetString() ?? "";
            var pageTitle = root.GetProperty("title").GetString() ?? "";

            var check = Enum.TryParse<DolaSessionCheck>(checkStr, out var c) ? c : DolaSessionCheck.Unknown;
            return new DolaSessionResult(check, detail, pageUrl, pageTitle);
        }
        catch (Exception ex)
        {
            return new DolaSessionResult(DolaSessionCheck.Unknown, $"exception: {ex.Message}", "", "");
        }
	}

	private static async Task<DolaSessionResult> CheckDolaSessionStableAsync(CoreWebView2 core)
	{
		const int attempts = 4;
		const int requiredLoggedOutConfirmations = 3;
		const int requiredLoggedInConfirmations = 3;
		var observations = new List<bool?>();
		DolaSessionResult? lastResult = null;
		DolaSessionResult? lastLoggedOut = null;

		for (var attempt = 1; attempt <= attempts; attempt++)
		{
			var result = await CheckDolaSessionDeepAsync(core);
			lastResult = result;
			var observation = result.Check switch
			{
				DolaSessionCheck.SessionAlive or DolaSessionCheck.SessionOnly => true,
				DolaSessionCheck.LoggedOut or DolaSessionCheck.Dead => false,
				_ => (bool?)null
			};
			observations.Add(observation);
			if (observation == false) lastLoggedOut = result;

			var consensus = SessionObservationPolicy.Resolve(observations, requiredLoggedOutConfirmations);
			if (consensus == true && observations.Count(x => x == true) >= requiredLoggedInConfirmations) return result;
			if (consensus == false && lastLoggedOut != null) return lastLoggedOut;
			if (result.Check == DolaSessionCheck.ManualRequired) return result;

			if (attempt < attempts) await Task.Delay(1500);
		}

		return new DolaSessionResult(
			DolaSessionCheck.Unknown,
			$"unstable_session_observations:{string.Join(',', observations.Select(x => x?.ToString() ?? "unknown"))};last={lastResult?.Detail}",
			lastResult?.PageUrl ?? "",
			lastResult?.PageTitle ?? "");
	}

	/// <summary>
    /// 向后兼容：返回 bool? (true=已登录, false=未登录, null=未知)
    /// </summary>
	private static async Task<bool?> CheckRealDolaLoggedInAsync(CoreWebView2 core)
	{
		var sharedResult = await global::DaFangYue.DolaSessionDetector.CheckDolaSessionStableAsync(core);
		var result = new DolaSessionResult((DolaSessionCheck)(int)sharedResult.Check, sharedResult.Detail, sharedResult.PageUrl, sharedResult.PageTitle);
        return result.Check switch
        {
            DolaSessionCheck.SessionAlive or DolaSessionCheck.SessionOnly => true,
            DolaSessionCheck.LoggedOut or DolaSessionCheck.Dead => false,
            _ => null
        };
    }

    private static string BuildAutoLoginBlockedReason(DolaGoogleAutoLogin.LoginAuditResult loginResult)
    {
        var text = string.IsNullOrWhiteSpace(loginResult.LastChallengeText)
            ? loginResult.FailStage
            : loginResult.LastChallengeText;
        text = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        if (text.Length > 180) text = text[..180];
        return string.IsNullOrWhiteSpace(text) ? "google_challenge" : text;
    }

    /// <summary>
    /// 提交任务
    /// </summary>
    private async Task<object> SubmitTaskAsync(string body)
    {
        try
        {
            var request = ParseApiTaskRequest(body);
            if (request == null)
                return new { success = false, error = "无效的请求数据" };

            var task = new VideoTask
            {
                Id = CreateTaskId(request.TaskId),
                NovelName = request.NovelName ?? "API任务",
                Episode = request.Episode ?? "",
                ShotId = request.ShotId ?? "",
                TimelineStartSec = request.TimelineStartSec,
                TimelineEndSec = request.TimelineEndSec,
				Attempt = request.Attempt ?? 1,
                Platform = request.Platform ?? "DOLA",
                Prompt = request.Prompt ?? "",
                Duration = request.Duration ?? "10",
                RespectRequestedDuration = true,
			Ratio = request.Ratio ?? GenerationSpec.DefaultRatio,
                ReferenceImagePaths = request.ReferenceImages ?? new List<string>(),
                OutputDirectory = request.OutputDirectory ?? "",
                OutputFileName = request.OutputFileName ?? "",
                OutputPath = request.OutputPath,
                MaxRetries = request.MaxRetries ?? 3,
                MaxAttempts = request.MaxAttempts ?? 3,
                AutoRetry = request.AutoRetry ?? true,
                UploadValidationOnly = request.UploadValidationOnly ?? false,
                ExperimentId = request.ExperimentId,
                SubmitIntentId = request.SubmitIntentId,
                AssignedAccountId = string.IsNullOrWhiteSpace(request.AccountId) ? null : request.AccountId
            };
            V3ExperimentExecutionPolicy.Apply(task);
            PersistInlinePromptForRetry(task);

            return await _window.Dispatcher.InvokeAsync<object>(() =>
            {
                var existing = _scheduler.Tasks.FirstOrDefault(candidate =>
                    string.Equals(candidate.AttemptIdentity, task.AttemptIdentity, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    var match = TaskAttemptContract.Compare(existing, task);
                    if (existing.Status == TaskStatus.Failed && CanResumeFailedDuplicate(existing, task, match))
                    {
                        HydrateFailedDuplicateFromSubmission(existing, task);
                        if (!_scheduler.RetryTask(existing.AttemptIdentity, out var retryError))
                        {
                            return new
                            {
                                success = false,
                                taskId = existing.Id,
                                attempt = existing.Attempt,
                                attemptIdentity = existing.AttemptIdentity,
                                duplicate = true,
                                resumed = false,
                                error = retryError
                            };
                        }

                        if (!IsSubmitTaskRegistered(existing.Id, existing.AttemptIdentity))
                            return BuildUnreconciledSubmitResponse(existing, duplicate: true, resumed: true);
                        if (!_scheduler.EnsureTaskReceiptCommitted(existing))
                            return BuildUnreconciledSubmitResponse(existing, duplicate: true, resumed: true);

                        return new
                        {
                            success = true,
                            taskId = existing.Id,
                            attempt = existing.Attempt,
                            attemptIdentity = existing.AttemptIdentity,
                            promptDigest = existing.PromptDigest,
                            duration = existing.Duration,
                            ratio = existing.Ratio,
                            ratioRequested = existing.Ratio ?? "",
                            ratioSelected = existing.Ratio ?? "",
                            ratioReadback = existing.Ratio ?? "",
                            ratioProofStep = "duplicate_resume_no_new_proof",
                            accountId = existing.AssignedAccountId ?? "",
                            accountSelectionMode = string.IsNullOrWhiteSpace(existing.AssignedAccountId) ? "manager_auto" : "explicit_or_assigned",
                            managerOwnsAccountSelection = string.IsNullOrWhiteSpace(existing.AssignedAccountId),
                            quotaReserved = _scheduler.GetReservedQuotaUnitsForAttempt(existing.AttemptIdentity),
                            quotaCommitted = _window.GetQuotaLedger().GetTodayUsedCount(existing.AssignedAccountId ?? ""),
                            quotaRemainingAfter = BuildRemainingForAccount(existing.AssignedAccountId),
                            quotaSource = "duplicate_resume",
                            status = existing.Status.ToString(),
                            duplicate = true,
                            resumed = true,
                            message = "该失败尝试已用新提交恢复并重新入队"
                        };
                    }

                    if (match == TaskAttemptMatch.IdentityConflict)
                    {
                        return new
                        {
                            success = false,
                            taskId = task.Id,
                            attempt = task.Attempt,
                            attemptIdentity = task.AttemptIdentity,
                            error = "同一尝试标识对应了不同提示词或生成规格"
                        };
                    }

                    if (!_scheduler.EnsureTaskReceiptCommitted(existing))
                        return BuildUnreconciledSubmitResponse(existing, duplicate: true, resumed: false);

                    return new
                    {
                        success = true,
                        taskId = existing.Id,
                        attempt = existing.Attempt,
                        attemptIdentity = existing.AttemptIdentity,
                        promptDigest = existing.PromptDigest,
						duration = existing.Duration,
						ratio = existing.Ratio,
                        ratioRequested = existing.Ratio ?? "",
                        ratioSelected = existing.Ratio ?? "",
                        ratioReadback = existing.Ratio ?? "",
                        ratioProofStep = "duplicate_no_new_proof",
                        accountId = existing.AssignedAccountId ?? "",
                        accountSelectionMode = string.IsNullOrWhiteSpace(existing.AssignedAccountId) ? "manager_auto" : "explicit_or_assigned",
                        managerOwnsAccountSelection = string.IsNullOrWhiteSpace(existing.AssignedAccountId),
                        quotaReserved = _scheduler.GetReservedQuotaUnitsForAttempt(existing.AttemptIdentity),
                        quotaCommitted = _window.GetQuotaLedger().GetTodayUsedCount(existing.AssignedAccountId ?? ""),
                        quotaRemainingAfter = BuildRemainingForAccount(existing.AssignedAccountId),
                        quotaSource = "duplicate_existing",
                        status = existing.Status.ToString(),
                        duplicate = true,
                        resumed = existing.Status is TaskStatus.Pending or TaskStatus.Running or TaskStatus.Retrying or TaskStatus.AwaitingReconciliation,
                        message = "该尝试已存在，返回现有任务"
                    };
                }

                var accepted = _scheduler.AddTask(task);
                if (!accepted)
                {
                    return new
                    {
                        success = false,
                        taskId = task.Id,
                        attempt = task.Attempt,
                        attemptIdentity = task.AttemptIdentity,
                        error = task.LastError ?? "任务被拒绝"
                    };
                }

                if (!IsSubmitTaskRegistered(task.Id, task.AttemptIdentity))
                    return BuildUnreconciledSubmitResponse(task, duplicate: false, resumed: false);

                // [P0-5] 若工厂在提交时指定了 accountId,管理器在入队后立刻预占额度,使 SubmitTask
                // 响应里的 quotaReserved 反映真实状态,而不是永远为 0。
                if (!string.IsNullOrWhiteSpace(task.AssignedAccountId))
                {
                    _scheduler.TryReserveQuotaForPendingTask(task);
                }

                var quotaSnapshot = BuildSubmitQuotaSnapshot(task);
                var ratioReadback = BuildSubmitRatioReadback(task);

                return new
                {
                    success = true,
                    taskId = task.Id,
                    attempt = task.Attempt,
                    attemptIdentity = task.AttemptIdentity,
                    promptDigest = task.PromptDigest,
					duration = task.Duration,
					ratio = task.Ratio,
                    ratioRequested = ratioReadback.Requested,
                    ratioSelected = ratioReadback.Selected,
                    ratioReadback = ratioReadback.Readback,
                    ratioProofStep = ratioReadback.ProofStep,
                    duplicate = false,
                    message = "任务已提交",
                    accountId = task.AssignedAccountId ?? "",
                    accountSelectionMode = string.IsNullOrWhiteSpace(task.AssignedAccountId) ? "manager_auto" : "explicit_request",
                    managerOwnsAccountSelection = string.IsNullOrWhiteSpace(task.AssignedAccountId),
                    estimatedTime = 120,
                    quotaReserved = quotaSnapshot.Reserved,
                    quotaCommitted = quotaSnapshot.Committed,
                    quotaRemainingAfter = quotaSnapshot.RemainingAfter,
                    quotaSource = quotaSnapshot.Source
                };
            });
        }
        catch (Exception ex)
        {
            // [P1-5] 提交失败路径也走 JsonSafeErrorText + 结构化 errorStructure
            return new
            {
                success = false,
                error = TaskScheduler.JsonSafeErrorText($"提交失败: {ex.Message}"),
                errorStructure = BuildSafeErrorStructure($"提交失败: {ex.Message}", fallbackStep: "submit_task")
            };
        }
    }

    private bool IsSubmitTaskRegistered(string taskId, string attemptIdentity)
    {
        return _scheduler.Tasks.Any(candidate =>
            string.Equals(candidate.Id, taskId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(candidate.AttemptIdentity, attemptIdentity, StringComparison.OrdinalIgnoreCase));
    }

    private static object BuildUnreconciledSubmitResponse(VideoTask task, bool duplicate, bool resumed)
    {
        return new
        {
            success = false,
            taskId = task.Id,
            attempt = task.Attempt,
            attemptIdentity = task.AttemptIdentity,
            duplicate,
            resumed,
            error = "accepted_submit_unreconciled_task_missing"
        };
    }

    private SubmitQuotaSnapshot BuildSubmitQuotaSnapshot(VideoTask task)
    {
        try
        {
            var ledger = _window.GetQuotaLedger();
            int reserved = _scheduler.GetReservedQuotaUnitsForAttempt(task.AttemptIdentity);
            int committed = ledger.GetTodayUsedCount(task.AssignedAccountId ?? "");
            int remainingAfter = BuildRemainingForAccount(task.AssignedAccountId);
            string source = "unknown";
            if (!string.IsNullOrWhiteSpace(task.AssignedAccountId))
            {
                var account = _window.GetAccountsList()
                    .FirstOrDefault(a => string.Equals(a.Id, task.AssignedAccountId, StringComparison.OrdinalIgnoreCase));
                if (account != null)
                {
                    var snapshot = ledger.ResolvePresentationSnapshot(
                        account.Id,
                        account.PlatformRemainingQuota,
                        account.DolaQuotaConfirmedAt,
                        account.DolaQuotaSource);
                    source = snapshot.Source ?? "unknown";
                }
            }
            return new SubmitQuotaSnapshot(reserved, committed, remainingAfter, source);
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.BuildSubmitQuotaSnapshot", ex);
            return new SubmitQuotaSnapshot(0, 0, -1, "error");
        }
    }

    private int BuildRemainingForAccount(string? accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId)) return -1;
        try
        {
            var account = _window.GetAccountsList()
                .FirstOrDefault(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
            if (account == null) return -1;
            var snapshot = _window.GetQuotaLedger().ResolvePresentationSnapshot(
                account.Id,
                account.PlatformRemainingQuota,
                account.DolaQuotaConfirmedAt,
                account.DolaQuotaSource);
            return snapshot.Remaining;
        }
        catch
        {
            return -1;
        }
    }

    private SubmitRatioReadback BuildSubmitRatioReadback(VideoTask task)
    {
        var requested = task.Ratio ?? "";
        var selected = GenerationSpec.TryNormalizeRatio(requested, out var normalized) ? normalized : requested;
        var readback = selected;
        var proofStep = "submit_ratio_acknowledged_no_page_proof_yet";
        try
        {
            if (!string.IsNullOrWhiteSpace(task.AssignedAccountId)
                && _scheduler.TryGetLatestRatioReadback(task.AssignedAccountId, out var recorded)
                && string.Equals(recorded.TaskAttemptIdentity, task.AttemptIdentity, StringComparison.OrdinalIgnoreCase))
            {
                readback = recorded.Readback ?? selected;
                proofStep = recorded.ProofStep ?? proofStep;
            }
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.BuildSubmitRatioReadback", ex);
        }
        return new SubmitRatioReadback(requested, selected, readback, proofStep);
    }

    private readonly record struct SubmitQuotaSnapshot(int Reserved, int Committed, int RemainingAfter, string Source);
    private readonly record struct SubmitRatioReadback(string Requested, string Selected, string Readback, string ProofStep);

    /// <summary>
    /// [P1-5] 把任意 LastError 文本规范化为 JSON-safe 结构,工厂可直接消费。
    /// 不暴露原始 DOM / 完整 innerException 堆栈;所有字段长度受控。
    /// </summary>
    internal static object BuildSafeErrorStructure(string? rawError, string fallbackStep = "unknown")
    {
        var safe = TaskScheduler.JsonSafeErrorText(rawError, maxLength: 600);
        var (step, selector, screenshot) = ExtractSafeErrorHints(safe);
        return new
        {
            summary = TruncateForSummary(safe),
            step = string.IsNullOrWhiteSpace(step) ? fallbackStep : step,
            selectorSummary = string.IsNullOrWhiteSpace(selector) ? "" : selector,
            screenshotPath = screenshot
        };
    }

    private static string TruncateForSummary(string text, int max = 220)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Length <= max ? text : text[..max] + "...";
    }

    private static (string step, string selector, string screenshotPath) ExtractSafeErrorHints(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ("", "", "");
        var stepMatch = System.Text.RegularExpressions.Regex.Match(
            text, @"\bstep=([A-Za-z0-9_./:-]{1,80})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var selectorMatch = System.Text.RegularExpressions.Regex.Match(
            text, @"\bselector=([^\s;|]{1,160})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var screenshotMatch = System.Text.RegularExpressions.Regex.Match(
            text, @"\bscreenshot=([^\s;|]{1,260})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return (
            stepMatch.Success ? stepMatch.Groups[1].Value : "",
            selectorMatch.Success ? selectorMatch.Groups[1].Value : "",
            screenshotMatch.Success ? screenshotMatch.Groups[1].Value : ""
        );
    }

    private static bool CanResumeFailedDuplicate(VideoTask existing, VideoTask incoming, TaskAttemptMatch match)
    {
        if (!existing.AutoRetry || !incoming.AutoRetry
            || V3ExperimentExecutionPolicy.IsV3Experiment(existing)
            || V3ExperimentExecutionPolicy.IsV3Experiment(incoming))
            return false;
        if (match == TaskAttemptMatch.ResumeExisting) return true;
        if (match != TaskAttemptMatch.IdentityConflict) return false;
        if (!string.IsNullOrWhiteSpace(existing.Prompt)) return false;
        if (!string.IsNullOrWhiteSpace(existing.PromptPath) && File.Exists(existing.PromptPath)) return false;
        if (string.IsNullOrWhiteSpace(incoming.Prompt) && string.IsNullOrWhiteSpace(incoming.PromptPath)) return false;
        return string.Equals(existing.Duration, incoming.Duration, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.Ratio, incoming.Ratio, StringComparison.OrdinalIgnoreCase);
    }

    private static void HydrateFailedDuplicateFromSubmission(VideoTask existing, VideoTask incoming)
    {
        existing.NovelName = incoming.NovelName;
        existing.Episode = incoming.Episode;
        existing.ShotId = incoming.ShotId;
        existing.TimelineStartSec = incoming.TimelineStartSec;
        existing.TimelineEndSec = incoming.TimelineEndSec;
        existing.Platform = incoming.Platform;
        existing.Prompt = incoming.Prompt;
        existing.Duration = incoming.Duration;
        existing.RespectRequestedDuration = incoming.RespectRequestedDuration;
        existing.Ratio = incoming.Ratio;
        existing.ReferenceImagePaths = incoming.ReferenceImagePaths.ToList();
        existing.OutputDirectory = incoming.OutputDirectory;
        existing.OutputFileName = incoming.OutputFileName;
        existing.OutputPath = incoming.OutputPath;
        existing.TaskDir = incoming.TaskDir;
        existing.PromptPath = incoming.PromptPath;
        existing.Model = incoming.Model;
        existing.MaxRetries = incoming.MaxRetries;
        existing.MaxAttempts = incoming.MaxAttempts;
        existing.AutoRetry = incoming.AutoRetry;
        existing.UploadValidationOnly = incoming.UploadValidationOnly;
        existing.ExperimentId = incoming.ExperimentId;
        existing.AttachmentsHash = incoming.AttachmentsHash;
        existing.SubmitIntentId = incoming.SubmitIntentId;
        if (!string.IsNullOrWhiteSpace(incoming.AssignedAccountId))
            existing.AssignedAccountId = incoming.AssignedAccountId;
    }

    private static void PersistInlinePromptForRetry(VideoTask task)
    {
        if (task == null) return;
        if (string.IsNullOrWhiteSpace(task.Prompt)) return;
        if (!string.IsNullOrWhiteSpace(task.PromptPath) && File.Exists(task.PromptPath)) return;

        var dir = Path.Combine(App.AppDataDirectory, "tasks", "prompts");
        Directory.CreateDirectory(dir);
        var safeIdentity = SanitizeFileNameForApi(task.AttemptIdentity);
        var path = Path.Combine(dir, safeIdentity + ".prompt.txt");
        File.WriteAllText(path, task.Prompt, Encoding.UTF8);
        task.PromptPath = path;
    }

    private static string SanitizeFileNameForApi(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) value = Guid.NewGuid().ToString("N");
        foreach (var ch in Path.GetInvalidFileNameChars())
            value = value.Replace(ch, '_');
        return value;
    }

    public static string CreateTaskId(string? requestedTaskId)
    {
        if (!string.IsNullOrWhiteSpace(requestedTaskId))
        {
            var trimmed = requestedTaskId.Trim();
            if (IsSafeTaskId(trimmed)) return trimmed;
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(trimmed));
            return "api_" + Convert.ToHexString(hash)[..8].ToLowerInvariant();
        }
        return "api_" + Guid.NewGuid().ToString("N")[..8];
    }

    private static bool IsSafeTaskId(string value)
    {
        if (value.Length is < 1 or > 80) return false;
        if (value.Contains("..", StringComparison.Ordinal)) return false;
        return value.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.');
    }

    /// <summary>
    /// 获取任务状态
    /// </summary>
private async Task<object> GetTaskStatusAsync(NameValueCollection? query)
    {
        var taskId = FirstQueryValue(query, "task_id", "taskId", "id");
        var attemptIdentity = FirstQueryValue(query, "attemptIdentity", "attempt_identity", "attemptId", "attempt_id");
        var shotId = FirstQueryValue(query, "shotId", "shot_id");
        var promptDigest = FirstQueryValue(query, "promptDigest", "prompt_digest");
        if (string.IsNullOrWhiteSpace(taskId)
            && string.IsNullOrWhiteSpace(attemptIdentity)
            && string.IsNullOrWhiteSpace(shotId)
            && string.IsNullOrWhiteSpace(promptDigest))
            return new { success = false, error = "missing_task_query" };

        // task_id is optional; attemptIdentity, shotId, and promptDigest are valid reconciliation keys.
        if (string.IsNullOrEmpty(taskId)
            && string.IsNullOrEmpty(attemptIdentity)
            && string.IsNullOrEmpty(shotId)
            && string.IsNullOrEmpty(promptDigest))
            return new { success = false, error = "缺少task_id参数" };

        return await _window.Dispatcher.InvokeAsync<object>(() =>
        {
            _scheduler.RecoverTimedOutRunningTasks();
            var attempts = FilterTasks(
                    _scheduler.Tasks,
                    taskId: taskId,
                    attemptIdentity: attemptIdentity,
                    shotId: shotId,
                    promptDigest: promptDigest,
                    episode: null,
                    status: null,
                    createdAfter: null)
                .ToList();
            var task = attempts
				.OrderByDescending(t => t.Attempt)
				.ThenByDescending(t => GetTaskProgress(t))
                .ThenByDescending(t => t.CreatedTime)
                .FirstOrDefault();
            if (task == null)
                return new { success = false, error = "任务不存在" };

			var proofFile = !string.IsNullOrWhiteSpace(task.DownloadedPath)
				? task.DownloadedPath
				: task.OutputPath ?? "";
			var proofFileExists = !string.IsNullOrWhiteSpace(proofFile) && File.Exists(proofFile);
			var proofFileSize = proofFileExists ? new FileInfo(proofFile).Length : 0;
			var proofComplete = task.Status == TaskStatus.Completed
				&& !string.IsNullOrWhiteSpace(task.AssignedAccountId)
				&& !string.IsNullOrWhiteSpace(task.MediaUrl)
				&& proofFileExists
				&& VideoFileValidator.LooksLikeMp4(proofFile);
            var verification = BuildVideoVerification(task);
            var latestTerminalAttempt = attempts
                .Where(t => t.Status is TaskStatus.Completed or TaskStatus.Failed)
                .OrderByDescending(t => t.CompletedTime ?? t.CreatedTime)
                .ThenByDescending(t => t.Attempt)
                .FirstOrDefault();
            var missingReferenceImages = GetMissingReferenceImages(task.ReferenceImagePaths);

            return new
            {
                success = true,
                query = new { taskId, attemptIdentity, shotId, promptDigest },
                matchCount = attempts.Count,
                taskId = task.Id,
				attempt = task.Attempt,
				attemptIdentity = task.AttemptIdentity,
				promptDigest = task.PromptDigest,
				duration = task.Duration,
				ratio = task.Ratio,
                status = task.Status.ToString(),
                progress = GetTaskProgress(task),
                // [M4] 暴露重试计数给 API 客户端：CurrentRetry 是运行时已用重试次数，MaxRetries 是上限。
                retryCount = task.CurrentRetry,
                maxRetries = task.MaxRetries,
                mediaUrl = task.MediaUrl,
                downloadedPath = task.DownloadedPath,
                accountId = task.AssignedAccountId,
                shotId = task.ShotId,
                timelineStartSec = task.TimelineStartSec,
                timelineEndSec = task.TimelineEndSec,
                timeRange = task.TimeRange,
                platform = task.Platform,
                episode = task.Episode,
                novelName = task.NovelName,
                referenceImageCount = task.ReferenceImagePaths.Count,
                missingReferenceImageCount = missingReferenceImages.Count,
                missingReferenceImages,
                referenceImages = BuildReferenceImageAttachments(task, task.ReferenceImagePaths),
                error = TaskScheduler.JsonSafeErrorText(task.LastError),
                errorStructure = BuildSafeErrorStructure(task.LastError, fallbackStep: "task_status"),
                createdAt = task.CreatedTime,
                startedAt = task.StartTime,
                completedAt = task.CompletedTime,
                fileExists = verification.fileExists,
                fileSize = verification.fileSize,
                sha256 = verification.sha256,
                durationSec = verification.durationSec,
                width = verification.width,
                height = verification.height,
                fps = verification.fps,
                hasAudio = verification.hasAudio,
                probeOk = verification.probeOk,
                verification,
                currentAttempt = BuildTaskDetail(task),
                attempts = attempts.Select(BuildTaskDetail).ToList(),
                latestTerminalAttempt = latestTerminalAttempt == null ? null : BuildTaskDetail(latestTerminalAttempt),
                // 证明链字段
                proof = task.Status == TaskStatus.Completed ? new
                {
                    taskId = task.Id,
					attempt = task.Attempt,
					attemptIdentity = task.AttemptIdentity,
                    promptDigest = task.PromptDigest,
                    shotId = task.ShotId,
                    timelineStartSec = task.TimelineStartSec,
                    timelineEndSec = task.TimelineEndSec,
                    timeRange = task.TimeRange,
                    accountId = task.AssignedAccountId ?? "",
                    provider = task.Platform?.ToLowerInvariant() ?? "dola",
                    mediaUrl = task.MediaUrl ?? "",
                    downloadedPath = task.DownloadedPath ?? "",
					outputPath = task.OutputPath ?? task.DownloadedPath ?? "",
                    referenceImagePaths = task.ReferenceImagePaths,
                    status = "completed",
					submitTime = task.CompletedTime ?? DateTime.Now,
					proofComplete,
					verification = new
					{
						fileExists = proofFileExists,
						looksLikeMp4 = proofFileExists && VideoFileValidator.LooksLikeMp4(proofFile),
						fileSize = proofFileSize
					}
                } : null
            };
        });
    }

    private int GetTaskProgress(VideoTask task)
    {
        return task.Status switch
        {
            TaskStatus.Pending => 0,
            TaskStatus.Running => 50,
            TaskStatus.Completed => 100,
            TaskStatus.Failed => 0,
            _ => 0
        };
    }

    private sealed class VideoVerificationDto
    {
        public bool valid { get; set; }
        public string reason { get; set; } = "";
        public string downloadedPath { get; set; } = "";
        public bool fileExists { get; set; }
        public long fileSize { get; set; }
        public string sha256 { get; set; } = "";
        public double durationSec { get; set; }
        public int width { get; set; }
        public int height { get; set; }
        public double fps { get; set; }
        public bool hasAudio { get; set; }
        public bool probeOk { get; set; }
        public bool looksLikeMp4 { get; set; }
    }

    private static bool IsActiveTask(VideoTask task) =>
        task.Status is TaskStatus.Pending or TaskStatus.Running or TaskStatus.Retrying or TaskStatus.AwaitingReconciliation;

    private static string? FirstQueryValue(NameValueCollection? query, params string[] names)
    {
        if (query == null) return null;
        foreach (var name in names)
        {
            var value = query[name];
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return null;
    }

    private static DateTime? ParseDateTimeQuery(string? value) =>
        DateTime.TryParse(value, out var parsed) ? parsed : null;

    private static IEnumerable<VideoTask> FilterTasks(
        IEnumerable<VideoTask> source,
        string? taskId,
        string? attemptIdentity,
        string? shotId,
        string? promptDigest,
        string? episode,
        string? status,
        DateTime? createdAfter)
    {
        if (!string.IsNullOrWhiteSpace(taskId))
            source = source.Where(t => string.Equals(t.Id, taskId, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(attemptIdentity))
            source = source.Where(t => string.Equals(t.AttemptIdentity, attemptIdentity, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(shotId))
            source = source.Where(t => string.Equals(t.ShotId, shotId, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(promptDigest))
            source = source.Where(t => string.Equals(t.PromptDigest, promptDigest, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(episode))
            source = source.Where(t => string.Equals(t.Episode, episode, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(status))
            source = source.Where(t => string.Equals(t.Status.ToString(), status, StringComparison.OrdinalIgnoreCase));
        if (createdAfter.HasValue)
            source = source.Where(t => t.CreatedTime >= createdAfter.Value);
        return source;
    }

    private static VideoVerificationDto BuildVideoVerification(VideoTask task)
    {
        var path = !string.IsNullOrWhiteSpace(task.DownloadedPath)
            ? task.DownloadedPath!
            : task.OutputPath ?? "";
        if (string.IsNullOrWhiteSpace(path))
            return new VideoVerificationDto { valid = false, reason = "downloaded_path_missing" };

        string cacheKey = path;
        try
        {
            if (File.Exists(path))
            {
                var fileInfo = new FileInfo(path);
                cacheKey = string.Join("|", path, fileInfo.Length, fileInfo.LastWriteTimeUtc.Ticks, task.Duration, task.Ratio);
                lock (VideoVerificationCacheGate)
                {
                    if (VideoVerificationCache.TryGetValue(cacheKey, out var cached))
                        return cached;
                }
            }
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.VideoVerificationCacheKey", ex);
        }

        var probe = VideoFileValidator.ProbeForTask(path, task.Duration, task.Ratio, VideoValidationMode.StrictProduction);
        var result = new VideoVerificationDto
        {
            valid = probe.Valid,
            reason = probe.Reason,
            downloadedPath = path,
            fileExists = probe.FileExists,
            fileSize = probe.FileSize,
            sha256 = probe.Sha256,
            durationSec = probe.DurationSeconds,
            width = probe.Width,
            height = probe.Height,
            fps = probe.Fps,
            hasAudio = probe.HasAudio,
            probeOk = probe.ProbeOk,
            looksLikeMp4 = probe.FileExists && VideoFileValidator.LooksLikeMp4(path)
        };
        lock (VideoVerificationCacheGate)
        {
            if (VideoVerificationCache.Count > 2048)
                VideoVerificationCache.Clear();
            VideoVerificationCache[cacheKey] = result;
        }
        return result;
    }

    private object BuildTaskSummary(VideoTask t) => new
    {
        taskId = t.Id,
        attempt = t.Attempt,
        attemptIdentity = t.AttemptIdentity,
        promptDigest = t.PromptDigest,
        shotId = t.ShotId ?? "",
        episode = t.Episode ?? "",
        status = t.Status.ToString(),
        progress = GetTaskProgress(t),
        accountId = t.AssignedAccountId ?? "",
        mediaUrl = t.MediaUrl ?? "",
        downloadedPath = t.DownloadedPath ?? "",
        referenceImageCount = t.ReferenceImagePaths.Count,
        missingReferenceImageCount = GetMissingReferenceImages(t.ReferenceImagePaths).Count,
        // [P1-4] summary 路径同样附结构化参考图附件,工厂可据此判断 missing/重复/旧图污染
        referenceImages = BuildReferenceImageAttachments(t, t.ReferenceImagePaths),
        error = TaskScheduler.JsonSafeErrorText(t.LastError),
        errorStructure = BuildSafeErrorStructure(t.LastError, fallbackStep: "task_summary"),
        createdAt = t.CreatedTime,
        startedAt = t.StartTime,
        completedAt = t.CompletedTime,
        // [P0-3] Summary 路径也携带本地视频校验(只为 Completed 状态生成,Running/Failed 不误报 fileSize=0)
        verification = t.Status == TaskStatus.Completed ? BuildVideoVerification(t) : null,
        // [P1-2] 长时间 Running 诊断:runningState ∈ {running, page_frozen, download_frozen, cancelable}
        diagnostics = BuildTaskDiagnostics(t)
    };

    private object BuildTaskDiagnostics(VideoTask t)
    {
        if (t.Status is not (TaskStatus.Running or TaskStatus.Retrying or TaskStatus.AwaitingReconciliation))
            return new { runningState = "n/a", heartbeatAgeSec = 0, cancelable = false, reason = "not_in_running_state" };

        var heartbeat = (t.StartTime ?? t.CreatedTime);
        var ageSec = heartbeat == default ? 0 : (int)Math.Max(0, (DateTime.Now - heartbeat).TotalSeconds);
        string state = "running";
        string reason = "ok";
        bool cancelable = true;
        if (ageSec > 300)
        {
            // 5 分钟仍 Running,标记 page_frozen(平台页可能已卡死)
            state = string.IsNullOrWhiteSpace(t.DownloadedPath) ? "page_frozen" : "download_frozen";
            reason = $"heartbeat_age_{ageSec}s_exceeds_300s";
        }
        return new
        {
            runningState = state,
            heartbeatAgeSec = ageSec,
            cancelable,
            reason
        };
    }

    private object BuildTaskDetail(VideoTask t)
    {
        var missingReferenceImages = GetMissingReferenceImages(t.ReferenceImagePaths);
        var verification = t.Status == TaskStatus.Completed ? BuildVideoVerification(t) : null;
        return new
        {
            taskId = t.Id,
            id = t.Id,
            attempt = t.Attempt,
            attemptIdentity = t.AttemptIdentity,
            promptDigest = t.PromptDigest,
            duration = t.Duration,
            ratio = t.Ratio,
            status = t.Status.ToString(),
            progress = GetTaskProgress(t),
            retryCount = t.CurrentRetry,
            maxRetries = t.MaxRetries,
            platform = t.Platform,
            accountId = t.AssignedAccountId ?? "",
            shotId = t.ShotId ?? "",
            episode = t.Episode ?? "",
            novelName = t.NovelName ?? "",
            timelineStartSec = t.TimelineStartSec,
            timelineEndSec = t.TimelineEndSec,
            timeRange = t.TimeRange,
            referenceImageCount = t.ReferenceImagePaths.Count,
            missingReferenceImageCount = missingReferenceImages.Count,
            missingReferenceImages,
            referenceImagePaths = t.ReferenceImagePaths,
            // [P1-4] 结构化参考图附件:每张图 role/localPath/sha256/uploaded/materialId/missingReason
            referenceImages = BuildReferenceImageAttachments(t, t.ReferenceImagePaths),
            mediaUrl = t.MediaUrl ?? "",
            downloadedPath = t.DownloadedPath ?? "",
            outputPath = t.OutputPath ?? t.DownloadedPath ?? "",
            fileExists = verification?.fileExists ?? false,
            fileSize = verification?.fileSize ?? 0,
            sha256 = verification?.sha256 ?? "",
            durationSec = verification?.durationSec ?? 0,
            width = verification?.width ?? 0,
            height = verification?.height ?? 0,
            fps = verification?.fps ?? 0,
            hasAudio = verification?.hasAudio ?? false,
            probeOk = verification?.probeOk ?? false,
            verification,
            error = TaskScheduler.JsonSafeErrorText(t.LastError),
            errorStructure = BuildSafeErrorStructure(t.LastError, fallbackStep: "task_detail"),
            createdAt = t.CreatedTime,
            startedAt = t.StartTime,
            completedAt = t.CompletedTime,
            diagnostics = BuildTaskDiagnostics(t)
        };
    }

    /// <summary>
    /// 获取任务列表
    /// </summary>
    private async Task<object> GetTaskListAsync(NameValueCollection? query = null)
    {
        return await _window.Dispatcher.InvokeAsync(() =>
        {
            _scheduler.RecoverTimedOutRunningTasks();
            var activeOnly = ParseBool(query?["activeOnly"]) || ParseBool(query?["active_only"]);
            var includeRecovery = !string.Equals(query?["includeRecovery"], "false", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(query?["include_recovery"], "false", StringComparison.OrdinalIgnoreCase);
            var taskId = FirstQueryValue(query, "task_id", "taskId", "id");
            var attemptIdentity = FirstQueryValue(query, "attemptIdentity", "attempt_identity", "attemptId", "attempt_id");
            var shotId = FirstQueryValue(query, "shotId", "shot_id");
            var promptDigest = FirstQueryValue(query, "promptDigest", "prompt_digest");
            var episode = FirstQueryValue(query, "episode");
            var status = FirstQueryValue(query, "status");
            var createdAfter = ParseDateTimeQuery(FirstQueryValue(query, "createdAfter", "created_after"));
            _ = int.TryParse(FirstQueryValue(query, "limit"), out var requestedLimit);
            requestedLimit = Math.Clamp(requestedLimit <= 0 ? 500 : requestedLimit, 1, 1000);
            _ = long.TryParse(FirstQueryValue(query, "cursor"), out var cursorTicks);
            var source = _scheduler.Tasks.AsEnumerable();
            if (activeOnly)
            {
                source = source.Where(t => t.Status is TaskStatus.Pending
                    or TaskStatus.Running
                    or TaskStatus.Retrying
                    or TaskStatus.AwaitingReconciliation);
            }
            if (!includeRecovery)
            {
                source = source.Where(t => t.Status != TaskStatus.ReadOnlyRecoveryRequired);
            }
            source = FilterTasks(source, taskId, attemptIdentity, shotId, promptDigest, episode, status, createdAfter);
            if (cursorTicks > 0)
                source = source.Where(t => t.CreatedTime.Ticks < cursorTicks);

            var ordered = source
                .OrderByDescending(t => t.CreatedTime)
                .ThenByDescending(t => t.Attempt)
                .ToList();
            var page = ordered.Take(requestedLimit).ToList();
            var nextCursor = ordered.Count > requestedLimit ? page.Last().CreatedTime.Ticks.ToString() : "";

            var tasks = page.Select(t => new
            {
                id = t.Id,
				attempt = t.Attempt,
				attemptIdentity = t.AttemptIdentity,
				promptDigest = t.PromptDigest,
				duration = t.Duration,
				ratio = t.Ratio,
                status = t.Status.ToString(),
                // [M4] 暴露重试计数给 API 客户端
                retryCount = t.CurrentRetry,
                maxRetries = t.MaxRetries,
                platform = t.Platform,
				accountId = t.AssignedAccountId ?? "",
				shotId = t.ShotId ?? "",
				timelineStartSec = t.TimelineStartSec,
				timelineEndSec = t.TimelineEndSec,
				timeRange = t.TimeRange,
                referenceImageCount = t.ReferenceImagePaths.Count,
                missingReferenceImageCount = GetMissingReferenceImages(t.ReferenceImagePaths).Count,
				referenceImagePaths = t.ReferenceImagePaths,
                // [P1-4] 任务列表行也附结构化参考图附件
                referenceImages = BuildReferenceImageAttachments(t, t.ReferenceImagePaths),
				mediaUrl = t.MediaUrl ?? "",
				downloadedPath = t.DownloadedPath ?? "",
				fileExists = t.Status == TaskStatus.Completed && BuildVideoVerification(t).fileExists,
				fileSize = t.Status == TaskStatus.Completed ? BuildVideoVerification(t).fileSize : 0,
				sha256 = t.Status == TaskStatus.Completed ? BuildVideoVerification(t).sha256 : "",
				durationSec = t.Status == TaskStatus.Completed ? BuildVideoVerification(t).durationSec : 0,
				width = t.Status == TaskStatus.Completed ? BuildVideoVerification(t).width : 0,
				height = t.Status == TaskStatus.Completed ? BuildVideoVerification(t).height : 0,
				fps = t.Status == TaskStatus.Completed ? BuildVideoVerification(t).fps : 0,
				hasAudio = t.Status == TaskStatus.Completed && BuildVideoVerification(t).hasAudio,
				probeOk = t.Status == TaskStatus.Completed && BuildVideoVerification(t).probeOk,
				error = TaskScheduler.JsonSafeErrorText(t.LastError),
                errorStructure = BuildSafeErrorStructure(t.LastError, fallbackStep: "task_list_row"),
                prompt = t.Prompt?[..Math.Min(50, t.Prompt?.Length ?? 0)],
                createdAt = t.CreatedTime,
				startedAt = t.StartTime,
				completedAt = t.CompletedTime,
                verification = t.Status == TaskStatus.Completed ? BuildVideoVerification(t) : null,
                // [P1-2] 任务列表行也带诊断
                diagnostics = BuildTaskDiagnostics(t)
            }).ToList();

            return new
            {
                success = true,
                activeOnly,
                includeRecovery,
                filters = new { taskId, attemptIdentity, shotId, promptDigest, episode, status, createdAfter },
                limit = requestedLimit,
                nextCursor,
                tasks
            };
        });
    }

    private static bool ParseBool(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// Preview-only: returns which explicit taskIds are eligible for the
	/// read-only historical reconciliation recovery. Never mutates state and
	/// never calls EnqueueTask. success is false ONLY when the request was
	/// malformed (no explicit task ids supplied).
	/// </summary>
	private async Task<object> PreviewHistoricalReconciliationRecovery(IEnumerable<string> ids)
	{
		var preview = await _window.Dispatcher.InvokeAsync(() =>
			_scheduler.PreviewHistoricalReconciliationRecovery(ids));
		var explicitRequired = preview.IneligibleReasons.Contains("explicit_task_ids_required");
		return new
		{
			success = !explicitRequired,
			mode = "preview",
			explicit_task_ids_required = explicitRequired,
			inspected = preview.InspectedCount,
			eligible = preview.EligibleTaskIds,
			ineligible = preview.IneligibleReasons
		};
	}

	/// <summary>
	/// Apply historical reconciliation recovery to the supplied explicit taskIds.
	/// Empty body or empty list ⇒ explicit_task_ids_required, success=false.
	/// Returns per-task applied/skipped/failed outcomes. The HTTP layer never
	/// collapses these into a single "success=true" – the caller must read
	/// the applied/skipped/failed arrays to determine whether the operation
	/// actually moved any tasks to Completed.
	/// </summary>
	private async Task<object> ApplyHistoricalReconciliationRecovery(string body)
	{
		var ids = await Task.Run(() => ExtractExplicitTaskIds(body));
		if (ids == null || ids.Count == 0)
			return new { success = false, error = "explicit_task_ids_required", applied = Array.Empty<object>(), skipped = Array.Empty<object>(), failed = Array.Empty<object>() };

		// Resolve the distinct accounts this recovery will touch so we can hold a
		// maintenance lease per account (mirrors the per-account lease the login /
		// refresh-session endpoint uses). This keeps the read-only capture from
		// contending with an in-flight login or other maintenance op over the
		// same CoreWebView2.
		var operationId = $"reconcile-recovery-{Guid.NewGuid():N}";
		var affectedAccounts = await _window.Dispatcher.InvokeAsync(() => ids
			.Select(key => TaskScheduler.ResolveRecoveryTask(_scheduler.Tasks, key).Task)
			.Where(t => t != null && !string.IsNullOrWhiteSpace(t.AssignedAccountId))
			.Select(t => t!.AssignedAccountId!)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList());

		var lease = await _window.Dispatcher.InvokeAsync(() => TryAcquireAffectedAccountLeases(
			affectedAccounts,
			operationId,
			(acc, op) => _scheduler.TryAcquireMaintenanceLease(acc, op),
			(acc, op) => _scheduler.ReleaseMaintenanceLease(acc, op)));

		// If any account-bound task exists but its lease could not be acquired,
		// abort honestly instead of racing the other maintenance operation.
		if (affectedAccounts.Count > 0 && lease.AcquiredAccounts.Count < affectedAccounts.Count)
		{
			return new
			{
				success = false,
				error = "maintenance_lease_busy",
				applied = Array.Empty<object>(),
				skipped = Array.Empty<object>(),
				failed = Array.Empty<object>()
			};
		}

		try
		{
			// The read-only capture navigates CoreWebView2, so the scheduler work
			// must run on the UI thread via the Dispatcher (matching the login
			// endpoint). InvokeAsync(async ()=>...) yields an inner Task we must
			// await twice before the work is actually complete.
			var innerOp = await _window.Dispatcher.InvokeAsync(async () =>
				await _scheduler.ApplyHistoricalReconciliationRecovery(ids, CancellationToken.None));
			var report = await innerOp;

			// Mirror the TaskScheduler report as JSON-friendly shapes; success is
			// true ONLY when AppliedCount > 0. When the read-only capture genuinely
			// recovered zero tasks the operator gets an honest success=false.
			return new
			{
				success = report.AnyApplied,
				mode = "apply",
				requested = report.RequestedCount,
				inspected = report.InspectedCount,
			applied = report.Applied.Select(a => new
			{
				taskId = a.TaskId,
				attemptIdentity = a.AttemptIdentity,
				status = a.Status,
				reason = a.Reason,
				chatUrl = a.ChatUrl,
				discoveredMediaUrls = a.DiscoveredMediaUrls,
				downloadedPath = a.DownloadedPath,
				sha256 = a.Sha256,
				candidatePaths = a.CandidatePaths
			}),
			skipped = report.Skipped.Select(s => new
			{
				taskId = s.TaskId,
				attemptIdentity = s.AttemptIdentity,
				status = s.Status,
				reason = s.Reason,
				chatUrl = s.ChatUrl,
				discoveredMediaUrls = s.DiscoveredMediaUrls,
				downloadedPath = s.DownloadedPath,
				sha256 = s.Sha256
			}),
			failed = report.Failed.Select(f => new
			{
				taskId = f.TaskId,
				attemptIdentity = f.AttemptIdentity,
				status = f.Status,
				reason = f.Reason,
				chatUrl = f.ChatUrl,
				discoveredMediaUrls = f.DiscoveredMediaUrls,
				downloadedPath = f.DownloadedPath,
				sha256 = f.Sha256
			})
		};
		}
		finally
		{
			await _window.Dispatcher.InvokeAsync(() => ReleaseAffectedAccountLeases(
				lease.AcquiredAccounts,
				operationId,
				(acc, op) => _scheduler.ReleaseMaintenanceLease(acc, op)));
		}
	}

	private static List<string> ExtractExplicitTaskIds(System.Collections.Specialized.NameValueCollection query)
	{
		var values = new List<string>();
		foreach (var key in new[] { "attemptIdentities", "attemptIdentity", "attempt_identities", "attempt_identity", "taskIds", "taskId", "task_ids", "task_id" })
		{
			foreach (var raw in query.GetValues(key) ?? Array.Empty<string>())
				values.AddRange(raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
		}
		return values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
	}

    private static List<string> ExtractExplicitTaskIds(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            var list = new List<string>();
			foreach (var propertyName in new[] { "attemptIdentities", "taskIds" })
			{
				if (!doc.RootElement.TryGetProperty(propertyName, out var ids) || ids.ValueKind != JsonValueKind.Array) continue;
				foreach (var item in ids.EnumerateArray())
					if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
						list.Add(item.GetString()!);
			}
			foreach (var propertyName in new[] { "attemptIdentity", "taskId" })
				if (doc.RootElement.TryGetProperty(propertyName, out var item)
					&& item.ValueKind == JsonValueKind.String
					&& !string.IsNullOrWhiteSpace(item.GetString()))
					list.Add(item.GetString()!);
			return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// Observable runtime hook recording every maintenance-lease acquisition/release
    /// performed by the reconciliation-recovery apply endpoint (and the shared
    /// lease-orchestration helpers below). Tests assert against <see cref="Events"/>
    /// to prove the endpoint genuinely holds a per-account maintenance lease while it
    /// runs — this is a real behavioral signal, not a source-string assertion.
    /// </summary>
    public static class MaintenanceLeaseProbe
    {
        public sealed record LeaseEvent(string Kind, string AccountId, string OperationId, DateTimeOffset At);

        private static readonly object _gate = new();
        private static readonly List<LeaseEvent> _events = new();

        public static event Action<LeaseEvent>? OnEvent;

        public static IReadOnlyList<LeaseEvent> Events
        {
            get { lock (_gate) return _events.ToList(); }
        }

        public static int AcquiredCount
        {
            get { lock (_gate) return _events.Count(e => e.Kind == "acquired"); }
        }

        public static int ReleasedCount
        {
            get { lock (_gate) return _events.Count(e => e.Kind == "released"); }
        }

        public static void Reset()
        {
            lock (_gate)
            {
                _events.Clear();
                OnEvent = null;
            }
        }

        public static void Record(string kind, string accountId, string operationId)
        {
            var ev = new LeaseEvent(kind, accountId, operationId, DateTimeOffset.UtcNow);
            lock (_gate) _events.Add(ev);
            OnEvent?.Invoke(ev);
        }
    }

    /// <summary>
    /// Result of attempting to acquire a maintenance lease for every account the
    /// reconciliation-recovery apply endpoint is about to touch.
    /// </summary>
    public sealed record AffectedAccountLeaseResult(
        IReadOnlyList<string> AffectedAccounts,
        IReadOnlyList<string> AcquiredAccounts,
        bool AllAcquired);

    /// <summary>
    /// Acquires a maintenance lease for each distinct account in <paramref name="accountIds"/>
    /// (mirroring the login endpoint's per-account lease). Every successful acquisition is
    /// reported to <see cref="MaintenanceLeaseProbe"/> so the behavior is observable. If any
    /// account cannot be leased, already-acquired leases are rolled back and an empty
    /// acquisition list is returned (caller must NOT proceed).
    /// </summary>
    public static AffectedAccountLeaseResult TryAcquireAffectedAccountLeases(
        IEnumerable<string>? accountIds,
        string operationId,
        Func<string, string, bool> tryAcquire,
        Func<string, string, bool> tryRelease)
    {
        var affected = (accountIds ?? Array.Empty<string>())
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var acquired = new List<string>();
        foreach (var accountId in affected)
        {
            if (tryAcquire(accountId, operationId))
            {
                MaintenanceLeaseProbe.Record("acquired", accountId, operationId);
                acquired.Add(accountId);
            }
            else
            {
                // Roll back partial holds so we never leave a half-locked state.
                foreach (var taken in acquired)
                {
                    tryRelease(taken, operationId);
                    MaintenanceLeaseProbe.Record("released", taken, operationId);
                }

                return new AffectedAccountLeaseResult(affected, new List<string>(), false);
            }
        }

        return new AffectedAccountLeaseResult(affected, acquired, acquired.Count == affected.Count);
    }

    /// <summary>
    /// Releases every acquired maintenance lease and reports each release to
    /// <see cref="MaintenanceLeaseProbe"/>. Intended to be called from a finally block.
    /// </summary>
    public static void ReleaseAffectedAccountLeases(
        IEnumerable<string>? acquiredAccounts,
        string operationId,
        Func<string, string, bool> tryRelease)
    {
        if (acquiredAccounts == null) return;
        foreach (var accountId in acquiredAccounts)
        {
            tryRelease(accountId, operationId);
            MaintenanceLeaseProbe.Record("released", accountId, operationId);
        }
    }

    /// <summary>
    /// 获取媒体列表
    /// </summary>
    private async Task<object> GetMediaListAsync()
    {
        return await _window.Dispatcher.InvokeAsync(() =>
        {
            var media = _window.GetMediaItems().Select(m => new
            {
                uniqueKey = m.UniqueKey,
                taskId = m.TaskId,
                type = m.Type,
                url = m.Url,
                thumbnail = m.Thumbnail,
                vid = m.Vid,
                accountId = m.AccountId,
                platform = m.Platform,
                addedTime = m.AddedTime,
                downloadedTime = m.DownloadedTime,
                localPath = m.LocalPath,
                fileSize = m.FileSize,
                status = m.Status.ToString(),
                isWatermarkRemoved = m.IsWatermarkRemoved,
                cleanPath = m.CleanPath,
                errorMessage = m.ErrorMessage
            }).ToList();

            return new { success = true, media };
        });
    }

    /// <summary>
    /// 校验前端/工厂传入的角色、场景参考图。管理器只校验和执行上传，不托管素材库。
    /// </summary>
    private Task<object> ValidateAssetsAsync(string body)
    {
        try
        {
            var request = ParseAssetValidationRequest(body);
            if (request == null)
                return Task.FromResult<object>(new { success = false, error = "无效的请求数据" });

            var assets = request.Assets
                .Where(asset => !string.IsNullOrWhiteSpace(asset.Path))
                .ToList();
            var results = assets.Select(ValidateAssetReference).ToList();
            return Task.FromResult<object>(new
            {
                success = true,
                total = results.Count,
                existing = results.Count(r => r.Exists),
                missing = results.Count(r => !r.Exists),
                imageLike = results.Count(r => r.IsImageLike),
                assets = results.Select(r => new
                {
                    path = r.Path,
                    fullPath = r.FullPath,
                    type = r.Type,
                    name = r.Name,
                    extension = r.Extension,
                    exists = r.Exists,
                    isImageLike = r.IsImageLike,
                    fileSize = r.FileSize,
                    error = r.Error
                }).ToList()
            });
        }
        catch (Exception ex)
        {
            return Task.FromResult<object>(new { success = false, error = $"素材校验失败: {ex.Message}" });
        }
    }

    /// <summary>
    /// 获取素材库列表：给前端按小说、集数、镜头检查生产结果。
    /// </summary>
    private async Task<object> GetMaterialListAsync(System.Collections.Specialized.NameValueCollection query)
    {
        return await _window.Dispatcher.InvokeAsync(() =>
        {
            var scanner = new MaterialLibraryScanner();
            var filteredItems = FilterMaterials(scanner.Scan(_window), query).ToList();
            var page = ParsePositiveInt(query["page"]);
            var pageSize = ParsePositiveInt(query["pageSize"] ?? query["page_size"] ?? query["limit"]);
            var pageItems = page.HasValue || pageSize.HasValue
                ? filteredItems
                    .Skip(((page ?? 1) - 1) * (pageSize ?? 50))
                    .Take(pageSize ?? 50)
                    .ToList()
                : filteredItems;
            var materials = pageItems.Select(ToMaterialDto).ToList();
            return new
            {
                success = true,
                count = filteredItems.Count,
                page = page,
                pageSize = pageSize,
                returned = materials.Count,
                materials
            };
        });
    }

    /// <summary>
    /// 获取素材库汇总：前端仪表盘可直接看缺失、异常、待重生。
    /// </summary>
    private async Task<object> GetMaterialSummaryAsync()
    {
        return await _window.Dispatcher.InvokeAsync(() =>
        {
            var items = new MaterialLibraryScanner().Scan(_window);
            var byNovel = items
                .GroupBy(i => string.IsNullOrWhiteSpace(i.NovelName) ? "未命名" : i.NovelName)
                .OrderBy(g => g.Key)
                .Select(g => new
                {
                    novelName = g.Key,
                    total = g.Count(),
                    completed = g.Count(IsMaterialComplete),
                    missing = g.Count(i => !i.FileExists),
                    invalid = g.Count(IsMaterialInvalid),
                    missingReferenceImages = g.Count(i => i.MissingReferenceImageCount > 0),
                    needsRegeneration = g.Count(i => i.NeedsRegeneration),
                    episodes = g
                        .GroupBy(i => string.IsNullOrWhiteSpace(i.Episode) ? "未分集" : i.Episode)
                        .OrderBy(e => e.Key)
                        .Select(e => new
                        {
                            episode = e.Key,
                            total = e.Count(),
                            completed = e.Count(IsMaterialComplete),
                            missing = e.Count(i => !i.FileExists),
                            invalid = e.Count(IsMaterialInvalid),
                            missingReferenceImages = e.Count(i => i.MissingReferenceImageCount > 0),
                            needsRegeneration = e.Count(i => i.NeedsRegeneration)
                        })
                        .ToList()
                })
                .ToList();

            return new
            {
                success = true,
                total = items.Count,
                completed = items.Count(IsMaterialComplete),
                missing = items.Count(i => !i.FileExists),
                invalid = items.Count(IsMaterialInvalid),
                missingReferenceImages = items.Count(i => i.MissingReferenceImageCount > 0),
                needsRegeneration = items.Count(i => i.NeedsRegeneration),
                canRequeue = items.Count(i => i.CanRequeue),
                byNovel
            };
        });
    }

    /// <summary>
    /// 标记或取消标记素材需要重生。
    /// </summary>
    private async Task<object> MarkMaterialRegenerationAsync(string body)
    {
        try
        {
            var request = ParseMaterialActionRequest(body);
            if (request == null)
                return new { success = false, error = "无效的请求数据" };

            return await _window.Dispatcher.InvokeAsync<object>(() =>
            {
                var scanner = new MaterialLibraryScanner();
                var item = FindMaterial(scanner.Scan(_window), request);
                if (item == null)
                    return new { success = false, error = "素材不存在" };

                scanner.SetNeedsRegeneration(item, request.NeedsRegeneration ?? true);
                return new
                {
                    success = true,
                    material = ToMaterialDto(item)
                };
            });
        }
        catch (Exception ex)
        {
            return new { success = false, error = $"标记失败: {ex.Message}" };
        }
    }

    /// <summary>
    /// 根据素材库记录重新入队，仍然走唯一的 TaskScheduler。
    /// </summary>
    private async Task<object> RequeueMaterialAsync(string body)
    {
        try
        {
            var request = ParseMaterialActionRequest(body);
            if (request == null)
                return new { success = false, error = "无效的请求数据" };

            return await _window.Dispatcher.InvokeAsync<object>(() =>
            {
                var scanner = new MaterialLibraryScanner();
                var item = FindMaterial(scanner.Scan(_window), request);
                if (item == null)
                    return new { success = false, error = "素材不存在" };
                if (!item.CanRequeue)
                    return new { success = false, error = "这个素材缺少原始提示词，不能自动重生" };

                var task = scanner.CreateRetryTask(item);
                var accepted = _scheduler.AddTask(task);
                if (!accepted)
                    return new
                    {
                        success = false,
                        taskId = task.Id,
                        attempt = task.Attempt,
                        attemptIdentity = task.AttemptIdentity,
                        error = task.LastError ?? "任务被拒绝"
                    };

                scanner.SetNeedsRegeneration(item, false);
                return new
                {
                    success = true,
                    taskId = task.Id,
                    attempt = task.Attempt,
                    attemptIdentity = task.AttemptIdentity,
                    promptDigest = task.PromptDigest,
                    novelName = task.NovelName,
                    episode = task.Episode,
                    shotId = task.ShotId,
                    status = task.Status.ToString()
                };
            });
        }
        catch (Exception ex)
        {
            return new { success = false, error = $"重新入队失败: {ex.Message}" };
        }
    }

    /// <summary>
    /// 从素材库视图移出素材记录。只写 hidden 清单，不删除源文件、不删除任务回执。
    /// </summary>
    private async Task<object> HideMaterialsAsync(string body)
    {
        try
        {
            var request = ParseMaterialHideRequest(body);
            if (request == null)
                return new { success = false, error = "无效的请求数据" };

            return await _window.Dispatcher.InvokeAsync<object>(() =>
            {
                var scanner = new MaterialLibraryScanner();
                var items = scanner.Scan(_window);
                var targets = FindMaterialsForHide(items, request).ToList();
                if (!request.Apply)
                {
                    return new
                    {
                        success = true,
                        dryRun = true,
                        count = targets.Count,
                        materials = targets.Select(ToMaterialDto).ToList()
                    };
                }

                scanner.HideMany(targets);
                return new
                {
                    success = true,
                    hidden = targets.Count,
                    materials = targets.Select(ToMaterialDto).ToList()
                };
            });
        }
        catch (Exception ex)
        {
            return new { success = false, error = $"移出素材记录失败: {ex.Message}" };
        }
    }


    /// <summary>
    /// 获取额度信息（含 QuotaLedger 日账本）
    /// </summary>
    private async Task<object> GetQuotaAsync()
    {
        return await _window.Dispatcher.InvokeAsync(() =>
        {
			_window.NormalizeDailyQuotaStates();
            var usageManager = _window.GetQuotaUsageManager();
            var quotaLedger = _window.GetQuotaLedger();
            var todayEntries = quotaLedger.GetTodayAll();
            var accounts = _window.GetAccountsList().Select(a =>
            {
                var ledgerUsed = a.Type == AccountType.Dola
                    ? quotaLedger.GetTodayUsedCount(a.Id)
                    : 0;
                var exhausted = a.Type == AccountType.Dola && quotaLedger.IsExhaustedToday(a.Id);
                var ledgerEntry = todayEntries.FirstOrDefault(e => e.AccountId == a.Id);
				var quotaSnapshot = a.Type == AccountType.Dola
					? quotaLedger.ResolvePresentationSnapshot(a.Id, a.PlatformRemainingQuota, a.DolaQuotaConfirmedAt, a.DolaQuotaSource)
					: new QuotaPresentationSnapshot(a.PlatformRemainingQuota, "platform_cached", a.PlatformRemainingQuota >= 0 ? "stale" : "unknown", null, null);
                var ledgerRemaining = a.Type == AccountType.Dola
                    ? ResolveLedgerPresentationRemaining(quotaLedger, a, quotaSnapshot)
                    : -1;
                return new
                {
                    id = a.Id,
                    email = ExtractEmailFromAccount(a),
                    name = a.Name,
                    platform = a.Type.ToString(),
					remainingQuota = quotaSnapshot.Remaining,
					platformRemainingQuota = a.PlatformRemainingQuota,
					effectiveRemainingQuota = quotaSnapshot.Remaining,
					quotaSource = quotaSnapshot.Source,
					quotaConfidence = quotaSnapshot.Confidence,
					quotaCheckedAt = quotaSnapshot.CheckedAt,
					generationSlotsRemaining = a.Type == AccountType.Dola
						? ToGenerationSlots(quotaSnapshot.Remaining)
						: quotaSnapshot.Remaining,
                    ledgerRemainingQuota = ledgerRemaining,
                    ledgerUsedCount = ledgerUsed,
                    ledgerExhausted = exhausted,
                    quotaExhaustedAt = ledgerEntry?.QuotaExhaustedAt,
                    nextRetryAfter = ledgerEntry?.NextRetryAfter,
                    dailyQuota = QuotaLedger.DefaultDolaDailyQuota
                };
            }).ToList();

            var ledgerSummary = quotaLedger.GetTodayAll().Select(e => new
            {
                accountId = e.AccountId,
                date = e.Date,
                dailyQuota = e.DailyQuota,
                usedCount = e.UsedCount,
				usedUnits = e.UsedUnits,
                remainingQuota = e.RemainingQuota,
				remainingUnits = e.RemainingUnits,
				unitCost = e.UnitCost,
                quotaExhaustedAt = e.QuotaExhaustedAt,
                nextRetryAfter = e.NextRetryAfter,
                exhaustedReason = e.ExhaustedReason ?? "",
                lastTaskId = e.LastTaskId ?? "",
                lastConsumedAt = e.LastConsumedAt
            }).ToList();

            return new
            {
                success = true,
                accounts,
                usageSummary = usageManager.GetSummary(7),
                recentQuotaUnavailable = usageManager.GetRecentQuotaUnavailableRecords(50),
                quotaLedger = ledgerSummary
            };
        });
    }

    private static IEnumerable<MaterialLibraryItem> FilterMaterials(
        IReadOnlyList<MaterialLibraryItem> items,
        System.Collections.Specialized.NameValueCollection query)
    {
        var novel = query["novel"] ?? query["novelName"] ?? query["novel_name"];
        var episode = query["episode"];
        var shotId = query["shot_id"] ?? query["shotId"];
        var status = query["status"];
        var type = NormalizeMaterialType(query["type"] ?? query["materialType"] ?? query["material_type"]);
        var q = query["q"] ?? query["keyword"];
        var needsRegeneration = ParseNullableBool(query["needs_regeneration"] ?? query["needsRegeneration"]);
        var missing = ParseNullableBool(query["missing"]);
        var invalid = ParseNullableBool(query["invalid"]);
        var assetKind = query["asset_kind"] ?? query["assetKind"];

        return items.Where(item =>
        {
            if (!IsBlankOrEqual(item.NovelName, novel)) return false;
            if (!IsBlankOrEqual(item.Episode, episode)) return false;
            if (!IsBlankOrEqual(item.ShotId, shotId)) return false;
            if (!IsBlankOrEqual(item.Type, type)) return false;
            if (!IsBlankOrEqual(item.Status, status)) return false;
            if (!IsBlankOrEqual(item.AssetKind, assetKind)) return false;
            if (needsRegeneration.HasValue && item.NeedsRegeneration != needsRegeneration.Value) return false;
            if (missing.HasValue && (!item.FileExists) != missing.Value) return false;
            if (invalid.HasValue && IsMaterialInvalid(item) != invalid.Value) return false;
            if (!string.IsNullOrWhiteSpace(q))
            {
                var searchable = string.Join(" ", item.NovelName, item.Episode, item.ShotId, item.AttemptIdentity,
                    item.FileName, item.AccountName, item.AccountId, item.ReferenceStateText, item.Status, item.LastError);
                if (!searchable.Contains(q, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        });
    }

    private static object ToMaterialDto(MaterialLibraryItem item) => new
    {
        key = item.Key,
        source = item.Source,
        type = item.Type,
        assetKind = item.AssetKind,
        status = item.Status,
        success = item.Success,
        complete = IsMaterialComplete(item),
        novelName = item.NovelName,
        episode = item.Episode,
        shotId = item.ShotId,
        timelineStartSec = item.TimelineStartSec,
        timelineEndSec = item.TimelineEndSec,
        timeRange = item.TimeRange,
        attempt = item.Attempt,
        attemptIdentity = item.AttemptIdentity,
        promptDigest = item.PromptDigest,
        platform = item.Platform,
        model = item.Model,
        duration = item.Duration,
        ratio = item.Ratio,
        accountId = item.AccountId,
        accountName = item.AccountName,
        referenceImages = item.ReferenceImagePaths,
        referenceImageCount = item.ReferenceImageCount,
        missingReferenceImageCount = item.MissingReferenceImageCount,
        missingReferenceImages = item.MissingReferenceImages,
        referenceState = item.ReferenceStateText,
        mediaUrl = item.MediaUrl,
        filePath = item.FilePath,
        fileName = item.FileName,
        thumbnailPath = item.ThumbnailPath,
        outputPath = item.OutputPath,
        outputDirectory = item.OutputDirectory,
        outputFileName = item.OutputFileName,
        taskDir = item.TaskDir,
        promptPath = item.PromptPath,
        createdAt = item.CreatedTime,
        startedAt = item.StartTime,
        completedAt = item.CompletedTime,
        fileModifiedAt = item.FileModifiedTime,
        productionTime = item.ProductionTime,
        productionTimeSource = item.ProductionTimeSource,
        productionTimeText = item.ProductionTimeLine,
        fileSize = item.FileSize,
        fileExists = item.FileExists,
        looksLikeMp4 = item.LooksLikeMp4,
        fileState = item.FileStateText,
        duplicateCount = item.DuplicateCount,
        needsRegeneration = item.NeedsRegeneration,
        canOpen = item.CanOpen,
        canRequeue = item.CanRequeue,
        lastError = item.LastError
    };

    private static bool IsMaterialComplete(MaterialLibraryItem item) =>
        item.Success && item.FileExists && (item.Type == "image" || item.LooksLikeMp4);

    private static bool IsMaterialInvalid(MaterialLibraryItem item) =>
        item.Type == "video" && item.FileExists && !item.LooksLikeMp4;

    private static bool IsBlankOrEqual(string value, string? expected) =>
        string.IsNullOrWhiteSpace(expected) || string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

    private static string? NormalizeMaterialType(string? type)
    {
        if (string.IsNullOrWhiteSpace(type)) return null;
        return type.Trim() switch
        {
            "视频" or "视频素材" => "video",
            "图片" or "图片素材" => "image",
            _ => type.Trim()
        };
    }

    private static MaterialLibraryItem? FindMaterial(IReadOnlyList<MaterialLibraryItem> items, MaterialActionRequest request)
    {
        return items.FirstOrDefault(item =>
            (!string.IsNullOrWhiteSpace(request.Key) && string.Equals(item.Key, request.Key, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(request.AttemptIdentity) && string.Equals(item.AttemptIdentity, request.AttemptIdentity, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(request.FilePath)
                && !string.IsNullOrWhiteSpace(item.FilePath)
                && PathsEqual(item.FilePath, request.FilePath)));
    }

    private static IEnumerable<MaterialLibraryItem> FindMaterialsForHide(
        IReadOnlyList<MaterialLibraryItem> items,
        MaterialHideRequest request)
    {
        var keys = new HashSet<string>(request.Keys.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        var filePaths = request.FilePaths.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        return items.Where(item =>
            keys.Contains(item.Key)
            || (!string.IsNullOrWhiteSpace(item.FilePath) && filePaths.Any(path => PathsEqual(item.FilePath, path))));
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ========== 工具方法 ==========

    private async Task<string> ReadRequestBodyAsync(HttpListenerRequest request)
    {
        if (!request.HasEntityBody) return "";
        
        using var reader = new StreamReader(
            request.InputStream,
            ResolveRequestBodyEncoding(request.ContentType, request.ContentEncoding),
            detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync();
    }

    public static Encoding ResolveRequestBodyEncoding(string? contentType, Encoding? requestEncoding)
    {
        if (!string.IsNullOrWhiteSpace(contentType)
            && contentType.Contains("charset", StringComparison.OrdinalIgnoreCase))
            return requestEncoding ?? Encoding.UTF8;

        if (!string.IsNullOrWhiteSpace(contentType)
            && contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            return Encoding.UTF8;

        return requestEncoding ?? Encoding.UTF8;
    }

    private async Task WriteJsonResponseAsync(HttpListenerResponse response, object data, int statusCode = 200)
    {
        var json = JsonSerializer.Serialize(data);
        var buffer = Encoding.UTF8.GetBytes(json);

        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentEncoding = Encoding.UTF8;
        response.ContentLength64 = buffer.Length;

        await response.OutputStream.WriteAsync(buffer);
        response.Close();
    }

    /// <summary>
    /// GET /api/v1/tasks/{id}/video — 流式返回任务生成的 mp4 文件。
    /// 行为契约：
    ///   - 任务不存在 → 404 JSON {success:false, error:"task_not_found"}
    ///   - downloadedPath 文件存在 → 200/206 video/mp4，流式写入 OutputStream，支持 Range
    ///   - 任务 status != Completed 且无本地文件 → 409 JSON {success:false, error:"not_ready", status}
    ///   - Completed 且 downloadedPath 文件存在 → 200/206 video/mp4，流式写入 OutputStream，支持 Range
    ///   - Completed 仅有 mediaUrl（无本地文件）→ 200 JSON {success:true, mediaUrl, downloadedPath}，由客户端自行下载
    ///   - Completed 但既无 downloadedPath 也无 mediaUrl → 404 JSON {success:false, error:"no_video_available"}
    /// </summary>
    private async Task GetTaskVideoAsync(string taskId, HttpListenerRequest request, HttpListenerResponse response)
    {
        if (string.IsNullOrWhiteSpace(taskId))
        {
            await WriteJsonResponseAsync(response, new { success = false, error = "task_not_found" }, 404);
            return;
        }

        var task = await _window.Dispatcher.InvokeAsync(() =>
        {
            _scheduler.RecoverTimedOutRunningTasks();
            return _scheduler.Tasks
                .Where(t => t.Id == taskId)
                .OrderByDescending(t => t.Attempt)
                .ThenByDescending(t => GetTaskProgress(t))
                .ThenByDescending(t => t.CreatedTime)
                .FirstOrDefault();
        });

        if (task == null)
        {
            await WriteJsonResponseAsync(response, new { success = false, error = "task_not_found" }, 404);
            return;
        }

        var filePath = task.DownloadedPath;
        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            await StreamVideoFileAsync(filePath, request, response);
            return;
        }

        if (task.Status != TaskStatus.Completed)
        {
            await WriteJsonResponseAsync(response, new { success = false, error = "not_ready", status = task.Status.ToString(), mediaUrl = task.MediaUrl ?? "", downloadedPath = task.DownloadedPath ?? "" }, 409);
            return;
        }

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            if (!string.IsNullOrWhiteSpace(task.MediaUrl))
            {
                await WriteJsonResponseAsync(response, new
                {
                    success = true,
                    mediaUrl = task.MediaUrl,
                    downloadedPath = task.DownloadedPath ?? ""
                });
                return;
            }
            await WriteJsonResponseAsync(response, new { success = false, error = "no_video_available" }, 404);
            return;
        }
    }

    /// <summary>
    /// 以 HttpListenerResponse.OutputStream 流式返回本地视频文件，支持 HTTP Range 请求（206 Partial Content）。
    /// </summary>
    private async Task StreamVideoFileAsync(string filePath, HttpListenerRequest request, HttpListenerResponse response)
    {
        long totalSize;
        try
        {
            var fileInfo = new FileInfo(filePath);
            if (!fileInfo.Exists)
            {
                await WriteJsonResponseAsync(response, new { success = false, error = "no_video_available" }, 404);
                return;
            }
            totalSize = fileInfo.Length;
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.StreamVideo.Stat", ex);
            await WriteJsonResponseAsync(response, new { success = false, error = "video_file_unreadable" }, 500);
            return;
        }

        long start = 0;
        long end = totalSize - 1;
        var isPartial = false;

        var rangeHeader = request.Headers["Range"];
        if (!string.IsNullOrWhiteSpace(rangeHeader)
            && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var rangeSpec = rangeHeader.Substring(6).Trim();
            var dashIdx = rangeSpec.IndexOf('-');
            if (dashIdx >= 0)
            {
                var startPart = rangeSpec.Substring(0, dashIdx).Trim();
                var endPart = rangeSpec.Substring(dashIdx + 1).Trim();

                if (!string.IsNullOrEmpty(startPart) && long.TryParse(startPart, out var s))
                {
                    start = s;
                    if (!string.IsNullOrEmpty(endPart) && long.TryParse(endPart, out var e))
                        end = e >= 0 ? Math.Min(e, totalSize - 1) : totalSize - 1;
                    else
                        end = totalSize - 1;
                    isPartial = true;
                }
                else if (string.IsNullOrEmpty(startPart) && !string.IsNullOrEmpty(endPart) && long.TryParse(endPart, out var suffix))
                {
                    // bytes=-N → 最后 N 字节
                    start = Math.Max(0, totalSize - suffix);
                    end = totalSize - 1;
                    isPartial = true;
                }
            }
        }

        if (start < 0 || start >= totalSize || end < start || end >= totalSize)
        {
            response.StatusCode = 416; // Range Not Satisfiable
            response.ContentType = "application/json";
            response.Headers["Content-Range"] = $"bytes */{totalSize}";
            response.ContentLength64 = 0;
            response.Close();
            return;
        }

        var length = end - start + 1;
        response.StatusCode = isPartial ? 206 : 200;
        response.ContentType = "video/mp4";
        response.Headers["Accept-Ranges"] = "bytes";
        response.Headers["Content-Range"] = $"bytes {start}-{end}/{totalSize}";
        response.ContentLength64 = length;

        FileStream? fileStream = null;
        try
        {
            fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            fileStream.Position = start;

            var buffer = new byte[64 * 1024];
            long remaining = length;
            while (remaining > 0)
            {
                var toRead = (int)Math.Min(buffer.Length, remaining);
                var read = await fileStream.ReadAsync(buffer, 0, toRead);
                if (read <= 0) break;
                await response.OutputStream.WriteAsync(buffer, 0, read);
                remaining -= read;
            }
        }
        catch (Exception ex)
        {
            // 客户端断开等：仅记录，不再尝试写响应（连接已不可写）
            App.LogException("ApiServer.StreamVideo.Write", ex);
        }
        finally
        {
            try { fileStream?.Dispose(); } catch { }
            try { response.Close(); } catch { }
        }
    }

    private static AssetValidationRequest? ParseAssetValidationRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        var request = new AssetValidationRequest();
        foreach (var path in GetStringList(root, "reference_images", "referenceImages", "ReferenceImages", "reference_image_paths", "referenceImagePaths") ?? new List<string>())
            request.Assets.Add(new AssetReferenceInput { Path = path, Type = "reference" });

        if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsElement.EnumerateArray())
            {
                if (asset.ValueKind == JsonValueKind.String)
                {
                    var path = asset.GetString();
                    if (!string.IsNullOrWhiteSpace(path))
                        request.Assets.Add(new AssetReferenceInput { Path = path, Type = "reference" });
                    continue;
                }

                if (asset.ValueKind != JsonValueKind.Object) continue;
                var assetPath = GetString(asset, "path", "filePath", "file_path", "url");
                if (string.IsNullOrWhiteSpace(assetPath)) continue;
                request.Assets.Add(new AssetReferenceInput
                {
                    Path = assetPath,
                    Type = GetString(asset, "type", "assetType", "asset_type") ?? "",
                    Name = GetString(asset, "name", "label") ?? ""
                });
            }
        }

        var singlePath = GetString(root, "path", "filePath", "file_path");
        if (!string.IsNullOrWhiteSpace(singlePath))
            request.Assets.Add(new AssetReferenceInput { Path = singlePath, Type = "reference" });

        request.Assets = request.Assets
            .GroupBy(asset => asset.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        return request;
    }

    private static AssetValidationResult ValidateAssetReference(AssetReferenceInput asset)
    {
        var result = new AssetValidationResult
        {
            Path = asset.Path,
            Type = string.IsNullOrWhiteSpace(asset.Type) ? "reference" : asset.Type,
            Name = asset.Name
        };

        if (Uri.TryCreate(asset.Path, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == "blob"))
        {
            result.Error = "仅支持本地文件路径";
            result.Extension = Path.GetExtension(uri.AbsolutePath);
            result.IsImageLike = IsImageLikeExtension(result.Extension);
            return result;
        }

        try
        {
            result.FullPath = Path.GetFullPath(asset.Path);
            result.Extension = Path.GetExtension(result.FullPath);
            result.IsImageLike = IsImageLikeExtension(result.Extension);
            result.Exists = File.Exists(result.FullPath);
            if (result.Exists)
            {
                result.FileSize = new FileInfo(result.FullPath).Length;
                if (!result.IsImageLike) result.Error = "文件存在，但不是常见图片扩展";
            }
            else
            {
                result.Error = "文件不存在";
            }
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
        }
        return result;
    }

    private static ApiTaskRequest? ParseApiTaskRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        var request = new ApiTaskRequest
        {
            TaskId = GetString(root, "task_id", "taskId", "TaskId"),
            NovelName = GetString(root, "novel_name", "novelName", "NovelName"),
            Episode = GetString(root, "episode", "Episode"),
            ShotId = GetString(root, "shot_id", "shotId", "ShotId"),
            TimelineStartSec = GetDouble(root, "timeline_start_sec", "timelineStartSec", "start_sec", "startSec"),
            TimelineEndSec = GetDouble(root, "timeline_end_sec", "timelineEndSec", "end_sec", "endSec"),
			Attempt = GetInt(root, "attempt", "Attempt"),
            AccountId = GetString(root, "account_id", "accountId", "AccountId"),
            Platform = GetString(root, "platform", "Platform"),
            Prompt = GetString(root, "prompt", "Prompt"),
            Duration = GetString(root, "duration", "Duration"),
            Ratio = GetString(root, "ratio", "Ratio"),
            ReferenceImages = GetStringList(root, "reference_images", "referenceImages", "ReferenceImages"),
            OutputDirectory = GetString(root, "output_directory", "outputDirectory", "OutputDirectory"),
            OutputFileName = GetString(root, "output_filename", "outputFileName", "outputFilename", "OutputFileName"),
            OutputPath = GetString(root, "output_path", "outputPath", "OutputPath"),
            MaxRetries = GetInt(root, "max_retries", "maxRetries", "MaxRetries"),
            MaxAttempts = GetInt(root, "max_attempts", "maxAttempts", "MaxAttempts"),
            AutoRetry = GetBool(root, "auto_retry", "autoRetry", "AutoRetry"),
            UploadValidationOnly = GetBool(root, "upload_validation_only", "uploadValidationOnly", "UploadValidationOnly"),
            ExperimentId = GetString(root, "experiment_id", "experimentId", "ExperimentId"),
            SubmitIntentId = GetString(root, "submit_intent_id", "submitIntentId", "SubmitIntentId")
        };
        if ((!request.TimelineStartSec.HasValue || !request.TimelineEndSec.HasValue)
            && TryParseTimeRange(GetString(root, "time_range", "timeRange", "TimeRange"), out var parsedStart, out var parsedEnd))
        {
            request.TimelineStartSec ??= parsedStart;
            request.TimelineEndSec ??= parsedEnd;
        }
        return request;
    }

    private static string? GetString(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        return null;
    }

    private static int? GetInt(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out var parsed))
                return parsed;
        }
        return null;
    }

    private static double? GetDouble(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var parsed)) return parsed;
            if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), out parsed)) return parsed;
        }
        return null;
    }

    private static bool TryParseTimeRange(string? text, out double start, out double end)
    {
        start = 0;
        end = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var match = Regex.Match(text, @"(?<start>\d+(?:\.\d+)?)\s*(?:-|~|—|至|到)\s*(?<end>\d+(?:\.\d+)?)");
        if (!match.Success) return false;
        return double.TryParse(match.Groups["start"].Value, out start)
            && double.TryParse(match.Groups["end"].Value, out end);
    }

    private static bool? GetBool(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.True) return true;
            if (value.ValueKind == JsonValueKind.False) return false;
            if (value.ValueKind == JsonValueKind.String)
                return ParseNullableBool(value.GetString());
        }
        return null;
    }

    private static bool? ParseNullableBool(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (bool.TryParse(value, out var parsed)) return parsed;
        return value.Trim() switch
        {
            "1" => true,
            "0" => false,
            "是" => true,
            "否" => false,
            _ => null
        };
    }

    private static List<string> GetMissingReferenceImages(IEnumerable<string> paths) =>
        paths.Where(path => !string.IsNullOrWhiteSpace(path) && !File.Exists(path)).ToList();

    /// <summary>
    /// [P1-4] 把任务的参考图路径列表展开为结构化附件数组,工厂可据此判断
    /// 每张图的角色、本地路径、sha256、上传状态、materialId、缺失原因。
    /// 角色(role)由提交顺序 + 启发式推断(首张=主角色/前几张=角色/末几张=场景)。
    /// </summary>
    private static List<object> BuildReferenceImageAttachments(VideoTask t, IReadOnlyList<string> paths)
    {
        var result = new List<object>(paths.Count);
        var missingSet = new HashSet<string>(GetMissingReferenceImages(paths), StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < paths.Count; i++)
        {
            var path = paths[i] ?? "";
            bool exists = !missingSet.Contains(path) && !string.IsNullOrWhiteSpace(path) && File.Exists(path);
            string sha = exists ? TryComputeSha256OrEmpty(path) : "";
            string role = InferReferenceImageRole(i, paths.Count);
            string uploaded = exists ? "local_resolved" : "missing";
            string materialId = exists ? Path.GetFileNameWithoutExtension(path) : "";
            string reason = exists
                ? ""
                : (string.IsNullOrWhiteSpace(path) ? "empty_path" : "file_not_found_on_disk");
            result.Add(new
            {
                index = i,
                role,
                localPath = path,
                sha256 = sha,
                uploaded,
                materialId,
                missingReason = reason
            });
        }
        return result;
    }

    private static string InferReferenceImageRole(int index, int total)
    {
        if (total <= 0) return "unknown";
        if (index == 0) return "primary_character";
        if (index == total - 1 && total >= 3) return "primary_scene";
        if (index < 3) return "character_reference";
        return "scene_reference";
    }

    private static string TryComputeSha256OrEmpty(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var sha = System.Security.Cryptography.SHA256.Create();
            var bytes = sha.ComputeHash(stream);
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
        catch (Exception ex)
        {
            App.LogException("ApiServer.ReferenceImageSha", ex);
            return "";
        }
    }

    private static bool IsImageLikeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) return false;
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string>? GetStringList(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
                continue;

            return value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item!)
                .ToList();
        }
        return null;
    }

    private static int? ParsePositiveInt(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return int.TryParse(value, out var parsed) && parsed > 0 ? parsed : null;
    }

    /// <summary>
    /// 批量登录请求
    /// </summary>
    private static BatchLoginRequest? ParseBatchLoginRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        var ids = GetStringList(doc.RootElement, "AccountIds", "accountIds", "account_ids");
        return ids == null ? null : new BatchLoginRequest { AccountIds = ids };
    }

    private class BatchLoginRequest
    {
        public List<string> AccountIds { get; set; } = new();
    }

    private class AssetValidationRequest
    {
        public List<AssetReferenceInput> Assets { get; set; } = new();
    }

    private class AssetReferenceInput
    {
        public string Path { get; set; } = "";
        public string Type { get; set; } = "";
        public string Name { get; set; } = "";
    }

    private class AssetValidationResult
    {
        public string Path { get; set; } = "";
        public string FullPath { get; set; } = "";
        public string Type { get; set; } = "";
        public string Name { get; set; } = "";
        public string Extension { get; set; } = "";
        public bool Exists { get; set; }
        public bool IsImageLike { get; set; }
        public long FileSize { get; set; }
        public string Error { get; set; } = "";
    }

    /// <summary>
    /// 添加账号请求
    /// </summary>
    private static AddAccountRequest? ParseAddAccountRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return new AddAccountRequest
        {
            Email = GetString(root, "email", "Email") ?? "",
            Password = GetString(root, "password", "Password") ?? "",
            RecoveryEmail = GetString(root, "recoveryEmail", "recovery_email", "RecoveryEmail") ?? "",
            Type = GetString(root, "type", "Type") ?? "dola"
        };
    }

    private class AddAccountRequest
    {
        public string Email { get; set; } = "";
        public string Password { get; set; } = "";
        public string RecoveryEmail { get; set; } = "";
        public string Type { get; set; } = "dola";
    }

    /// <summary>
    /// 更新账号请求
    /// </summary>
    private static UpdateAccountRequest? ParseUpdateAccountRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return new UpdateAccountRequest
        {
            AccountId = GetString(root, "accountId", "account_id", "AccountId") ?? "",
            Password = GetString(root, "password", "Password") ?? "",
            RecoveryEmail = GetString(root, "recoveryEmail", "recovery_email", "RecoveryEmail") ?? ""
			,ClearAutoLoginBlock = root.TryGetProperty("clearAutoLoginBlock", out var clearBlock)
				&& clearBlock.ValueKind is JsonValueKind.True
        };
    }

    private class UpdateAccountRequest
    {
        public string AccountId { get; set; } = "";
        public string Password { get; set; } = "";
        public string RecoveryEmail { get; set; } = "";
		public bool ClearAutoLoginBlock { get; set; }
    }

    /// <summary>
    /// 取消任务请求
    /// </summary>
    private static CancelTaskRequest? ParseCancelTaskRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return new CancelTaskRequest
        {
            TaskId = GetString(root, "taskId", "task_id", "TaskId") ?? ""
        };
    }

    private class CancelTaskRequest
    {
        public string TaskId { get; set; } = "";
    }

    /// <summary>
    /// 重试任务请求
    /// </summary>
    private static RetryTaskRequest? ParseRetryTaskRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return new RetryTaskRequest
        {
            TaskId = GetString(root, "taskId", "task_id", "TaskId") ?? ""
        };
    }

    private class RetryTaskRequest
    {
        public string TaskId { get; set; } = "";
    }

    private static ExecutionQualificationRequest? ParseExecutionQualificationRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        return new ExecutionQualificationRequest
        {
            Concurrency = GetInt(root, "concurrency", "Concurrency", "maxConcurrency", "max_concurrency"),
            Evidence = GetString(root, "evidence", "Evidence") ?? ""
        };
    }

    private class ExecutionQualificationRequest
    {
        public int? Concurrency { get; set; }
        public string Evidence { get; set; } = "";
    }

    private static MaterialActionRequest? ParseMaterialActionRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        return new MaterialActionRequest
        {
            Key = GetString(root, "key", "Key") ?? "",
            AttemptIdentity = GetString(root, "attemptIdentity", "attempt_identity", "AttemptIdentity") ?? "",
            FilePath = GetString(root, "filePath", "file_path", "FilePath") ?? "",
            NeedsRegeneration = GetBool(root, "needsRegeneration", "needs_regeneration", "NeedsRegeneration")
        };
    }

    private static MaterialHideRequest? ParseMaterialHideRequest(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        var request = new MaterialHideRequest
        {
            Apply = GetBool(root, "apply", "Apply") == true
        };
        request.Keys.AddRange(GetStringList(root, "keys", "Keys") ?? new List<string>());
        request.FilePaths.AddRange(GetStringList(root, "filePaths", "file_paths", "FilePaths") ?? new List<string>());

        var key = GetString(root, "key", "Key");
        if (!string.IsNullOrWhiteSpace(key)) request.Keys.Add(key);
        var filePath = GetString(root, "filePath", "file_path", "FilePath");
        if (!string.IsNullOrWhiteSpace(filePath)) request.FilePaths.Add(filePath);

        if (root.TryGetProperty("materials", out var materials) && materials.ValueKind == JsonValueKind.Array)
        {
            foreach (var material in materials.EnumerateArray())
            {
                if (material.ValueKind != JsonValueKind.Object) continue;
                var materialKey = GetString(material, "key", "Key");
                if (!string.IsNullOrWhiteSpace(materialKey)) request.Keys.Add(materialKey);
                var materialPath = GetString(material, "filePath", "file_path", "FilePath");
                if (!string.IsNullOrWhiteSpace(materialPath)) request.FilePaths.Add(materialPath);
            }
        }

        request.Keys = request.Keys.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        request.FilePaths = request.FilePaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return request;
    }

    private class MaterialActionRequest
    {
        public string Key { get; set; } = "";
        public string AttemptIdentity { get; set; } = "";
        public string FilePath { get; set; } = "";
        public bool? NeedsRegeneration { get; set; }
    }

    private class MaterialHideRequest
    {
        public List<string> Keys { get; set; } = new();
        public List<string> FilePaths { get; set; } = new();
        public bool Apply { get; set; }
    }

    private static bool IsAllowedLocalOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return false;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == "http"
            && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("127.0.0.1"));
    }

    private void SaveApiConfig(string configPath, string apiKey)
    {
        var newConfig = new ApiConfig { ApiKey = LocalSecretStore.Protect(apiKey), Port = Port };
        File.WriteAllText(configPath, JsonSerializer.Serialize(newConfig), Encoding.UTF8);
    }

    private static string GetAppVersion()
    {
		return AppVersionInfo.Current;
    }

    public void Dispose()
    {
        Stop();
    }
}

/// <summary>
/// API配置
/// </summary>
public class ApiConfig
{
    public string ApiKey { get; set; } = "";
    public int Port { get; set; } = 18763;
}

public class LoginAuditItem
{
    public string AccountId { get; set; } = "";
    public string Type { get; set; } = "";
    public string Platform { get; set; } = "";
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string LoginState { get; set; } = "";
    public string Classification { get; set; } = "";
    public bool IsOnline { get; set; }
    public bool CachedOnline { get; set; }
    public bool LoginEvidenceFresh { get; set; }
	public bool PreflightRequired { get; set; }
	public bool CanSchedule { get; set; }
    public bool SessionOnly { get; set; }
	public bool SessionVerified { get; set; }
    public int RemainingQuota { get; set; }
	public int RawRemainingQuota { get; set; }
	public int GenerationSlotsRemaining { get; set; }
	public string QuotaSource { get; set; } = "unknown";
	public string QuotaConfidence { get; set; } = "unknown";
	public string QuotaBlockedReason { get; set; } = "";
	public string QuotaBlockedSource { get; set; } = "";
	public bool QuotaBlockedByLedger { get; set; }
	public bool QuotaBlockedByPlatform { get; set; }
	public bool QuotaBlockedByCache { get; set; }
    public int FactoryRequiredQuotaUnits { get; set; } = 2;
    public bool IsFactoryQuotaConfirmed =>
        (QuotaSource is "api" or "page" or "platform_reconciled")
        && !string.Equals(QuotaConfidence, "stale", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(QuotaConfidence, "unknown", StringComparison.OrdinalIgnoreCase);
    public bool FactoryCanUse =>
        Status == "usable_for_generation"
        && LoginEvidenceFresh
        && RemainingQuota >= FactoryRequiredQuotaUnits
        && IsFactoryQuotaConfirmed;
    public bool FactoryCanAttempt =>
        CanSchedule
        && (RemainingQuota < 0 || RemainingQuota >= FactoryRequiredQuotaUnits);
    public string FactoryUseConfidence
    {
        get
        {
            if (FactoryCanUse) return "confirmed";
            if (!CanSchedule) return Status == "online_no_quota" ? "blocked_quota" : "blocked_login";
            if (PreflightRequired) return "preflight_required";
            if (RemainingQuota < 0) return "quota_unknown_attemptable";
            if (RemainingQuota < FactoryRequiredQuotaUnits) return "insufficient_for_factory_duration";
            return IsFactoryQuotaConfirmed ? "confirmed" : "estimated_or_cached";
        }
    }
    public string Status { get; set; } = "";
    public bool CanAutoLogin { get; set; }
    public bool NeedsManualLogin { get; set; }
    public string Reason { get; set; } = "";
    public string LastCheckedAt { get; set; } = "";
    public int LedgerRemainingQuota { get; set; }
    public int LedgerUsedCount { get; set; }
    public bool LedgerExhausted { get; set; }
	public bool ProfileProtected { get; set; }
}

public class FactoryAccountCapacity
{
    public int RequiredQuotaUnits { get; set; } = 2;
    public bool ManagerOwnsAccountSelection { get; set; } = true;
    public bool FactoryShouldSendAccountId { get; set; }
    public int ConfirmedUsable { get; set; }
    public int Attemptable { get; set; }
    public int ConfirmedUsableNow { get; set; }
    public int AttemptableWithManagerPreflight { get; set; }
    public int SchedulableByManager { get; set; }
    public int AttemptableButUnconfirmed { get; set; }
    public int PreflightRequired { get; set; }
    public int QuotaUnknownAttemptable { get; set; }
    public int CachedLoginNeedsPreflight { get; set; }
    public int EstimatedOrCachedQuotaAttemptable { get; set; }
    public int FreshLogin { get; set; }
    public int FreshConfirmedQuota { get; set; }
    public int FreshUnknownQuota { get; set; }
    public int BlockedByQuota { get; set; }
    public int BlockedByLogin { get; set; }
    public string ConfirmedUsableMeaning { get; set; } =
        "fresh login plus live platform quota evidence with enough units for a 10s DOLA task";
    public string AttemptableMeaning { get; set; } =
        "manager may try after preflight; includes unknown, cached, or local-ledger quota estimates";
}

/// <summary>
/// API任务请求
/// </summary>
public class ApiTaskRequest
{
    public string? TaskId { get; set; }
    public string? NovelName { get; set; }
    public string? Episode { get; set; }
    public string? ShotId { get; set; }
    public double? TimelineStartSec { get; set; }
    public double? TimelineEndSec { get; set; }
	public int? Attempt { get; set; }
    public string? AccountId { get; set; }
    public string? Platform { get; set; }
    public string? Prompt { get; set; }
    public string? Duration { get; set; }
    public string? Ratio { get; set; }
    public List<string>? ReferenceImages { get; set; }
    public string? OutputDirectory { get; set; }
    public string? OutputFileName { get; set; }
    public string? OutputPath { get; set; }
    public int? MaxRetries { get; set; }
    public int? MaxAttempts { get; set; }
    public bool? AutoRetry { get; set; }
    public bool? UploadValidationOnly { get; set; }
    public string? ExperimentId { get; set; }
    public string? SubmitIntentId { get; set; }
}
