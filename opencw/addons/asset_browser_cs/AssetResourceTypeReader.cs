#if TOOLS
using Godot;

namespace OpenCommonwealth.AssetBrowser;

internal static class AssetResourceTypeReader
{
	internal static string TypeText(string path)
	{
		switch (path.GetExtension().ToLower())
		{
			case "tscn":
				return "PackedScene";
			case "tres":
				return ReadTextResourceType(path) ?? "Resource";
			case "scn":
			case "res":
				return ReadBinaryResourceType(path) ?? (path.GetExtension().ToLower() == "scn" ? "PackedScene" : "Resource");
			default:
				return path.GetExtension().ToUpper();
		}
	}

	private static string? ReadTextResourceType(string path)
	{
		using Godot.FileAccess f = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
		if (f == null)
		{
			return null;
		}
		string line = f.GetLine();
		if (line.StartsWith("[gd_scene"))
		{
			return "PackedScene";
		}
		int idx = line.Find("type=\"");
		if (idx >= 0)
		{
			int start = idx + 6;
			int end = line.Find("\"", start);
			if (end > start)
			{
				return line.Substring(start, end - start);
			}
		}
		return null;
	}

	private static string? ReadBinaryResourceType(string path)
	{
		using Godot.FileAccess f = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
		if (f == null || f.GetLength() < 32)
		{
			return null;
		}
		byte[] magic = f.GetBuffer(4);
		if (magic.Length < 4)
		{
			return null;
		}
		if (magic[0] == (byte)'R' && magic[1] == (byte)'S' && magic[2] == (byte)'C' && magic[3] == (byte)'C')
		{
			string compressedType = ResourceLoader.GetResourceType(path);
			return string.IsNullOrEmpty(compressedType) ? null : compressedType;
		}
		if (magic[0] != (byte)'R' || magic[1] != (byte)'S' || magic[2] != (byte)'R' || magic[3] != (byte)'C')
		{
			return null;
		}
		uint bigEndian = f.Get32();
		if (bigEndian != 0)
		{
			return null;
		}
		f.Get32();
		f.Get32();
		f.Get32();
		f.Get32();
		uint len = f.Get32();
		if (len == 0 || len > 256)
		{
			return null;
		}
		byte[] str = f.GetBuffer((long)len);
		string type = System.Text.Encoding.UTF8.GetString(str).TrimEnd('\0');
		return string.IsNullOrEmpty(type) ? null : type;
	}
}
#endif
