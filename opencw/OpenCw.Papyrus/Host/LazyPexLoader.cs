using System;
using System.Collections.Generic;
using System.Text;
using InteropRuntime = Radicle.Interop.PapyrusRuntime;

namespace OpenCommonwealth.Services.Papyrus.Host;

internal sealed class LazyPexLoader
{
    private readonly InteropRuntime _runtime;
    private readonly RadiclePexMetadata _metadata;
    private readonly Func<bool> _canLoad;
    private readonly bool _lazyLoad;
    private readonly Dictionary<string, byte[]> _lazyPex = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _childrenByParent = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loadedScripts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _metadataLoaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _engineTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedReturnTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _nativeOrStubCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _engineTypesDirty;

    internal LazyPexLoader(InteropRuntime runtime, RadiclePexMetadata metadata, Func<bool> canLoad, bool lazyLoad)
    {
        _runtime = runtime;
        _metadata = metadata;
        _canLoad = canLoad;
        _lazyLoad = lazyLoad;
    }

    internal int LoadedCount => _loadedScripts.Count;
    internal int IndexedCount => _lazyLoad ? _lazyPex.Count : _loadedScripts.Count;
    internal bool IsLoaded(string name) => _loadedScripts.Contains(name);
    internal bool ContainsIndexed(string name) => _lazyPex.ContainsKey(name);

    internal void LoadInitial(IEnumerable<byte[]> pex)
    {
        if (_lazyLoad)
        {
            _metadata.SetLazyLoader(EnsureMetadataLoaded);
            foreach (var bytes in pex)
                IndexPex(bytes);
            return;
        }

        foreach (var bytes in pex)
        {
            _runtime.AddPex(bytes);
            foreach (var script in _metadata.IndexHeader(bytes))
            {
                _loadedScripts.Add(script);
                _metadataLoaded.Add(script);
            }
            _metadata.RecordParents(bytes);
        }
    }

    internal void RegisterEngineType(string? scriptName)
    {
        if (!_lazyLoad || string.IsNullOrWhiteSpace(scriptName)) return;
        if (_engineTypes.Add(scriptName))
            _engineTypesDirty = true;
    }

    internal void EnsureMetadataLoaded(string scriptName)
    {
        if (!_lazyLoad || string.IsNullOrWhiteSpace(scriptName) || _metadataLoaded.Contains(scriptName)) return;
        if (!_lazyPex.TryGetValue(scriptName, out var bytes)) return;
        foreach (var name in _metadata.IndexHeader(bytes)) _metadataLoaded.Add(name);
        _metadata.RecordParents(bytes);
    }

