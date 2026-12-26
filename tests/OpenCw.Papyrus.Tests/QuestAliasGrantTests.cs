namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using System.Reflection;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Simulation.Services;
using Xunit;
using LinkKind = Radicle.Interop.Native.QuestAliasLinkKind;

public sealed class QuestAliasGrantTests
{
    private const string Quest = "000001:Test.esm";
    private const string First = "0000A1:Test.esm";
    private const string Second = "0000A2:Test.esm";
    private const string Faction = "0000F1:Test.esm";
    private const string Key = "0000B1:Test.esm";

    private static readonly AliasLinks[] Links =
        [new(3, [new AliasLink(LinkKind.Faction, Faction, 0), new AliasLink(LinkKind.Item, Key, 2)])];

    [Fact]
    public void AliasLinksFollowTheHolderAndSurviveASaveWithoutRepeating()
    {
        var factions = new FactionService();
        var inventory = new InventoryService();
        var engine = new EngineServicesContainer(Stub<IWorldQueryService>(), Stub<IWorldMutationService>(), new ActorStateService(),
            Stub<IActorPresentationService>(), factions, Stub<IInputLayerService>(), inventory, Stub<IQuestSceneService>(),
            Stub<IAudioVisualService>(), Stub<IUiMenuService>());
        var grants = new QuestAliasGrants();
        string? holder = null;

        grants.Sync(Quest, Links, _ => holder, engine);
        Assert.Equal(new[] { Quest }, grants.Waiting);

        holder = First;
        grants.Sync(Quest, Links, _ => holder, engine);
        var reloaded = new QuestAliasGrants();
        var json = SceneStateSave.Serialize(new SceneStateSnapshot([], [], null, grants.Capture()));
        reloaded.Restore(SceneStateSave.Deserialize(json).GrantList);
        factions.RemoveFromFaction(First, Faction);
        reloaded.Sync(Quest, Links, _ => holder, engine);

        Assert.True(factions.IsInFaction(First, Faction));
        Assert.Equal(2, inventory.GetItemCount(First, Key));
        Assert.Empty(reloaded.Waiting);

        holder = Second;
        reloaded.Sync(Quest, Links, _ => holder, engine);
        Assert.False(factions.IsInFaction(First, Faction));
        Assert.Equal(0, inventory.GetItemCount(First, Key));
        Assert.Equal(2, inventory.GetItemCount(Second, Key));

        reloaded.Release(Quest, engine, keepItems: true);
        Assert.False(factions.IsInFaction(Second, Faction));
        Assert.Equal(2, inventory.GetItemCount(Second, Key));
        reloaded.Sync(Quest, Links, _ => holder, engine);
        Assert.Equal(2, inventory.GetItemCount(Second, Key));

        reloaded.Release(Quest, engine);
        Assert.False(factions.IsInFaction(Second, Faction));
        Assert.Equal(0, inventory.GetItemCount(Second, Key));
    }

    [Fact]
    public void DataAppliedToAReferenceOutlivesTheFillSweepUntilItIsRemoved()
    {
        var factions = new FactionService();
        var inventory = new InventoryService();
        var engine = new EngineServicesContainer(Stub<IWorldQueryService>(), Stub<IWorldMutationService>(), new ActorStateService(),
            Stub<IActorPresentationService>(), factions, Stub<IInputLayerService>(), inventory, Stub<IQuestSceneService>(),
            Stub<IAudioVisualService>(), Stub<IUiMenuService>());
        var grants = new QuestAliasGrants();
        var quests = Stub<IQuestSceneService>();
        AliasDataNativeAdapters.Owners.AddOrUpdate(quests, new DataOwner(grants, engine));
        var receiver = EngineValue.FromReference(new EngineRefHandle(Quest) { Identity = $"alias:{Quest}#3" });
        var target = EngineValue.FromReference(new EngineRefHandle(First));

        AliasDataNativeAdapters.ApplyToRef(quests, receiver, target);
        var reloaded = SceneStateSave.Deserialize(SceneStateSave.Serialize(new SceneStateSnapshot([], [], null, grants.Capture())));
        grants.Restore(reloaded.GrantList);
        factions.RemoveFromFaction(First, Faction);
        grants.Sync(Quest, Links, _ => null, engine);

        Assert.True(factions.IsInFaction(First, Faction));
        Assert.Equal(2, inventory.GetItemCount(First, Key));

        AliasDataNativeAdapters.RemoveFromRef(quests, receiver, target);
        Assert.False(factions.IsInFaction(First, Faction));
        Assert.Equal(0, inventory.GetItemCount(First, Key));
        Assert.Empty(grants.Capture());
    }

