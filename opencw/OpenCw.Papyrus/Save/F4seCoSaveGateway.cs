using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Papyrus.Save;

public enum F4seCoSaveStatus
{
    Loaded,
    Missing,
    Corrupt,
    Unavailable,
}

public sealed record F4sePluginChunk(string Name, string? Type, ulong? Version, long? Length);

public sealed record F4seCoSaveSnapshot(
    string SavePath,
    string CoSavePath,
    F4seCoSaveStatus Status,
    string Message,
    uint? F4seVersion,
    ulong? FormatVersion,
    IReadOnlyList<F4sePluginChunk> Plugins)
{
    public bool IsLoaded => Status == F4seCoSaveStatus.Loaded;

    public string ToLine()
    {
        if (Status == F4seCoSaveStatus.Loaded) return $"F4SE co-save {Path.GetFileName(CoSavePath)} loaded: {Plugins.Count} plugin chunk(s)" + VersionText();
        if (Status == F4seCoSaveStatus.Missing) return $"no F4SE co-save beside {Path.GetFileName(SavePath)}";
        if (Status == F4seCoSaveStatus.Corrupt) return $"F4SE co-save {Path.GetFileName(CoSavePath)} could not be read: {Message}";
        return $"F4SE co-save reader unavailable: {Message}";
    }

    private string VersionText() => F4seVersion is { } version ? $", F4SE version {version}" : "";
}

public static class F4seCoSaveGateway
{
    public const string Extension = ".f4se";
    private const int MaxChunks = 4096;

    private static readonly string[] LoaderNames =
        { "Load", "Read", "Open", "Parse", "FromFile", "LoadFile", "ReadFile", "FromPath", "OpenFile", "FromBytes" };

    private static readonly string[] CollectionNames =
        { "Plugins", "PluginChunks", "PluginData", "Chunks", "Entries", "ChunksData" };

    private static Type? _coSaveType;
    private static bool _searched;

    public static bool IsAvailable => FindCoSaveType() is not null;

    public static string CompanionPath(string savePath) => Path.ChangeExtension(savePath, Extension);

    public static F4seCoSaveSnapshot LoadForSave(string savePath)
    {
        var companion = CompanionPath(savePath);
        return File.Exists(companion) ? LoadCoSaveFile(companion, savePath) : Missing(savePath, companion);
    }

    public static F4seCoSaveSnapshot LoadCoSaveFile(string coSavePath) =>
        LoadCoSaveFile(coSavePath, Path.ChangeExtension(coSavePath, ".fos"));

    public static F4seCoSaveSnapshot LoadCoSaveFile(string coSavePath, string savePath)
    {
        if (!File.Exists(coSavePath)) return Missing(savePath, coSavePath);
        try
        {
            var decoded = DecodeWithRadicle(coSavePath);
            return decoded is null ? Unavailable(savePath, coSavePath) : Project(savePath, coSavePath, decoded);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Corrupt(savePath, coSavePath, error);
        }
    }

    internal static bool IsLoadedResultForTest(object? result) => IsLoadedResult(result);

    internal static F4seCoSaveSnapshot ProjectForTest(string savePath, string coSavePath, object decoded) => Project(savePath, coSavePath, decoded);

    private static F4seCoSaveSnapshot Missing(string savePath, string coSavePath) =>
        new(savePath, coSavePath, F4seCoSaveStatus.Missing, "", null, null, Array.Empty<F4sePluginChunk>());

    private static F4seCoSaveSnapshot Unavailable(string savePath, string coSavePath) =>
        new(savePath, coSavePath, F4seCoSaveStatus.Unavailable,
            "Radicle.Interop exposes no F4SE co-save reader in this build", null, null, Array.Empty<F4sePluginChunk>());

    private static F4seCoSaveSnapshot Corrupt(string savePath, string coSavePath, Exception error) =>
        new(savePath, coSavePath, F4seCoSaveStatus.Corrupt, error.Message, null, null, Array.Empty<F4sePluginChunk>());

    private static object? DecodeWithRadicle(string coSavePath)
    {
        var type = FindCoSaveType();
        return type is null ? null : InvokeLoaders(type, coSavePath);
    }

