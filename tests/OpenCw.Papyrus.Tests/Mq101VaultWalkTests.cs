namespace OpenCw.Papyrus.Tests
{
using Xunit;

[Trait("Category", "RealDataWeekly")]
public sealed class Mq101VaultWalkRealTests
{
    [RealDataFact]
    public void Mq101WalksFromTheVaultElevatorToThePod()
    {
        var output = Environment.GetEnvironmentVariable("MQ101_VAULT_WALK_OUT");
        if (string.IsNullOrEmpty(output)) output = Path.Combine(AppContext.BaseDirectory, "mq101-vault-walk.txt");
        var lines = new List<string>();
        (string? Stall, long Lost) result = (null, 0);
        try { result = HeadlessQuestWalk.Run("MQ101", new[] { "MQ101Vault111" }, Plan, lines); }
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
            S(500, "start point: the surface walk is covered by Mq101TimelineRealTests", () => w.SetStage(500)),
            S(510, "ElevatorDescend 0CB1BE ends", after: 30),
            S(600, "player enters trigger 0CB1C8", () => w.Enter(Esm("0CB1C8"), w.Player)),
            S(620, "player enters trigger 0CB1CB", () => w.Enter(Esm("0CB1CB"), w.Player), 15),
            S(625, "Greeting01a 18A8D2", after: 60),
            S(630, "Greeting01b 0CB1CC phase 1 end"), S(632, "Greeting01b phase 7 begin"),
            S(647, "Greeting01b phase 8 end"), S(648, "Greeting01b phase 11 end"), S(649, "Greeting01b phase 14 end"),
            S(675, "player activates VaultTecSuitGiver (alias 43)", () => w.ActivateAlias(43), 30),
            S(680, "suit scene 14774B / INFO chain", after: 60),
            S(690, "INFO 18A8B3 end", after: 60),
            S(692, "player enters trigger 0D3C80", () => w.Enter(Esm("0D3C80"), w.Player)),
            S(694, "player enters trigger 0D3C81", () => w.Enter(Esm("0D3C81"), w.Player)),
            S(700, "Vault111ToPods 0CEA9A phase 9 begin", after: 60),
            S(705, "player activates ShaunName (alias 75)", () => w.ActivateAlias(75)),
            S(710, "Vault111Shaun 177732 phase 3 end"),
            S(720, "player activates PlayerPod (alias 46)", () => w.ActivateAlias(46)),
            S(715, "stage 720 fragment"),
        };
    }
}
}