    [Fact]
    public void ARankSetAfterTheGrantSurvivesTheRelease()
    {
        var factions = new FactionService();
        var engine = new EngineServicesContainer(Stub<IWorldQueryService>(), Stub<IWorldMutationService>(), new ActorStateService(),
            Stub<IActorPresentationService>(), factions, Stub<IInputLayerService>(), new InventoryService(), Stub<IQuestSceneService>(),
            Stub<IAudioVisualService>(), Stub<IUiMenuService>());
        var grants = new QuestAliasGrants();

        grants.Sync(Quest, Links, _ => First, engine);
        factions.SetFactionRank(First, Faction, 2);
        grants.Release(Quest, engine);

        Assert.Equal(2, factions.GetFactionRank(First, Faction));
    }

    [Fact]
    public void ASpellComesOffUnderTheSameKeyItWentOn()
    {
        var overlay = new ActorRuntimeOverlay();
        overlay.AddSpell("000000A1:Test.esm", "000000B2:Test.esm");
        Assert.True(overlay.RemoveSpell("000000A1:Test.esm", "000000B2:Test.esm"));
        Assert.False(overlay.HasSpell("0000A1:Test.esm", "0000B2:Test.esm"));
    }

    [Fact]
    public void ASharedFactionStaysUntilTheLastQuestAliasLetsGo()
    {
        var factions = new FactionService();
        var engine = new EngineServicesContainer(Stub<IWorldQueryService>(), Stub<IWorldMutationService>(), new ActorStateService(),
            Stub<IActorPresentationService>(), factions, Stub<IInputLayerService>(), new InventoryService(), Stub<IQuestSceneService>(),
            Stub<IAudioVisualService>(), Stub<IUiMenuService>());
        var grants = new QuestAliasGrants();
        IReadOnlyList<AliasLinks> member = [new(3, [new AliasLink(LinkKind.Faction, Faction, 0)])];

        grants.Sync(Quest, member, _ => First, engine);
        grants.Sync(Key, member, _ => First.ToLowerInvariant(), engine);
        grants.Release(Quest, engine);
        Assert.True(factions.IsInFaction(First, Faction));
        grants.Release(Key, engine);
        Assert.False(factions.IsInFaction(First, Faction));
    }

    [Fact]
    public void AKeywordGrantLeavesScriptKeywordChangesAlone()
    {
        var engine = new EngineServicesContainer(Stub<IWorldQueryService>(), Stub<IWorldMutationService>(), new ActorStateService(),
            Stub<IActorPresentationService>(), new FactionService(), Stub<IInputLayerService>(), new InventoryService(), Stub<IQuestSceneService>(),
            Stub<IAudioVisualService>(), Stub<IUiMenuService>());
        var grants = new QuestAliasGrants();
        var overlay = new KeywordOverlay { Granted = grants.GivesKeyword };
        overlay.Set(First, Key, false);
        overlay.Set(Second, Key, true);

        grants.Sync(Quest, [new(3, [new AliasLink(LinkKind.Keyword, Key, 0)])], _ => First, engine);
        grants.Sync(Faction, [new(4, [new AliasLink(LinkKind.Keyword, Key, 0)])], _ => Second, engine);
        Assert.True(overlay.Changed(First, Key));
        Assert.Equal(2, overlay.Capture().Count);

        grants.Release(Quest, engine);
        grants.Release(Faction, engine);
        Assert.False(overlay.Changed(First, Key));
        Assert.True(overlay.Changed(Second, Key));
    }