    private static Type? FindCoSaveType()
    {
        if (_searched) return _coSaveType;
        lock (typeof(F4seCoSaveGateway))
        {
            if (_searched) return _coSaveType;
            _coSaveType = AssemblyTypes().Where(IsCoSaveType).OrderBy(TypeRank).FirstOrDefault();
            _searched = true;
            return _coSaveType;
        }
    }

    private static IEnumerable<Type> AssemblyTypes()
    {
        try
        {
            return typeof(Radicle.Interop.Record).Assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException error)
        {
            return error.Types.Where(type => type is not null).Cast<Type>();
        }
    }

    private static bool IsCoSaveType(Type type) =>
        type.IsClass && type.Namespace?.Contains("Radicle", StringComparison.OrdinalIgnoreCase) == true
        && (type.Name.Contains("F4se", StringComparison.OrdinalIgnoreCase)
            || type.Name.Contains("CoSave", StringComparison.OrdinalIgnoreCase)
            || type.Name.Contains("ScriptExtender", StringComparison.OrdinalIgnoreCase));

    private static int TypeRank(Type type) =>
        type.Name.Contains("CoSave", StringComparison.OrdinalIgnoreCase) ? 0
        : type.Name.Contains("F4se", StringComparison.OrdinalIgnoreCase) ? 1 : 2;

    private static object? InvokeLoaders(Type type, string path)
    {
        Exception? firstError = null;
        var candidates = LoaderCandidates(type);
        foreach (var (target, method) in candidates)
        {
            var result = TryInvokeLoader(target, method, path, out var error);
            if (IsLoadedResult(result)) return result;
            DisposeRejectedResult(result);
            firstError ??= error;
        }
        var constructed = TryConstructors(type, path, out var ctorError);
        if (IsLoadedResult(constructed)) return constructed;
        DisposeRejectedResult(constructed);
        firstError ??= ctorError;
        if (firstError is not null) throw firstError;
        return null;
    }

    private static object? TryInvokeLoader(object? target, MethodInfo method, string path, out Exception? error)
    {
        error = null;
        try
        {
            return InvokeLoader(target, method, path);
        }
        catch (Exception caught) when (caught is not OutOfMemoryException)
        {
            error = Unwrap(caught);
            return null;
        }
    }

    private static object? TryConstructors(Type type, string path, out Exception? error)
    {
        error = null;
        foreach (var ctor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            if (ctor.GetParameters().Length != 1) continue;
            var instance = TryConstructor(ctor, path, out var ctorError);
            error ??= ctorError;
            if (IsLoadedResult(instance)) return instance;
            DisposeRejectedResult(instance);
        }
        return null;
    }

    private static object? TryConstructor(ConstructorInfo ctor, string path, out Exception? error)
    {
        error = null;
        object? argument = null;
        try
        {
            argument = ConstructorArgument(ctor.GetParameters()[0].ParameterType, path);
            if (argument is null) return null;
            return ctor.Invoke(new object[] { argument });
        }
        catch (Exception caught) when (caught is not OutOfMemoryException)
        {
            error = Unwrap(caught);
            return null;
        }
        finally
        {
            DisposeArgument(argument);
        }
    }

    private static Exception Unwrap(Exception error) => error is TargetInvocationException { InnerException: { } inner } ? inner : error;

    private static void DisposeArgument(object? argument)
    {
        if (argument is Stream stream) stream.Dispose();
    }

    private static bool IsLoadedResult(object? result) => result is not null && ResultStatus(result) == F4seCoSaveStatus.Loaded;

    private static F4seCoSaveStatus? ResultStatus(object result)
    {
        if (DeclaredStatus(result) is { } declared) return declared;
        return IsSuccessShape(result) ? F4seCoSaveStatus.Loaded : null;
    }

    private static F4seCoSaveStatus? DeclaredStatus(object result)
    {
        var status = Member(result, "Status");
        if (status is null) return null;
        return status is Enum member ? EnumStatus(member) : TextStatus(status);
    }

