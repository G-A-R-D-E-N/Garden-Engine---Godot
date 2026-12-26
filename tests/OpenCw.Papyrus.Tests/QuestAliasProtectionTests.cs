using System;
using System.Collections.Generic;
using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class QuestAliasProtectionTests
{
    private const string Quest = "000001:Fallout4.esm";
    private const string Ref = "000002:Fallout4.esm";

    [Fact]
    public void ARunningQuestsAliasKeepsItsReferenceAlive()
    {
        var aliases = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), fill => fill.Target);
        aliases.ForceRefTo(Quest, 1, Ref);
        aliases.AddMember(Quest, 2, Ref);
        bool? Of(params ProtectedAlias[] flagged) => QuestAliasProtection.EssentialOf(aliases, new[] { Quest }, _ => flagged, Ref);

        Assert.Null(Of(new ProtectedAlias(3, true)));
        Assert.False(Of(new ProtectedAlias(1, false)));
        Assert.True(Of(new ProtectedAlias(1, false), new ProtectedAlias(2, true)));
        Assert.Null(QuestAliasProtection.EssentialOf(aliases, Array.Empty<string>(), _ => new[] { new ProtectedAlias(1, true) }, Ref));

        var state = ActorSpawnRules.StateFor(1, null, 10f, ActorProtection.None);
        state.AliasEssential = () => Of(new ProtectedAlias(1, true));
        state.Damage(50f, null);
        Assert.False(state.IsDead);
        Assert.True(state.IsEssentialDown);

        aliases.Clear(Quest, 1);
        var freed = ActorSpawnRules.StateFor(1, null, 10f, ActorProtection.None);
        freed.AliasEssential = () => Of(new ProtectedAlias(1, true));
        freed.Damage(50f, null);
        Assert.True(freed.IsDead);
    }
}
