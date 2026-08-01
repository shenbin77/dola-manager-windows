using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace DaFangYue;

/// <summary>
/// 插件管理器 - 支持第三方插件集成
/// </summary>
public class PluginManager
{
    private readonly string _pluginsDirectory;
    private readonly Dictionary<string, IPlugin> _plugins = new();

    public PluginManager()
    {
        _pluginsDirectory = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory,
            "plugins");
        
        Directory.CreateDirectory(_pluginsDirectory);
        LoadPlugins();
    }

    /// <summary>
    /// 加载所有插件
    /// </summary>
    private void LoadPlugins()
    {
        var pluginDirs = Directory.GetDirectories(_pluginsDirectory);
        
        foreach (var dir in pluginDirs)
        {
            try
            {
                var manifestPath = Path.Combine(dir, "plugin.json");
                if (!File.Exists(manifestPath)) continue;

                var manifest = JsonSerializer.Deserialize<PluginManifest>(
                    File.ReadAllText(manifestPath));
                
                if (manifest?.Enabled == true)
                {
                    var plugin = CreatePlugin(manifest, dir);
                    if (plugin != null)
                    {
                        _plugins[manifest.Id] = plugin;
                        App.LogMessage("Plugin", $"加载插件: {manifest.Name} v{manifest.Version}");
                    }
                }
            }
            catch (Exception ex)
            {
                App.LogException("Plugin.Load", ex);
            }
        }
    }

    private IPlugin? CreatePlugin(PluginManifest manifest, string directory)
    {
        return manifest.Type switch
        {
            "watermark-remover" => new WatermarkRemoverPlugin(manifest, directory),
            "duration-patcher" => new DurationPatcherPlugin(manifest, directory),
            "api-bridge" => new ApiBridgePlugin(manifest, directory),
            _ => null
        };
    }

    /// <summary>
    /// 执行去水印插件
    /// </summary>
    public async Task<WatermarkResult?> RemoveWatermarkAsync(string videoUrl, string inputPath)
    {
        foreach (var plugin in _plugins.Values.OfType<IWatermarkPlugin>())
        {
            try
            {
                var result = await plugin.RemoveWatermarkAsync(videoUrl, inputPath);
                if (result?.Success == true) return result;
            }
            catch (Exception ex)
            {
                App.LogException($"Plugin.{plugin.Name}", ex);
            }
        }
        return null;
    }

    /// <summary>
    /// 执行时长修改插件（15秒强提）
    /// </summary>
    public async Task<bool> PatchDurationAsync(CoreWebView2 cwv, int targetDuration)
    {
        foreach (var plugin in _plugins.Values.OfType<IDurationPlugin>())
        {
            try
            {
                var success = await plugin.PatchDurationAsync(cwv, targetDuration);
                if (success) return true;
            }
            catch (Exception ex)
            {
                App.LogException($"Plugin.{plugin.Name}", ex);
            }
        }
        return false;
    }

    /// <summary>
    /// 获取所有插件信息
    /// </summary>
    public IReadOnlyList<PluginInfo> GetPluginInfos()
    {
        var list = new List<PluginInfo>();
        foreach (var kv in _plugins)
        {
            list.Add(new PluginInfo
            {
                Id = kv.Key,
                Name = kv.Value.Name,
                Version = kv.Value.Version,
                Description = kv.Value.Description
            });
        }
        return list;
    }
}

/// <summary>
/// 插件接口
/// </summary>
public interface IPlugin
{
    string Name { get; }
    string Version { get; }
    string Description { get; }
}

/// <summary>
/// 去水印插件接口
/// </summary>
public interface IWatermarkPlugin : IPlugin
{
    Task<WatermarkResult?> RemoveWatermarkAsync(string videoUrl, string inputPath);
}

/// <summary>
/// 时长修改插件接口
/// </summary>
public interface IDurationPlugin : IPlugin
{
    Task<bool> PatchDurationAsync(CoreWebView2 cwv, int targetDuration);
}

/// <summary>
/// 去水印结果
/// </summary>
public class WatermarkResult
{
    public bool Success { get; set; }
    public string? OutputPath { get; set; }
    public string? Message { get; set; }
}

/// <summary>
/// 插件清单
/// </summary>
public class PluginManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string EntryPoint { get; set; } = "";
    public Dictionary<string, string> Config { get; set; } = new();
}

/// <summary>
/// 插件信息
/// </summary>
public class PluginInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
}

/// <summary>
/// 外部程序插件基类
/// </summary>
public abstract class ExternalPlugin : IPlugin
{
    protected readonly PluginManifest Manifest;
    protected readonly string Directory;