    private static F4seCoSaveStatus? EnumStatus(Enum member)
    {
        var name = member.ToString();
        return Enum.TryParse<F4seCoSaveStatus>(name, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;
    }

    private static F4seCoSaveStatus? TextStatus(object status)
    {
        var text = Convert.ToString(status, CultureInfo.InvariantCulture);
        return text is not null && Enum.TryParse<F4seCoSaveStatus>(text, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;
    }

    private static bool IsSuccessShape(object result) => !HasFailureMember(result) && HasPayloadMember(result);

    private static bool HasFailureMember(object result) => BoolMember(result, "Success") == false || BoolMember(result, "Succeeded") == false || BoolMember(result, "IsValid") == false || BoolMember(result, "Valid") == false;

    private static bool? BoolMember(object result, string name) => Member(result, name) is bool value ? value : null;

    private static bool HasPayloadMember(object result) => Member(result, "Plugins", "PluginChunks", "PluginData", "Chunks", "Entries", "ChunksData", "F4seVersion", "F4SEVersion", "FormatVersion", "FileVersion", "Version") is not null;

    private static void DisposeRejectedResult(object? result)
    {
        if (result is IDisposable disposable) disposable.Dispose();
    }

    private static object? ConstructorArgument(Type parameter, string path) =>
        parameter == typeof(string) ? path
        : parameter == typeof(byte[]) ? File.ReadAllBytes(path)
        : parameter == typeof(Stream) ? File.OpenRead(path)
        : null;

    private static object? InvokeLoader(object? target, MethodInfo method, string path)
    {
        var parameter = method.GetParameters()[0].ParameterType;
        if (parameter == typeof(string)) return method.Invoke(target, new object[] { path });
        if (parameter == typeof(byte[])) return method.Invoke(target, new object[] { File.ReadAllBytes(path) });
        if (parameter == typeof(Stream))
        {
            using var stream = File.OpenRead(path);
            return method.Invoke(target, new object[] { stream });
        }
        return null;
    }

    private static List<(object? Target, MethodInfo Method)> LoaderCandidates(Type type)
    {
        var candidates = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => IsLoader(method) && method.GetParameters().Length == 1)
            .OrderBy(method => LoaderRank(method)).ThenBy(method => method.Name, StringComparer.Ordinal)
            .Select(method => ((object?)null, method)).ToList();
        AddInstanceCandidate(type, candidates);
        return candidates;
    }

    private static void AddInstanceCandidate(Type type, List<(object? Target, MethodInfo Method)> candidates)
    {
        var method = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => !m.IsStatic && IsLoader(m) && m.GetParameters().Length == 1)
            .OrderBy(m => LoaderRank(m)).ThenBy(m => m.Name, StringComparer.Ordinal).FirstOrDefault();
        if (method is null) return;
        var instance = TryCreateInstance(type);
        if (instance is not null) candidates.Add((instance, method));
    }

    private static object? TryCreateInstance(Type type)
    {
        try
        {
            return Activator.CreateInstance(type, nonPublic: true);
        }
        catch (Exception error) when (error is MissingMethodException or MemberAccessException or TargetInvocationException)
        {
            throw new InvalidOperationException("Radicle co-save loader instance could not be created", error);
        }
    }

    private static bool IsLoader(MethodInfo method)
    {
        if (method.ReturnType == typeof(void) || method.IsGenericMethod) return false;
        var parameters = method.GetParameters();
        return parameters.Length == 1 && parameters[0].ParameterType is var type
            && (type == typeof(string) || type == typeof(byte[]) || type == typeof(Stream))
            && LoaderNameRank(method.Name) <= LoaderNames.Length;
    }

    private static int LoaderNameRank(string name)
    {
        var index = Array.FindIndex(LoaderNames, candidate => string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) return index;
        foreach (var candidate in LoaderNames)
        {
            if (name.StartsWith(candidate, StringComparison.OrdinalIgnoreCase)) return LoaderNames.Length;
        }
        return LoaderNames.Length + 1;
    }

    private static int LoaderRank(MethodInfo method)
    {
        var parameter = method.GetParameters()[0].ParameterType;
        var kind = parameter == typeof(string) ? 0 : parameter == typeof(byte[]) ? 1 : 2;
        return LoaderNameRank(method.Name) * 4 + kind;
    }

    private static F4seCoSaveSnapshot Project(string savePath, string coSavePath, object decoded)
    {
        try
        {
            return new F4seCoSaveSnapshot(savePath, coSavePath, F4seCoSaveStatus.Loaded, "",
                VersionOf(decoded, "F4seVersion", "F4SEVersion", "RuntimeVersion", "LoaderVersion"),
                Unsigned(Member(decoded, "FormatVersion", "FileVersion", "SaveVersion", "Version", "HeaderVersion")),
                ReadChunks(decoded));
        }
        finally
        {
            DisposeQuietly(decoded);
        }
    }

