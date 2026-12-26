using System.Text.Json;

namespace OpenCommonwealth.Services.Offscreen;

public sealed record HeldPackage(string RefKey, string Package, double StartedHours);

public sealed record OffscreenState(int Version, List<OffscreenActor> Actors, int MarkDay, List<string> Marks, List<HeldPackage>? Held = null);

public static class OffscreenSave
{
    public const string SectionName = "offscreen-actors.json";

    public static Dictionary<string, byte[]> Sections(IEnumerable<OffscreenActor> actors, DailyMarks marks, IEnumerable<HeldPackage>? held = null)
    {
        var state = new OffscreenState(1, actors.ToList(), marks.Day, marks.All.ToList(), held?.ToList());
        var sections = new Dictionary<string, byte[]>();
        if (state.Actors.Count > 0 || state.Marks.Count > 0 || state.Held is { Count: > 0 }) sections[SectionName] = JsonSerializer.SerializeToUtf8Bytes(state);
        return sections;
    }

    public static OffscreenState Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var bytes)) return new OffscreenState(1, [], 0, []);
        OffscreenState? state;
        try { state = JsonSerializer.Deserialize<OffscreenState>(bytes); }
        catch (JsonException ex) { throw new FormatException($"{SectionName} is malformed", ex); }
        if (state is not { Version: 1, Actors: { } actors, Marks: { } marks }
            || marks.Any(mark => mark is null)
            || state.Held is { } held && held.Any(row => row is null || string.IsNullOrWhiteSpace(row.RefKey) || string.IsNullOrWhiteSpace(row.Package))
            || actors.Any(actor => actor is null || string.IsNullOrWhiteSpace(actor.RefKey) || string.IsNullOrWhiteSpace(actor.Cell)
                || actor.Route is null || actor.Step < 0))
            throw new FormatException($"{SectionName} is malformed");
        return state;
    }
}
