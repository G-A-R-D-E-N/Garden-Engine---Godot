using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Interaction;

public sealed record BookRequest(string RefKey, string BaseKey, BookContent Content, Func<ActivationResult> Take, object? Handle = null)
{
    public bool CanTake => RefKey.Length > 0 && (Content.Flags & (BookRecordReader.CannotBeTakenMask ?? 0)) == 0;
}

public interface IBookSource
{
    BookContent? Read(string baseKey);
}

public interface IBookHost
{
    bool Show(BookRequest request);
}

public sealed class BookActivation(IActivationHandler inner, IBookSource source, IBookHost host) : IActivationHandler
{
    public const string BaseType = "Book";

    public bool HandlesTarget(ActivationTarget target) => inner.HandlesTarget(target);

    public ActivationResult ActivateTarget(ActivationTarget target)
    {
        if (target.BaseType != BaseType || source.Read(target.BaseKey) is not { } content)
            return inner.ActivateTarget(target);
        var request = new BookRequest(target.RefKey, target.BaseKey, content, () => inner.ActivateTarget(target), target.Handle);
        if (content.OpensMenu && host.Show(request))
            return new ActivationResult(ActivationStatus.Handled, "reading");
        return request.CanTake ? request.Take() : new ActivationResult(ActivationStatus.Blocked, "cannot be taken");
    }
}
