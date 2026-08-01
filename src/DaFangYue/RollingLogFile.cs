using System;
using System.IO;
using System.Text;

namespace DaFangYue;

public static class RollingLogFile
{
	private static readonly object SyncRoot = new();

	public static void Append(string path, string entry, long maxBytes, int maxBackups)
	{
		if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("日志路径不能为空", nameof(path));
		if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
		if (maxBackups < 1) throw new ArgumentOutOfRangeException(nameof(maxBackups));

		lock (SyncRoot)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
			var incomingBytes = Encoding.UTF8.GetByteCount(entry);
			if (File.Exists(path) && new FileInfo(path).Length + incomingBytes > maxBytes)
			{
				Rotate(path, maxBackups);
			}
			File.AppendAllText(path, entry, Encoding.UTF8);
		}
	}

	private static void Rotate(string path, int maxBackups)
	{
		var oldest = $"{path}.{maxBackups}";
		if (File.Exists(oldest)) File.Delete(oldest);

		for (var index = maxBackups - 1; index >= 1; index--)
		{
			var source = $"{path}.{index}";
			if (File.Exists(source)) File.Move(source, $"{path}.{index + 1}", true);
		}

		File.Move(path, $"{path}.1", true);
	}
}
