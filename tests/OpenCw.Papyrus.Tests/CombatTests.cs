namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using CompanionDistance = OpenCommonwealth.Services.Interaction.CompanionDistance;
using CompanionEntry = OpenCommonwealth.Services.Interaction.CompanionEntry;
using CompanionStance = OpenCommonwealth.Services.Interaction.CompanionStance;
using CompanionState = OpenCommonwealth.Services.Interaction.CompanionState;
using PlayerTeammates = OpenCommonwealth.Services.Interaction.PlayerTeammates;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Tests;
using Xunit;

public sealed class ActorCombatAdoptionPortTests : HostFixture
{
    private const string BaseNpc = "000D00:Combat.esp";
    private const string RefA = "000D01:Combat.esp";
    private const string RefB = "000D02:Combat.esp";
    private const string RefC = "000D03:Combat.esp";
    private const string Missing = "000D09:Combat.esp";
    private const string Player = "000014:Fallout4.esm";
    private const string Raiders = "000E01:Combat.esp";
    private const string NoState = " reached no live actor state";
    private const string HealthValue = "0000A1:Combat.esp";

    private const string Fights =
        "Scriptname Fights extends Actor\n" +
        "Bool Property Flag Auto\n" +
        "Int Property Reaction Auto\n" +
        "Function Slay(Actor who)\n  Kill(who)\nEndFunction\n" +
        "Function SlayDefault()\n  Kill()\nEndFunction\n" +
        "Function Revive()\n  Resurrect()\nEndFunction\n" +
        "Function GetIC()\n  Flag = IsInCombat()\nEndFunction\n" +
        "Function Calm()\n  StopCombat()\nEndFunction\n" +
        "Function CalmAll()\n  StopCombatAlarm()\nEndFunction\n" +
        "Function GetU()\n  Flag = IsUnconscious()\nEndFunction\n" +
        "Function GetSleep(bool on)\n  Flag = SetUnconscious(on)\nEndFunction\n" +
        "Function GetSleepDefault()\n  Flag = SetUnconscious()\nEndFunction\n" +
        "Function GetReaction(Actor other)\n  Reaction = GetFactionReaction(other)\nEndFunction\n" +
        "Function GetReactionNone()\n  Reaction = GetFactionReaction(None)\nEndFunction\n" +
        "Function GetHostile(Actor other)\n  Flag = IsHostileToActor(other)\nEndFunction\n" +
        "Function GetHostileNone()\n  Flag = IsHostileToActor(None)\nEndFunction\n" +
        "Function SlayAlias()\n  Kill(Probe.Alias())\nEndFunction\n" +
        "Function GetReactionAlias()\n  Reaction = GetFactionReaction(Probe.Alias())\nEndFunction\n" +
        "Function GetHostileAlias()\n  Flag = IsHostileToActor(Probe.Alias())\nEndFunction\n" +
        "Function SeeTarget()\n  Probe.Seen(GetCombatTarget())\nEndFunction\n" +
        "Function SeeKiller()\n  Probe.Seen(GetKiller())\nEndFunction\n" +
        "Function SeeHealth()\n  Probe.Seen(Game.GetHealthAV())\nEndFunction\n" +
        "Function SeeLuck()\n  Probe.Seen(Game.GetLuckAV())\nEndFunction\n";

    private const string Banner =
        "Scriptname Banner extends Faction\n" +
        "Bool Property Flag Auto\n" +
        "Function Mark(bool on)\n  SetPlayerEnemy(on)\nEndFunction\n" +
        "Function MarkDefault()\n  SetPlayerEnemy()\nEndFunction\n" +
        "Function GetPE()\n  Flag = IsPlayerEnemy()\nEndFunction\n";

    private sealed class Side : IActorRelations, IPlayerEnemyFactions, IActorValueFormLookup
    {
        public Side()
        {
            foreach (var key in new[] { RefA, RefB, RefC }) States[key] = ActorSpawnRules.StateFor(5, null, 100f, ActorProtection.None);
            var brain = Brains[RefB] = new NpcCombatBrain(CombatTunables.Default);
            brain.Step(0.1f, new CombatSense(RefA, true, true, true, 10f, 1f), null);
            Aggro[RefC] = RefA;
            Table[(RefA, RefB)] = 1;
            Table[(RefA, RefC)] = 3;
        }

        public Dictionary<string, ActorState> States { get; } = new();
        public Dictionary<string, NpcCombatBrain> Brains { get; } = new();
        public Dictionary<string, string> Aggro { get; } = new();
        public List<string> Revived { get; } = new();
        public Dictionary<(string, string), int> Table { get; } = new();
        public HashSet<string> Enemies { get; } = new();
        public int Calls { get; private set; }

        public ActorCombatAccess Access() => new(Find, key => Brains.GetValueOrDefault(key), key => Aggro.GetValueOrDefault(key),
            key => Aggro.Remove(key), () => States.Keys.ToArray(), Revive,
            key => key == Player ? "player" : key, key => key == "player" ? Player : key, "player", (actor, target) => Aggro[actor] = target);

        private ActorState? Find(string key)
        {
            Calls++;
            return States.GetValueOrDefault(key);
        }

        private void Revive(string key)
        {
            Revived.Add(key);
            States[key].RestoreAlive();
        }

        public int? ReactionOf(string actorKey, string otherKey)
        {
            Calls++;
            return Table.TryGetValue((actorKey, otherKey), out var reaction) ? reaction : null;
        }

        public bool IsEnemy(string factionKey)
        {
            Calls++;
            return Enemies.Contains(factionKey);
        }

        public void FlagEnemy(string factionKey, bool enemy)
        {
            Calls++;
            if (enemy) Enemies.Add(factionKey);
            else Enemies.Remove(factionKey);
        }

        public string? FormKeyOf(string editorId)
        {
            Calls++;
            return editorId == "Health" ? HealthValue : null;
        }

