using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public sealed record TutorialMovieScreenInfo(int Width, int Height, float Density);

public sealed record TutorialMovieEntry(
    string ObjectId,
    string MovieTag,
    bool Visible,
    TutorialMovieScreenInfo? ScreenInfo);

public readonly record struct TutorialCallResult(bool Accepted, string? RejectionReason = null);

public sealed class TutorialMovieRegistry
{
    private readonly Dictionary<string, TutorialMovieEntry> _movies = new(StringComparer.Ordinal);
    private readonly HashSet<string> _destroyed = new(StringComparer.Ordinal);

    public int Count => _movies.Count;

    public TutorialMovieEntry? Find(string objectId) =>
        !string.IsNullOrWhiteSpace(objectId) && _movies.TryGetValue(objectId, out var entry) ? entry : null;

    public TutorialCallResult RegisterMovie(string? objectId, string? movieTag)
    {
        if (string.IsNullOrWhiteSpace(objectId))
            return new TutorialCallResult(false, "RegisterMovie refused: target object identity is null or empty.");
        if (string.IsNullOrWhiteSpace(movieTag))
            return new TutorialCallResult(false, "RegisterMovie refused: movie tag is null or empty.");
        if (_destroyed.Contains(objectId))
            return new TutorialCallResult(false, $"RegisterMovie refused: target '{objectId}' was already destroyed.");
        if (_movies.ContainsKey(objectId))
            return new TutorialCallResult(false, $"RegisterMovie refused: duplicate registration for '{objectId}'.");

        _movies[objectId] = new TutorialMovieEntry(objectId, movieTag, Visible: false, ScreenInfo: null);
        return new TutorialCallResult(true);
    }

    public TutorialCallResult SetScreenInfo(string? objectId, int width, int height, float density = 1f)
    {
        if (string.IsNullOrWhiteSpace(objectId))
            return new TutorialCallResult(false, "SetScreenInfo refused: target object identity is null or empty.");
        if (width <= 0 || height <= 0 || !float.IsFinite(density) || density <= 0f)
            return new TutorialCallResult(false, "SetScreenInfo refused: screen dimensions and density must be positive.");
        if (_destroyed.Contains(objectId))
            return new TutorialCallResult(false, $"SetScreenInfo refused: target '{objectId}' was destroyed.");
        if (!_movies.TryGetValue(objectId, out var existing))
            return new TutorialCallResult(false, $"SetScreenInfo refused: target '{objectId}' is not registered.");

        _movies[objectId] = existing with
        {
            Visible = true,
            ScreenInfo = new TutorialMovieScreenInfo(width, height, density),
        };
        return new TutorialCallResult(true);
    }

    public bool DestroyMovie(string? objectId)
    {
        if (string.IsNullOrWhiteSpace(objectId))
            return false;
        _destroyed.Add(objectId);
        return _movies.Remove(objectId);
    }

    public TutorialCallResult DispatchExternalCall(string methodName, string? objectId = null, string? movieTag = null, int width = 0, int height = 0, float density = 1f) =>
        methodName switch
        {
            "RegisterMovie" => RegisterMovie(objectId, movieTag),
            "SetScreenInfo" => SetScreenInfo(objectId, width, height, density),
            _ => new TutorialCallResult(false, $"Unexpected external call: {methodName}."),
        };

    public void Clear()
    {
        _movies.Clear();
        _destroyed.Clear();
    }
}
