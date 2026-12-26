using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI.Bootstrap;

namespace OpenCommonwealth;

public partial class PlayerRumble : Node
{
    private readonly Dictionary<string, Rumble?> _read = new(StringComparer.OrdinalIgnoreCase);
    private int _session = -1;
    private PlayerController? _player;
    private SettingsModel? _settings;

    public static void Attach(Node3D player)
    {
        if (player is PlayerController && player.GetNodeOrNull(nameof(PlayerRumble)) is null)
            player.AddChild(new PlayerRumble { Name = nameof(PlayerRumble) });
    }

    public override void _EnterTree()
    {
        _player = GetParent<PlayerController>();
        _player.WeaponAnimationTriggered += OnWeaponAnimation;
        ActorCombat.Hit += OnActorHit;
        PlayerHit.HitLanded += OnPlayerStruck;
        _settings = UiBootstrap.Instance?.PlayerSettings;
        if (_settings is not null) _settings.Applied += OnSettingsApplied;
    }

    public override void _ExitTree()
    {
        if (_player is not null) _player.WeaponAnimationTriggered -= OnWeaponAnimation;
        ActorCombat.Hit -= OnActorHit;
        PlayerHit.HitLanded -= OnPlayerStruck;
        if (_settings is not null) _settings.Applied -= OnSettingsApplied;
        Stop();
    }

    private bool Allowed => _settings is null
        || _settings.AppliedValue("controls.vibration").Flag && _settings.AppliedValue("gameplay.controller").Flag;

    private void OnSettingsApplied(IReadOnlyList<string> ids)
    {
        if (!Allowed) Stop();
    }

    private void OnWeaponAnimation(PlayerWeaponAnimEvent kind)
    {
        if (kind != PlayerWeaponAnimEvent.Fire || _player?.Weapons.Weapon?.Kind != WeaponKind.Ranged || _player.WeaponKey is not { } weapon) return;
        Play(weapon, reader => Rumble.OfWeapon(reader, weapon));
    }

    private void OnActorHit(ActorCombat combat, ActorIdentity? source, string? weapon, ActorBodyPart? part, float? mitigated, bool alreadyMultiplied)
    {
        if (source?.Kind != ActorKind.Player || weapon is null || weapon != _player?.WeaponKey || _player.Weapons.Weapon?.Kind != WeaponKind.Melee) return;
        Play("fRumbleHit", reader => Rumble.OfSettings(reader, "fRumbleHitStrength", "fRumbleHitTime"));
    }

    private void OnPlayerStruck(Vector3 from) =>
        Play("fRumbleStruck", reader => Rumble.OfSettings(reader, "fRumbleStruckStrength", "fRumbleStruckTime"));

    private void Play(string key, Func<IRecordReader, Rumble?> read)
    {
        if (!Allowed || Input.GetConnectedJoypads() is not { Count: > 0 } pads) return;
        if (_session != PlayRecordAccess.RecordSessionId)
        {
            _session = PlayRecordAccess.RecordSessionId;
            _read.Clear();
        }
        if (!_read.TryGetValue(key, out var rumble))
        {
            void Warn(Exception ex) => GD.PushWarning($"[Rumble] {key} unread: {ex.Message}");
            long failures = 0;
            if (!PlayRecordAccess.TryReadRecords(records =>
                {
                    var reader = new RadicleRecordReader(records) { OnFailure = Warn };
                    var value = read(reader);
                    failures = reader.FailureCount;
                    return value;
                }, out rumble, Warn)) return;
            if (failures == 0) _read[key] = rumble;
        }
        if (rumble is not { } shake) return;
        foreach (var pad in pads)
            Input.StartJoyVibration(pad, (float)shake.Weak, (float)shake.Strong, (float)shake.Seconds);
    }

    private static void Stop()
    {
        foreach (var pad in Input.GetConnectedJoypads())
            Input.StopJoyVibration(pad);
    }
}
