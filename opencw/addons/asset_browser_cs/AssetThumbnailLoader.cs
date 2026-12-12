#if TOOLS
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.AssetLibrary;

namespace OpenCommonwealth.AssetBrowser;

internal sealed class AssetThumbnailLoader(AssetThumbnailGenerator generator, IReadOnlyList<AssetCard> cards, int maxAutoThumbnails)
{
	private const string CacheDir = "user://asset_browser_cache/";

	private readonly AssetThumbnailGenerator _generator = generator;
	private readonly IReadOnlyList<AssetCard> _cards = cards;
	private readonly ThumbnailQuota _quota = new(maxAutoThumbnails);
	private readonly HashSet<AssetCard> _tried = new();
	private readonly Dictionary<AssetCard, string> _cachePaths = new();
	private int _generation;

	internal void Reset()
	{
		_quota.Reset();
		_tried.Clear();
		_cachePaths.Clear();
		_generation++;
	}

	internal void ScheduleVisible()
	{
		foreach (AssetCard card in _cards.ToList())
		{
			if (!card.IsFolder && card.Visible)
			{
				LoadOrGenerateThumbnail(card, card.ScenePath);
			}
		}
	}

	private void LoadOrGenerateThumbnail(AssetCard card, string scenePath)
	{
		if (!AssetKinds.RendersThumbnail(scenePath.GetExtension()) || _tried.Contains(card))
		{
			return;
		}
		if (!_cachePaths.TryGetValue(card, out var cache))
		{
			cache = CachePath(scenePath);
			_cachePaths[card] = cache;
		}
		if (Godot.FileAccess.FileExists(cache))
		{
			using var img = new Image();
			if (img.Load(cache) == Error.Ok)
			{
				_tried.Add(card);
				ApplyGeneratedThumbnail(card, ImageTexture.CreateFromImage(img));
				return;
			}
		}
		if (!_quota.TryTake())
		{
			return;
		}
		_tried.Add(card);
		int generation = _generation;
		_generator.GenerateForScene(scenePath, (_, tex) => OnThumbnailReady(card, cache, generation, tex),
			() => generation != _generation || !GodotObject.IsInstanceValid(card));
	}

	private void OnThumbnailReady(AssetCard card, string cache, int generation, Texture2D? tex)
	{
		if (generation != _generation)
		{
			return;
		}
		if (tex == null)
		{
			_quota.Refund();
			ScheduleVisible();
			return;
		}
		if (!GodotObject.IsInstanceValid(card) || card.Thumbnail == null)
		{
			return;
		}
		ApplyGeneratedThumbnail(card, tex);
		using Image img = tex.GetImage();
		if (img != null)
		{
			img.SavePng(cache);
		}
	}

	private static void ApplyGeneratedThumbnail(AssetCard card, Texture2D tex)
	{
		var thumb = card.Thumbnail;
		if (thumb == null)
		{
			GD.PushWarning($"Generated thumbnail dropped: card '{card.ScenePath}' has no Thumbnail control.");
			return;
		}
		thumb.Texture = tex;
		thumb.Modulate = Colors.White;
		thumb.TextureFilter = CanvasItem.TextureFilterEnum.ParentNode;
	}

	private static string CachePath(string scenePath)
	{
		long[] stamps = AssetThumbnailKey.Stamps(scenePath, path => ResourceLoader.GetDependencies(path), path => (long)Godot.FileAccess.GetModifiedTime(path), FileLength);
		return CacheDir + AssetThumbnailKey.FileName(scenePath, (long)Godot.FileAccess.GetModifiedTime(scenePath), stamps);
	}

	private static long FileLength(string path)
	{
		using Godot.FileAccess file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
		return file == null ? 0 : (long)file.GetLength();
	}

	internal static void ClearCache()
	{
		DirAccess dir = DirAccess.Open(CacheDir);
		if (dir == null)
		{
			return;
		}
		foreach (string f in dir.GetFiles())
		{
			dir.Remove(f);
		}
	}

	internal static void EnsureCacheDir()
	{
		if (!DirAccess.DirExistsAbsolute(ProjectSettings.GlobalizePath(CacheDir)))
		{
			DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(CacheDir));
		}
	}
}
#endif
