using System;

namespace DaFangYue;

/// <summary>
/// 媒体项 - 视频或图片
/// </summary>
public class MediaItem
{
    /// <summary>媒体类型：视频/图片</summary>
    public string Type { get; set; } = "";

    /// <summary>媒体URL（原始URL）</summary>
    public string Url { get; set; } = "";

    /// <summary>缩略图URL</summary>
    public string? Thumbnail { get; set; } = "";

    /// <summary>添加到面板的时间</summary>
    public DateTime AddedTime { get; set; } = DateTime.Now;

    /// <summary>视频ID</summary>
    public string? Vid { get; set; } = "";

    /// <summary>唯一标识</summary>
    public string UniqueKey { get; set; } = "";

    // ========== 新增字段 ==========

    /// <summary>
    /// 实际下载完成时间
    /// </summary>
    public DateTime? DownloadedTime { get; set; }

    /// <summary>
    /// 本地文件路径
    /// </summary>
    public string? LocalPath { get; set; }

    /// <summary>
    /// 文件大小（字节）
    /// </summary>
    public long? FileSize { get; set; }

    /// <summary>
    /// 下载状态
    /// </summary>
    public DownloadStatus Status { get; set; } = DownloadStatus.Pending;

    /// <summary>
    /// 是否已去水印
    /// </summary>
    public bool IsWatermarkRemoved { get; set; } = false;

    /// <summary>
    /// 去水印后的本地路径
    /// </summary>
    public string? CleanPath { get; set; }

    /// <summary>
    /// 关联的任务ID
    /// </summary>
    public string? TaskId { get; set; }

    /// <summary>
    /// 来源账号ID
    /// </summary>
    public string? AccountId { get; set; }

    /// <summary>
    /// 平台（DOLA/豆包）
    /// </summary>
    public string? Platform { get; set; }

    /// <summary>
    /// 最近一次下载或预览失败原因
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// 获取格式化后的文件大小
    /// </summary>
    public string GetFormattedFileSize()
    {
        if (!FileSize.HasValue || FileSize.Value <= 0) return "未知";
        
        var size = FileSize.Value;
        string[] units = { "B", "KB", "MB", "GB" };
        int unitIndex = 0;
        
        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }
        
        return $"{size:F2} {units[unitIndex]}";
    }

    /// <summary>
    /// 获取下载耗时（秒）
    /// </summary>
    public double? GetDownloadDuration()
    {
        if (!DownloadedTime.HasValue) return null;
        return (DownloadedTime.Value - AddedTime).TotalSeconds;
    }
}

/// <summary>
/// 下载状态
/// </summary>
public enum DownloadStatus
{
    /// <summary>等待下载</summary>
    Pending,
    
    /// <summary>下载中</summary>
    Downloading,
    
    /// <summary>下载完成</summary>
    Completed,
    
    /// <summary>下载失败</summary>
    Failed,
    
    /// <summary>正在去水印</summary>
    RemovingWatermark,
    
    /// <summary>已去水印</summary>
    WatermarkRemoved
}