        public string Digest() =>
            string.Join(";", States.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
                pair.Key[..6] + (pair.Value.IsDead ? " dead" : " alive") + " killer=" + pair.Value.Killer + (pair.Value.Unconscious ? " out" : "")
                + (Brains.GetValueOrDefault(pair.Key)?.Engaged == true ? " engaged" : "") + " aggro=" + Aggro.GetValueOrDefault(pair.Key)))
            + " revived=" + string.Join(",", Revived) + " enemies=" + string.Join(",", Enemies.OrderBy(key => key, StringComparer.Ordinal));
    }

    private sealed record World(RadicleScriptHost Host, Side Ran, Side Idle, int Adopted, List<string> Seen);

    private static double? NoBase(string reference, string value, out string source)
    {
        source = "";
        return null;
    }

    private World Build(bool adopt, bool bareService = false)
    {
        var gate = TestHosts.Gate((ActorCombatControlNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function Kill(Actor akKiller = None) native",
                "Function Resurrect() native",
                "bool Function IsInCombat() native",
                "Actor Function GetCombatTarget() native",
                "Function StopCombat() native",
                "Function StopCombatAlarm() native",
                "Actor Function GetKiller() native",
                "bool Function IsUnconscious() native",
                "bool Function SetUnconscious(bool abUnconscious = true) native",
                "int Function GetFactionReaction(Actor akOther) native",
                "bool Function IsHostileToActor(Actor akActor) native"),
            TestHosts.Stub("Faction", "Form",
                "bool Function IsPlayerEnemy() native",
                "Function SetPlayerEnemy(bool abIsEnemy = true) native"),
            TestHosts.Stub("ActorValue", "Form"),
            TestHosts.Stub("Game", null, "ActorValue Function GetHealthAV() native global", "ActorValue Function GetLuckAV() native global"),
            TestHosts.Stub("Probe", null, "Actor Function Alias() global native", "Function Seen(Form akForm) global native"),
            new ScriptSpec("Fights", Fights),
            new ScriptSpec("Banner", Banner)));
        host.RegisterNative(new NativeId("Probe", "Alias"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 1)) { ScriptType = "Actor" }));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference form ? form.Identity + "|" + form.Owner?.Key + "|" + form.ScriptType : "none");
            return PapyrusValue.None;
        });

        var legacy = new Side();
        var service = new Side();
        IActorStateService actors = bareService
            ? new ActorStateService()
            : new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
                new LiveActorHosts(Combat: new LiveActorCombat(service.Access(), service, service, service)));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());

        Assert.Equal(9, new ActorCombatControlNativeAdapters(host, gate, legacy.Access()).Bind().Bound);
        Assert.Equal(4, new ActorRelationNativeAdapters(host, gate, legacy, legacy).Bind().Bound);
        Assert.Equal(2, new GameCombatValueNativeAdapters(host, gate, legacy).Bind().Bound);
        var adopted = adopt ? ActorFactsServiceAdoption.Enable(host, services) : 0;
        return adopt ? new World(host, service, legacy, adopted, seen) : new World(host, legacy, service, adopted, seen);
    }

    private static ScriptInstance On(World world, string reference)
    {
        var instance = world.Host.Attach("Fights", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, reference));
        Assert.True(world.Host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    private static PapyrusValue Handle(string key) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "Actor" });

    private static string Step(World world, ScriptInstance instance, string function, params PapyrusValue[] arguments)
    {
        var result = world.Host.RunEvent(instance, function, arguments);
        if (!result.Completed) return function + " failed: " + world.Host.LastNativeFailure;
        if (!function.StartsWith("Get", StringComparison.Ordinal)) return function + " ok";
        var read = world.Host.TryReadScalarProperty(instance, function.StartsWith("GetReaction", StringComparison.Ordinal) ? "Reaction" : "Flag", out var value);
        return function + (read ? " ok " + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : " ok unread");
    }

    private void Same(Func<World, IEnumerable<string>> steps, Action<string[], World> expect)
    {
        var generated = Build(true);
        var legacy = Build(false);
        var idleBefore = generated.Idle.Digest();
        var ran = steps(generated).ToArray();
        Assert.Equal(15, generated.Adopted);
        Assert.Equal(steps(legacy).ToArray(), ran);
        Assert.Equal(legacy.Ran.Digest(), generated.Ran.Digest());
        Assert.True(generated.Ran.Calls > 0);
        Assert.Equal(legacy.Ran.Calls, generated.Ran.Calls);
        Assert.Equal(0, generated.Idle.Calls);
        Assert.Equal(0, legacy.Idle.Calls);
        Assert.Equal(idleBefore, generated.Idle.Digest());
        expect(ran, generated);
    }

    [Fact]
    public void KillAndResurrectGoThroughTheActorStateServiceWithTheLegacyOutcome()
    {
        Same(world =>
        {
            var a = On(world, RefA);
            var c = On(world, RefC);
            var steps = new List<string> { Step(world, a, "Slay", Handle(RefB)) };
            steps.Add("killer " + world.Ran.States[RefA].Killer + " dead " + world.Ran.States[RefA].IsDead);
            steps.Add(Step(world, a, "Revive"));
            steps.Add("dead " + world.Ran.States[RefA].IsDead + " revived " + string.Join(",", world.Ran.Revived));
            steps.Add(Step(world, a, "Revive"));
            steps.Add(Step(world, a, "SlayDefault"));
            steps.Add("killer " + world.Ran.States[RefA].Killer + " dead " + world.Ran.States[RefA].IsDead);
            steps.Add(Step(world, c, "Slay", PapyrusValue.None));
            steps.Add("killer " + world.Ran.States[RefC].Killer + " dead " + world.Ran.States[RefC].IsDead);
            steps.Add(Step(world, c, "Revive"));
            steps.Add(Step(world, c, "Slay", Handle(Player)));
            steps.Add("killer " + world.Ran.States[RefC].Killer + " dead " + world.Ran.States[RefC].IsDead);
            return steps;
        }, (steps, world) =>
        {
            Assert.Equal(new[]
            {
                "Slay ok", "killer " + RefB + " dead True", "Revive ok", "dead False revived " + RefA, "Revive ok", "SlayDefault ok", "killer  dead True",
                "Slay ok", "killer  dead True", "Revive ok", "Slay ok", "killer player dead True",
            }, steps);
            Assert.Equal(new[] { RefA, RefC }, world.Ran.Revived.ToArray());
            Assert.False(world.Idle.States[RefA].IsDead);
            Assert.False(world.Idle.States[RefC].IsDead);
        });
    }

    private RadicleScriptHost Generated(Side side, string native, string declaration, string body)
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(),
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference", declaration),
            new ScriptSpec("Quiet", "Scriptname Quiet extends Actor\nBool Property Done Auto\n" + body)));
        var actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
            new LiveActorHosts(Combat: new LiveActorCombat(side.Access(), side, side, side)));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());
        var id = new NativeId("Actor", native);
        Assert.Contains(id, ActorCombatServiceNativeAdapters.Adopted);
        Assert.True(host.TryRegisterGeneratedNative(id, services, NativeTargetKind.EngineObject));
        return host;
    }

    private sealed class Followed(PlayerTeammates teammates, CompanionEntry? companion) : ITeammateNativeHost
    {
        public void SetTeammate(string actor, bool on) => teammates.Set(actor, on);
        public bool IsTeammate(string actor) => teammates.IsTeammate(actor);
        public void GiveXp(string actor, bool on) { }
        public IReadOnlyList<string> Followers() => teammates.Followers(companion);
    }

    [Theory]
    [InlineData(false, null, false, 0, -1)]
    [InlineData(true, null, false, 2, 1)]
    [InlineData(false, "000B00:Base.esp", false, 1, 0)]
    [InlineData(true, "000B00:Base.esp", false, 2, 1)]
    [InlineData(true, "000B00:Base.esp", true, 1, -1)]
    public void GetPlayerFollowersListsTeammatesAndTheCompanionInKeyOrder(bool scripted, string? companion, bool waiting, int count, int index)
    {
        var teammates = new PlayerTeammates();
        if (scripted)
        {
            teammates.Set("000B00:Base.esp", true);
            teammates.Set("000A00:Base.esp", true);
        }
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(),
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Game", null, "Actor[] Function GetPlayerFollowers() native global"),
            new ScriptSpec("Caller", "Scriptname Caller\nInt Property Count Auto\nInt Property Index Auto\n" +
                "Function Read(Actor mate)\n  Actor[] followers = Game.GetPlayerFollowers()\n" +
                "  Count = followers.Length\n  Index = followers.Find(mate)\nEndFunction\n")));
        var actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
            new LiveActorHosts(Runtime: new LiveActorRuntime(new ActorRuntimeOverlay(), Teammates: new Followed(teammates, companion is null ? null : new CompanionEntry(companion, "000001:Base.esp",
                waiting ? CompanionState.Wait : CompanionState.Follow, CompanionDistance.Medium, CompanionStance.Defensive)))));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());
        var id = new NativeId("Game", "GetPlayerFollowers");
        Assert.Contains(id, ActorCombatServiceNativeAdapters.Adopted);
        Assert.True(host.TryRegisterGeneratedNative(id, services, NativeTargetKind.Static));
        Assert.Equal(1, ActorFactsServiceAdoption.Enable(host, services));
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var mate = PapyrusValue.FromObject(new EngineObjectReference(
            PapyrusOwnerId.ForPlacedReference(BaseNpc, "000B00:Base.esp")) { ScriptType = "Actor" });

        Assert.True(host.RunEvent(instance, "Read", [mate]).Completed, host.LastNativeFailure);

        Assert.True(host.TryReadScalarProperty(instance, "Count", out var length));
        Assert.True(host.TryReadScalarProperty(instance, "Index", out var found));
        Assert.Equal((count, index), (Convert.ToInt32(length), Convert.ToInt32(found)));
    }

    private static void RunOn(RadicleScriptHost host, string reference, string function, params PapyrusValue[] arguments)
    {
        var instance = host.Attach("Quiet", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, reference));
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.RunEvent(instance, function, arguments).Completed, host.LastNativeFailure);
        Assert.True(host.TryReadScalarProperty(instance, "Done", out var done) && Equals(done, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CombatKillsAgreeWithLifeQueriesAndTheActorState(bool lifeWired)
    {
        var side = new Side();
        var state = new ActorStateService();
        var runtimeOverlay = new ActorRuntimeOverlay();
        Assert.True(state.SetState(RefA, new ActorStateService.State()));
        Func<string, LiveActorLife?>? life = lifeWired
            ? (key => side.States.TryGetValue(key, out var s) ? new LiveActorLife(s.IsDead, false) : null)
            : null;
        IActorStateService actors = new LiveActorValueService(state, new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
            new LiveActorHosts(life, Combat: new LiveActorCombat(side.Access(), side, side, side), Runtime: new LiveActorRuntime(runtimeOverlay)));

        runtimeOverlay.SetDoingFavor(RefA, true);
        Assert.True(actors.TryKillActor(RefA, RefB));
        Assert.False(runtimeOverlay.IsDoingFavor(RefA));
        Assert.True(side.States[RefA].IsDead);
        Assert.True(state.IsActorDead(RefA));
        Assert.True(actors.IsActorDead(RefA));
        Assert.False(actors.IsActorAlive(RefA));

        runtimeOverlay.SetDoingFavor(RefA, true);
        Assert.True(actors.TryResurrectActor(RefA));
        Assert.False(runtimeOverlay.IsDoingFavor(RefA));
        Assert.False(state.IsActorDead(RefA));
        Assert.False(actors.IsActorDead(RefA));
        Assert.True(actors.IsActorAlive(RefA));
    }

    [Fact]
    public void AnAcceptedKillRequestDoesNotMirrorDeathTheLifeSourceDoesNotReport()
    {
        var side = new Side();
        var state = new ActorStateService();
        var runtimeOverlay = new ActorRuntimeOverlay();
        Assert.True(state.SetState(RefA, new ActorStateService.State()));
        IActorStateService actors = new LiveActorValueService(state, new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
            new LiveActorHosts(_ => new LiveActorLife(false, false), Combat: new LiveActorCombat(side.Access(), side, side, side), Runtime: new LiveActorRuntime(runtimeOverlay)));

        runtimeOverlay.SetDoingFavor(RefA, true);
        Assert.True(actors.TryKillActor(RefA, RefB));
        Assert.True(runtimeOverlay.IsDoingFavor(RefA));
        Assert.False(state.IsActorDead(RefA));
        Assert.True(actors.IsActorAlive(RefA));
    }

    [Fact]
    public void AnAcceptedKillMirrorsDeathWhenTheLifeSourceHasNotSeenTheActorYet()
    {
        var side = new Side();
        var state = new ActorStateService();
        Assert.True(state.SetState(RefA, new ActorStateService.State()));
        IActorStateService actors = new LiveActorValueService(state, new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
            new LiveActorHosts(_ => null, Combat: new LiveActorCombat(side.Access(), side, side, side)));

        Assert.True(actors.TryKillActor(RefA, RefB));
        Assert.True(state.IsActorDead(RefA));
        Assert.True(actors.TryResurrectActor(RefA));
        Assert.False(state.IsActorDead(RefA));
    }

    [Fact]
    public void KillSilentKillsWithTheKillerRecordedAndTheScriptRunsOn()
    {
        var side = new Side();
        var host = Generated(side, "KillSilent", "Function KillSilent(Actor akKiller = None) native",
            "Function Go(Actor who)\n  KillSilent(who)\n  Done = true\nEndFunction\n" +
            "Function GoNone()\n  KillSilent()\n  Done = true\nEndFunction\n");

        RunOn(host, RefA, "Go", Handle(RefB));
        RunOn(host, RefC, "GoNone");

        Assert.True(side.States[RefA].IsDead);
        Assert.Equal(RefB, side.States[RefA].Killer);
        Assert.True(side.States[RefC].IsDead);
        Assert.Null(side.States[RefC].Killer);
    }

    [Fact]
    public void StartCombatHoldsTheTargetForALiveActorAndTheScriptRunsOn()
    {
        var side = new Side();
        side.States[RefB].Kill(null);
        var host = Generated(side, "StartCombat", "Function StartCombat(Actor akTarget, bool abPreferredTarget = false) native",
            "Function Go(Actor who)\n  StartCombat(who)\n  Done = true\nEndFunction\n");

        RunOn(host, RefA, "Go", Handle(Player));
        RunOn(host, RefB, "Go", Handle(RefA));

        Assert.Equal("player", side.Aggro[RefA]);
        Assert.False(side.Aggro.ContainsKey(RefB));
        var missing = Generated(new Side(), "StartCombat", "Function StartCombat(Actor akTarget, bool abPreferredTarget = false) native",
            "Function Go(Actor who)\n  StartCombat(who)\n  Done = true\nEndFunction\n");
        var instance = missing.Attach("Quiet", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, Missing));
        Assert.True(missing.Initialize(instance).Completed, instance.Failure);
        Assert.False(missing.RunEvent(instance, "Go", Handle(Player)).Completed);
        Assert.Contains("StartCombat" + NoState, missing.LastNativeFailure);
    }

    [Fact]
    public void StartCombatIgnoresThePlayerAsActorADeadOrMissingTargetItselfAndNoTarget()
    {
        var side = new Side();
        side.States[RefB].Kill(null);
        var untouched = new Dictionary<string, string>(side.Aggro);
        var host = Generated(side, "StartCombat", "Function StartCombat(Actor akTarget, bool abPreferredTarget = false) native",
            "Function Go(Actor who)\n  StartCombat(who)\n  Done = true\nEndFunction\n" +
            "Function GoNone()\n  StartCombat(None)\n  Done = true\nEndFunction\n");

        RunOn(host, Player, "Go", Handle(RefA));
        RunOn(host, RefA, "Go", Handle(RefB));
        RunOn(host, RefA, "Go", Handle(Missing));
        RunOn(host, RefA, "Go", Handle(RefA));
        RunOn(host, RefA, "GoNone");

        Assert.Equal(untouched, side.Aggro);

        RunOn(host, RefA, "Go", Handle(RefC));

        Assert.Equal(RefC, side.Aggro[RefA]);
    }

    [Fact]
    public void AnEngagedBrainChasesAnUnseenTargetAndAttacksOnceItSeesIt()
    {
        var brain = new NpcCombatBrain(CombatTunables.Default);

        brain.Engage(RefB);

        Assert.True(brain.Engaged);
        Assert.Equal(RefB, brain.Target);
        Assert.Equal(CombatPhase.Pursue, brain.Step(0.1f, new CombatSense(RefB, true, false, true, 10f, 1f), null).Phase);
        Assert.Equal(CombatPhase.Attack, brain.Step(0.1f, new CombatSense(RefB, true, true, true, 1f, 1f), null).Phase);
    }

    [Fact]
    public void CombatReadsAndStopsGoThroughTheActorStateServiceWithTheLegacyOutcome()
    {
        Same(world =>
        {
            var a = On(world, RefA);
            var b = On(world, RefB);
            var c = On(world, RefC);
            return new[]
            {
                Step(world, a, "GetIC"), Step(world, b, "GetIC"), Step(world, c, "GetIC"),
                Step(world, c, "Calm"), Step(world, c, "GetIC"),
                Step(world, a, "CalmAll"), Step(world, b, "GetIC"),
            };
        }, (steps, world) =>
        {
            Assert.Equal(new[] { "GetIC ok False", "GetIC ok True", "GetIC ok True", "Calm ok", "GetIC ok False", "CalmAll ok", "GetIC ok False" }, steps);
            Assert.Empty(world.Ran.Aggro);
            Assert.False(world.Ran.Brains[RefB].Engaged);
            Assert.True(world.Idle.Brains[RefB].Engaged);
            Assert.Equal(RefA, world.Idle.Aggro[RefC]);
        });
    }

    [Fact]
    public void UnconsciousGoesThroughTheActorStateServiceAndReportsWhetherItChanged()
    {
        Same(world =>
        {
            var a = On(world, RefA);
            return new[]
            {
                Step(world, a, "GetU"), Step(world, a, "GetSleep", PapyrusValue.FromBool(true)), Step(world, a, "GetSleep", PapyrusValue.FromBool(true)),
                Step(world, a, "GetU"), Step(world, a, "GetSleepDefault"), Step(world, a, "GetSleep", PapyrusValue.FromBool(false)),
                Step(world, a, "GetU"), Step(world, a, "GetSleepDefault"), Step(world, a, "GetU"),
            };
        }, (steps, world) =>
        {
            Assert.Equal(new[]
            {
                "GetU ok False", "GetSleep ok True", "GetSleep ok False", "GetU ok True", "GetSleepDefault ok False", "GetSleep ok True",
                "GetU ok False", "GetSleepDefault ok True", "GetU ok True",
            }, steps);
            Assert.True(world.Ran.States[RefA].Unconscious);
            Assert.False(world.Idle.States[RefA].Unconscious);
        });
    }

    [Fact]
    public void ReactionAndHostilityGoThroughTheActorStateServiceWithTheLegacyAnswers()
    {
        Same(world =>
        {
            var a = On(world, RefA);
            var b = On(world, RefB);
            return new[]
            {
                Step(world, a, "GetReaction", Handle(RefB)), Step(world, a, "GetHostile", Handle(RefB)),
                Step(world, a, "GetReaction", Handle(RefC)), Step(world, a, "GetHostile", Handle(RefC)),
                Step(world, a, "GetHostileNone"), Step(world, a, "GetReactionNone"),
                Step(world, b, "GetReaction", Handle(RefA)), Step(world, b, "GetHostile", Handle(RefA)), Step(world, b, "GetHostileNone"),
            };
        }, (steps, _) => Assert.Equal(new[]
        {
            "GetReaction ok 1", "GetHostile ok True", "GetReaction ok 3", "GetHostile ok False", "GetHostileNone ok False",
            "GetReactionNone failed: Actor.GetFactionReaction takes one actor",
            "GetReaction failed: Actor.GetFactionReaction reached no live actor",
            "GetHostile failed: Actor.IsHostileToActor reached no live actor",
            "GetHostileNone ok False",
        }, steps));
    }

    [Fact]
    public void PlayerEnemyFactionFlagsGoThroughTheActorStateService()
    {
        Same(world =>
        {
            var banner = world.Host.Attach("Banner", owner: PapyrusOwnerId.ForForm(Raiders));
            Assert.True(world.Host.Initialize(banner).Completed, banner.Failure);
            return new[]
            {
                Step(world, banner, "GetPE"), Step(world, banner, "Mark", PapyrusValue.FromBool(true)), Step(world, banner, "GetPE"),
                Step(world, banner, "Mark", PapyrusValue.FromBool(false)), Step(world, banner, "GetPE"),
                Step(world, banner, "MarkDefault"), Step(world, banner, "GetPE"),
            };
        }, (steps, world) =>
        {
            Assert.Equal(new[] { "GetPE ok False", "Mark ok", "GetPE ok True", "Mark ok", "GetPE ok False", "MarkDefault ok", "GetPE ok True" }, steps);
            Assert.Equal(new[] { Raiders }, world.Ran.Enemies.ToArray());
            Assert.Empty(world.Idle.Enemies);
        });
    }

    [Fact]
    public void AnActorWithNoLiveStateIsRefusedWithTheLegacyText()
    {
        Same(world =>
        {
            var gone = On(world, Missing);
            return new[]
            {
                Step(world, gone, "Slay", Handle(RefA)), Step(world, gone, "SlayDefault"), Step(world, gone, "Revive"), Step(world, gone, "GetIC"),
                Step(world, gone, "Calm"), Step(world, gone, "CalmAll"), Step(world, gone, "GetU"),
                Step(world, gone, "GetSleep", PapyrusValue.FromBool(true)), Step(world, gone, "GetSleepDefault"),
            };
        }, (steps, _) => Assert.Equal(new[]
        {
            "Slay failed: Actor.Kill" + NoState, "SlayDefault failed: Actor.Kill" + NoState, "Revive failed: Actor.Resurrect" + NoState,
            "GetIC failed: Actor.IsInCombat" + NoState, "Calm failed: Actor.StopCombat" + NoState, "CalmAll failed: Actor.StopCombatAlarm" + NoState,
            "GetU failed: Actor.IsUnconscious" + NoState, "GetSleep failed: Actor.SetUnconscious" + NoState,
            "GetSleepDefault failed: Actor.SetUnconscious" + NoState,
        }, steps));
    }

    [Fact]
    public void CombatTargetKillerAndActorValueFormsComeBackTypedLikeTheLegacyBodies()
    {
        Same(world =>
        {
            var a = On(world, RefA);
            var c = On(world, RefC);
            var gone = On(world, Missing);
            var steps = new List<string>
            {
                Step(world, a, "SeeTarget"), Step(world, c, "SeeTarget"), Step(world, a, "SeeKiller"),
                Step(world, a, "Slay", Handle(Player)), Step(world, a, "SeeKiller"),
                Step(world, c, "Slay", Handle(RefB)), Step(world, c, "SeeKiller"),
                Step(world, a, "SeeHealth"), Step(world, a, "SeeLuck"),
                Step(world, gone, "SeeTarget"), Step(world, gone, "SeeKiller"),
            };
            steps.AddRange(world.Seen);
            return steps;
        }, (steps, _) => Assert.Equal(new[]
        {
            "SeeTarget ok", "SeeTarget ok", "SeeKiller ok", "Slay ok", "SeeKiller ok", "Slay ok", "SeeKiller ok", "SeeHealth ok",
            "SeeLuck failed: no AVIF record named Luck is loaded",
            "SeeTarget failed: Actor.GetCombatTarget" + NoState, "SeeKiller failed: Actor.GetKiller" + NoState,
            "none", RefA + "||Actor", "none", Player + "||Actor", RefB + "||Actor", HealthValue + "||ActorValue",
        }, steps));
    }

    [Fact]
    public void AnActorValueFormIsRefusedWhenTheLiveCombatStateCarriesNoRecordLookup()
    {
        var service = new Side();
        IActorStateService actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
            new LiveActorHosts(Combat: new LiveActorCombat(service.Access(), service, service)));

        var refusal = Assert.Throws<UnimplementedNativeException>(() => ActorCombatServiceNativeAdapters.GetHealthAV(actors));

        Assert.Contains("IActorStateService.ActorValueFormKey", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(0, service.Calls);
    }

    [Fact]
    public void AQuestAliasReceiverOrArgumentStaysOnTheLegacyBodyOnceAdopted()
    {
        string[] Play(World world)
        {
            var alias = world.Host.Attach("Fights", owner: PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 1));
            Assert.True(world.Host.Initialize(alias).Completed, alias.Failure);
            var a = On(world, RefA);
            return new[]
            {
                Step(world, alias, "SlayDefault"), Step(world, alias, "Revive"), Step(world, alias, "GetIC"), Step(world, alias, "Calm"),
                Step(world, alias, "CalmAll"), Step(world, alias, "GetU"), Step(world, alias, "GetSleepDefault"),
                Step(world, alias, "GetReaction", Handle(RefB)), Step(world, alias, "GetHostile", Handle(RefB)),
                Step(world, a, "SlayAlias"), Step(world, a, "GetReactionAlias"), Step(world, a, "GetHostileAlias"),
            };
        }

        var generated = Build(true);
        var legacy = Build(false);
        var steps = Play(generated);

        Assert.Equal(Play(legacy), steps);
        Assert.All(steps, step => Assert.Contains(" failed: ", step, StringComparison.Ordinal));
        Assert.Equal(0, generated.Ran.Calls);
        Assert.Equal(0, generated.Idle.Calls);
        Assert.Equal(0, legacy.Idle.Calls);
        Assert.False(generated.Ran.States[RefA].IsDead);
        Assert.False(generated.Idle.States[RefA].IsDead);
    }

    [Fact]
    public void AServiceWithoutTheLiveCombatStateRefusesInsteadOfAnsweringOnceAdopted()
    {
        var world = Build(true, bareService: true);
        var a = On(world, RefA);
        var banner = world.Host.Attach("Banner", owner: PapyrusOwnerId.ForForm(Raiders));
        Assert.True(world.Host.Initialize(banner).Completed, banner.Failure);
        var steps = new[]
        {
            Step(world, a, "SlayDefault"), Step(world, a, "Revive"), Step(world, a, "GetIC"), Step(world, a, "Calm"), Step(world, a, "CalmAll"),
            Step(world, a, "GetU"), Step(world, a, "GetSleepDefault"), Step(world, a, "GetReaction", Handle(RefB)), Step(world, a, "GetHostile", Handle(RefB)),
            Step(world, banner, "MarkDefault"), Step(world, banner, "GetPE"),
        };

        Assert.Equal(15, world.Adopted);
        Assert.All(steps, step => Assert.Contains(" failed: ", step, StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.TryKillActor", StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.IsPlayerEnemyFaction", StringComparison.Ordinal));
        Assert.Equal(0, world.Ran.Calls);
        Assert.Equal(0, world.Idle.Calls);
        Assert.False(world.Idle.States[RefA].IsDead);
    }

    private const string Settlers = "000E02:Combat.esp";

    private const string Member =
        "Scriptname Member extends Actor\n" +
        "Bool Property Flag Auto\n" +
        "Int Property Rank Auto\n" +
        "Function GetRank(Faction which)\n  Rank = GetFactionRank(which)\nEndFunction\n" +
        "Function GetIn(Faction which)\n  Flag = IsInFaction(which)\nEndFunction\n" +
        "Function Join(Faction which, int rank)\n  SetFactionRank(which, rank)\nEndFunction\n" +
        "Function Leave(Faction which)\n  RemoveFromFaction(which)\nEndFunction\n" +
        "Function Crime(Faction which)\n  SetCrimeFaction(which)\nEndFunction\n" +
        "Function SeeCrime()\n  Probe.Seen(GetCrimeFaction())\nEndFunction\n";

    private sealed class Ledger : IActorFactions, ILiveFactionOwner
    {
        public Dictionary<(string Actor, string Faction), int> Ranks { get; } = new() { [(RefA, Raiders)] = 2, [(Player, Raiders)] = 4 };
        public Dictionary<string, string?> Crime { get; } = new() { [RefA] = Raiders, [RefB] = null };
        public int Calls { get; private set; }

        public int? Rank(string actor, string faction)
        {
            Calls++;
            if (actor == Missing) return null;
            return Ranks.TryGetValue((actor, faction), out var rank) ? rank : -1;
        }

        public void SetRank(string actor, string faction, int rank)
        {
            Calls++;
            Ranks[(actor, faction)] = rank;
        }

        public void Leave(string actor, string faction)
        {
            Calls++;
            Ranks.Remove((actor, faction));
        }

        public bool WriteRank(string actor, string faction, int rank)
        {
            if (rank < 0) Leave(actor, faction);
            else SetRank(actor, faction, rank);
            return true;
        }

        public bool TryCrimeFaction(string actor, out string? faction)
        {
            Calls++;
            return Crime.TryGetValue(actor, out faction);
        }

        public bool SetCrimeFaction(string actor, string? faction)
        {
            Calls++;
            Crime[actor] = faction;
            return true;
        }

        public int CrimeGold(string faction, bool violent) => 0;

        public bool ModifyCrimeGold(string faction, int delta, bool violent) => false;

        public string Digest() =>
            string.Join(";", Ranks.OrderBy(pair => pair.Key.ToString(), StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value))
            + " crime=" + string.Join(";", Crime.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));
    }

    private sealed record FactionWorld(RadicleScriptHost Host, Ledger Ran, Ledger Idle, int Adopted, List<string> Seen);

    private FactionWorld BuildFactions(bool adopt)
    {
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "ENGINE_POLICY"), (CrimeFactionNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Faction", "Form"),
            TestHosts.Stub("Actor", "ObjectReference",
                "int Function GetFactionRank(Faction akFaction) native",
                "bool Function IsInFaction(Faction akFaction) native",
                "Function SetFactionRank(Faction akFaction, int aiRank) native",
                "Function RemoveFromFaction(Faction akFaction) native",
                "Faction Function GetCrimeFaction() native",
                "Function SetCrimeFaction(Faction akFaction) native"),
            TestHosts.Stub("Probe", null, "Function Seen(Form akForm) global native"),
            new ScriptSpec("Member", Member)));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference form ? form.Identity + "|" + form.Owner?.Key + "|" + form.ScriptType : "none");
            return PapyrusValue.None;
        });

        var legacy = new Ledger();
        var service = new Ledger();
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), new ActorStateService(),
            new ActorPresentationService(), new FactionService(live: service), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());

        Assert.Equal(4, new FactionNativeAdapters(host, gate, key => key == Player, faction => legacy.Rank(Player, faction) ?? -1,
            (faction, rank) => legacy.WriteRank(Player, faction, rank), faction => legacy.WriteRank(Player, faction, -1), legacy).Bind().Bound);
        Assert.Equal(2, new CrimeFactionNativeAdapters(host, gate, legacy.TryCrimeFaction, (actor, faction) => legacy.SetCrimeFaction(actor, faction)).Bind().Bound);
        var adopted = adopt ? ActorFactsServiceAdoption.Enable(host, services) : 0;
        return adopt ? new FactionWorld(host, service, legacy, adopted, seen) : new FactionWorld(host, legacy, service, adopted, seen);
    }

    private static PapyrusValue FactionForm(string key) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "Faction" });

    private static string FactionStep(FactionWorld world, ScriptInstance instance, string function, params PapyrusValue[] arguments)
    {
        var result = world.Host.RunEvent(instance, function, arguments);
        if (!result.Completed) return function + " failed: " + world.Host.LastNativeFailure;
        if (!function.StartsWith("Get", StringComparison.Ordinal)) return function + " ok";
        var read = world.Host.TryReadScalarProperty(instance, function == "GetRank" ? "Rank" : "Flag", out var value);
        return function + (read ? " ok " + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : " ok unread");
    }

    private static ScriptInstance MemberOn(FactionWorld world, string reference)
    {
        var instance = world.Host.Attach("Member", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, reference));
        Assert.True(world.Host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    private string[] SameFactions(Func<FactionWorld, IEnumerable<string>> steps, bool generatedRuns = true)
    {
        var generated = BuildFactions(true);
        var legacy = BuildFactions(false);
        var idleBefore = generated.Idle.Digest();
        var ran = steps(generated).ToArray();
        Assert.Equal(6, generated.Adopted);
        Assert.Equal(steps(legacy).ToArray(), ran);
        if (generatedRuns)
        {
            Assert.Equal(legacy.Ran.Digest(), generated.Ran.Digest());
            Assert.True(generated.Ran.Calls > 0);
            Assert.Equal(legacy.Ran.Calls, generated.Ran.Calls);
            Assert.Equal(0, generated.Idle.Calls);
            Assert.Equal(idleBefore, generated.Idle.Digest());
        }
        else
        {
            Assert.Equal(legacy.Ran.Digest(), generated.Idle.Digest());
            Assert.Equal(legacy.Ran.Calls, generated.Idle.Calls);
            Assert.Equal(0, generated.Ran.Calls);
        }
        Assert.Equal(0, legacy.Idle.Calls);
        return ran;
    }

    [Fact]
    public void FactionRanksGoThroughTheFactionServiceWithTheLegacyOutcome()
    {
        var steps = SameFactions(world =>
        {
            var a = MemberOn(world, RefA);
            var player = MemberOn(world, Player);
            var gone = MemberOn(world, Missing);
            return new[]
            {
                FactionStep(world, a, "GetRank", FactionForm(Raiders)), FactionStep(world, a, "GetIn", FactionForm(Raiders)),
                FactionStep(world, a, "GetRank", FactionForm(Settlers)), FactionStep(world, a, "GetIn", FactionForm(Settlers)),
                FactionStep(world, a, "Join", FactionForm(Settlers), PapyrusValue.FromInt(0)), FactionStep(world, a, "GetIn", FactionForm(Settlers)),
                FactionStep(world, a, "Leave", FactionForm(Raiders)), FactionStep(world, a, "GetRank", FactionForm(Raiders)),
                FactionStep(world, player, "GetRank", FactionForm(Raiders)), FactionStep(world, player, "Join", FactionForm(Settlers), PapyrusValue.FromInt(3)),
                FactionStep(world, player, "GetRank", FactionForm(Settlers)), FactionStep(world, player, "Leave", FactionForm(Raiders)),
                FactionStep(world, player, "GetIn", FactionForm(Raiders)),
                FactionStep(world, gone, "GetRank", FactionForm(Raiders)), FactionStep(world, gone, "GetIn", FactionForm(Raiders)),
            };
        });

        Assert.Equal(new[]
        {
            "GetRank ok 2", "GetIn ok True", "GetRank ok -1", "GetIn ok False", "Join ok", "GetIn ok True", "Leave ok", "GetRank ok -1",
            "GetRank ok 4", "Join ok", "GetRank ok 3", "Leave ok", "GetIn ok False",
            "GetRank failed: the base factions of " + Missing + " are unreadable", "GetIn failed: the base factions of " + Missing + " are unreadable",
        }, steps);
    }

    [Fact]
    public void CrimeFactionGoesThroughTheFactionServiceAndComesBackLikeTheLegacyBody()
    {
        var steps = SameFactions(world =>
        {
            var a = MemberOn(world, RefA);
            var b = MemberOn(world, RefB);
            var gone = MemberOn(world, Missing);
            var ran = new List<string>
            {
                FactionStep(world, a, "SeeCrime"), FactionStep(world, b, "SeeCrime"), FactionStep(world, gone, "SeeCrime"),
                FactionStep(world, b, "Crime", FactionForm(Settlers)), FactionStep(world, b, "SeeCrime"),
                FactionStep(world, a, "Crime", PapyrusValue.None), FactionStep(world, a, "SeeCrime"),
            };
            ran.Add("crime " + world.Ran.Crime[RefA] + "|" + world.Ran.Crime[RefB]);
            ran.AddRange(world.Seen);
            return ran;
        });

        Assert.Equal(new[] { "SeeCrime ok", "SeeCrime ok", "SeeCrime failed: Garden cannot read the receiver's crime faction", "Crime ok", "SeeCrime ok", "Crime ok", "SeeCrime ok" },
            steps.Take(7).ToArray());
        Assert.Equal("crime |" + Settlers, steps[7]);
        Assert.Equal(4, steps.Length - 8);
        Assert.StartsWith(Raiders + "|", steps[8], StringComparison.Ordinal);
        Assert.Equal("none", steps[9]);
        Assert.StartsWith(Settlers + "|", steps[10], StringComparison.Ordinal);
        Assert.Equal("none", steps[11]);
    }

    [Fact]
    public void AFactionCallTheLegacyBodyRefusesStaysOnTheLegacyBodyOnceAdopted()
    {
        var steps = SameFactions(world =>
        {
            var a = MemberOn(world, RefA);
            var alias = world.Host.Attach("Member", owner: PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 1));
            Assert.True(world.Host.Initialize(alias).Completed, alias.Failure);
            return new[]
            {
                FactionStep(world, a, "Join", FactionForm(Settlers), PapyrusValue.FromInt(-1)), FactionStep(world, a, "GetRank", PapyrusValue.None),
                FactionStep(world, a, "GetIn", PapyrusValue.None), FactionStep(world, a, "Leave", PapyrusValue.None),
                FactionStep(world, a, "GetRank", FactionForm("notaformkey")),
                FactionStep(world, alias, "GetRank", FactionForm(Raiders)), FactionStep(world, alias, "SeeCrime"), FactionStep(world, alias, "Crime", FactionForm(Raiders)),
            };
        }, generatedRuns: false);

        Assert.Equal("Join failed: the faction rank is not a non-negative integer", steps[0]);
        Assert.Equal("GetRank failed: the faction is none or not a form", steps[1]);
        Assert.Equal("GetRank failed: the faction identity is not a form key", steps[4]);
        Assert.All(steps, step => Assert.Contains(" failed: ", step, StringComparison.Ordinal));
    }

    private const string PerkA = "000F01:Combat.esp";
    private const string PerkB = "000F02:Combat.esp";

    private const string Companion =
        "Scriptname Companion extends Actor\n" +
        "Bool Property Flag Auto\n" +
        "Int Property Xp Auto\n" +
        "Function Gain(Perk which)\n  AddPerk(which)\nEndFunction\n" +
        "Function GainSilent(Perk which, bool notify)\n  AddPerk(which, notify)\nEndFunction\n" +
        "Function Drop(Perk which)\n  RemovePerk(which)\nEndFunction\n" +
        "Function GetPerk(Perk which)\n  Flag = HasPerk(which)\nEndFunction\n" +
        "Function JoinDefault()\n  SetPlayerTeammate()\nEndFunction\n" +
        "Function JoinFull(bool on, bool favor, bool giveXp)\n  SetPlayerTeammate(on, favor, giveXp)\nEndFunction\n" +
        "Function GetMate()\n  Flag = IsPlayerTeammate()\nEndFunction\n" +
        "Function AwardDefault(int amount)\n  Game.RewardPlayerXP(amount)\nEndFunction\n" +
        "Function AwardDirect(int amount, bool direct)\n  Game.RewardPlayerXP(amount, direct)\nEndFunction\n" +
        "Function GetLevelXp(int level)\n  Xp = Game.GetXPForLevel(level)\nEndFunction\n";

    private sealed class Progression : IPerkNativeHost, ITeammateNativeHost, IXpNativeHost
    {
        public HashSet<string> Perks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Mates { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, bool> XpShares { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(long Amount, bool Direct)> Rewards { get; } = new();
        public int Calls { get; private set; }

        public bool IsPlayer(string actor)
        {
            Calls++;
            return string.Equals(actor, Player, StringComparison.OrdinalIgnoreCase);
        }

        public bool Has(string perk)
        {
            Calls++;
            return Perks.Contains(perk);
        }

        public bool Add(string perk)
        {
            Calls++;
            return Perks.Add(perk);
        }

        public bool Remove(string perk)
        {
            Calls++;
            return Perks.Remove(perk);
        }

        public void SetTeammate(string actor, bool on)
        {
            Calls++;
            if (on) Mates.Add(actor);
            else Mates.Remove(actor);
        }

        public bool IsTeammate(string actor)
        {
            Calls++;
            return Mates.Contains(actor);
        }

        public void GiveXp(string actor, bool on)
        {
            Calls++;
            XpShares[actor] = on;
        }

        public void Reward(long amount, bool direct)
        {
            Calls++;
            Rewards.Add((amount, direct));
        }

        public long TotalForLevel(int level)
        {
            Calls++;
            return level >= 100 ? (long)int.MaxValue + 500L : level * 100L;
        }

        public string Digest() =>
            "perks=" + string.Join(",", Perks.OrderBy(key => key, StringComparer.Ordinal))
            + " mates=" + string.Join(",", Mates.OrderBy(key => key, StringComparer.Ordinal))
            + " share=" + string.Join(",", XpShares.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value))
            + " rewards=" + string.Join(",", Rewards.Select(item => item.Amount + ":" + item.Direct));
    }

    private sealed record ProgressionWorld(RadicleScriptHost Host, Progression Ran, Progression Idle, int Adopted);

    private ProgressionWorld BuildProgression(bool adopt, bool bareService = false)
    {
        var gate = TestHosts.Gate(
            (PerkNativeAdapters.SystemKey, "APPROXIMATED"),
            (TeammateNativeAdapters.SystemKey, "APPROXIMATED"),
            (XpNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Perk", "Form"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function AddPerk(Perk akPerk, bool abNotify = true) native",
                "Function RemovePerk(Perk akPerk) native",
                "bool Function HasPerk(Perk akPerk) native",
                "Function SetPlayerTeammate(bool abTeammate = true, bool abCanDoFavor = true, bool abGivePlayerXP = false) native",
                "bool Function IsPlayerTeammate() native"),
            TestHosts.Stub("Game", null,
                "Function RewardPlayerXP(int auiXPAmount, bool abDirect = false) native global",
                "int Function GetXPForLevel(int auiLevel) native global"),
            new ScriptSpec("Companion", Companion)));

        var legacy = new Progression();
        var service = new Progression();
        IActorStateService actors = bareService
            ? new ActorStateService()
            : new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
                new LiveActorHosts(Runtime: new LiveActorRuntime(new ActorRuntimeOverlay(), null, null, service, service, service)));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());

        Assert.Equal(3, new PerkNativeAdapters(host, gate, legacy).Bind().Bound);
        Assert.Equal(2, new TeammateNativeAdapters(host, gate, legacy).Bind().Bound);
        Assert.Equal(2, new XpNativeAdapters(host, gate, legacy).Bind().Bound);
        var adopted = adopt ? ActorFactsServiceAdoption.Enable(host, services) : 0;
        return adopt ? new ProgressionWorld(host, service, legacy, adopted) : new ProgressionWorld(host, legacy, service, adopted);
    }

    private static PapyrusValue PerkForm(string key) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "Perk" });

    private static PapyrusValue PerkOwnerForm(string key) => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(key)) { ScriptType = "Perk" });

    private static ScriptInstance CompanionOn(ProgressionWorld world, string reference)
    {
        var instance = world.Host.Attach("Companion", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, reference));
        Assert.True(world.Host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    private static string ProgressionStep(ProgressionWorld world, ScriptInstance instance, string function, params PapyrusValue[] arguments)
    {
        var result = world.Host.RunEvent(instance, function, arguments);
        if (!result.Completed) return function + " failed: " + world.Host.LastNativeFailure;
        if (!function.StartsWith("Get", StringComparison.Ordinal)) return function + " ok";
        var read = world.Host.TryReadScalarProperty(instance, function == "GetLevelXp" ? "Xp" : "Flag", out var value);
        return function + (read ? " ok " + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : " ok unread");
    }

    private string[] SameProgression(Func<ProgressionWorld, IEnumerable<string>> steps, bool generatedRuns = true)
    {
        var generated = BuildProgression(true);
        var legacy = BuildProgression(false);
        var idleBefore = generated.Idle.Digest();
        var ran = steps(generated).ToArray();
        Assert.Equal(7, generated.Adopted);
        Assert.Equal(steps(legacy).ToArray(), ran);
        if (generatedRuns)
        {
            Assert.Equal(legacy.Ran.Digest(), generated.Ran.Digest());
            Assert.True(generated.Ran.Calls > 0);
            Assert.Equal(legacy.Ran.Calls, generated.Ran.Calls);
            Assert.Equal(0, generated.Idle.Calls);
            Assert.Equal(idleBefore, generated.Idle.Digest());
        }
        else
        {
            Assert.Equal(legacy.Ran.Digest(), generated.Idle.Digest());
            Assert.Equal(legacy.Ran.Calls, generated.Idle.Calls);
            Assert.Equal(0, generated.Ran.Calls);
        }
        Assert.Equal(0, legacy.Idle.Calls);
        return ran;
    }

    [Fact]
    public void PerksGoThroughTheActorStateServiceWithTheLegacyOutcome()
    {
        var steps = SameProgression(world =>
        {
            var player = CompanionOn(world, Player);
            var a = CompanionOn(world, RefA);
            return new[]
            {
                ProgressionStep(world, player, "GetPerk", PerkForm(PerkA)),
                ProgressionStep(world, player, "Gain", PerkForm(PerkA)),
                ProgressionStep(world, player, "GetPerk", PerkForm(PerkA)),
                ProgressionStep(world, player, "GainSilent", PerkOwnerForm(PerkB), PapyrusValue.FromBool(false)),
                ProgressionStep(world, player, "GetPerk", PerkForm(PerkB)),
                ProgressionStep(world, player, "Drop", PerkForm(PerkA)),
                ProgressionStep(world, player, "GetPerk", PerkForm(PerkA)),
                ProgressionStep(world, a, "GetPerk", PerkForm(PerkB)),
                ProgressionStep(world, a, "Gain", PerkForm(PerkA)),
                ProgressionStep(world, a, "Drop", PerkForm(PerkB)),
            };
        });

        Assert.Equal(new[]
        {
            "GetPerk ok False", "Gain ok", "GetPerk ok True", "GainSilent ok", "GetPerk ok True", "Drop ok", "GetPerk ok False",
            "GetPerk ok False", "Gain ok", "Drop ok",
        }, steps);
    }

    [Fact]
    public void TeammatesAndXpGoThroughTheActorStateServiceWithTheLegacyOutcome()
    {
        var steps = SameProgression(world =>
        {
            var a = CompanionOn(world, RefA);
            var b = CompanionOn(world, RefB);
            return new[]
            {
                ProgressionStep(world, a, "GetMate"),
                ProgressionStep(world, a, "JoinDefault"),
                ProgressionStep(world, a, "GetMate"),
                ProgressionStep(world, a, "JoinFull", PapyrusValue.FromBool(true), PapyrusValue.FromBool(false), PapyrusValue.FromBool(true)),
                ProgressionStep(world, a, "JoinFull", PapyrusValue.FromBool(false), PapyrusValue.FromBool(true), PapyrusValue.FromBool(true)),
                ProgressionStep(world, a, "GetMate"),
                ProgressionStep(world, b, "JoinFull", PapyrusValue.FromBool(true), PapyrusValue.FromBool(true), PapyrusValue.FromBool(true)),
                ProgressionStep(world, b, "GetMate"),
                ProgressionStep(world, a, "AwardDefault", PapyrusValue.FromInt(40)),
                ProgressionStep(world, a, "AwardDirect", PapyrusValue.FromInt(25), PapyrusValue.FromBool(true)),
                ProgressionStep(world, a, "GetLevelXp", PapyrusValue.FromInt(3)),
                ProgressionStep(world, a, "GetLevelXp", PapyrusValue.FromInt(100)),
            };
        });

        Assert.Equal(new[]
        {
            "GetMate ok False", "JoinDefault ok", "GetMate ok True", "JoinFull ok", "JoinFull ok", "GetMate ok False",
            "JoinFull ok", "GetMate ok True", "AwardDefault ok", "AwardDirect ok", "GetLevelXp ok 300", "GetLevelXp ok 2147483647",
        }, steps);
    }

    [Fact]
    public void APerkOrTeammateCallTheLegacyBodyRefusesOrAnswersFalseStaysOnTheLegacyBodyOnceAdopted()
    {
        string[] Play(ProgressionWorld world)
        {
            var player = CompanionOn(world, Player);
            var alias = world.Host.Attach("Companion", owner: PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 1));
            Assert.True(world.Host.Initialize(alias).Completed, alias.Failure);
            return new[]
            {
                ProgressionStep(world, player, "Gain", PapyrusValue.None),
                ProgressionStep(world, player, "Drop", PerkForm("notaformkey")),
                ProgressionStep(world, player, "GetPerk", PapyrusValue.None),
                ProgressionStep(world, alias, "Gain", PerkForm(PerkA)),
                ProgressionStep(world, alias, "GetPerk", PerkForm(PerkA)),
                ProgressionStep(world, alias, "JoinDefault"),
                ProgressionStep(world, alias, "GetMate"),
            };
        }

        var generated = BuildProgression(true);
        var legacy = BuildProgression(false);
        var steps = Play(generated);

        Assert.Equal(7, generated.Adopted);
        Assert.Equal(Play(legacy), steps);
        Assert.Equal(0, generated.Idle.Calls);
        Assert.Equal(0, generated.Ran.Calls);
        Assert.Equal("Gain failed: the perk is none or not a form", steps[0]);
        Assert.Equal("Drop failed: the perk identity is not a form key", steps[1]);
        Assert.Equal("GetPerk failed: the perk is none or not a form", steps[2]);
        Assert.Equal("Gain failed: the receiver owner kind QuestAlias is unsupported", steps[3]);
        Assert.Equal("GetPerk ok False", steps[4]);
        Assert.Equal("JoinDefault failed: the receiver owner kind QuestAlias is unsupported", steps[5]);
        Assert.Equal("GetMate ok False", steps[6]);
    }

    [Fact]
    public void AServiceWithoutPerksTeammatesOrXpRefusesInsteadOfAnsweringOnceAdopted()
    {
        var world = BuildProgression(true, bareService: true);
        var player = CompanionOn(world, Player);
        var a = CompanionOn(world, RefA);
        var steps = new[]
        {
            ProgressionStep(world, player, "Gain", PerkForm(PerkA)),
            ProgressionStep(world, player, "Drop", PerkForm(PerkA)),
            ProgressionStep(world, player, "GetPerk", PerkForm(PerkA)),
            ProgressionStep(world, a, "JoinDefault"),
            ProgressionStep(world, a, "GetMate"),
            ProgressionStep(world, a, "AwardDefault", PapyrusValue.FromInt(10)),
            ProgressionStep(world, a, "GetLevelXp", PapyrusValue.FromInt(2)),
        };

        Assert.Equal(7, world.Adopted);
        Assert.All(steps, step => Assert.Contains(" failed: ", step, StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.TryAddActorPerk", StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.SetActorPlayerTeammate", StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.RewardPlayerXp", StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.GetXpForLevel", StringComparison.Ordinal));
        Assert.Equal(0, world.Ran.Calls);
        Assert.Equal(0, world.Idle.Calls);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Tests;
using Xunit;

public sealed class CombatNativeGapTests : HostFixture
{
    private const string BaseNpc = "000D00:Combat.esp";
    private const string RefA = "000D01:Combat.esp";
    private const string RefB = "000D02:Combat.esp";
    private const string RefC = "000D03:Combat.esp";
    private const string RefD = "000D04:Combat.esp";
    private const string RefMissing = "000D09:Combat.esp";
    private const string Player = "000014:Fallout4.esm";

    private static readonly ScriptSpec Form = TestHosts.Stub("Form");
    private static readonly ScriptSpec ObjectReference = TestHosts.Stub("ObjectReference", "Form");
    private static readonly ScriptSpec Actor = TestHosts.Stub("Actor", "ObjectReference",
        "Function Kill(Actor akKiller = None) native",
        "Function Resurrect() native",
        "bool Function IsInCombat() native",
        "Actor Function GetCombatTarget() native",
        "Function StopCombat() native",
        "Function StopCombatAlarm() native",
        "Actor Function GetKiller() native",
        "bool Function IsUnconscious() native",
        "bool Function SetUnconscious(bool abUnconscious = true) native",
        "int Function GetFactionReaction(Actor akOther) native",
        "bool Function IsHostileToActor(Actor akActor) native");

    private static readonly ScriptSpec Faction = TestHosts.Stub("Faction", "Form",
        "bool Function IsPlayerEnemy() native",
        "Function SetPlayerEnemy(bool abIsEnemy = true) native");

    private const string Fights =
        "Scriptname Fights extends Actor\n" +
        "Bool Property InCombat Auto\n" +
        "Bool Property HasTarget Auto\n" +
        "Bool Property TargetIsOther Auto\n" +
        "Bool Property HasKiller Auto\n" +
        "Bool Property KillerIsOther Auto\n" +
        "Bool Property Asleep Auto\n" +
        "Bool Property Changed Auto\n" +
        "Function Look(Actor other)\n" +
        "  InCombat = IsInCombat()\n" +
        "  Actor target = GetCombatTarget()\n" +
        "  HasTarget = target != None\n" +
        "  TargetIsOther = target == other\n" +
        "  Actor killer = GetKiller()\n" +
        "  HasKiller = killer != None\n" +
        "  KillerIsOther = killer == other\n" +
        "  Asleep = IsUnconscious()\n" +
        "EndFunction\n" +
        "Function Slay(Actor who)\n" +
        "  Kill(who)\n" +
        "EndFunction\n" +
        "Function Revive()\n" +
        "  Resurrect()\n" +
        "EndFunction\n" +
        "Function Calm()\n" +
        "  StopCombat()\n" +
        "EndFunction\n" +
        "Function CalmAll()\n" +
        "  StopCombatAlarm()\n" +
        "EndFunction\n" +
        "Function Sleep(bool on)\n" +
        "  Changed = SetUnconscious(on)\n" +
        "EndFunction\n";

    private const string Reacts =
        "Scriptname Reacts extends Actor\n" +
        "Int Property Reaction Auto\n" +
        "Bool Property Hostile Auto\n" +
        "Function Ask(Actor other)\n" +
        "  Reaction = GetFactionReaction(other)\n" +
        "  Hostile = IsHostileToActor(other)\n" +
        "EndFunction\n" +
        "Function Blank()\n" +
        "  Hostile = IsHostileToActor(None)\n" +
        "EndFunction\n";

    private const string Banner =
        "Scriptname Banner extends Faction\n" +
        "Bool Property Enemy Auto\n" +
        "Function Flag(bool on)\n" +
        "  SetPlayerEnemy(on)\n" +
        "  Enemy = IsPlayerEnemy()\n" +
        "EndFunction\n" +
        "Function FlagDefault()\n" +
        "  SetPlayerEnemy()\n" +
        "  Enemy = IsPlayerEnemy()\n" +
        "EndFunction\n";

    private const string Values =
        "Scriptname Values extends ObjectReference\n" +
        "Bool Property IsHealth Auto\n" +
        "Bool Property IsLuck Auto\n" +
        "Function Check(ActorValue health, ActorValue luck)\n" +
        "  IsHealth = Game.GetHealthAV() == health\n" +
        "  IsLuck = Game.GetLuckAV() == luck\n" +
        "EndFunction\n";

    private sealed class Forms(bool loaded) : IActorValueFormLookup
    {
        public string? FormKeyOf(string editorId) => !loaded ? null : editorId switch { "Health" => "0000A1:Test.esm", "Luck" => "0000A2:Test.esm", _ => null };
    }

    private ScriptInstance ValuesOn(bool loaded)
    {
        var gate = TestHosts.Gate((GameCombatValueNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, [Form, ObjectReference, TestHosts.Stub("ActorValue", "Form"),
            TestHosts.Stub("Game", null, "ActorValue Function GetHealthAV() native global", "ActorValue Function GetLuckAV() native global"), new ScriptSpec("Values", Values)]));
        Assert.Equal(2, new GameCombatValueNativeAdapters(host, gate, new Forms(loaded)).Bind().Natives.Count(outcome => outcome.State == AdapterState.Bound));
        _values = host;
        return Attached(host, RefA, "Values");
    }

    private RadicleScriptHost? _values;

    private sealed class Relations : IActorRelations
    {
        public readonly Dictionary<(string, string), int> Table = new();

        public int? ReactionOf(string actorKey, string otherKey) =>
            Table.TryGetValue((actorKey, otherKey), out var reaction) ? reaction : null;
    }

    private (RadicleScriptHost Host, Relations Relations, PlayerEnemyFactions Enemies) RelationHost()
    {
        var gate = TestHosts.Gate((ActorRelationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            [Form, ObjectReference, Actor, Faction, new ScriptSpec("Reacts", Reacts), new ScriptSpec("Banner", Banner)]));
        var relations = new Relations();
        var enemies = new PlayerEnemyFactions();
        Assert.Equal(4, new ActorRelationNativeAdapters(host, gate, relations, enemies).Bind().Natives.Count(outcome => outcome.State == AdapterState.Bound));
        return (host, relations, enemies);
    }

    private sealed class World
    {
        public readonly Dictionary<string, ActorState> States = new();
        public readonly Dictionary<string, NpcCombatBrain> Brains = new();
        public readonly Dictionary<string, string> Aggro = new();
        public readonly List<string> Revived = new();

        public ActorCombatAccess Access() => new(
            key => States.GetValueOrDefault(key), key => Brains.GetValueOrDefault(key), key => Aggro.GetValueOrDefault(key),
            key => Aggro.Remove(key), () => States.Keys.ToArray(), key => { Revived.Add(key); States[key].RestoreAlive(); },
            key => key == Player ? "player" : key, key => key == "player" ? Player : key, "player");

        public ActorState Add(string key, ActorProtection protection = ActorProtection.None) =>
            States[key] = ActorSpawnRules.StateFor(5, null, 100f, protection);

        public void Engage(string key, string target)
        {
            var brain = Brains[key] = new NpcCombatBrain(CombatTunables.Default);
            brain.Step(0.1f, new CombatSense(target, true, true, true, 10f, 1f), null);
        }
    }

    private (RadicleScriptHost Host, World World) CombatHost()
    {
        var gate = TestHosts.Gate((ActorCombatControlNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, [Form, ObjectReference, Actor, new ScriptSpec("Fights", Fights)]));
        var world = new World();
        var report = new ActorCombatControlNativeAdapters(host, gate, world.Access()).Bind();
        Assert.Equal(9, report.Natives.Count(outcome => outcome.State == AdapterState.Bound));
        return (host, world);
    }

    private ScriptInstance Attached(RadicleScriptHost host, string reference, string script = "Fights")
    {
        var instance = host.Attach(script, owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, reference));
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    private static PapyrusValue Handle(string key) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "Actor" });

    private static PapyrusValue AvHandle(string key) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "ActorValue" });

    private static void Run(RadicleScriptHost host, ScriptInstance instance, string function, params PapyrusValue[] arguments)
    {
        var result = host.RunEvent(instance, function, arguments);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
    }

    private static T Read<T>(RadicleScriptHost host, ScriptInstance instance, string property)
    {
        Assert.True(host.TryReadScalarProperty(instance, property, out var value), property);
        return (T)Convert.ChangeType(value, typeof(T));
    }

    [Fact]
    public void ActorKillDrainsHealthRecordsTheKillerAndRaisesDied()
    {
        var (host, world) = CombatHost();
        var victim = world.Add(RefA);
        world.Add(RefB);
        var died = 0;
        victim.Died += _ => died++;
        var a = Attached(host, RefA);

        Run(host, a, "Look", Handle(RefB));
        Assert.False(Read<bool>(host, a, "HasKiller"));
        Run(host, a, "Slay", Handle(RefB));
        Run(host, a, "Look", Handle(RefB));

        Assert.True(victim.IsDead);
        Assert.Equal(0f, victim.Health);
        Assert.Equal(RefB, victim.Killer);
        Assert.Equal(1, died);
        Assert.True(Read<bool>(host, a, "HasKiller"));
        Assert.True(Read<bool>(host, a, "KillerIsOther"));
    }

    [Fact]
    public void ActorKillWithNoKillerLeavesNoKillerAndPlayerKillsCountAsFromThePlayer()
    {
        var (host, world) = CombatHost();
        var anonymous = world.Add(RefA);
        var shielded = world.Add(RefB, ActorProtection.Protected);
        var fought = world.Add(RefC, ActorProtection.Protected);
        var a = Attached(host, RefA);
        var b = Attached(host, RefB);
        var c = Attached(host, RefC);

        Run(host, a, "Slay", PapyrusValue.None);
        Assert.True(anonymous.IsDead);
        Assert.Null(anonymous.Killer);
        Run(host, a, "Look", Handle(RefB));
        Assert.False(Read<bool>(host, a, "HasKiller"));

        Run(host, b, "Slay", Handle(RefA));
        Assert.False(shielded.IsDead);
        Assert.Equal(1f, shielded.Health);
        Run(host, c, "Slay", Handle(Player));
        Assert.True(fought.IsDead);
        Assert.Equal("player", fought.Killer);
        Run(host, c, "Look", Handle(Player));
        Assert.True(Read<bool>(host, c, "KillerIsOther"));
    }

    [Fact]
    public void ActorKillStopsAtEssentialAndInvulnerableAndRefusesAnActorWithNoLiveState()
    {
        var (host, world) = CombatHost();
        var essential = world.Add(RefA, ActorProtection.Essential);
        var invulnerable = world.Add(RefB, ActorProtection.Invulnerable);
        var a = Attached(host, RefA);
        var b = Attached(host, RefB);

        Run(host, a, "Slay", PapyrusValue.None);
        Assert.False(essential.IsDead);
        Assert.True(essential.IsEssentialDown);
        Assert.Equal(1f, essential.Health);
        Run(host, b, "Slay", PapyrusValue.None);
        Assert.False(invulnerable.IsDead);
        Assert.Equal(100f, invulnerable.Health);

        var gone = Attached(host, RefMissing);
        Assert.False(host.RunEvent(gone, "Slay", PapyrusValue.None).Completed);
        Assert.False(host.RunEvent(gone, "Revive").Completed);
        Assert.False(host.RunEvent(gone, "Sleep", PapyrusValue.FromBool(true)).Completed);
    }

    [Fact]
    public void ActorResurrectRestoresADeadActorThroughTheLiveReviveAndLeavesTheLivingAlone()
    {
        var (host, world) = CombatHost();
        var dead = world.Add(RefA);
        var living = world.Add(RefB);
        dead.Kill(RefC);
        living.Damage(40f, null);
        var a = Attached(host, RefA);
        var b = Attached(host, RefB);

        Run(host, a, "Revive");
        Assert.False(dead.IsDead);
        Assert.Equal(100f, dead.Health);
        Assert.Null(dead.Killer);
        Run(host, b, "Revive");

        Assert.Equal(new[] { RefA }, world.Revived);
        Assert.Equal(60f, living.Health);
    }

    [Fact]
    public void ActorIsInCombatAndGetCombatTargetFollowTheBrainAndTheHeldAggro()
    {
        var (host, world) = CombatHost();
        world.Add(RefA);
        world.Add(RefB);
        world.Add(RefC);
        world.Engage(RefA, RefB);
        world.Aggro[RefC] = "player";
        var a = Attached(host, RefA);
        var b = Attached(host, RefB);
        var c = Attached(host, RefC);

        Run(host, a, "Look", Handle(RefB));
        Assert.True(Read<bool>(host, a, "InCombat"));
        Assert.True(Read<bool>(host, a, "HasTarget"));
        Assert.True(Read<bool>(host, a, "TargetIsOther"));
        Run(host, b, "Look", Handle(RefA));
        Assert.False(Read<bool>(host, b, "InCombat"));
        Assert.False(Read<bool>(host, b, "HasTarget"));
        Run(host, c, "Look", Handle(Player));
        Assert.True(Read<bool>(host, c, "InCombat"));
        Assert.True(Read<bool>(host, c, "TargetIsOther"));

        var gone = Attached(host, RefMissing);
        Assert.False(host.RunEvent(gone, "Look", Handle(RefA)).Completed);
        Assert.False(host.RunEvent(gone, "Calm").Completed);
        Assert.False(host.RunEvent(gone, "CalmAll").Completed);
    }

    [Fact]
    public void ActorStopCombatResetsTheBrainAndDropsTheAggroOfOnlyThatActor()
    {
        var (host, world) = CombatHost();
        world.Add(RefA);
        world.Add(RefB);
        world.Engage(RefA, RefB);
        world.Aggro[RefA] = RefB;
        world.Engage(RefB, RefA);
        var a = Attached(host, RefA);

        Run(host, a, "Calm");
        Run(host, a, "Look", Handle(RefB));

        Assert.False(Read<bool>(host, a, "InCombat"));
        Assert.Equal(CombatPhase.Idle, world.Brains[RefA].Phase);
        Assert.False(world.Aggro.ContainsKey(RefA));
        Assert.True(world.Brains[RefB].Engaged);
    }

    [Fact]
    public void ActorStopCombatAlarmCallsOffEveryoneFightingThatActorAndNobodyElse()
    {
        var (host, world) = CombatHost();
        foreach (var key in new[] { RefA, RefB, RefC, RefD }) world.Add(key);
        world.Engage(RefB, RefA);
        world.Aggro[RefC] = RefA;
        world.Engage(RefD, RefC);
        world.Engage(RefA, Player);
        var a = Attached(host, RefA);

        Run(host, a, "CalmAll");

        Assert.False(world.Brains[RefB].Engaged);
        Assert.False(world.Aggro.ContainsKey(RefC));
        Assert.False(world.Brains[RefA].Engaged);
        Assert.True(world.Brains[RefD].Engaged);
        Assert.Equal(RefC, world.Brains[RefD].Target);
    }

    [Fact]
    public void ActorSetUnconsciousReportsTheChangeAndIsUnconsciousReadsTheLiveFlag()
    {
        var (host, world) = CombatHost();
        var sleeper = world.Add(RefA);
        var corpse = world.Add(RefB);
        corpse.Kill(null);
        var a = Attached(host, RefA);
        var b = Attached(host, RefB);

        Run(host, a, "Sleep", PapyrusValue.FromBool(true));
        Assert.True(Read<bool>(host, a, "Changed"));
        Assert.True(sleeper.Unconscious);
        Run(host, a, "Look", Handle(RefB));
        Assert.True(Read<bool>(host, a, "Asleep"));
        Run(host, a, "Sleep", PapyrusValue.FromBool(true));
        Assert.False(Read<bool>(host, a, "Changed"));
        Run(host, a, "Sleep", PapyrusValue.FromBool(false));
        Assert.True(Read<bool>(host, a, "Changed"));
        Assert.False(sleeper.Unconscious);

        Run(host, b, "Sleep", PapyrusValue.FromBool(true));
        Assert.False(Read<bool>(host, b, "Changed"));
        Assert.False(corpse.Unconscious);
    }

    [Fact]
    public void GameHealthAndLuckAvAnswerTheAvifFormsTheRecordsResolve()
    {
        var values = ValuesOn(loaded: true);
        Run(_values!, values, "Check", AvHandle("0000A1:Test.esm"), AvHandle("0000A2:Test.esm"));
        Assert.True(Read<bool>(_values!, values, "IsHealth"));
        Assert.True(Read<bool>(_values!, values, "IsLuck"));
        Run(_values!, values, "Check", AvHandle("0000A2:Test.esm"), AvHandle("0000A1:Test.esm"));
        Assert.False(Read<bool>(_values!, values, "IsHealth"));
        Assert.False(Read<bool>(_values!, values, "IsLuck"));
    }

    [Fact]
    public void GameHealthAvRefusesWhenNoAvifRecordIsLoaded()
    {
        var values = ValuesOn(loaded: false);
        Assert.False(_values!.RunEvent(values, "Check", AvHandle("0000A1:Test.esm"), AvHandle("0000A2:Test.esm")).Completed);
    }

    [Fact]
    public void ActorFactionReactionAndHostilityReadTheLiveRelationBetweenTheTwoActors()
    {
        var (host, relations, _) = RelationHost();
        relations.Table[(RefA, RefB)] = 1;
        relations.Table[(RefA, RefC)] = 2;
        relations.Table[(RefA, RefD)] = 3;
        relations.Table[(RefA, Player)] = 0;
        var a = Attached(host, RefA, "Reacts");

        foreach (var (other, reaction) in new[] { (RefB, 1), (RefC, 2), (RefD, 3), (Player, 0) })
        {
            Run(host, a, "Ask", Handle(other));
            Assert.Equal(reaction, Read<long>(host, a, "Reaction"));
            Assert.Equal(reaction == 1, Read<bool>(host, a, "Hostile"));
        }
        Run(host, a, "Blank");
        Assert.False(Read<bool>(host, a, "Hostile"));
        Assert.False(host.RunEvent(a, "Ask", Handle(RefMissing)).Completed);
    }

    [Fact]
    public void FactionSetPlayerEnemyFlagsTheFactionForTheRelationSourceAndIsPlayerEnemyReadsItBack()
    {
        var (host, _, enemies) = RelationHost();
        var raiders = host.Attach("Banner", owner: PapyrusOwnerId.ForForm("000E01:Combat.esp"));
        var settlers = host.Attach("Banner", owner: PapyrusOwnerId.ForForm("000E02:Combat.esp"));
        Assert.True(host.Initialize(raiders).Completed, raiders.Failure);
        Assert.True(host.Initialize(settlers).Completed, settlers.Failure);

        Run(host, raiders, "Flag", PapyrusValue.FromBool(true));
        Assert.True(Read<bool>(host, raiders, "Enemy"));
        Assert.True(enemies.CoversAny(faction => faction == "000E01:Combat.esp"));
        Assert.False(enemies.CoversAny(faction => faction == "000E02:Combat.esp"));
        Run(host, settlers, "FlagDefault");
        Assert.True(Read<bool>(host, settlers, "Enemy"));
        Run(host, raiders, "Flag", PapyrusValue.FromBool(false));
        Assert.False(Read<bool>(host, raiders, "Enemy"));
        Assert.False(enemies.CoversAny(faction => faction == "000E01:Combat.esp"));
        Assert.True(enemies.IsEnemy("000E02:Combat.esp"));
    }

    [Fact]
    public void LeavingEveryFactionCoversRecordAndScriptedMemberships()
    {
        const string Raiders = "000E01:Combat.esp";
        const string Settlers = "000E02:Combat.esp";
        var factions = new OpenCommonwealth.Services.Ui.Character.ActorFactions();
        var record = new Dictionary<Radicle.Interop.FormKey, int> { [new Radicle.Interop.FormKey("Combat.esp", 0xE01)] = 2 };
        Assert.True(factions.SetRank(RefA, Settlers, 1));

        Assert.True(factions.LeaveAll(RefA, record));

        Assert.Equal(OpenCommonwealth.Services.Ui.Character.ActorFactions.NotMember, factions.Rank(RefA, Raiders, record));
        Assert.Equal(OpenCommonwealth.Services.Ui.Character.ActorFactions.NotMember, factions.Rank(RefA, Settlers, record));
        Assert.Equal(2, factions.Rank(RefB, Raiders, record));
    }

    [Fact]
    public void ActorStateKeepsUnconsciousUntilItIsRestoredAlive()
    {
        var state = ActorSpawnRules.StateFor(5, null, 100f, ActorProtection.None);
        Assert.True(state.SetUnconscious(true));
        Assert.True(state.Unconscious);
        state.Kill(null);
        state.RestoreAlive();
        Assert.False(state.Unconscious);
        Assert.False(state.IsDead);
    }
}
}
