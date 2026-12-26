using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed class PlayerFall
{
    private readonly FallTracker _tracker = new();
    private (FallDamageSettings Value, int Session)? _settings;

    public void Reset() => _tracker.Reset();

    public void ResetOnPlatform(PlayerController player, bool clearDownwardVelocity)
    {
        _tracker.Reset();
        if (clearDownwardVelocity && player.Velocity.Y < 0f)
            player.Velocity = new Vector3(player.Velocity.X, 0f, player.Velocity.Z);
    }

    public void Tick(PlayerController player, double waterSurface, float standHeight)
    {
        if (player.NoClip || player.IsSwimming || player.ArmorSession?.InArmor == true)
        {
            _tracker.Reset();
            return;
        }
        if (_tracker.Update(player.IsOnFloor(), player.GlobalPosition.Y) is not { } drop || standHeight <= 0f) return;
        if (PlayerHealth.Current is not { } vitals || vitals.Health <= 0) return;
        bool inPowerArmor = player.InPowerArmor || player.ArmorSession?.InArmor == true;
        var submerged = double.IsFinite(waterSurface) ? (waterSurface - player.GlobalPosition.Y) / standHeight : 0;
        if (Settings() is not { } settings) return;
        var result = settings.Evaluate(
            drop * WorldScale.UnitsPerMeter,
            submerged,
            noFallDamage: PlayerHealth.GodMode,
            inPowerArmor: inPowerArmor,
            perkModifier: raw => PlayerPerkEntry.Apply(PerkEntryPointEvaluator.ModFallingDamage, raw));
        if (!(result.FinalDamage > 0)) return;
        vitals.AddHealth(-result.FinalDamage, DamageSource.Other);
        if (vitals.MaxHealth > 0)
        {
            if (result.LeftLegDamage > 0)
                PlayerLimbs.Current.ApplyDamage(LimbKind.LeftLeg, result.LeftLegDamage / vitals.MaxHealth);
            if (result.RightLegDamage > 0)
                PlayerLimbs.Current.ApplyDamage(LimbKind.RightLeg, result.RightLegDamage / vitals.MaxHealth);
        }
        NotifyFallLongDistance(player, (float)result.FinalDamage);
    }

    private static void NotifyFallLongDistance(PlayerController player, float damage)
    {
        if (ScriptRuntimeAccess.Of(player)?.Session is not { } session
            || ScriptRuntimeAccess.OwnerOf?.Invoke(player, out var owner) != true) return;
        PlayerRemoteEvents.FellLongDistance(session, owner, damage);
    }

    private FallDamageSettings? Settings()
    {
        if (_settings is { } cached && cached.Session == GameLoader.SessionId) return cached.Value;
        if (!PlayRecordAccess.TryReadRecords(records => FallDamageSettings.Read(new RadicleRecordReader(records)), out var read,
                ex => GD.PushWarning($"PlayerFall settings read failed: {ex.Message}")) || read is null) return null;
        _settings = (read, GameLoader.SessionId);
        return read;
    }
}
