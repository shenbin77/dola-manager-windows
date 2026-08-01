using System;
using System.Windows;

namespace DaFangYue;

/// <summary>
/// 统一错误处理中心
/// </summary>
public static class ErrorHandler
{
    /// <summary>
    /// 处理异常并显示用户友好的错误信息
    /// </summary>
    public static void Handle(Exception ex, string context, Window? owner = null, bool showDialog = true)
    {
        // 记录日志
        App.LogException(context, ex);
        
        if (!showDialog) return;
        
        // 分析异常类型，提供针对性建议
        var (title, message, suggestion) = AnalyzeException(ex, context);
        
        var fullMessage = $"{message}\n\n💡 建议: {suggestion}\n\n详细错误: {ex.Message}";
        
        MessageBox.Show(owner, fullMessage, title, MessageBoxButton.OK, 
            ex is InvalidOperationException ? MessageBoxImage.Warning : MessageBoxImage.Error);
    }
    
    /// <summary>
    /// 分析异常并提供针对性建议
    /// </summary>
    private static (string title, string message, string suggestion) AnalyzeException(Exception ex, string context)
    {
        var exType = ex.GetType().Name;
        var message = ex.Message.ToLower();
        
        return exType switch
        {
            "HttpRequestException" => (
                "网络请求失败",
                $"在 {context} 时无法连接到服务器。",
                "请检查网络连接，或稍后重试。"
            ),
            "TaskCanceledException" => (
                "请求超时",
                $"在 {context} 时操作超时。",
                "网络较慢，请检查网络或降低请求频率。"
            ),
            "JsonException" => (
                "数据解析错误",
                $"在 {context} 时无法解析服务器返回的数据。",
                "服务器可能已更新，请检查是否有新版本。"
            ),
            "UnauthorizedAccessException" => (
                "权限不足",
                $"在 {context} 时访问被拒绝。",
                "请检查文件/文件夹权限，或以管理员身份运行。"
            ),
            "IOException" => (
                "文件操作失败",
                $"在 {context} 时无法读写文件。",
                "请检查磁盘空间，或文件是否被其他程序占用。"
            ),
            "ArgumentNullException" => (
                "参数错误",
                $"在 {context} 时遇到空值参数。",
                "这是一个程序错误，请重启应用或联系开发者。"
            ),
            "InvalidOperationException" => (
                "操作无效",
                $"在 {context} 时无法执行该操作。",
                "请确保前置步骤已完成，或当前状态允许该操作。"
            ),
            _ => (
                "发生错误",
                $"在 {context} 时发生未知错误。",
                "请尝试重启应用，如果问题持续请查看日志。"
            )
        };
    }
    
    /// <summary>
    /// 显示成功提示
    /// </summary>
    public static void ShowSuccess(string message, Window? owner = null)
    {
        MessageBox.Show(owner, message, "操作成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    
    /// <summary>
    /// 显示警告
    /// </summary>
    public static void ShowWarning(string message, Window? owner = null)
    {
        MessageBox.Show(owner, message, "警告", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    
    /// <summary>
    /// 显示确认对话框
    /// </summary>
    public static bool Confirm(string message, Window? owner = null)
    {
        return MessageBox.Show(owner, message, "确认", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }
}
