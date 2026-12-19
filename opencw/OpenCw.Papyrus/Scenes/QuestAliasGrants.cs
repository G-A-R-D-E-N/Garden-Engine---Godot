namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using LinkKind = Radicle.Interop.Native.QuestAliasLinkKind;

public sealed record AliasLink(LinkKind Kind, string Form, int Count);

public sealed record AliasLinks(int Alias, IReadOnlyList<AliasLink> Links);

public sealed record AliasGrant(string Quest, int Alias, string RefKey, LinkKind Kind, string Form, int Count, bool Applied = false);

public interface IQuestAliasDataOwner
{
    void ChangeAliasData(string quest, int alias, string refKey, bool apply);

    void SetTextData(string refKey, string token, string form);
}

public sealed record RefText(string RefKey, string Token, string Form);

/* The forms a script put behind a reference's text tokens (AddTextReplacementData). */
public sealed class RefTextData
{
    private readonly Dictionary<string, Dictionary<string, string>> _refs = new(FormKeyComparer.Instance);

    public void Set(string refKey, string token, string form)
    {
        if (!_refs.TryGetValue(refKey, out var tokens)) _refs[refKey] = tokens = new(StringComparer.OrdinalIgnoreCase);
        tokens[token] = form;
    }

    public string? Form(string refKey, string token) =>
        _refs.TryGetValue(refKey, out var tokens) && tokens.TryGetValue(token, out var form) ? form : null;

    public IReadOnlyList<RefText> Capture() =>
        _refs.SelectMany(entry => entry.Value.Select(token => new RefText(entry.Key, token.Key, token.Value))).ToArray();

    public void Restore(IEnumerable<RefText> entries)
    {
        Clear();
        foreach (var entry in entries) Set(entry.RefKey, entry.Token, entry.Form);
    }

    public void Clear() => _refs.Clear();
}

public sealed class QuestAliasGrants
{
    private readonly List<AliasGrant> _given = new();
    private readonly HashSet<string> _waiting = new(FormKeyComparer.Instance);
    private readonly HashSet<string> _synced = new(FormKeyComparer.Instance);
    private readonly List<AliasGrant> _refused = new();

    public IReadOnlyList<string> Waiting => _waiting.ToArray();

    public IReadOnlyList<string> Synced => _synced.ToArray();


    public RefTextData TextData { get; } = new();

    public bool GivesKeyword(string refKey, string keyword) => _given.Exists(grant => grant.Kind == LinkKind.Keyword
        && FormKeyComparer.Instance.Equals(grant.RefKey, refKey) && FormKeyComparer.Instance.Equals(grant.Form, keyword));

    public IReadOnlyList<AliasGrant> Capture() => _given.ToArray();

    public void Restore(IEnumerable<AliasGrant> grants)
    {
        Clear();
        _given.AddRange(grants);
    }

    public void Clear()
    {
        _given.Clear();
        _refused.Clear();
        _waiting.Clear();
        _synced.Clear();
        TextData.Clear();
    }

    public void Sync(string quest, IReadOnlyList<AliasLinks> aliases, Func<int, string?> holderOf, IEngineServices? engine)
    {
        _synced.Add(quest);
        if (engine is null)
        {
            _waiting.Add(quest);
            return;
        }
        var waiting = false;
        foreach (var alias in aliases)
        {
            var holder = holderOf(alias.Alias);
            var stale = _given.Where(grant => !grant.Applied && grant.Alias == alias.Alias && FormKeyComparer.Instance.Equals(grant.Quest, quest)
                && !FormKeyComparer.Instance.Equals(grant.RefKey, holder)).ToArray();
            foreach (var grant in stale)
            {
                _given.Remove(grant);
                Take(engine, grant);
            }
            if (string.IsNullOrWhiteSpace(holder))
            {
                waiting = true;
                continue;
            }
            foreach (var link in alias.Links)
                if (!Claim(engine, new AliasGrant(quest, alias.Alias, holder, link.Kind, link.Form, link.Count))) waiting = true;
        }
        foreach (var grant in _given.Where(grant => grant.Applied && grant.Kind != LinkKind.Item && FormKeyComparer.Instance.Equals(grant.Quest, quest)).ToArray())
            if (!Has(engine, grant) && !Give(engine, grant)) waiting = true;
        foreach (var grant in _refused.Where(grant => FormKeyComparer.Instance.Equals(grant.Quest, quest)).ToArray())
            if (Claim(engine, grant)) _refused.Remove(grant);
            else waiting = true;
        if (waiting) _waiting.Add(quest);
        else _waiting.Remove(quest);
    }

