using System.Reflection;

namespace DaFangYue;

public static class AppVersionInfo
{
	public static string Current
	{
		get
		{
			var version = typeof(AppVersionInfo).Assembly
				.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
				.InformationalVersion;

			return version?.Split('+')[0]
				?? typeof(AppVersionInfo).Assembly.GetName().Version?.ToString(3)
				?? "unknown";
		}
	}

	public static string WindowTitle => $"豆包DOLA多开管理器 v{Current}";
	public static string ProductLabel => $"v{Current} 专业版";
}
