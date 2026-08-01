using System.Text;
using System.Text.Json;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace DaFangYue.Tests;

public class MediaIndexStoreTests
{
	[Fact]
	public void RoundTripAndCorruptFileRecovery_AreDurableAndSafe()
	{
		var root = Path.Combine(Path.GetTempPath(), "dafangyue-media-index", Guid.NewGuid().ToString("N"));
		var path = Path.Combine(root, "media-index.json");
		try
		{
			var store = new MediaIndexStore(path);
			store.Upsert(new[] { Item("a", 1), Item("b", 2) });

			var reopened = new MediaIndexStore(path).Load();
			Assert.Equal(new[] { "a", "b" }, reopened.Select(item => item.UniqueKey));

			File.WriteAllText(path, "{broken", Encoding.UTF8);
			Assert.Empty(new MediaIndexStore(path).Load());
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public void Load_DropsAndPersistsStaleImageRecordsThatWereIndexedAsVideo()
	{
		var root = Path.Combine(Path.GetTempPath(), "dafangyue-media-index", Guid.NewGuid().ToString("N"));
		var path = Path.Combine(root, "media-index.json");
		try
		{
			Directory.CreateDirectory(root);
			var staleImage = new MediaItem
			{
				Type = "\u89c6\u9891",
				Url = "https://p16-flow-image-sign.ibyteimg.com/tos-cn-i-a9rns2rl98/image-qvalue.png~tplv-a9rns2rl98-image.png?mime_type=video_mp4",
				UniqueKey = "stale-image",
				TaskId = "task:image",
				AddedTime = new DateTime(2026, 7, 18, 8, 0, 0)
			};
			var validVideo = new MediaItem
			{
				Type = "video",
				Url = "https://v16-dola.example/video.mp4?mime_type=video_mp4&download=true",
				UniqueKey = "valid-video",
				TaskId = "task:video",
				AddedTime = new DateTime(2026, 7, 18, 8, 1, 0)
			};
			File.WriteAllText(path, JsonSerializer.Serialize(new[] { staleImage, validVideo }), Encoding.UTF8);

			var loaded = new MediaIndexStore(path).Load();

			Assert.Single(loaded);
			Assert.Equal("valid-video", loaded[0].UniqueKey);
			var persisted = File.ReadAllText(path, Encoding.UTF8);
			Assert.DoesNotContain("p16-flow-image", persisted);
			Assert.DoesNotContain("image-qvalue", persisted);
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public async Task ConcurrentUpserts_DoNotLoseItemsAndClipToNewestFiveHundred()
	{
		var root = Path.Combine(Path.GetTempPath(), "dafangyue-media-index", Guid.NewGuid().ToString("N"));
		var path = Path.Combine(root, "media-index.json");
		try
		{
			var writers = Enumerable.Range(0, 12).Select(lane => Task.Run(() =>
			{
				var store = new MediaIndexStore(path);
				store.Upsert(Enumerable.Range(0, 50).Select(i => Item($"{lane:00}-{i:00}", lane * 50 + i)));
			}));
			await Task.WhenAll(writers);

			var loaded = new MediaIndexStore(path).Load();
			Assert.Equal(MediaIndexStore.MaximumItemCount, loaded.Count);
			Assert.Equal(loaded.Count, loaded.Select(item => item.UniqueKey).Distinct(StringComparer.OrdinalIgnoreCase).Count());
			Assert.DoesNotContain(loaded, item => item.UniqueKey == "00-00");
			Assert.Contains(loaded, item => item.UniqueKey == "11-49");
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	private static MediaItem Item(string key, int minute) => new()
	{
		Type = "视频",
		Url = $"https://cdn.example/{key}.mp4",
		UniqueKey = key,
		TaskId = $"task:{key}",
		AddedTime = new DateTime(2026, 7, 16).AddMinutes(minute)
	};
}
