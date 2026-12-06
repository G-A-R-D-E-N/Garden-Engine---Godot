using System;

namespace OpenCommonwealth.Services.Ui.MainMenu;

public readonly record struct BackdropRect(float X, float Y, float Width, float Height);

public static class MainMenuBackdropMath
{
    public const float DefaultOverscale = 1.065f;

    public static BackdropRect ComputeCoverRect(
        float viewportWidth,
        float viewportHeight,
        float textureWidth,
        float textureHeight,
        float overscale = DefaultOverscale,
        float normalizedOffsetX = 0f,
        float normalizedOffsetY = 0f,
        float extraZoom = 1f)
    {
        if (!float.IsFinite(viewportWidth) || viewportWidth <= 0f ||
            !float.IsFinite(viewportHeight) || viewportHeight <= 0f)
        {
            return new BackdropRect(0f, 0f, 0f, 0f);
        }

        if (!float.IsFinite(textureWidth) || textureWidth <= 0f ||
            !float.IsFinite(textureHeight) || textureHeight <= 0f)
        {
            return new BackdropRect(0f, 0f, viewportWidth, viewportHeight);
        }

        var safeOverscale = float.IsFinite(overscale) ? MathF.Max(1f, overscale) : DefaultOverscale;
        var safeZoom = float.IsFinite(extraZoom) ? MathF.Max(1f, extraZoom) : 1f;
        var scale = MathF.Max(viewportWidth / textureWidth, viewportHeight / textureHeight) * safeOverscale * safeZoom;
        var width = textureWidth * scale;
        var height = textureHeight * scale;

        var slackX = MathF.Max(0f, (width - viewportWidth) * 0.5f);
        var slackY = MathF.Max(0f, (height - viewportHeight) * 0.5f);

        var clampedX = float.IsFinite(normalizedOffsetX) ? Math.Clamp(normalizedOffsetX, -1f, 1f) : 0f;
        var clampedY = float.IsFinite(normalizedOffsetY) ? Math.Clamp(normalizedOffsetY, -1f, 1f) : 0f;

        var x = -slackX + clampedX * slackX;
        var y = -slackY + clampedY * slackY;
        return new BackdropRect(x, y, width, height);
    }

    public static (float X, float Y) NormalizePointer(float pointerX, float pointerY, float viewportWidth, float viewportHeight)
    {
        if (!float.IsFinite(viewportWidth) || viewportWidth <= 0f ||
            !float.IsFinite(viewportHeight) || viewportHeight <= 0f ||
            !float.IsFinite(pointerX) || !float.IsFinite(pointerY))
        {
            return (0f, 0f);
        }

        var nx = Math.Clamp((pointerX / viewportWidth) * 2f - 1f, -1f, 1f);
        var ny = Math.Clamp((pointerY / viewportHeight) * 2f - 1f, -1f, 1f);
        return (nx, ny);
    }
}

public static class MainMenuMotion
{
    public static float EaseOutCubic(float t)
    {
        if (!float.IsFinite(t) || t <= 0f) return 0f;
        if (t >= 1f) return 1f;
        var inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    public static float StaggeredProgress(float elapsedSeconds, float delaySeconds, float durationSeconds)
    {
        if (!float.IsFinite(elapsedSeconds) || !float.IsFinite(delaySeconds) || !float.IsFinite(durationSeconds) || durationSeconds <= 0f)
            return 1f;
        var raw = (elapsedSeconds - delaySeconds) / durationSeconds;
        return EaseOutCubic(raw);
    }

    public static float Approach(float current, float target, float speed, float deltaSeconds)
    {
        if (!float.IsFinite(target)) return float.IsFinite(current) ? current : 0f;
        if (!float.IsFinite(current)) return target;
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0f || !float.IsFinite(speed) || speed <= 0f)
            return current;
        var weight = 1f - MathF.Exp(-speed * deltaSeconds);
        return current + (target - current) * Math.Clamp(weight, 0f, 1f);
    }
}

public enum MainMenuBackdropSource
{
    Live,
    Video,
    Static,
}

public static class MainMenuBackdropOrder
{
    public const MainMenuBackdropSource First = MainMenuBackdropSource.Live;

    public static MainMenuBackdropSource After(MainMenuBackdropSource failed) =>
        failed == MainMenuBackdropSource.Live ? MainMenuBackdropSource.Video : MainMenuBackdropSource.Static;

