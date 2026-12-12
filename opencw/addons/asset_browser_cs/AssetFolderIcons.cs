#if TOOLS
using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth.AssetBrowser;

internal sealed class AssetFolderIcons
{
	private const string IconsDir = "res://addons/asset_browser_cs/icons";
	private const string FolderEmptyIconPath = IconsDir + "/FolderEmpty.svg";
	private const string FolderFullIconPath = IconsDir + "/FolderFull.svg";

	private Texture2D? _folderIconEmpty;
	private Texture2D? _folderIconFull;
	private readonly Dictionary<string, Texture2D> _folderIconsByKey = new(StringComparer.OrdinalIgnoreCase);
	private bool _folderIconsLoaded;

	private static readonly string[] ThemedFolderIconKeys =
	{
		"BOS",
		"Cave",
		"Cells",
		"DiamondCity",
		"Institute",
		"Meshes",
		"Minutemen",
		"Railroad",
		"RedRocket",
		"Submarine",
		"Subway",
		"Textures",
		"Vault",
	};

	private static readonly Dictionary<string, string> FolderIconAliases = new(StringComparer.OrdinalIgnoreCase)
	{
		["Brotherhood"] = "BOS",
		["BrotherhoodOfSteel"] = "BOS",
		["BoS"] = "BOS",
		["Prydwen"] = "BOS",
		["Prydwyn"] = "BOS",
		["Vertibird"] = "BOS",
		["Vertibirds"] = "BOS",
		["TheInstitute"] = "Institute",
		["Diamond City"] = "DiamondCity",
		["Red Rocket"] = "RedRocket",
		["Cell"] = "Cells",
		["Mesh"] = "Meshes",
		["Texture"] = "Textures",
		["Tex"] = "Textures",
	};

	private static readonly (string Token, string Key)[] FolderIconKeywords =
	{
		("brotherhoodofsteel", "BOS"),
		("brotherhood", "BOS"),
		("prydwen", "BOS"),
		("prydwyn", "BOS"),
		("vertibird", "BOS"),
		("bos", "BOS"),
	};

	internal Texture2D Resolve(string folderPath, Func<Texture2D> fallback)
	{
		EnsureFolderIcons();
		if (!FolderHasContents(folderPath))
		{
			return _folderIconEmpty
				?? fallback();
		}

		string? key = ResolveFolderIconKey(folderPath.GetFile());
		if (!string.IsNullOrEmpty(key) && _folderIconsByKey.TryGetValue(key, out var themed) && themed != null)
		{
			return themed;
		}

		return _folderIconFull
			?? fallback();
	}

	private void EnsureFolderIcons()
	{
		if (_folderIconsLoaded)
		{
			return;
		}
		_folderIconsLoaded = true;
		_folderIconEmpty = LoadAddonIcon(FolderEmptyIconPath);
		_folderIconFull = LoadAddonIcon(FolderFullIconPath);

		foreach (string key in ThemedFolderIconKeys)
		{
			Texture2D? tex = LoadAddonIcon($"{IconsDir}/FolderFull-{key}.svg");
			if (tex != null)
			{
				_folderIconsByKey[key] = tex;
			}
		}

		foreach (string file in DirAccess.GetFilesAt(IconsDir))
		{
			if (!file.StartsWith("FolderFull-", StringComparison.OrdinalIgnoreCase)
				|| !file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			string key = file.Substring("FolderFull-".Length);
			key = key.Substring(0, key.Length - ".svg".Length);
			if (string.IsNullOrEmpty(key) || _folderIconsByKey.ContainsKey(key))
			{
				continue;
			}
			Texture2D? tex = LoadAddonIcon($"{IconsDir}/{file}");
			if (tex != null)
			{
				_folderIconsByKey[key] = tex;
			}
		}
	}

	private static string? ResolveFolderIconKey(string folderName)
	{
		if (string.IsNullOrEmpty(folderName))
		{
			return null;
		}
		if (FolderIconAliases.TryGetValue(folderName, out var alias))
		{
			return alias;
		}
		string compact = NormalizeFolderToken(folderName);
		if (FolderIconAliases.TryGetValue(compact, out alias))
		{
			return alias;
		}

		foreach (string key in ThemedFolderIconKeys)
		{
			if (compact.Equals(NormalizeFolderToken(key), StringComparison.OrdinalIgnoreCase))
			{
				return key;
			}
		}

		string? keywordHit = MatchFolderIconKeyword(compact);
		if (keywordHit != null)
		{
			return keywordHit;
		}

		string? best = null;
		int bestLen = 0;
		foreach (string key in ThemedFolderIconKeys)
		{
			string token = NormalizeFolderToken(key);
			if (token.Equals("bos", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			bool hit = compact.Length >= 4
				&& (token.StartsWith(compact, StringComparison.OrdinalIgnoreCase)
					|| compact.StartsWith(token, StringComparison.OrdinalIgnoreCase));
			if (hit && token.Length > bestLen)
			{
				best = key;
				bestLen = token.Length;
			}
		}
		return best;
	}

	private static string? MatchFolderIconKeyword(string compact)
	{
		string? bestKey = null;
		int bestLen = 0;
		foreach ((string token, string key) in FolderIconKeywords)
		{
			if (token.Length <= bestLen)
			{
				continue;
			}
			if (!compact.Contains(token, StringComparison.OrdinalIgnoreCase)
				&& !compact.Equals(token, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (token.Equals("bos", StringComparison.OrdinalIgnoreCase)
				&& compact.StartsWith("boston", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			bestKey = key;
			bestLen = token.Length;
		}
		return bestKey;
	}

	private static string NormalizeFolderToken(string name)
	{
		return name.Replace(" ", "", StringComparison.Ordinal)
			.Replace("_", "", StringComparison.Ordinal)
			.Replace("-", "", StringComparison.Ordinal);
	}

	private static Texture2D? LoadAddonIcon(string resPath)
	{
		if (!ResourceLoader.Exists(resPath))
		{
			return null;
		}
		return ResourceLoader.Load<Texture2D>(resPath);
	}

	private static bool FolderHasContents(string folder)
	{
		using DirAccess dir = DirAccess.Open(folder);
		if (dir == null)
		{
			return false;
		}

		dir.ListDirBegin();
		for (string name = dir.GetNext(); name.Length > 0; name = dir.GetNext())
		{
			if (name == "." || name == ".." || name.StartsWith("."))
			{
				continue;
			}
			dir.ListDirEnd();
			return true;
		}
		dir.ListDirEnd();
		return false;
	}
}
#endif
