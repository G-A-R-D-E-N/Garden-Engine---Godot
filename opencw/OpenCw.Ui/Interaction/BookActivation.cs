using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Interaction;

public sealed record BookRequest(string RefKey, string BaseKey, BookContent Content, Func<ActivationResult> Take);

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
        if (target.BaseType != BaseType || source.Read(target.BaseKey) is not { OpensMenu: true } content)
            return inner.ActivateTarget(target);
        return host.Show(new BookRequest(target.RefKey, target.BaseKey, content, () => inner.ActivateTarget(target)))
            ? new ActivationResult(ActivationStatus.Handled, "reading")
            : inner.ActivateTarget(target);
    }
}
