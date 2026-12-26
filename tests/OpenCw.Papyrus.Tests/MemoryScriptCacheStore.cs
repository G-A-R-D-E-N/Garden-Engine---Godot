using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;

namespace OpenCw.Papyrus.Tests;

public sealed class MemoryScriptCacheStore : IScriptCacheStore
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    public string Location => "memory:script-cache";

    public byte[]? Read(string entry) => Files.TryGetValue(entry, out var bytes) ? bytes : null;

    public void Commit(IReadOnlyList<ScriptCacheFile> files)
    {
        Files.Clear();
        foreach (var file in files)
            Files[file.Entry] = file.Bytes;
    }

    public byte[] Pex(string name) => Files[ScriptCacheLayout.PexRelativePath(name)];
}
