using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed class PapyrusVisualEffectHost(PapyrusRuntime runtime) : IScriptVisualEffectHost
{
    private const uint RotateToFaceTarget = 1;
    private const uint AttachToCamera = 2;
    private const uint InheritRotation = 4;

    private readonly Dictionary<(string Effect, string Target), Node3D> _art = [];

    private sealed record Facts(string? ArtModel, string? Shader, uint Flags);

    public string? ResolveAlias(string questKey, int aliasId) => runtime.Session?.ResolveQuestAlias?.Invoke(questKey, aliasId);

    public void Warn(string message) => PapyrusBinderLog.Warn(message);

    public void Play(string effectKey, string targetKey, double seconds, string? facingKey)
    {
        var target = NodeOf(targetKey) ?? throw new InvalidOperationException($"{targetKey} has no loaded model");
        var facts = Read(effectKey);
        Stop(effectKey, targetKey);
        if (facts.Shader is { } shader) ApplyShader(shader, targetKey, seconds);
        if (facts.ArtModel is { } model) AttachArt(effectKey, targetKey, target, model, facts.Flags, seconds, facingKey);
    }

    public void Stop(string effectKey, string targetKey)
    {
        if (_art.Remove((effectKey, targetKey), out var art) && GodotObject.IsInstanceValid(art)) art.QueueFree();
        if (Read(effectKey).Shader is { } shader)
            runtime.Session?.Services?.AudioVisual.RemoveEffectShader(ShaderTarget(targetKey), shader);
    }

    public bool SetSubGraphFloatVariable(string actorKey, string variableName, double value) =>
        !string.IsNullOrWhiteSpace(variableName)
        && runtime.Session?.Services?.ActorPresentation.SetAnimationVariableFloat(actorKey, variableName, value) == true;

    public bool PlaySubGraphAnimation(string actorKey, string eventName) =>
        !string.IsNullOrWhiteSpace(eventName)
        && runtime.Session?.Services?.ActorPresentation.SendAnimationEvent(actorKey, eventName) == true;

    private void ApplyShader(string shader, string targetKey, double seconds)
    {
        var timing = seconds < 0 ? EffectShaderTiming.Held : new EffectShaderTiming(seconds, 0, 0, true);
        if (!PlayRecordAccess.TryReadRecords(records => EffectShaderRecords.Read(new RadicleRecordReader(records), shader, timing),
                out var plan, ex => GD.PushWarning($"PapyrusVisualEffectHost shader {shader} failed: {ex.Message}"))
            || plan is null
            || runtime.Session?.Services?.AudioVisual.ApplyEffectShader(ShaderTarget(targetKey), plan) != true)
            Warn($"VisualEffect.Play: shader {shader} could not be applied to {targetKey}");
    }

    private void AttachArt(string effectKey, string targetKey, Node3D target, string model, uint flags, double seconds, string? facingKey)
    {
        var anchor = (flags & AttachToCamera) != 0 ? runtime.GetViewport().GetCamera3D() : target;
        if (anchor is null || FxBinder.Find(model) is not { } attach)
        {
            Warn($"VisualEffect.Play: art model {model} is not supported");
            return;
        }
        var art = new VisualEffectArt();
        anchor.AddChild(art);
        var source = new Node3D { Name = "EffectSource", SceneFilePath = model };
        anchor.AddChild(source);
        if (facingKey is not null)
        {
            if ((flags & RotateToFaceTarget) == 0) Warn($"VisualEffect.Play: {effectKey} does not rotate to face a target");
            else if (NodeOf(facingKey) is { } towards && (towards.GlobalPosition - source.GlobalPosition).Cross(Vector3.Up).LengthSquared() > 1e-6f)
                source.LookAt(towards.GlobalPosition);
        }
        attach(art, source);
        source.QueueFree();
        if (art.GetChildCount() == 0)
        {
            art.QueueFree();
            Warn($"VisualEffect.Play: art model {model} produced nothing");
            return;
        }
        if ((flags & InheritRotation) == 0) art.HeldBasis = art.GlobalBasis;
        _art[(effectKey, targetKey)] = art;
        if (seconds < 0) return;
        runtime.GetTree().CreateTimer(seconds, processAlways: false).Timeout += () =>
        {
            if (GodotObject.IsInstanceValid(art)) art.QueueFree();
        };
    }

    private Node3D? NodeOf(string refKey)
    {
        var node = runtime.IsPlayerReference(refKey)
            ? PapyrusReferenceLookup.FindPlayer(runtime.GetTree().Root)
            : ActorRegistry.Find(refKey)?.Node ?? ReferenceEnable.Find(refKey);
        return node is not null && GodotObject.IsInstanceValid(node) && node.IsInsideTree() ? node : null;
    }

    private string ShaderTarget(string targetKey) => runtime.IsPlayerReference(targetKey) ? ActorRegistry.PlayerKey : targetKey;

    private static Facts Read(string effectKey) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            if (reader.Signature(effectKey) != "RFCT") return null;
            var art = RecordRows.Link(reader, effectKey, "RFCT\\EffectArt");
            uint.TryParse(reader.Scalar(effectKey, "RFCT\\Flags"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags);
            return new Facts(art is null ? null : reader.Scalar(art, "ARTO\\Model"), RecordRows.Link(reader, effectKey, "RFCT\\Shader"), flags);
        }, out var facts, ex => GD.PushWarning($"PapyrusVisualEffectHost record read of {effectKey} failed: {ex.Message}")) && facts is not null
            ? facts
            : throw new InvalidOperationException($"{effectKey} is not a visual effect record");
}

internal sealed partial class VisualEffectArt : Node3D
{
    public Basis? HeldBasis { get; set; }

    public override void _Process(double delta)
    {
        if (HeldBasis is { } held) GlobalBasis = held;
    }
}
