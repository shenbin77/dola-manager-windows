using System;
using System.Text.Json;

namespace DaFangYue;

public static class GenerationOptionSelectionPolicy
{
	public static bool IsDurationConfirmed(string? result, string? wantedDuration)
	{
		if (string.IsNullOrWhiteSpace(result) || string.IsNullOrWhiteSpace(wantedDuration)) return false;
		try
		{
			using var doc = JsonDocument.Parse(result);
			var root = doc.RootElement;
			if (HasSelectedDuration(root, wantedDuration)) return true;
			if (HasCurrentDuration(root, wantedDuration)) return true;

			return HasExactClickedOption(root, wantedDuration, NormalizeDuration);
		}
		catch (JsonException)
		{
			return false;
		}
	}

	public static bool IsRatioConfirmed(string? result, string? wantedRatio)
	{
		if (string.IsNullOrWhiteSpace(result) || string.IsNullOrWhiteSpace(wantedRatio)) return false;
		try
		{
			using var doc = JsonDocument.Parse(result);
			var root = doc.RootElement;
			if (HasSelectedRatio(root, wantedRatio)) return true;
			if (HasCurrentRatio(root, wantedRatio)) return true;

			// DOLA closes and re-renders the menu after an option click. During that
			// transition the first DOM readback can be empty even though the exact
			// requested option received a real click. Preserve that strong evidence.
			return HasExactClickedOption(root, wantedRatio, NormalizeRatio);
		}
		catch (JsonException)
		{
			return false;
		}
	}

	private static bool HasSelectedDuration(JsonElement root, string wantedDuration) =>
		root.TryGetProperty("clicked", out var clicked)
		&& clicked.ValueKind == JsonValueKind.True
		&& root.TryGetProperty("selected", out var selected)
		&& string.Equals(NormalizeDuration(selected.GetString()), NormalizeDuration(wantedDuration), StringComparison.OrdinalIgnoreCase);

	private static bool HasCurrentDuration(JsonElement root, string wantedDuration)
	{
		if (CurrentDurationEquals(root, wantedDuration)) return true;
		if (!root.TryGetProperty("opened", out var opened) || opened.ValueKind != JsonValueKind.String)
			return false;
		var openedJson = opened.GetString();
		if (string.IsNullOrWhiteSpace(openedJson)) return false;
		try
		{
			using var openedDoc = JsonDocument.Parse(openedJson);
			return CurrentDurationEquals(openedDoc.RootElement, wantedDuration);
		}
		catch (JsonException)
		{
			return false;
		}
	}

	private static bool HasSelectedRatio(JsonElement root, string wantedRatio) =>
		root.TryGetProperty("clicked", out var clicked)
		&& clicked.ValueKind == JsonValueKind.True
		&& root.TryGetProperty("selected", out var selected)
		&& string.Equals(NormalizeRatio(selected.GetString()), NormalizeRatio(wantedRatio), StringComparison.OrdinalIgnoreCase);

	private static bool HasCurrentRatio(JsonElement root, string wantedRatio)
	{
		if (CurrentRatioEquals(root, wantedRatio)) return true;
		if (!root.TryGetProperty("opened", out var opened) || opened.ValueKind != JsonValueKind.String)
			return false;
		var openedJson = opened.GetString();
		if (string.IsNullOrWhiteSpace(openedJson)) return false;
		try
		{
			using var openedDoc = JsonDocument.Parse(openedJson);
			return CurrentRatioEquals(openedDoc.RootElement, wantedRatio);
		}
		catch (JsonException)
		{
			return false;
		}
	}

	private static bool CurrentRatioEquals(JsonElement root, string wantedRatio) =>
		root.TryGetProperty("clicked", out var clicked)
		&& clicked.ValueKind == JsonValueKind.True
		&& root.TryGetProperty("current", out var current)
		&& string.Equals(NormalizeRatio(current.GetString()), NormalizeRatio(wantedRatio), StringComparison.OrdinalIgnoreCase);

	private static bool CurrentDurationEquals(JsonElement root, string wantedDuration) =>
		root.TryGetProperty("clicked", out var clicked)
		&& clicked.ValueKind == JsonValueKind.True
		&& root.TryGetProperty("current", out var current)
		&& string.Equals(NormalizeDuration(current.GetString()), NormalizeDuration(wantedDuration), StringComparison.OrdinalIgnoreCase);

	private static bool HasExactClickedOption(JsonElement root, string wanted, Func<string?, string> normalize)
	{
		if (!root.TryGetProperty("option", out var option) || option.ValueKind != JsonValueKind.String)
			return false;
		var optionJson = option.GetString();
		if (string.IsNullOrWhiteSpace(optionJson)) return false;
		foreach (var fragment in optionJson.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			try
			{
				using var optionDoc = JsonDocument.Parse(fragment);
				var optionRoot = optionDoc.RootElement;
				if (optionRoot.TryGetProperty("clicked", out var clicked)
					&& clicked.ValueKind == JsonValueKind.True
					&& optionRoot.TryGetProperty("text", out var text)
					&& string.Equals(normalize(text.GetString()), normalize(wanted), StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
			catch (JsonException)
			{
				// Some diagnostic strings contain multiple JSON snippets plus text.
			}
		}
		return false;
	}

	private static string NormalizeRatio(string? value) =>
		(value ?? "").Trim().Replace("\uFF1A", ":", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);

	private static string NormalizeDuration(string? value)
	{
		var text = (value ?? "").Trim().Replace(" ", "", StringComparison.Ordinal);
		return text.EndsWith("s", StringComparison.OrdinalIgnoreCase)
			? text[..^1]
			: text;
	}
}
