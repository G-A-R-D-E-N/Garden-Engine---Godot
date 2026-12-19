using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Audio;

public sealed record AmbientSound(SoundShotFacts Facts, uint Flags = 0, float Chance = 1f, bool Loop = false);

public static class AmbientSoundRules
{
    public static bool WeatherAllows(uint soundFlags, uint? weatherFlags) =>
        soundFlags == 0 || weatherFlags is not { } weather || (soundFlags & weather) != 0;

    public static bool Rolls(float chance, double unit) => unit < chance;

    public static AmbientSound? Pick(IEnumerable<AmbientSound> rules, uint? weatherFlags, Random random) =>
        rules.FirstOrDefault(rule => WeatherAllows(rule.Flags, weatherFlags) && Rolls(rule.Chance, random.NextDouble()));

    public static bool LoopChanged(bool openedLooping, bool shotLooping, IEnumerable<AmbientSound> rules) =>
        openedLooping != (shotLooping || rules.Any(rule => rule.Loop));

    public static float Fade(float gain, bool audible, float seconds, float fadeSeconds) =>
        Math.Clamp(gain + (audible ? seconds : -seconds) / fadeSeconds, 0f, 1f);

    public static bool HasGate(SoundShotFacts facts) =>
        facts.Gate is not null || facts.Children?.Any(HasGate) == true;
}
