using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace DaFangYue;

public class StringToBrushConverter : IValueConverter
{
	// 缓存常用的颜色画刷，避免内存泄漏
	// [修复#10] 改为线程安全的 ConcurrentDictionary，避免多线程并发读写 BrushCache 竞争
	private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache = new()
	{
		["#22C55E"] = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)), // 绿色 - 正常在线
		["#EAB308"] = new SolidColorBrush(Color.FromRgb(0xEA, 0xB8, 0x08)), // 黄色 - 额度不足
		["#EF4444"] = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)), // 红色 - 掉线
		["#9CA3AF"] = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)), // 灰色 - 未检测
	};
	private const int MaxCacheSize = 64;

	static StringToBrushConverter()
	{
		foreach (var brush in BrushCache.Values)
			brush.Freeze();
	}

	public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
	{
		if (value is string colorStr)
		{
			// 优先从缓存获取
			if (BrushCache.TryGetValue(colorStr, out var cached))
				return cached;

			try
			{
				var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorStr));
				brush.Freeze(); // 冻结画刷使其不可修改，提升性能

				// 防止缓存无限增长
				if (BrushCache.Count < MaxCacheSize)
					BrushCache[colorStr] = brush;

				return brush;
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Color conversion failed: {ex.Message}");
			}
		}
		return Brushes.Gray; // 使用系统预定义的灰色画刷
	}
	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class QuotaDisplayConverter : IValueConverter
{
	public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
	{
		if (value is int quota) return quota < 0 ? "--" : quota.ToString();
		return "--";
	}
	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class StatusTooltipConverter : IValueConverter
{
	public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
	{
		return value?.ToString() switch
		{
			"#22C55E" => "🟢 正常在线",
			"#EAB308" => "🟡 额度不足",
			"#EF4444" => "🔴 账号掉线",
			_ => "⚪ 未检测"
		};
	}
	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}
