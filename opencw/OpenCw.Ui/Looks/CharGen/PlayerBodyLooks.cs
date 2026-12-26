namespace OpenCommonwealth.Services.Ui.Looks;

public static class PlayerBodyLooks
{
    public const string Male = "male";
    public const string Female = "female";
}

public interface IPlayerBody
{
    string BodySex { get; }
}
