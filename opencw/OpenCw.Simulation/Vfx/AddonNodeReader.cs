namespace OpenCommonwealth.Services.Vfx
{
using global::System;
using global::System.Globalization;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed record AddonNodeRecord
{
    public string Key { get; init; } = string.Empty;

    public string? ModelPath { get; init; }

    public uint? NodeIndex { get; init; }

    public string? SoundKey { get; init; }

    public string? LightKey { get; init; }

    public uint Flags { get; init; }

    public ushort? MasterParticleCap { get; init; }

    public ParticleEffectEvent? ToParticleEvent(string? targetRefKey, EngineVector3 position, EngineVector3 direction, double durationSeconds) =>
        ModelPath is { Length: > 0 } model && ValidDuration(durationSeconds)
            ? new ParticleEffectEvent(model, Key, targetRefKey, position, direction, durationSeconds)
            : null;

    private static bool ValidDuration(double value) => double.IsFinite(value) && value >= 0;
}

public static class AddonNodeReader
{
    public static AddonNodeRecord? Read(IRecordReader reader, string addonKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(addonKey) || reader.Signature(addonKey) != "ADDN") return null;
        var model = VfxSchemaScalars.Scalar(reader, "ADDN", addonKey, "Model", "ModelPath", "NifModel");
        var nodeIndex = Unsigned(reader, addonKey, "NodeIndex", "Node");
        var sound = VfxSchemaScalars.Link(reader, "ADDN", addonKey, "Sound", "SoundEffect");
        var light = VfxSchemaScalars.Link(reader, "ADDN", addonKey, "Light", "LightForm");
        return new AddonNodeRecord
        {
            Key = addonKey,
            ModelPath = string.IsNullOrWhiteSpace(model) ? null : model,
            NodeIndex = nodeIndex,
            SoundKey = sound,
            LightKey = light,
            Flags = UnsignedOrZero(reader, addonKey, "Flags"),
            MasterParticleCap = Cap(reader, addonKey),
        };
    }

    public static ParticleEffectEvent? ParticlesFor(IRecordReader reader, string addonKey, string? targetRefKey, EngineVector3 position, EngineVector3 direction, double durationSeconds) =>
        Read(reader, addonKey)?.ToParticleEvent(targetRefKey, position, direction, durationSeconds);

    private static ushort? Cap(IRecordReader reader, string addonKey)
    {
        var value = Unsigned(reader, addonKey, "MasterParticleCap", "ParticleCap", "Cap");
        return value is not null && value <= ushort.MaxValue ? (ushort)value.Value : null;
    }

    private static uint? Unsigned(IRecordReader reader, string id, params string[] tokens)
    {
        var text = VfxSchemaScalars.Scalar(reader, "ADDN", id, tokens);
        return text is not null && uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static uint UnsignedOrZero(IRecordReader reader, string id, params string[] tokens) => Unsigned(reader, id, tokens) ?? 0u;
}
}