    private static void DisposeQuietly(object value)
    {
        if (value is IDisposable disposable) disposable.Dispose();
    }

    private static uint? VersionOf(object decoded, params string[] names) =>
        Unsigned(Member(decoded, names)) is { } value && value <= uint.MaxValue ? (uint)value : null;

    private static IReadOnlyList<F4sePluginChunk> ReadChunks(object decoded)
    {
        var chunks = new List<F4sePluginChunk>();
        foreach (var item in RawChunks(decoded))
        {
            if (chunks.Count >= MaxChunks) break;
            var chunk = ChunkOf(item);
            if (chunk is not null) chunks.Add(chunk);
        }
        return chunks;
    }

    private static IEnumerable<object> RawChunks(object decoded)
    {
        if (decoded is IEnumerable enumerable and not string and not IDictionary)
            return enumerable.Cast<object>();
        var collection = CollectionNames.Select(name => Member(decoded, name)).FirstOrDefault(value => value is IEnumerable);
        return collection is IEnumerable found ? found.Cast<object>() : Enumerable.Empty<object>();
    }

    private static F4sePluginChunk? ChunkOf(object item)
    {
        var name = Text(item, "Name", "Plugin", "PluginName", "FileName", "File", "Module", "DLL", "TypeName");
        if (string.IsNullOrWhiteSpace(name)) return null;
        return new F4sePluginChunk(name.Trim(),
            Text(item, "Type", "Kind", "ChunkType", "Signature", "Tag"),
            Unsigned(Member(item, "Version", "PluginVersion", "ChunkVersion")),
            LengthOf(item));
    }

    private static long? LengthOf(object item) =>
        Signed(Member(item, "Length", "Size", "DataLength", "Bytes", "PayloadLength"));

    private static object? Member(object target, params string[] names)
    {
        var type = target.GetType();
        foreach (var name in names)
        {
            var value = PropertyValue(target, type, name) ?? FieldValue(target, type, name);
            if (value is not null) return value;
        }
        return null;
    }

