namespace OpenCommonwealth.Services.Ui.Swf
{
public static class ConsoleArt
{
    public const string Movie = "Interface/Console.swf";
    public const string Root = "AnimHolder_mc/Menu_mc/";
    public const string EntryField = Root + "CommandEntry";
    public const string HistoryField = Root + "CommandHistory";
    public const string SelectionField = Root + "CurrentSelection";
    public const string PromptField = Root + "CommandPrompt_tf";
    public const string FontClass = "$ConsoleFont";

    public const double HistoryHeight = 199.65;
    public const double TextGutter = 2;
    public const double Leading = 2;
    public const int HistoryFontSize = 18;
    public const int EntryFontSize = 20;

    public static readonly string[] Required = [EntryField, HistoryField, SelectionField];

    public static int ViewLines(double lineHeight) =>
        lineHeight > 0 ? Math.Max(1, (int)Math.Floor((HistoryHeight - 2 * TextGutter + Leading) / (lineHeight + Leading))) : 1;

    public static SwfBindings Build(string target, IEnumerable<string> history, string input)
    {
        var b = new SwfBindings();
        b.Text[SelectionField] = target;
        b.Text[HistoryField] = string.Join('\n', history);
        b.Text[PromptField] = string.Empty;
        b.Text[EntryField] = input;
        return b;
    }
}
}
