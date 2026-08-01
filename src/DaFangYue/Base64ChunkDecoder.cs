using System;

namespace DaFangYue;

public static class Base64ChunkDecoder
{
	public static bool TryDecode(string? payload, out byte[] bytes)
	{
		bytes = Array.Empty<byte>();
		if (string.IsNullOrWhiteSpace(payload)) return false;

		// ExecuteScriptAsync must return the raw btoa payload. Do not attempt to
		// decode URLs, paths, data URIs, error text, or arbitrary ordinary strings.
		var value = payload.Trim();
		if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
			|| value.Contains("://", StringComparison.Ordinal)
			|| value.Contains('\\')
			|| value.Length % 4 != 0)
			return false;

		var buffer = new byte[(value.Length * 3 / 4) + 3];
		if (!Convert.TryFromBase64String(value, buffer, out var written) || written == 0)
			return false;
		bytes = buffer[..written];
		if (!string.Equals(Convert.ToBase64String(bytes), value, StringComparison.Ordinal))
		{
			bytes = Array.Empty<byte>();
			return false;
		}
		return true;
	}
}