    public static bool FlatArtShown(bool liveShown, bool videoActive) => !liveShown && !videoActive;
}

public readonly record struct MainMenuStagePiece(string Nif, string Name, bool Required, System.Numerics.Vector3 Position, float YawDegrees = 0f);

public readonly record struct MainMenuStageLight(System.Numerics.Vector3 Position, float Red, float Green, float Blue, float Energy, float Range, bool Shadow);

public readonly record struct MainMenuStageShot(System.Numerics.Vector3 Eye, System.Numerics.Vector3 Target);

public static class MainMenuLiveStage
{
    public const string MenuFolder = "Meshes/Architecture/Unique/Menu/";
    public const string FloorTile = "Meshes/Interiors/RedRocket/RedRFlr02.nif";
    public const float FovDegrees = 42f;
    public const float LoopSeconds = 48f;
    public const float SwingDegrees = 16f;
    public const float RestDegrees = 62f;
    public const float EyeDistance = 215f;
    public const float EyeHeight = 100f;
    public const float EyeBob = 5f;
    public const float TargetHeight = 96f;
    public const float TargetSide = 62f;
    public const float AmbientRed = 0.5f;
    public const float AmbientGreen = 0.48f;
    public const float AmbientBlue = 0.5f;
    public const float AmbientEnergy = 0.14f;

    public static readonly System.Numerics.Vector3 RoomMin = new(-88f, 8f, 0f);
    public static readonly System.Numerics.Vector3 RoomMax = new(504f, 432f, 281f);
    public static readonly System.Numerics.Vector3 Subject = new(215f, 200f, 0f);

    public static readonly MainMenuStagePiece[] Pieces =
    [
        new(MenuFolder + "GarageShell.nif", "GarageShell", true, default),
        new(FloorTile, "FloorWestBack", false, new(0f, 128f, 0f)),
        new(FloorTile, "FloorMidBack", false, new(256f, 128f, 0f)),
        new(FloorTile, "FloorEastBack", false, new(512f, 128f, 0f)),
        new(FloorTile, "FloorWestFront", false, new(0f, 384f, 0f)),
        new(FloorTile, "FloorMidFront", false, new(256f, 384f, 0f)),
        new(FloorTile, "FloorEastFront", false, new(512f, 384f, 0f)),
        new(MenuFolder + "PowerArmorStatic01.nif", "PowerArmor", false, Subject),
        new("Meshes/Furniture/Workstations/WorkbenchPowerArmor/WorkbenchPowerArmor.nif", "PowerArmorStation", false, Subject),
        new(MenuFolder + "MenuGarageLight01.nif", "CeilingLight", false, new(215f, 200f, 281f)),
        new(MenuFolder + "MrHandyCorpse.nif", "MrHandy", false, new(420f, 110f, 0f), 35f),
        new(MenuFolder + "ChainHanging01.nif", "ChainNear", false, new(60f, 150f, 281f), 20f),
        new(MenuFolder + "ChainHanging03.nif", "ChainFar", false, new(380f, 330f, 281f)),
    ];

    public static readonly MainMenuStageLight[] Lights =
    [
        new(new(215f, 200f, 240f), 1f, 0.84f, 0.62f, 0.9f, 520f, true),
        new(new(430f, 200f, 120f), 0.6f, 0.72f, 0.95f, 0.3f, 420f, false),
    ];

    public static MainMenuStageShot Shot(double seconds)
    {
        var turn = double.IsFinite(seconds) ? Math.IEEERemainder(seconds, LoopSeconds) / LoopSeconds * Math.Tau : 0d;
        var angle = (RestDegrees + SwingDegrees * Math.Sin(turn)) * Math.PI / 180d;
        var (sin, cos) = ((float)Math.Sin(angle), (float)Math.Cos(angle));
        var eye = new System.Numerics.Vector3(
            Subject.X + cos * EyeDistance,
            Subject.Y + sin * EyeDistance,
            EyeHeight + EyeBob * (float)Math.Sin(turn * 2d));
        var target = new System.Numerics.Vector3(Subject.X + sin * TargetSide, Subject.Y - cos * TargetSide, TargetHeight);
        return new MainMenuStageShot(System.Numerics.Vector3.Clamp(eye, RoomMin, RoomMax), target);
    }
}
