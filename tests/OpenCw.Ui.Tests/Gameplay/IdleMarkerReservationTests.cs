using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class IdleMarkerReservationTests
{
    private const string MarkerKey = "000001:Fallout4.esm";
    private const string ActorA = "0000A1:Fallout4.esm";
    private const string ActorB = "0000B2:Fallout4.esm";

    private static IdleMarkerRecordInfo MarkerInfo(int slots = 1, float? timer = 5f, IdleMarkerFlags flags = IdleMarkerFlags.RunInSequence, string key = MarkerKey) =>
        new(key, key, ["00000A:Fallout4.esm", "00000B:Fallout4.esm"], timer, flags, slots, ["00000K:Fallout4.esm"]);

    private static FurnitureRecordInfo ChairInfo(string key = "000002:Fallout4.esm") =>
        new(key, 0, false, false, FurnitureUse.Sit,
            [new FurnitureMarkerSlotInfo(0, FurnitureUse.Sit, null, true), new FurnitureMarkerSlotInfo(1, FurnitureUse.Sit, null, true)],
            ["00000K:Fallout4.esm"]);

    private static IdleMarkerRecord TypedMarker(byte flags = 0x01, float timer = 5f, int animations = 2) =>
        new(new FormKey("Fallout4.esm", 0x1), null, null, flags, (byte?)animations, timer,
            [new FormKey("Fallout4.esm", 0xA), new FormKey("Fallout4.esm", 0xB)], []);

    [Fact]
    public void IdleMarker_info_reads_from_typed_record()
    {
        var info = IdleMarkerRecordInfo.From(TypedMarker());
        Assert.NotNull(info);
        Assert.Equal("000001:Fallout4.esm", info!.MarkerKey);
        Assert.Equal(["00000A:Fallout4.esm", "00000B:Fallout4.esm"], info.IdleKeys);
        Assert.Equal(5f, info.IdleTimer);
        Assert.True(info.RunInSequence);
        Assert.False(info.DoOnce);
        Assert.Equal(2, info.SlotCount);
    }

    [Fact]
    public void IdleMarker_info_reads_idlm_via_fake_reader_without_schedule()
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(MarkerKey, "IDLM");
        record.Links["INAM"] = ["00000A:Fallout4.esm", "00000B:Fallout4.esm"];
        record.Links["KWDA"] = ["00000K:Fallout4.esm"];
        var info = IdleMarkerRecordInfo.From(reader, MarkerKey);
        Assert.NotNull(info);
        Assert.Equal(["00000A:Fallout4.esm", "00000B:Fallout4.esm"], info!.IdleKeys);
        Assert.Equal(["00000K:Fallout4.esm"], info.Keywords);
        Assert.Null(info.IdleTimer);
        Assert.False(info.RunInSequence);
        Assert.Equal(2, info.SlotCount);
        Assert.True(new FurnitureReservationTable().ReserveIdleMarker(info, MarkerKey, ActorA, nowTicks: 0, expiresAtTicks: 1));
    }

    [Fact]
    public void IdleMarker_info_reads_idlm_timer_and_slots()
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(MarkerKey, "IDLM");
        record.Links["INAM"] = ["00000A:Fallout4.esm"];
        record.Scalars["IDLM\\IdleTimer"] = "7.5";
        record.Scalars["IDLM\\AnimationCount"] = "3";
        record.Scalars["IDLM\\Flags"] = "5";
        var info = IdleMarkerRecordInfo.From(reader, MarkerKey);
        Assert.NotNull(info);
        Assert.Equal(7.5f, info!.IdleTimer);
        Assert.Equal(3, info.SlotCount);
        Assert.True(info.RunInSequence);
        Assert.True(info.DoOnce);
        Assert.Null(IdleMarkerRecordInfo.From(reader, "000099:Fallout4.esm"));
        Assert.Null(IdleMarkerRecordInfo.From(reader, ""));
    }

    [Fact]
    public void IdleMarker_info_prefers_typed_reader_info()
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(MarkerKey, "IDLM");
        record.IdleMarker = MarkerInfo(slots: 4, timer: 9f);
        var info = IdleMarkerRecordInfo.From(reader, MarkerKey);
        Assert.NotNull(info);
        Assert.Equal(4, info!.SlotCount);
        Assert.Equal(9f, info.IdleTimer);
    }

    [Fact]
    public void Reservation_blocks_double_booking_of_marker_and_chair()
    {
        var table = new FurnitureReservationTable();
        Assert.True(table.ReserveIdleMarker(MarkerInfo(), MarkerKey, ActorA));
        Assert.False(table.ReserveIdleMarker(MarkerInfo(), MarkerKey, ActorB));
        Assert.Equal(ActorA, table.OccupantOf(MarkerKey, 0));
        Assert.True(table.Reserve(MarkerKey, 0, ActorA));
        var chair = new FurnitureReservationTable();
        Assert.True(chair.ReserveFurnitureSlot(ChairInfo(), "000002:Fallout4.esm", 0, ActorA));
        Assert.False(chair.ReserveFurnitureSlot(ChairInfo(), "000002:Fallout4.esm", 0, ActorB));
        Assert.True(chair.ReserveFurnitureSlot(ChairInfo(), "000002:Fallout4.esm", 1, ActorB));
        Assert.False(chair.ReserveFurnitureSlot(ChairInfo(), "000002:Fallout4.esm", 5, ActorB));
    }

    [Fact]
    public void Reservation_release_and_expiry_free_the_slot()
    {
        var table = new FurnitureReservationTable();
        Assert.True(table.Reserve(MarkerKey, 0, ActorA, nowTicks: 10, expiresAtTicks: 20));
        Assert.False(table.Reserve(MarkerKey, 0, ActorB, nowTicks: 15));
        Assert.False(table.Release(MarkerKey, 0, ActorB));
        Assert.Equal(ActorA, table.ReservationOf(MarkerKey, 0, nowTicks: 19)?.ActorKey);
        Assert.Null(table.OccupantOf(MarkerKey, 0, nowTicks: 20));
        Assert.True(table.Reserve(MarkerKey, 0, ActorB, nowTicks: 20, expiresAtTicks: 25));
        Assert.Equal(1, table.Expire(nowTicks: 25));
        Assert.Equal(0, table.Count);
        Assert.True(table.Reserve(MarkerKey, 0, ActorA));
        Assert.True(table.Release(MarkerKey, 0, ActorA));
        Assert.True(table.IsFree(MarkerKey, 0));
        Assert.True(table.Reserve(MarkerKey, 0, ActorA));
        Assert.Equal(1, table.ReleaseActor(ActorA));
    }

    [Fact]
    public void Nearest_unreserved_skips_taken_and_keyword_mismatch()
    {
        var table = new FurnitureReservationTable();
        var near = new MarkerCandidate(MarkerKey, MarkerKey, 0, 1.0, ["00000K:Fallout4.esm"], IdleMarker: MarkerInfo());
        var mid = new MarkerCandidate("000003:Fallout4.esm", "000003:Fallout4.esm", 0, 4.0, ["00000K:Fallout4.esm"], IdleMarker: MarkerInfo(key: "000003:Fallout4.esm"));
        var far = new MarkerCandidate("000004:Fallout4.esm", "000004:Fallout4.esm", 0, 9.0, [], IdleMarker: MarkerInfo(key: "000004:Fallout4.esm"));
        Assert.True(table.Reserve(MarkerKey, 0, ActorB));
        Assert.Equal("000003:Fallout4.esm", table.NearestFree([near, mid, far], ActorA, requiredKeyword: "00000k:FALLoUT4.ESM")?.MarkerKey);
        var reserved = table.ReserveNearest([near, mid, far], ActorA, requiredKeyword: "00000K:Fallout4.esm");
        Assert.Equal("000003:Fallout4.esm", reserved?.MarkerKey);
        Assert.False(table.Reserve("000003:Fallout4.esm", 0, ActorB));
        Assert.Equal("000004:Fallout4.esm", table.NearestFree([near, mid, far], ActorA, extraFilter: candidate => candidate.DistanceSquared > 5)?.MarkerKey);
        Assert.Null(table.NearestFree([], ActorA));
        Assert.Null(table.NearestFree([near], ""));
    }

    [Fact]
    public void Reservation_is_case_insensitive_and_ignores_invalid_input()
    {
        var table = new FurnitureReservationTable();
        Assert.True(table.Reserve("000001:Fallout4.esm", 0, ActorA));
        Assert.False(table.Reserve("000001:FALLoUT4.ESM", 0, ActorB));
        Assert.Equal(ActorA, table.OccupantOf("000001:FALLoUT4.ESM", 0));
        Assert.False(table.Reserve("", 0, ActorA));
        Assert.False(table.Reserve(MarkerKey, -1, ActorA));
        Assert.False(table.Reserve(MarkerKey, 0, ""));
        Assert.False(table.IsFree("", 0));
        Assert.Null(table.OccupantOf("", 0));
    }
}
