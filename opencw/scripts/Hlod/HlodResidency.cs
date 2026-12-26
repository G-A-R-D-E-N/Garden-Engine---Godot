using Godot;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class HlodSlotResidency<TSlot> where TSlot : class
{
    private sealed class FullFade
    {
        public Node3D Root = null!;
        public List<Rid> FadeInstances = null!;
        public List<int> FadeObjects = null!;
        public float[] Applied = null!;
        public bool FadingIn;
        public double Start;
        public float UnownedStartWeight;
    }

    public readonly HashSet<TSlot> HlodPresent = new();
    public readonly HashSet<TSlot> FullPresent = new();
    public readonly HlodRetirements<TSlot> Retirements = new();
    private readonly List<FullFade> _fades = new();

    public int FadesRunning => _fades.Count;

    public bool IsFading(Node3D root)
    {
        for (int i = 0; i < _fades.Count; i++)
            if (ReferenceEquals(_fades[i].Root, root)) return true;
        return false;
    }

    public void StartFade(Node3D root, List<Rid> instances, List<int> objects, bool fadeIn, double clock, HlodRenderer renderer)
    {
        float unownedStart = fadeIn ? 0f : 1f;
        for (int i = _fades.Count - 1; i >= 0; i--)
        {
            if (_fades[i].Root != root) continue;
            unownedStart = UnownedWeight(_fades[i], clock, renderer.FadeSeconds);
            _fades.RemoveAt(i);
        }
        var fade = new FullFade
        {
            Root = root,
            FadingIn = fadeIn,
            Start = clock,
            UnownedStartWeight = unownedStart,
            FadeInstances = instances,
            FadeObjects = objects,
        };
        bool hidden = false;
        foreach (int obj in objects) hidden |= obj >= 0 && renderer.IsHidden(obj);
        if (hidden)
        {
            fade.FadeInstances = new List<Rid>();
            fade.FadeObjects = new List<int>();
            for (int i = 0; i < instances.Count; i++)
            {
                if (objects[i] >= 0 && renderer.IsHidden(objects[i])) continue;
                fade.FadeInstances.Add(instances[i]);
                fade.FadeObjects.Add(objects[i]);
            }
        }
        if (fade.FadeInstances.Count == 0) return;
        fade.Applied = new float[fade.FadeInstances.Count];
        Array.Fill(fade.Applied, float.NaN);
        ApplyFade(fade, clock, renderer);
        _fades.Add(fade);
    }

    public void UpdateFades(double clock, HlodRenderer renderer)
    {
        double limit = renderer.WorstCaseFullDelay + 4.0 / 64.0;
        for (int i = _fades.Count - 1; i >= 0; i--)
        {
            var fade = _fades[i];
            if (!GodotObject.IsInstanceValid(fade.Root)) { _fades.RemoveAt(i); continue; }
            bool settled = ApplyFade(fade, clock, renderer);
            if (!settled && clock - fade.Start < limit) continue;
            if (fade.FadingIn && !settled) SetTransparency(fade, 0f);
            _fades.RemoveAt(i);
        }
    }

    public void ClearFades()
    {
        foreach (var fade in _fades) SetTransparency(fade, 0f);
        _fades.Clear();
    }

    private static float UnownedWeight(FullFade fade, double clock, float dur)
    {
        float target = fade.FadingIn ? 1f : 0f;
        if (dur <= 0f) return target;
        float t = Math.Clamp((float)((clock - fade.Start) / dur), 0f, 1f);
        return fade.UnownedStartWeight + (target - fade.UnownedStartWeight) * t;
    }

    private static bool ApplyFade(FullFade fade, double clock, HlodRenderer renderer)
    {
        bool settled = true;
        int last = int.MinValue;
        float value = 0f;
        float unownedWeight = UnownedWeight(fade, clock, renderer.FadeSeconds);
        int unownedByte = DitheredFade.Byte(unownedWeight);
        bool unownedSettled = DitheredFade.Settled(unownedByte, fade.FadingIn);
        float unownedValue = DitheredFade.Transparency(unownedByte);
        for (int i = 0; i < fade.FadeInstances.Count; i++)
        {
            int obj = fade.FadeObjects[i];
            if (obj != last)
            {
                last = obj;
                if (obj < 0)
                {
                    settled &= unownedSettled;
                    value = unownedValue;
                }
                else
                {
                    int k = DitheredFade.Byte(renderer.FullWeight(obj));
                    settled &= DitheredFade.Settled(k, fade.FadingIn);
                    value = DitheredFade.Transparency(k);
                }
            }
            if (fade.Applied[i] == value) continue;
            RenderingServer.InstanceGeometrySetTransparency(fade.FadeInstances[i], value);
            fade.Applied[i] = value;
        }
        return settled;
    }

    private static void SetTransparency(FullFade fade, float value)
    {
        if (!GodotObject.IsInstanceValid(fade.Root)) return;
        foreach (var instance in fade.FadeInstances) RenderingServer.InstanceGeometrySetTransparency(instance, value);
    }
}
