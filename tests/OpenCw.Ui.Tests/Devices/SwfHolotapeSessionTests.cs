using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy.Games;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public class SwfHolotapeSessionTests
{
    [Fact]
    public void CandidatePaths_resolve_bare_prefixed_interface_and_modded_paths()
    {
        var bare = SwfHolotapePaths.CandidatePaths("RedMenace.swf");
        Assert.Equal(@"Programs\RedMenace.swf", bare[0]);
        Assert.Contains(@"Interface\Programs\RedMenace.swf", bare);
        Assert.Contains("RedMenace.swf", bare);
        Assert.Equal(bare.Count, bare.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var prefixed = SwfHolotapePaths.CandidatePaths("Programs/RedMenace.swf\0 ");
        Assert.Equal(@"Programs\RedMenace.swf", prefixed[0]);
        Assert.Contains(@"Interface\Programs\RedMenace.swf", prefixed);

        var full = SwfHolotapePaths.CandidatePaths(@"Interface\Programs\RedMenace.swf");
        Assert.Equal(@"Interface\Programs\RedMenace.swf", full[0]);
        Assert.Contains(@"Programs\RedMenace.swf", full);

        var modded = SwfHolotapePaths.CandidatePaths(@"CustomGames/SpaceAce.swf");
        Assert.Equal(@"CustomGames\SpaceAce.swf", modded[0]);
        Assert.Contains(@"Programs\CustomGames\SpaceAce.swf", modded);
        Assert.Contains(@"Programs\SpaceAce.swf", modded);

        Assert.Empty(SwfHolotapePaths.CandidatePaths(null));
        Assert.Empty(SwfHolotapePaths.CandidatePaths("  \0\t "));
    }

    [Fact]
    public void CompanionCandidates_check_movie_directory_first_and_normalize_slashes()
    {
        var paths = SwfHolotapePaths.CompanionCandidates("xml/RedMenaceConfig.xml", @"Programs\");
        Assert.Equal(@"Programs\xml\RedMenaceConfig.xml", paths[0]);
        Assert.Contains(@"xml\RedMenaceConfig.xml", paths);
        Assert.Contains(@"Interface\Programs\xml\RedMenaceConfig.xml", paths);
        Assert.Contains("RedMenaceConfig.xml", paths);
        Assert.Equal(@"Programs\", SwfHolotapePaths.DirectoryOf("RedMenace.swf"));
        Assert.Equal(@"Interface\Programs\", SwfHolotapePaths.DirectoryOf("Interface/Programs/RedMenace.swf"));
    }

    [Fact]
    public void FlashKey_mapping_covers_menu_actions_and_common_game_keys()
    {
        Assert.Equal(SwfHolotapeInput.KeyUp, SwfHolotapeInput.FlashKeyForAction(MenuInputAction.Up));
        Assert.Equal(SwfHolotapeInput.KeyDown, SwfHolotapeInput.FlashKeyForAction(MenuInputAction.Down));
        Assert.Equal(SwfHolotapeInput.KeyLeft, SwfHolotapeInput.FlashKeyForAction(MenuInputAction.Left));
        Assert.Equal(SwfHolotapeInput.KeyRight, SwfHolotapeInput.FlashKeyForAction(MenuInputAction.Right));
        Assert.Equal(SwfHolotapeInput.KeyEnter, SwfHolotapeInput.FlashKeyForAction(MenuInputAction.Accept));
        Assert.Equal(SwfHolotapeInput.KeyEscape, SwfHolotapeInput.FlashKeyForAction(MenuInputAction.Back));

        Assert.Equal(SwfHolotapeInput.KeySpace, SwfHolotapeInput.FlashKeyForName("Space"));
        Assert.Equal(SwfHolotapeInput.KeyShift, SwfHolotapeInput.FlashKeyForName("shift"));
        Assert.Equal(SwfHolotapeInput.KeyControl, SwfHolotapeInput.FlashKeyForName("Ctrl"));
        Assert.Equal((uint)'W', SwfHolotapeInput.FlashKeyForName("w"));
        Assert.Equal((uint)'Z', SwfHolotapeInput.FlashKeyForName("z"));
        Assert.Equal((uint)'X', SwfHolotapeInput.FlashKeyForName("x"));
        Assert.Equal((uint)'E', SwfHolotapeInput.FlashKeyForName("e"));
        Assert.True(SwfHolotapeInput.IsExitKeyName("Escape"));
        Assert.False(SwfHolotapeInput.IsExitKeyName("Space"));
        Assert.Null(SwfHolotapeInput.FlashKeyForName("UnknownKey"));
    }

    [Fact]
    public void ColorTransform_and_effective_visibility_behave_as_expected()
    {
        // Text runs pack color as 0x00RRGGBB; opacity must come from entry alpha and color transform.
        var textColor = SwfHolotapeSession.ApplyColorTransform(
            0x00FFFFFFu,
            [1.0, 0.5, 0.25, 0.5, 0.0, 0.0, 0.0, 0.0],
            alphaScale: 0.5,
            hasExplicitAlpha: false);
        Assert.Equal(1.0f, textColor.R, 3);
        Assert.Equal(0.5f, textColor.G, 3);
        Assert.Equal(0.25f, textColor.B, 3);
        Assert.Equal(0.5f, textColor.A, 3);

        // Offset adds in 0..255 space and clamps to [0, 1].
        var offsetColor = SwfHolotapeSession.ApplyColorTransform(
            0xFF202020u,
            [1.0, 1.0, 1.0, 1.0, 255.0, -255.0, 128.0, 0.0],
            alphaScale: 1.0,
            hasExplicitAlpha: true);
        Assert.Equal(1.0f, offsetColor.R, 3);
        Assert.Equal(0.0f, offsetColor.G, 3);
        Assert.InRange(offsetColor.B, 0.6f, 0.66f);

        var identity = new[] { 1.0, 0.0, 0.0, 1.0, 0.0, 0.0 };
        var colour = new[] { 1.0, 1.0, 1.0, 1.0, 0.0, 0.0, 0.0, 0.0 };
        var entries = new[]
        {
            new RuntimeSnapshotEntry(RuntimeEntryKind.DisplayObject, 0, 0, 0, false, 1.0, "/stage/1/0/hidden", "hidden", identity, colour, Array.Empty<RuntimeTextRun>(), 0, 0, false),
            new RuntimeSnapshotEntry(RuntimeEntryKind.Text, 1, 0, 0, true, 1.0, "/stage/1/0/hidden/child", "child", identity, colour, Array.Empty<RuntimeTextRun>(), 0, 0, false),
            new RuntimeSnapshotEntry(RuntimeEntryKind.DisplayObject, 0, 0, 0, true, 0.5, "/stage/1/0/faded", "faded", identity, colour, Array.Empty<RuntimeTextRun>(), 0, 0, false),
            new RuntimeSnapshotEntry(RuntimeEntryKind.Shape, 2, 0, 0, true, 0.5, "/stage/1/0/faded/child", "child", identity, colour, Array.Empty<RuntimeTextRun>(), 0, 0, false),
        };

        Assert.False(SwfHolotapeSession.ComputeEffectiveVisibility(entries, 1, out _));
        Assert.True(SwfHolotapeSession.ComputeEffectiveVisibility(entries, 3, out var effectiveAlpha));
        Assert.Equal(0.25, effectiveAlpha, 4);
    }

    [Fact]
    public void Session_opens_synthetic_swf_advances_handles_input_and_disposes_cleanly()
    {
        var swfBytes = BuildMinimalSwf(widthPx: 826, heightPx: 700, frameRate: 30, frameCount: 2);
        using var session = SwfHolotapeSession.Open(swfBytes, @"Programs\TestGame.swf", bgsHost: true);

        Assert.Equal(826.0, session.StageWidth, 1);
        Assert.Equal(700.0, session.StageHeight, 1);
        Assert.Equal(30.0, session.FrameRate, 1);
        Assert.NotNull(session.CurrentSnapshot);
        Assert.Null(session.FrameError);
        Assert.NotNull(session.RootState);
        Assert.Equal(2u, session.RootState!.Total);

        var snap1 = session.Advance(1.0 / 30.0);
        Assert.NotNull(snap1);
        Assert.True(session.TimeMs > 0.0);

        session.SendKeyDown(SwfHolotapeInput.KeySpace);
        session.SendChar(' ');
        session.SendKeyUp(SwfHolotapeInput.KeySpace);
        session.SendMouseMove(120.0, 240.0);
        session.SendMouseDown(120.0, 240.0, 0);
        session.SendMouseUp(120.0, 240.0, 0);
        session.SendWheel(120.0, 240.0, 1);
        Assert.True(session.SendAction(MenuInputAction.Right));

        var snap2 = session.Advance(1.0 / 30.0);
        Assert.NotNull(snap2);
        Assert.Empty(session.DrainSounds());

        session.Dispose();
        Assert.True(session.IsDisposed);
        Assert.Null(session.Advance(1.0 / 30.0));
        Assert.Null(session.RootState);
        Assert.Null(session.FrameError);
        session.Dispose();
    }

    [Fact]
    public void Bgs_sound_host_calls_register_play_pause_and_stop_sounds()
    {
        var swfBytes = BuildMinimalSwf(widthPx: 826, heightPx: 700, frameRate: 30, frameCount: 1);
        using var session = SwfHolotapeSession.Open(swfBytes, @"Programs\TestGame.swf", bgsHost: true);

        var handleText = session.HandleHostCall("bgs.registerSound", ["UIMinorBeep"]);
        Assert.True(int.TryParse(handleText, out var handle) && handle > 0);
        Assert.Equal("true", session.HandleHostCall("bgs.playSound", ["UIStart"]));
        Assert.Equal("true", session.HandleHostCall("bgs.playRegisteredSound", [handleText!]));
        Assert.Equal("true", session.HandleHostCall("bgs.pauseRegisteredSound", [handleText!]));
        Assert.Equal("true", session.HandleHostCall("bgs.stopRegisteredSound", [handleText!]));
        Assert.Null(session.HandleHostCall("bgs.unknownMethod", []));

        var drained = session.DrainHostSounds();
        Assert.Equal(4, drained.Count);
        Assert.Equal((SwfHostSoundAction.Play, 0, "UIStart"), (drained[0].Action, drained[0].Handle, drained[0].EditorId));
        Assert.Equal((SwfHostSoundAction.Play, handle, "UIMinorBeep"), (drained[1].Action, drained[1].Handle, drained[1].EditorId));
        Assert.Equal((SwfHostSoundAction.Pause, handle, "UIMinorBeep"), (drained[2].Action, drained[2].Handle, drained[2].EditorId));
        Assert.Equal((SwfHostSoundAction.Stop, handle, "UIMinorBeep"), (drained[3].Action, drained[3].Handle, drained[3].EditorId));
        Assert.Empty(session.DrainHostSounds());
    }

    [Fact]
    public void Session_rejects_empty_swf_bytes()
    {
        Assert.Throws<ArgumentException>(() => SwfHolotapeSession.Open(ReadOnlySpan<byte>.Empty));
    }

    private static byte[] BuildMinimalSwf(int widthPx, int heightPx, byte frameRate, ushort frameCount)
    {
        var rectBytes = EncodeRectTwips(0, widthPx * 20, 0, heightPx * 20);
        using var body = new MemoryStream();
        body.Write(rectBytes);
        body.WriteByte(0); // frameRate fractional part
        body.WriteByte(frameRate); // frameRate integer part
        body.Write(BitConverter.GetBytes(frameCount));
        for (var i = 0; i < frameCount; i++)
        {
            body.Write(BitConverter.GetBytes((ushort)(1 << 6))); // ShowFrame
        }
        body.Write(BitConverter.GetBytes((ushort)0)); // End

        var payload = body.ToArray();
        var fileLength = (uint)(8 + payload.Length);
        using var ms = new MemoryStream((int)fileLength);
        ms.WriteByte((byte)'F');
        ms.WriteByte((byte)'W');
        ms.WriteByte((byte)'S');
        ms.WriteByte(10); // version 10 (AVM2 capable)
        ms.Write(BitConverter.GetBytes(fileLength));
        ms.Write(payload);
        return ms.ToArray();
    }

    private static byte[] EncodeRectTwips(int xMin, int xMax, int yMin, int yMax)
    {
        var values = new[] { xMin, xMax, yMin, yMax };
        var nBits = 1;
        foreach (var v in values)
        {
            var required = 1;
            var mag = v < 0 ? -v - 1 : v;
            while (mag > 0)
            {
                required++;
                mag >>= 1;
            }
            if (required > nBits)
                nBits = required;
        }

        var totalBits = 5 + nBits * 4;
        var bytes = new byte[(totalBits + 7) / 8];
        var bitPos = 0;

        void WriteBits(uint value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                var bit = (value >> i) & 1u;
                bytes[bitPos >> 3] |= (byte)(bit << (7 - (bitPos & 7)));
                bitPos++;
            }
        }

        WriteBits((uint)nBits, 5);
        foreach (var v in values)
            WriteBits((uint)v, nBits);
        return bytes;
    }
}
