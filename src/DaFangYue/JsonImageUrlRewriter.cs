using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DaFangYue;

public static class JsonImageUrlRewriter
{
	private static readonly string[] TargetImageFields = new string[4] { "image_thumb", "image_ori", "image_preview", "image_preview_resize" };

	public static string Rewrite(string json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return json;
		}
		try
		{
			var jsonNode = JsonNode.Parse(json);
			if (jsonNode == null)
			{
				return json;
			}
			RewriteNode(jsonNode);
			return jsonNode.ToJsonString(new JsonSerializerOptions
			{
				WriteIndented = false
			});
		}
		catch
		{
			return json;
		}
	}

	private static void RewriteNode(JsonNode node)
	{
		if (node is JsonObject jsonObject)
		{
			RewriteImageObject(jsonObject);
			{
				foreach (KeyValuePair<string, JsonNode?> item in jsonObject.ToList())
				{
					if (item.Value != null)
					{
						RewriteNode(item.Value);
					}
				}
				return;
			}
		}
		if (!(node is JsonArray jsonArray))
		{
			return;
		}
		foreach (var item2 in jsonArray)
		{
			if (item2 != null)
			{
				RewriteNode(item2);
			}
		}
	}

	private static void RewriteImageObject(JsonObject imageObject)
	{
		var text = imageObject["image_ori_raw"]?["url"]?.GetValue<string>();
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		string[] targetImageFields = TargetImageFields;
		foreach (string propertyName in targetImageFields)
		{
			if (imageObject[propertyName] is JsonObject jsonObject)
			{
				jsonObject["url"] = text;
			}
		}
	}
}
