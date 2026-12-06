using System.Text;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Save;

public static class QuestDecodedStartupSave
{
    public const string SectionName = "quest.decoded-startup.json";

    public static IReadOnlyDictionary<string, byte[]> Sections(IReadOnlyList<QuestStartupInput> decoded) =>
        decoded.Count == 0
            ? new Dictionary<string, byte[]>()
            : new Dictionary<string, byte[]> { [SectionName] = QuestStartupDatabase.ToBytes(decoded) };

    public static IReadOnlyList<QuestStartupInput> Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return Array.Empty<QuestStartupInput>();
        try { return QuestStartupDatabase.FromJson(Encoding.UTF8.GetString(payload)).Inputs; }
        catch (Exception error) when (error is not FormatException and not OutOfMemoryException)
        {
            throw new FormatException("invalid decoded quest startup section", error);
        }
    }
}
