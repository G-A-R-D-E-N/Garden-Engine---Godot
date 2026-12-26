using OpenCommonwealth.Services.Papyrus.Actors;

namespace OpenCommonwealth.Services.Ui.Character
{
    public enum PerkSubject
    {
        Owner,
        Weapon,
        Other,
        Unread,
        Spell,
        Item,
    }

    public static class PerkEntryPointSubjects
    {
        // Invariant: delegates to the canonical PerkEntrySubjectTable so simulation and Papyrus share identical per-entry-point filter-tab rules.
        public static PerkSubject Of(byte entryPoint, sbyte tab)
        {
            var kind = PerkEntrySubjectTable.Of(entryPoint, tab);
            if (kind == PerkSubjectKind.Owner) return PerkSubject.Owner;
            if (kind == PerkSubjectKind.Weapon) return PerkSubject.Weapon;
            if (kind == PerkSubjectKind.Other) return PerkSubject.Other;
            if (kind == PerkSubjectKind.Spell) return PerkSubject.Spell;
            if (kind == PerkSubjectKind.Item) return PerkSubject.Item;
            return PerkSubject.Unread;
        }
    }
}
