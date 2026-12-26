using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services.Session;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth;

public sealed class SplitWorldPlayerSave
{
    public const string WorldFileName = CoOpPersistenceCodec.WorldFileName;
    public const string PlayersDirectoryName = CoOpPersistenceCodec.PlayersDirectoryName;
    public const string PlayerFileExtension = CoOpPersistenceCodec.PlayerFileExtension;
    public const string WorldMetadataSection = CoOpPersistenceCodec.WorldMetadataSection;
    public const string PlayerMetadataSection = CoOpPersistenceCodec.PlayerMetadataSection;

    public static string SanitizeAccountId(string? accountId) =>
        CoOpPersistenceCodec.SanitizeAccountId(accountId);

    public static string ResolveDirectory(string worldSaveDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worldSaveDir);
        if (worldSaveDir.StartsWith("user://", StringComparison.OrdinalIgnoreCase)
            || worldSaveDir.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
        {
            return ProjectSettings.GlobalizePath(worldSaveDir);
        }
        return Path.GetFullPath(worldSaveDir);
    }

    public static string WorldFilePath(string worldSaveDir) =>
        CoOpPersistenceCodec.WorldFilePath(ResolveDirectory(worldSaveDir));

    public static string PlayerFilePath(string worldSaveDir, string accountId) =>
        CoOpPersistenceCodec.PlayerFilePath(ResolveDirectory(worldSaveDir), accountId);

    public static bool SaveWorld(
        string worldSaveDir,
        SessionWorldContext context,
        out string? error) =>
        SaveWorld(worldSaveDir, context, 0.0, null, out error);

    public static bool SaveWorld(
        string worldSaveDir,
        SessionWorldContext context,
        double nowSeconds,
        IReadOnlyDictionary<string, byte[]>? extraSections,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        var merged = MergeWorkshopWorldSections(context, extraSections);
        return CoOpPersistenceCodec.SaveWorld(ResolveDirectory(worldSaveDir), context, nowSeconds, merged, out error);
    }

    public static bool LoadWorld(
        string worldSaveDir,
        SessionWorldContext context,
        double nowSeconds,
        out IReadOnlyDictionary<string, byte[]> sections,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!CoOpPersistenceCodec.LoadWorld(ResolveDirectory(worldSaveDir), context, nowSeconds, out sections, out error))
        {
            return false;
        }
        try
        {
            if (context.BuiltObjectLedger is BuiltObjectLedger builtObjects)
            {
                builtObjects.Apply(sections);
            }
            if (context.SettlerAssignments is SettlerAssignments settlers)
            {
                settlers.Apply(sections);
            }
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool SavePlayer(
        string worldSaveDir,
        PlayerProfileState profile,
        out string? error) =>
        SavePlayer(worldSaveDir, profile, 0.0, null, out error);

    public static bool SavePlayer(
        string worldSaveDir,
        PlayerProfileState profile,
        double nowSeconds,
        IReadOnlyDictionary<string, byte[]>? extraSections,
        out string? error) =>
        CoOpPersistenceCodec.SavePlayer(ResolveDirectory(worldSaveDir), profile, nowSeconds, extraSections, out error);

    public static bool LoadPlayer(
        string worldSaveDir,
        string accountId,
        PlayerProfileState target,
        double nowSeconds,
        out IReadOnlyDictionary<string, byte[]> sections,
        out string? error) =>
        CoOpPersistenceCodec.LoadPlayer(ResolveDirectory(worldSaveDir), accountId, target, nowSeconds, out sections, out error);

    public static bool SaveAll(
        string worldSaveDir,
        SessionWorldContext context,
        double nowSeconds,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        var merged = MergeWorkshopWorldSections(context, null);
        return CoOpPersistenceCodec.SaveAll(ResolveDirectory(worldSaveDir), context, nowSeconds, merged, out error);
    }

    public static string? WriteAtomic(string targetPath, byte[] bytes) =>
        CoOpPersistenceCodec.WriteAtomic(targetPath, bytes);

    private static IReadOnlyDictionary<string, byte[]>? MergeWorkshopWorldSections(
        SessionWorldContext context,
        IReadOnlyDictionary<string, byte[]>? extraSections)
    {
        BuiltObjectLedger? builtObjects = context.BuiltObjectLedger as BuiltObjectLedger;
        SettlerAssignments? settlers = context.SettlerAssignments as SettlerAssignments;
        if (builtObjects is null && settlers is null)
        {
            return extraSections;
        }

        var merged = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (builtObjects is not null)
        {
            foreach (var (name, payload) in builtObjects.Sections())
            {
                merged[name] = payload;
            }
        }
        if (settlers is not null)
        {
            foreach (var (name, payload) in settlers.Sections())
            {
                merged[name] = payload;
            }
        }
        if (extraSections is not null)
        {
            foreach (var (name, payload) in extraSections)
            {
                merged[name] = payload;
            }
        }
        return merged;
    }
}
