using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCommonwealth.Services.Terrain;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class WorldspaceLandRepair
{
    private const string Op = "land_repair";
    private const int Samples = TerrainLodConstants.PatchVerts * TerrainLodConstants.PatchVerts;

    private sealed class Reply
    {
        [JsonPropertyName("cells")]
        public required int Cells { get; init; }

        [JsonPropertyName("replaced")]
        public int Replaced { get; init; }

        [JsonPropertyName("converged")]
        public bool Converged { get; init; }

        [JsonPropertyName("coords")]
        public required int[] Coords { get; init; }

        [JsonPropertyName("heights")]
        public required float[] Heights { get; init; }
    }

    public static void Apply(IGardenBakerWorldClient client, WorldHeightfield world, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(world);
        if (world.CellCount == 0) return;
        var say = log ?? Console.Error.WriteLine;
        try
        {
            var reply = Request(client, world);
            var staged = new float[reply.Coords.Length / 2][];
            for (int c = 0; c < staged.Length; c++)
                staged[c] = reply.Heights.AsSpan(c * Samples, Samples).ToArray();
            for (int c = 0; c < staged.Length; c++)
                world.SetOwnedCell(reply.Coords[c * 2], reply.Coords[c * 2 + 1], staged[c]);
            if (reply.Cells > 0)
                say($"  LAND: {reply.Cells} cells end in height steps cut off at the LAND limit; refilled {reply.Replaced} samples " +
                    $"from their neighbours{(reply.Converged ? "" : " (stopped before it settled)")}.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or ArgumentException or NotSupportedException or OutOfMemoryException)
        {
            DebugLog.Exception("WorldspaceLandRepair", ex);
            world.RepairSkipped = $"native land repair failed ({ex.GetType().Name}: {ex.Message})";
            say($"  LAND: {world.RepairSkipped}; height steps cut off at the LAND limit are left as read.");
        }
    }

    private static Reply Request(IGardenBakerWorldClient client, WorldHeightfield world)
    {
        var coords = new int[world.CellCount * 2];
        var heights = new float[world.CellCount * Samples];
        int n = 0;
        foreach (var (x, y) in world.CellCoords)
        {
            world.TryGetCell(x, y, out var cell);
            coords[n * 2] = x;
            coords[n * 2 + 1] = y;
            cell.CopyTo(heights, n * Samples);
            n++;
        }
        var response = client.BakeWorldspace(JsonSerializer.Serialize(new { op = Op, coords, heights, default_height = world.DefaultHeight }));
        if (!response.Ok) throw new InvalidOperationException(response.Error);
        var reply = JsonSerializer.Deserialize<Reply>(response.RawJson)
            ?? throw new InvalidOperationException("the native land repair returned no result");
        if (reply.Coords is null || reply.Coords.Length % 2 != 0)
            throw new InvalidOperationException("the native land repair returned no whole list of cells");
        if (reply.Heights is null || reply.Heights.Length < reply.Coords.Length / 2 * Samples)
            throw new InvalidOperationException("the native land repair returned fewer heights than cells");
        for (int c = 0; c < reply.Coords.Length; c += 2)
            if (!world.TryGetCell(reply.Coords[c], reply.Coords[c + 1], out _))
                throw new InvalidOperationException($"the native land repair returned cell {reply.Coords[c]}, {reply.Coords[c + 1]}, which was not sent to it");
        return reply;
    }
}
