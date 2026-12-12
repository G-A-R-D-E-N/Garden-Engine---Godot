using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public sealed class DoorOpenAccess : IReferenceOpenAccess
{
    internal static Action<Node3D, bool>? DoorOpenChangedPort { get; set; }

    public bool TryGetOpen(string refKey, out bool open)
    {
        open = false;
        if (!IsOpenable(refKey)) return false;
        open = ContainerLedger.Current.IsOpened(refKey);
        return true;
    }

    public bool TrySetOpen(string refKey, bool open)
    {
        if (!IsOpenable(refKey)) return false;
        var ledger = ContainerLedger.Current;
        if (ledger.IsOpened(refKey) == open) return true;
        ledger.SetOpened(refKey, open);
        if (Find(refKey) is { } node)
        {
            node.SetMeta(DoorToggle.OpenMeta, open);
            if (node.IsInGroup("doors") && !node.IsInGroup("teleport_doors"))
            {
                DoorToggle.Apply(node, open);
                NavService.NotifyDoorStateChanged(node, open);
                if (node.HasMeta(DoorBaseFormKeyMeta)) InteractionSounds.PlayDoorAt(node, MetaText(node, DoorBaseFormKeyMeta), open);
                if (DoorToggle.SwingEnabled) DoorSwingPlayer.Play(node, open, DoorBaseLookup.SwingPlanOf(node));
            }
            DoorOpenChangedPort?.Invoke(node, open);
        }
        return true;
    }

    private const string DoorBaseFormKeyMeta = "fo4_base_form_key";
    private static readonly string[] OpenableGroups = ["doors", "teleport_doors", "containers"];

    private static readonly LoadSession.EnvStamp DefaultsStamp = new();
    private static readonly Dictionary<Radicle.Interop.FormKey, bool> Defaults = new();

    public static bool OpenByDefault(string refKey)
    {
        if (!GameLoader.TryParseKey(refKey, out Radicle.Interop.FormKey key)) return false;
        return PlayRecordAccess.TryReadActiveRecords(records =>
        {
            lock (Defaults)
            {
                if (DefaultsStamp.Changed(records.Environment)) Defaults.Clear();
                if (!Defaults.TryGetValue(key, out var cached))
                    Defaults[key] = cached = records.Winner(key) is { } placed && records.Info(placed).Signature == "REFR"
                        && records.Environment.PlacedReference(placed).OpenByDefault;
                return cached;
            }
        }, out var open, ex => GD.PushWarning($"DoorOpenAccess.OpenByDefault record read failed for {refKey}: {ex.Message}")) && open;
    }

    public static bool LockedByDefault(string refKey)
    {
        if (!GameLoader.TryParseKey(refKey, out Radicle.Interop.FormKey key)) return false;
        return PlayRecordAccess.TryReadActiveRecords(
            records => records.Winner(key) is { } placed
                && records.Environment.Lock(placed) is { HasLockData: true, Kind: not Radicle.Interop.Native.LockKind.None },
            out var locked, ex => GD.PushWarning($"DoorOpenAccess.LockedByDefault record read failed for {refKey}: {ex.Message}")) && locked;
    }

    private static string MetaText(Node3D node, string key)
    {
        using var meta = node.GetMeta(key);
        return meta.AsString();
    }

    internal static string? KeyOf(Node3D node) =>
        node.HasMeta(DoorToggle.FormKeyMeta) ? MetaText(node, DoorToggle.FormKeyMeta) : null;

    internal static Node3D? Find(string refKey)
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return null;
        foreach (var group in OpenableGroups)
            foreach (var node in tree.GetNodesInGroup(group))
                if (node is Node3D found && GodotObject.IsInstanceValid(found) && found.IsInsideTree() && !found.IsQueuedForDeletion()
                    && string.Equals(KeyOf(found), refKey, StringComparison.OrdinalIgnoreCase)) return found;
        return null;
    }

    private static bool IsOpenable(string refKey)
    {
        if (Find(refKey) is not null) return true;
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(refKey, out Radicle.Interop.FormKey key)) return false;
            var records = LoadSession.Records;
            return records.Winner(key) is { } placed && records.Info(placed).Signature == "REFR"
                && records.Environment.PlacedReference(placed).Base is { } baseKey
                && records.Winner(baseKey) is { } basis && records.Info(basis).Signature is "DOOR" or "CONT";
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return false; }
    }
}