    private static object? PropertyValue(object target, Type type, string name) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(property => property.CanRead && property.GetIndexParameters().Length == 0
                && string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            ?.GetValue(target);

    private static object? FieldValue(object target, Type type, string name) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase))
            ?.GetValue(target);

    private static string? Text(object target, params string[] names)
    {
        var value = Member(target, names);
        if (value is null) return null;
        if (value is string text) return text;
        if (value is byte[] bytes) return Encoding.Latin1.GetString(bytes);
        if (value is Enum enumValue) return enumValue.ToString();
        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    internal static ulong? Unsigned(object? value)
    {
        if (value is null) return null;
        if (value is ulong unsignedLong) return unsignedLong;
        if (value is uint unsignedInt) return unsignedInt;
        if (value is long signedLong && signedLong >= 0) return (ulong)signedLong;
        if (value is int signedInt && signedInt >= 0) return (ulong)signedInt;
        if (value is short signedShort && signedShort >= 0) return (ulong)signedShort;
        if (value is byte unsignedByte) return unsignedByte;
        if (value is string text && ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return parsed;
        if (value is float floatNumber && float.IsFinite(floatNumber) && floatNumber >= 0) return (ulong)floatNumber;
        if (value is double doubleNumber && double.IsFinite(doubleNumber) && doubleNumber >= 0) return (ulong)doubleNumber;
        return null;
    }

    private static long? Signed(object? value) => Unsigned(value) is { } number && number <= long.MaxValue ? (long)number : null;
}

public static class F4seCoSaveSave
{
    public const string SectionName = "f4se.cosave.json";
    public const int CurrentVersion = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(F4seCoSaveSnapshot? snapshot) =>
        snapshot is { IsLoaded: true }
            ? new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(Serialize(snapshot)) }
            : new Dictionary<string, byte[]>();

    public static F4seCoSaveSnapshot? Read(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload) ? Deserialize(Encoding.UTF8.GetString(payload)) : null;

    public static string Serialize(F4seCoSaveSnapshot snapshot)
    {
        var node = CanonicalNode(snapshot);
        node["digest"] = Sha256Hex.OfText(node.ToJsonString());
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });
    }

    public static F4seCoSaveSnapshot Deserialize(string json)
    {
        var root = ParseRoot(json);
        if (PapyrusSaveJson.Int(root, "version") != CurrentVersion)
            throw new FormatException($"unsupported F4SE co-save section version {PapyrusSaveJson.Int(root, "version")}");
        var snapshot = SnapshotOf(root);
        var digest = PapyrusSaveJson.RequiredText(root, "digest");
        if (!string.Equals(digest, Sha256Hex.OfText(CanonicalNode(snapshot).ToJsonString()), StringComparison.Ordinal))
            throw new FormatException("the F4SE co-save section does not match its digest");
        return snapshot;
    }

    private static JsonObject ParseRoot(string json)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
                   ?? throw new FormatException("the F4SE co-save section must be a JSON object");
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new FormatException("the F4SE co-save section is not valid JSON", error);
        }
    }

    private static F4seCoSaveSnapshot SnapshotOf(JsonObject root)
    {
        var statusText = PapyrusSaveJson.RequiredText(root, "status");
        if (!Enum.TryParse<F4seCoSaveStatus>(statusText, ignoreCase: false, out var status) || !Enum.IsDefined(status))
            throw new FormatException($"the F4SE co-save section has an unknown status '{statusText}'");
        return new F4seCoSaveSnapshot(
            PapyrusSaveJson.RequiredText(root, "save"),
            PapyrusSaveJson.RequiredText(root, "cosave"),
            status,
            PapyrusSaveJson.OptionalText(root, "message") ?? "",
            UnsignedValue(root, "f4seVersion"),
            Unsigned(root, "formatVersion"),
            PapyrusSaveJson.Items(root, "plugins").Select(ChunkOf).ToArray());
    }

    private static F4sePluginChunk ChunkOf(JsonObject node) => new(
        PapyrusSaveJson.RequiredText(node, "name"),
        PapyrusSaveJson.OptionalText(node, "type"),
        Unsigned(node, "version"),
        SignedValue(node, "length"));

    private static JsonObject CanonicalNode(F4seCoSaveSnapshot snapshot)
    {
        var plugins = new JsonArray();
        foreach (var chunk in snapshot.Plugins.OrderBy(chunk => chunk.Name, StringComparer.Ordinal))
            plugins.Add(ChunkNode(chunk));
        var node = new JsonObject
        {
            ["version"] = CurrentVersion,
            ["status"] = snapshot.Status.ToString(),
            ["save"] = Path.GetFileName(snapshot.SavePath),
            ["cosave"] = Path.GetFileName(snapshot.CoSavePath),
            ["plugins"] = plugins,
        };
        if (!string.IsNullOrEmpty(snapshot.Message)) node["message"] = snapshot.Message;
        if (snapshot.F4seVersion is { } version) node["f4seVersion"] = version;
        if (snapshot.FormatVersion is { } format) node["formatVersion"] = format;
        return node;
    }

    private static JsonObject ChunkNode(F4sePluginChunk chunk)
    {
        var node = new JsonObject { ["name"] = chunk.Name };
        if (!string.IsNullOrEmpty(chunk.Type)) node["type"] = chunk.Type;
        if (chunk.Version is { } version) node["version"] = version;
        if (chunk.Length is { } length) node["length"] = length;
        return node;
    }

    private static uint? UnsignedValue(JsonObject node, string key) =>
        F4seCoSaveGateway.Unsigned(RawValue(node, key)) is { } value && value <= uint.MaxValue ? (uint)value : null;

    private static ulong? Unsigned(JsonObject node, string key) => F4seCoSaveGateway.Unsigned(RawValue(node, key));

    private static long? SignedValue(JsonObject node, string key) =>
        F4seCoSaveGateway.Unsigned(RawValue(node, key)) is { } value && value <= long.MaxValue ? (long)value : null;

    private static object? RawValue(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<JsonElement>(out var element)
            ? RawElement(element)
            : node[key] is JsonValue text && text.TryGetValue<string>(out var parsed) ? parsed : null;

    private static object? RawElement(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetUInt64(out var unsigned)) return unsigned;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var signed)) return signed;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var real)) return real;
        if (element.ValueKind == JsonValueKind.String) return element.GetString();
        return null;
    }
}