    internal void EnsureLoaded(string scriptName)
    {
        if (!_lazyLoad || !_canLoad() || string.IsNullOrWhiteSpace(scriptName)) return;
        if (!_engineTypesDirty && _loadedScripts.Contains(scriptName)) return;

        var pending = new Queue<string>();
        var queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        EnqueueRegisteredEngineTypes(pending, queued);
        if (!_loadedScripts.Contains(scriptName) && queued.Add(scriptName))
            pending.Enqueue(scriptName);

        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            if (_loadedScripts.Contains(current) || !_lazyPex.ContainsKey(current)) continue;
            LoadChainAndEnqueueRefs(current, pending, queued);
        }
    }

    internal void PreloadFromBlob(string blob)
    {
        if (!_lazyLoad || string.IsNullOrEmpty(blob) || _lazyPex.Count == 0) return;

        var start = -1;
        for (var i = 0; i <= blob.Length; i++)
        {
            var isIdent = i < blob.Length && IsIdentifierChar(blob[i]);
            if (isIdent && start < 0)
            {
                start = i;
            }
            else if (!isIdent && start >= 0)
            {
                var token = blob.Substring(start, i - start);
                if (_lazyPex.ContainsKey(token))
                    EnsureLoaded(token);
                start = -1;
            }
        }
    }

    private void IndexPex(byte[] bytes)
    {
        foreach (var script in _metadata.IndexHeader(bytes))
        {
            _lazyPex[script] = bytes;
            if (_metadata.TryGetParent(script, out var parent) && !string.IsNullOrEmpty(parent))
            {
                if (!_childrenByParent.TryGetValue(parent, out var children))
                {
                    children = new List<string>();
                    _childrenByParent[parent] = children;
                }
                children.Add(script);
            }
        }
    }

    private static bool IsIdentifierChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_' || c == ':';

    private void EnqueueRegisteredEngineTypes(Queue<string> pending, HashSet<string> queued)
    {
        if (!_engineTypesDirty) return;
        _engineTypesDirty = false;
        foreach (var type in _engineTypes)
            if (!_loadedScripts.Contains(type) && _lazyPex.ContainsKey(type) && queued.Add(type))
                pending.Enqueue(type);
    }

    private void LoadChainAndEnqueueRefs(string scriptName, Queue<string> pending, HashSet<string> queued)
    {
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cursor = scriptName;
        while (!string.IsNullOrEmpty(cursor) && seen.Add(cursor) && !_loadedScripts.Contains(cursor) && _lazyPex.ContainsKey(cursor))
        {
            chain.Add(cursor);
            if (!_metadata.TryGetParent(cursor, out var parent) || string.IsNullOrEmpty(parent)) break;
            cursor = parent;
        }
        for (var i = chain.Count - 1; i >= 0; --i)
            LoadSinglePex(chain[i], pending, queued);
    }

    private void LoadSinglePex(string name, Queue<string> pending, HashSet<string> queued)
    {
        if (_loadedScripts.Contains(name) || !_lazyPex.TryGetValue(name, out var bytes)) return;
        _runtime.AddPex(bytes);
        foreach (var obj in _metadata.IndexHeader(bytes))
        {
            _loadedScripts.Add(obj);
            _metadataLoaded.Add(obj);
        }
        _metadata.RecordParents(bytes, token =>
        {
            if (!_loadedScripts.Contains(token) && _lazyPex.ContainsKey(token) && queued.Add(token))
                pending.Enqueue(token);
        });
        EnqueueNativeReturnSubtypes(bytes, pending, queued);
    }

    private void EnqueueNativeReturnSubtypes(byte[] bytes, Queue<string> pending, HashSet<string> queued)
    {
        using var pex = Radicle.Interop.PexFile.FromBytes(bytes);
        for (var index = 0; index < pex.Objects.Count; ++index)
        {
            var code = pex.ReadCode(index);
            foreach (var function in code.Functions)
            {
                if (!function.IsNative || function.ReturnType < 0 || function.ReturnType >= pex.StringTable.Count) continue;
                var returnType = Encoding.Latin1.GetString(pex.StringTable[function.ReturnType]);
                if (returnType.EndsWith("[]", StringComparison.Ordinal))
                    returnType = returnType[..^2];
                ExpandNativeSubtypes(returnType, pending, queued);
            }
        }
    }

    private void ExpandNativeSubtypes(string baseType, Queue<string> pending, HashSet<string> queued)
    {
        if (string.IsNullOrEmpty(baseType) || !_expandedReturnTypes.Add(baseType)) return;
        if (!_childrenByParent.TryGetValue(baseType, out var children)) return;
        foreach (var child in children)
        {
            if (!IsNativeOrStubScript(child)) continue;
            if (!_loadedScripts.Contains(child) && queued.Add(child))
                pending.Enqueue(child);
            ExpandNativeSubtypes(child, pending, queued);
        }
    }

    private bool IsNativeOrStubScript(string scriptName)
    {
        if (_nativeOrStubCache.TryGetValue(scriptName, out var cached)) return cached;
        if (!_lazyPex.TryGetValue(scriptName, out var bytes)) return false;
        using var pex = Radicle.Interop.PexFile.FromBytes(bytes);
        var result = true;
        for (var index = 0; index < pex.Objects.Count && result; ++index)
        {
            foreach (var function in pex.ReadCode(index).Functions)
            {
                if (!function.IsNative)
                {
                    result = false;
                    break;
                }
            }
        }
        _nativeOrStubCache[scriptName] = result;
        return result;
    }
}