    [Fact]
    public void ASaveWithoutGrantsLoadsWithNone()
    {
        var saved = SceneStateSave.Serialize(SceneStateSnapshot.Empty);

        Assert.DoesNotContain("grants", saved);
        Assert.Empty(SceneStateSave.Deserialize(saved).GrantList);
    }

    private sealed class DataOwner(QuestAliasGrants grants, IEngineServices engine) : IQuestAliasDataOwner
    {
        public void SetTextData(string refKey, string token, string form) => grants.TextData.Set(refKey, token, form);

        public void ChangeAliasData(string quest, int alias, string refKey, bool apply)
        {
            if (apply) grants.Apply(quest, Links[0], refKey, engine);
            else grants.Remove(quest, alias, refKey, engine);
        }
    }

    [Fact]
    public void AScriptPutsAFormBehindAReferenceTextToken()
    {
        var quests = Stub<IQuestSceneService>();
        var grants = new QuestAliasGrants();
        AliasDataNativeAdapters.Owners.AddOrUpdate(quests, new DataOwner(grants, Stub<IEngineServices>()));
        var terminal = EngineValue.FromReference(new EngineRefHandle(First));
        var named = EngineValue.FromReference(new EngineRefHandle(Key));

        AliasDataNativeAdapters.AddTextReplacementData(quests, terminal, "DoorName", named);
        AliasDataNativeAdapters.AddTextReplacementData(quests, terminal, "DoorName", EngineValue.FromReference(EngineRefHandle.Empty));

        Assert.Equal(Key, grants.TextData.Form(First, "doorname"));
        Assert.Null(grants.TextData.Form(Second, "DoorName"));
        var saved = SceneStateSave.Serialize(new SceneStateSnapshot([], [], TextData: grants.TextData.Capture()));
        grants.Clear();
        grants.TextData.Restore(SceneStateSave.Deserialize(saved).TextList);
        Assert.Equal(Key, grants.TextData.Form(First, "DoorName"));
    }

    [Fact]
    public void AnItemGrantTheTargetRefusedIsGivenOnceItCanReceiveIt()
    {
        var inventory = new InventoryService();
        var gate = DispatchProxy.Create<IInventoryService, GatedInventory>();
        var gated = (GatedInventory)(object)gate;
        gated.Inner = inventory;
        var engine = new EngineServicesContainer(Stub<IWorldQueryService>(), Stub<IWorldMutationService>(), new ActorStateService(),
            Stub<IActorPresentationService>(), new FactionService(), Stub<IInputLayerService>(), gate, Stub<IQuestSceneService>(),
            Stub<IAudioVisualService>(), Stub<IUiMenuService>());
        var grants = new QuestAliasGrants();
        AliasLinks itemLink = new(3, [new AliasLink(LinkKind.Item, Key, 2)]);

        grants.Apply(Quest, itemLink, Second, engine);
        Assert.Equal(0, inventory.GetItemCount(Second, Key));
        Assert.Equal(new[] { Quest }, grants.Waiting);

        gated.Open = true;
        grants.Sync(Quest, [itemLink], _ => First, engine);
        Assert.Equal(2, inventory.GetItemCount(Second, Key));
        Assert.Empty(grants.Waiting);

        grants.Sync(Quest, [itemLink], _ => First, engine);
        Assert.Equal(2, inventory.GetItemCount(Second, Key));
    }

    public class GatedInventory : DispatchProxy
    {
        public InventoryService Inner { get; set; } = null!;
        public bool Open { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IInventoryService.AddItem) && !Open ? false : targetMethod?.Invoke(Inner, args);
    }

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, InventoryQuestUiServicesPhase2Tests.NullProxy>();
}
}
