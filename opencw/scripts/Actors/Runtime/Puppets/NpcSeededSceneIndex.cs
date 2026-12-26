using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenCommonwealth;

internal sealed class NpcSeededSceneIndex
{
    private static readonly Regex SeededScene = new(
        @"_[0-9A-F]{16}\.tscn$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly object _gate = new();
    private string? _indexedDir;
    private readonly Dictionary<string, HashSet<string>> _byStem = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsSeededFileName(string fileName) => SeededScene.IsMatch(fileName);

    internal static bool TryExtractSeededStem(string fileName, out string stem)
    {
        stem = "";
        if (!SeededScene.IsMatch(fileName)) return false;
        int suffixLen = 1 + 16 + 5;
        if (fileName.Length <= suffixLen) return false;
        stem = fileName[..^suffixLen];
        return stem.Length > 0;
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _indexedDir = null;
            _byStem.Clear();
        }
    }

    internal void TrackFile(string absFile)
    {
        if (!TryExtractSeededStem(Path.GetFileName(absFile), out var stem)) return;
        string? dir = Path.GetDirectoryName(absFile);
        if (string.IsNullOrEmpty(dir)) return;
        lock (_gate)
        {
            if (string.Equals(_indexedDir, dir, StringComparison.OrdinalIgnoreCase))
                AddLocked(stem, absFile);
        }
    }

    internal string[]? TakeForStem(string dir, string stem)
    {
        lock (_gate)
        {
            EnsureIndexedLocked(dir);
            if (!_byStem.Remove(stem, out var set) || set.Count == 0) return null;
            return set.ToArray();
        }
    }

    private void EnsureIndexedLocked(string dir)
    {
        if (string.Equals(_indexedDir, dir, StringComparison.OrdinalIgnoreCase)) return;
        _byStem.Clear();
        _indexedDir = dir;
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.GetFiles(dir, "*.tscn"))
        {
            if (TryExtractSeededStem(Path.GetFileName(file), out var stem))
                AddLocked(stem, file);
        }
    }

    private void AddLocked(string stem, string file)
    {
        if (!_byStem.TryGetValue(stem, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _byStem[stem] = set;
        }
        set.Add(file);
    }
}
