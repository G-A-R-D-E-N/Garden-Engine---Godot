namespace OpenCw.Papyrus.Tests
{
using Xunit;

[Trait("Category", "RealDataWeekly")]
public sealed class Mq101TimelineRealTests
{
    [RealDataFact]
    public void Mq101PlaysFromANewGameUntilTheFirstStageThatNeverComes()
    {
        var output = Environment.GetEnvironmentVariable("MQ101_TIMELINE_OUT");
        if (string.IsNullOrEmpty(output)) output = Path.Combine(AppContext.BaseDirectory, "mq101-timeline.txt");
        var lines = new List<string>();
        (string? Stall, long Lost) result = (null, 0);
        try { result = HeadlessQuestWalk.Run("MQ101", new[] { "MQ101TVStation", "MQ101PrewarSanctuaryHills" }, Plan, lines); }
        finally { File.WriteAllLines(output, lines); }

        Assert.True(result.Stall is null, result.Stall);
        Assert.Equal(0L, result.Lost);
    }

    private static string Esm(string id) => id + ":Fallout4.esm";

    private static IReadOnlyList<TimelineStep> Plan(QuestWalkActions w)
    {
        TimelineStep S(int stage, string setter, Func<string>? inject = null, double after = 5) => new(w.Quest, stage, setter, inject, after);
        return new[]
        {
            S(10, "MirrorScene 0A7D3C phase 2 end"), S(12, "MirrorScene 0A7D3C phase 3 end"), S(15, "MirrorScene 0A7D3C phase 7 end"),
            S(30, "player enters trigger 0AA765", () => w.Enter(Esm("0AA765"), w.Player)),
            S(70, "CodsworthScene01 0AA766 phase 2 end"), S(65, "ShaunCries 0AA772 phase 1 end"), S(75, "ShaunCries 0AA772 phase 3 end"),
            S(85, "ShaunCries 0AA772 phase end"), S(80, "stage 85 fragment"), S(90, "stage 80 fragment"),
            S(93, "Doorbell 0ABF9B phase 2 end"), S(95, "Doorbell 0ABF9B phase 4 begin"),
            S(97, "player activates PlayerHouseDoor (alias 10)", () => w.ActivateAlias(10)),
            S(100, "PlayerHouseDoor (alias 10) opens", () => w.OpenAlias(10)),
            S(110, "rep forcegreet INFO 0ABF8F begin (forcegreet stand-in)", () => w.SpeakInfo(Esm("0ABF8F")), 30),
            S(120, "VaultTecRep 0ABFA2 phase 10 end"),
            S(200, "INFO 0D4C95 / 0ABFC8 end (player reply stand-in)", () => w.SpeakInfo(Esm("0D4C95")), 60),
            S(210, "AfterSign 0BACFE phase 6 end"), S(220, "GotoShaun 0BDAD9 phase 2 end"),
            S(230, "player activates ShaunActivateTrigger (alias 59)", () => w.ActivateAlias(59)),
            S(240, "SpouseMobile 0BDAE5 phase 3 end"),
            S(250, "player activates CribMobile (alias 18)", () => w.ActivateAlias(18)),
            S(252, "SpouseTakesBaby 0BDAE6 phase 1 end"), S(260, "SpouseTakesBaby 0BDAE6 phase 5 end"),
            S(270, "player enters trigger 0E7BF5", () => w.Enter(Esm("0E7BF5"), w.Player)),
            S(300, "player enters trigger 0BDB74", () => w.Enter(Esm("0BDB74"), w.Player)),
            S(305, "MQ101TVStation stage 150 fragment"), S(310, "MQ101TVStation stage 200 fragment"),
            S(400, "AfterNukeTV 0BAD0C line INFO 0BAD09 begin"),
            S(405, "PlayerHouseDoorOpenAgain (alias 25) opens", () => w.OpenAlias(25)),
            S(410, "player enters trigger 0BE251", () => w.Enter(Esm("0BE251"), w.Player)),
            S(425, "player enters trigger 197B96", () => w.Enter(Esm("197B96"), w.Player)),
            S(435, "MQ101PrewarSanctuaryHills fragment"),
            S(440, "player enters trigger 0C5083", () => w.Enter(Esm("0C5083"), w.Player)),
            S(450, "player enters trigger 0C5089", () => w.Enter(Esm("0C5089"), w.Player)),
            S(455, "VaultTecRepSoldierScene 0C5084 phase 8 begin"), S(460, "stage 450/455 fragment"),
            S(465, "player activates the gate guard: GREE INFO 0CB1A1 begin (greeting stand-in)", () => w.SpeakInfo(Esm("0CB1A1"))),
            S(470, "stage 465 fragment"),
            S(475, "spouse (alias 2) enters trigger 197B99", () => w.Enter(Esm("197B99"), w.AliasOwner(2))),
            S(480, "stage 470 fragment chain"),
            S(490, "MQ101QuestScript.OnDistanceLessThan: player near the elevator center (walk stand-in)", w.WalkToWaitedPlace),
            S(495, "MQ101QuestScript.OnDistanceLessThan: player on the elevator"),
            S(496, "CheckElevator: OnDistanceLessThan for the 7 actors (they walk there by alias packages, which do not move actors headless)"),
            S(500, "CheckElevator"),
            S(505, "WaveAboutToHit animation event (no headless emitter)"), S(510, "stage fragment chain"),
            S(515, "WavePeopleReact animation event (no headless emitter)"), S(530, "FadetoBlack animation event (no headless emitter)"),
        };
    }
}
}