    public void Apply(string quest, AliasLinks alias, string refKey, IEngineServices engine)
    {
        foreach (var link in alias.Links)
        {
            var grant = new AliasGrant(quest, alias.Alias, refKey, link.Kind, link.Form, link.Count, true);
            if (Claim(engine, grant) || _refused.Contains(grant)) continue;
            _refused.Add(grant);
            _waiting.Add(quest);
        }
    }

    public void Remove(string quest, int alias, string refKey, IEngineServices engine)
    {
        _refused.RemoveAll(grant => grant.Alias == alias && FormKeyComparer.Instance.Equals(grant.Quest, quest)
            && FormKeyComparer.Instance.Equals(grant.RefKey, refKey));
        foreach (var grant in _given.Where(grant => grant.Applied && grant.Alias == alias && FormKeyComparer.Instance.Equals(grant.Quest, quest)
            && FormKeyComparer.Instance.Equals(grant.RefKey, refKey)).ToArray())
        {
            _given.Remove(grant);
            Take(engine, grant);
        }
    }

    private bool Claim(IEngineServices engine, AliasGrant grant)
    {
        var recorded = _given.Exists(other => other.Applied == grant.Applied && other.Alias == grant.Alias && other.Count == grant.Count
            && FormKeyComparer.Instance.Equals(other.Quest, grant.Quest) && SameEffect(other, grant));
        /* Invariant: items are given once; faction, keyword and spell are given again when the actor lost them on load. */
        if (recorded && grant.Kind == LinkKind.Item) return true;
        if (Has(engine, grant))
        {
            /* Invariant: every alias that leans on a granted effect holds a claim, so it outlives the first quest to stop. */
            if (!recorded && _given.Exists(other => SameEffect(other, grant))) _given.Add(grant);
            return true;
        }
        if (!Give(engine, grant)) return false;
        if (!recorded) _given.Add(grant);
        return true;
    }

    public void Release(string quest, IEngineServices engine, bool keepItems = false)
    {
        foreach (var grant in _given.Where(grant => FormKeyComparer.Instance.Equals(grant.Quest, quest)
            && !(keepItems && grant.Kind == LinkKind.Item)).ToArray())
        {
            _given.Remove(grant);
            Take(engine, grant);
        }
        _refused.RemoveAll(grant => FormKeyComparer.Instance.Equals(grant.Quest, quest));
        _waiting.Remove(quest);
        _synced.Remove(quest);
    }

    private static bool SameEffect(AliasGrant left, AliasGrant right) => left.Kind == right.Kind
        && FormKeyComparer.Instance.Equals(left.RefKey, right.RefKey) && FormKeyComparer.Instance.Equals(left.Form, right.Form);

    private static bool Has(IEngineServices engine, AliasGrant grant) => grant.Kind switch
    {
        LinkKind.Faction => engine.Factions.IsInFaction(grant.RefKey, grant.Form),
        LinkKind.Spell => engine.ActorState.HasActorSpell(grant.RefKey, grant.Form),
        _ => false,
    };

    private static bool Give(IEngineServices engine, AliasGrant grant)
    {
        switch (grant.Kind)
        {
            case LinkKind.Faction: return engine.Factions.AddToFaction(grant.RefKey, grant.Form);
            case LinkKind.Spell: return engine.ActorState.AddActorSpell(grant.RefKey, grant.Form);
            case LinkKind.Item: return engine.Inventory.AddItem(grant.RefKey, grant.Form, grant.Count, true);
            /* Invariant: a keyword grant is the ledger entry itself (GivesKeyword); script keyword changes are never written. */
            case LinkKind.Keyword: return true;
            default: return false;
        }
    }

    private void Take(IEngineServices engine, AliasGrant grant)
    {
        if (grant.Kind != LinkKind.Item && _given.Any(other => SameEffect(other, grant))) return;
        switch (grant.Kind)
        {
            /* Invariant: the grant writes rank 0; any other rank was set by someone else and stays. */
            case LinkKind.Faction when !(engine.Factions.TryGetFactionRank(grant.RefKey, grant.Form, out var rank) && rank > 0):
                engine.Factions.RemoveFromFaction(grant.RefKey, grant.Form);
                break;
            case LinkKind.Spell: engine.ActorState.RemoveActorSpell(grant.RefKey, grant.Form); break;
            case LinkKind.Item: engine.Inventory.RemoveItem(grant.RefKey, grant.Form, grant.Count, true); break;
        }
    }
}
}
