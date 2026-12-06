using Godot;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class HlodResidency<TSlot> where TSlot : class
{
    private sealed class FullFade
    {
        public Node3D Root = null!;
        public List<Rid> Instances = null!;
        public List<int> Objects = null!;
        public float[] Applied = null!;
        public bool In;
        public double Start;
    }

    public readonly HashSet<TSlot> HlodPresent = new();
    public readonly HashSet<TSlot> FullPresent = new();
    public readonly HlodRetirements<TSlot> Retirements = new();
    private readonly List<FullFade> _fades = new();

    public int FadesRunning => _fades.Count;

    public void StartFade(Node3D root, List<Rid> instances, List<int> objects, bool fadeIn, double clock, HlodRenderer renderer)
    {
        for (int i = _fades.Count - 1; i >= 0; i--)
            if (_fades[i].Root == root) _fades.RemoveAt(i);
        var fade = new FullFade { Root = root, In = fadeIn, Start = clock, Instances = instances, Objects = objects };
        bool hidden = false;
        foreach (int obj in objects) hidden |= renderer.IsHidden(obj);
        if (hidden)
        {
            fade.Instances = new List<Rid>();
            fade.Objects = new List<int>();
            for (int i = 0; i < instances.Count; i++)
            {
                if (renderer.IsHidden(objects[i])) continue;
                fade.Instances.Add(instances[i]);
                fade.Objects.Add(objects[i]);
            }
        }
        if (fade.Instances.Count == 0) return;
        fade.Applied = new float[fade.Instances.Count];
        Array.Fill(fade.Applied, float.NaN);
        ApplyFade(fade, renderer);
        _fades.Add(fade);
    }

    public void UpdateFades(double clock, HlodRenderer renderer)
    {
        double limit = renderer.WorstCaseFullDelay + 4.0 / 64.0;
        for (int i = _fades.Count - 1; i >= 0; i--)
        {
            var fade = _fades[i];
            if (!GodotObject.IsInstanceValid(fade.Root)) { _fades.RemoveAt(i); continue; }
            bool settled = ApplyFade(fade, renderer);
            if (!settled && clock - fade.Start < limit) continue;
            if (fade.In && !settled) SetTransparency(fade, 0f);
            _fades.RemoveAt(i);
        }
    }

    public void ClearFades()
    {
        foreach (var fade in _fades) SetTransparency(fade, 0f);
        _fades.Clear();
    }

    private static bool ApplyFade(FullFade fade, HlodRenderer renderer)
    {
        bool settled = true;
        int last = -1;
        float value = 0f;
        for (int i = 0; i < fade.Instances.Count; i++)
        {
            int obj = fade.Objects[i];
            if (obj != last)
            {
                last = obj;
                int k = DitheredFade.Byte(renderer.FullWeight(obj));
                settled &= DitheredFade.Settled(k, fade.In);
                value = DitheredFade.Transparency(k);
            }
            if (fade.Applied[i] == value) continue;
            RenderingServer.InstanceGeometrySetTransparency(fade.Instances[i], value);
            fade.Applied[i] = value;
        }
        return settled;
    }

    private static void SetTransparency(FullFade fade, float value)
    {
        if (!GodotObject.IsInstanceValid(fade.Root)) return;
        foreach (var instance in fade.Instances) RenderingServer.InstanceGeometrySetTransparency(instance, value);
    }
}
