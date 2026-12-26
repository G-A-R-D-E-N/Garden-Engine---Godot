using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public readonly record struct LoadedReference(string Key, double X, double Y, double Z, bool IsActor);

public interface IScriptFindHost : IScriptNativeHost
{
    IReadOnlyList<LoadedReference> LoadedReferences();
    (double X, double Y, double Z)? PositionOf(string refKey);
    string? BaseObjectOf(string refKey);
    bool HasKeyword(string refKey, string keywordKey);
    string? LinkedRefOf(string refKey, string? keywordKey);
    IReadOnlyList<string> FormsOf(string formOrListKey);
}

public sealed class FindNativeAdapters(IScriptHost host, IScriptFindHost find) : ScriptNativeBinding(host, find)
{
    private static readonly PapyrusValue Nothing = PapyrusValue.FromArray(Array.Empty<PapyrusValue>());

    public void Bind()
    {
        Member("ObjectReference", "GetRefsLinkedToMe", Nothing, (self, args) => References(Linked(self, args, false)));
        Member("ObjectReference", "GetActorsLinkedToMe", Nothing, (self, args) => References(Linked(self, args, true)));
        Member("ObjectReference", "CountActorsLinkedToMe", PapyrusValue.FromInt(0), (self, args) =>
            PapyrusValue.FromInt(Linked(self, args, true).Count()));
        Member("ObjectReference", "FindAllReferencesWithKeyword", Nothing, (self, args) =>
        {
            var words = find.FormsOf(Form(Argument(args, 0)));
            return References(Around(self, Number(Argument(args, 1))).Where(found => words.Any(word => find.HasKeyword(found.Key, word))));
        });
        Member("ObjectReference", "FindAllReferencesOfType", Nothing, (self, args) =>
        {
            var bases = find.FormsOf(Form(Argument(args, 0)));
            return References(Around(self, Number(Argument(args, 1))).Where(found => IsOf(found, bases)));
        });
        foreach (var function in new[] { "FindClosestReferenceOfType", "FindClosestReferenceOfAnyTypeInList" })
            Global(function, (_, args) => One(OfType(args).FirstOrDefault()));
        foreach (var function in new[] { "FindRandomReferenceOfType", "FindRandomReferenceOfAnyTypeInList" })
            Global(function, (_, args) => One(Pick(OfType(args))));
        Global("FindClosestActor", (_, args) => One(Actors(args).FirstOrDefault()));
        Global("FindRandomActor", (_, args) => One(Pick(Actors(args))));
    }

    private void Global(string function, Handler body) =>
        Register("Game", function, NativeTargetKind.Static, PapyrusValue.None, body);

    private IEnumerable<LoadedReference> OfType(IReadOnlyList<PapyrusValue> args)
    {
        var bases = find.FormsOf(Form(Argument(args, 0)));
        return Within(Point(args, 1), Number(Argument(args, 4))).Where(found => IsOf(found, bases));
    }

    private IEnumerable<LoadedReference> Actors(IReadOnlyList<PapyrusValue> args) =>
        Within(Point(args, 0), Number(Argument(args, 3))).Where(found => found.IsActor);

    private IEnumerable<LoadedReference> Around(PapyrusValue self, double radius) =>
        Within(find.PositionOf(Ref(self)) ?? throw new InvalidOperationException("the reference has no position"), radius);

    // Invariant: nearest first, so the first match is the closest one.
    private IEnumerable<LoadedReference> Within((double X, double Y, double Z) at, double radius) => find.LoadedReferences()
        .Select(found => (Found: found, Square: Square(found.X - at.X) + Square(found.Y - at.Y) + Square(found.Z - at.Z)))
        .Where(row => radius >= 0 && row.Square <= radius * radius)
        .OrderBy(row => row.Square)
        .Select(row => row.Found);

    private IEnumerable<LoadedReference> Linked(PapyrusValue self, IReadOnlyList<PapyrusValue> args, bool actorsOnly)
    {
        var target = Ref(self);
        var keyword = args.Count > 0 && args[0].Kind != PapyrusValueKind.None ? Form(args[0]) : null;
        var exclude = args.Count > 1 && args[1].Kind != PapyrusValueKind.None ? Form(args[1]) : null;
        return find.LoadedReferences().Where(found =>
            (found.IsActor || !actorsOnly) && find.LinkedRefOf(found.Key, keyword) is { } held && FormKeyComparer.Instance.Equals(held, target)
            && (exclude is null || !find.HasKeyword(found.Key, exclude)));
    }

    private bool IsOf(LoadedReference found, IReadOnlyList<string> bases) =>
        find.BaseObjectOf(found.Key) is { } own && bases.Contains(own, FormKeyComparer.Instance);

    private static (double X, double Y, double Z) Point(IReadOnlyList<PapyrusValue> args, int first) =>
        (Number(Argument(args, first)), Number(Argument(args, first + 1)), Number(Argument(args, first + 2)));

    private static double Square(double value) => value * value;

    private static LoadedReference Pick(IEnumerable<LoadedReference> found)
    {
        var all = found.ToArray();
        return all.Length == 0 ? default : all[Random.Shared.Next(all.Length)];
    }

    private static PapyrusValue One(LoadedReference found) => found.Key is null
        ? PapyrusValue.None
        : PapyrusValue.FromObject(new EngineObjectReference(found.Key) { ScriptType = found.IsActor ? "Actor" : "ObjectReference" });

    private static PapyrusValue References(IEnumerable<LoadedReference> found) =>
        PapyrusValue.FromArray(found.Select(One).ToArray());
}
