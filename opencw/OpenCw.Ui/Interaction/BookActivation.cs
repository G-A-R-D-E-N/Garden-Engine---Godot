using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Interaction;

public sealed record BookRequest(string RefKey, BookContent Content, Func<ActivationResult> Take);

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

    public bool Handles(ActivationTarget target) => inner.Handles(target);

    public ActivationResult Activate(ActivationTarget target)
    {
        if (target.BaseType != BaseType || source.Read(target.BaseKey) is not { OpensMenu: true } content)
            return inner.Activate(target);
        return host.Show(new BookRequest(target.RefKey, content, () => inner.Activate(target)))
            ? new ActivationResult(ActivationStatus.Handled, "reading")
            : inner.Activate(target);
    }
}