    public string Name => Manifest.Name;
    public string Version => Manifest.Version;
    public string Description => Manifest.Description;

    protected ExternalPlugin(PluginManifest manifest, string directory)
    {
        Manifest = manifest;
        Directory = directory;
    }

    protected static ProcessStartInfo BuildProcessStartInfo(string entryPath, IReadOnlyList<string> arguments)
    {
        var isPython = Path.GetExtension(entryPath).Equals(".py", StringComparison.OrdinalIgnoreCase);
        var safeArguments = new List<string?>();
        if (isPython)
            safeArguments.Add(entryPath);
        foreach (var argument in arguments)
            safeArguments.Add(argument);
        return ProcessLaunchPolicy.CreateRedirected(isPython ? "python" : entryPath, safeArguments);
    }

    protected async Task<string?> ExecuteAsync(params string[] arguments)
    {
        var entryPath = Path.Combine(Directory, Manifest.EntryPoint);
        var psi = BuildProcessStartInfo(entryPath, arguments);

        using var process = Process.Start(psi);
        if (process == null) return null;

        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception killEx) { App.LogException("Plugin.KillTimedOut", killEx); }
            App.LogMessage("Plugin", $"插件执行超时: {Name}");
            return null;
        }

        var output = await outputTask;
        var error = await errorTask;

        if (process.ExitCode != 0)
        {
            App.LogMessage("Plugin", $"插件执行失败: {Name} - {error}");
            return null;
        }

        return output;
    }
}

/// <summary>
/// 去水印插件实现
/// </summary>
public class WatermarkRemoverPlugin : ExternalPlugin, IWatermarkPlugin
{
    public WatermarkRemoverPlugin(PluginManifest manifest, string directory) 
        : base(manifest, directory) { }

    public async Task<WatermarkResult?> RemoveWatermarkAsync(string videoUrl, string inputPath)
    {
        var output = await ExecuteAsync("--input", inputPath, "--url", videoUrl);
        return ParseWatermarkResult(output);
    }

    public static WatermarkResult ParseWatermarkResult(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return new WatermarkResult { Success = false, Message = "插件执行失败" };

        try
        {
            return JsonSerializer.Deserialize<WatermarkResult>(output, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new WatermarkResult { Success = false, Message = "插件输出为空" };
        }
        catch (JsonException ex)
        {
            App.LogException("Plugin.InvalidResult", ex);
            return new WatermarkResult
            {
                Success = false,
                OutputPath = null,
                Message = "插件输出格式无效"
            };
        }
    }
}

/// <summary>
/// 时长修改插件实现
/// </summary>
public class DurationPatcherPlugin : ExternalPlugin, IDurationPlugin
{
    public DurationPatcherPlugin(PluginManifest manifest, string directory) 
        : base(manifest, directory) { }

    public async Task<bool> PatchDurationAsync(CoreWebView2 cwv, int targetDuration)
    {
        // 通过CDP协议注入时长修改脚本
        var script = $@"
(function() {{
    // 查找并修改duration参数
    var durationSelectors = [
        '[data-duration=""{targetDuration}""]',
        'button:contains(""{targetDuration}s"")',
        '.duration-option[data-value=""{targetDuration}""]'
    ];
    
    for (var selector of durationSelectors) {{
        var el = document.querySelector(selector);
        if (el) {{
            el.click();
            return 'success';
        }}
    }}
    
    // 如果没有找到，尝试强制修改API请求
    var originalFetch = window.fetch;
    window.fetch = function(...args) {{
        if (args[0].includes('chat/completion') || args[0].includes('generate')) {{
            var body = JSON.parse(args[1]?.body || '{{}}');
            if (body.duration || body.ability_param?.duration) {{
                body.duration = {targetDuration};
                if (body.ability_param) body.ability_param.duration = {targetDuration};
                args[1].body = JSON.stringify(body);
            }}
        }}
        return originalFetch.apply(this, args);
    }};
    
    return 'patched';
}})()";

        try
        {
            var result = await cwv.ExecuteScriptAsync(script);
            return result?.Contains("success") == true || result?.Contains("patched") == true;
        }
		catch (Exception ex)
		{
			App.LogException("DurationPatcher.Patch", ex);
			return false;
		}
    }
}

/// <summary>
/// API桥接插件
/// </summary>
public class ApiBridgePlugin : ExternalPlugin
{
    public ApiBridgePlugin(PluginManifest manifest, string directory) 
        : base(manifest, directory) { }

    public async Task<string?> ProcessApiRequestAsync(string action, Dictionary<string, object> parameters)
    {
        var json = JsonSerializer.Serialize(parameters);
        return await ExecuteAsync("--action", action, "--params", json);
    }
}
