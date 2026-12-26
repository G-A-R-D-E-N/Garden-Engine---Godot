using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

internal sealed class MovedReferenceSaveSection(IWorldStoreSaveProvider stores) : IWorldStoreSaveProvider
{
    public int PlayerLevel => stores.PlayerLevel;

    public void EnsureExperienceCurve() => stores.EnsureExperienceCurve();

    public void WriteSections(double nowSeconds, IDictionary<string, byte[]> sections)
    {
        stores.WriteSections(nowSeconds, sections);
        foreach (var (name, payload) in MovedReferences.Current.Sections()) sections[name] = payload;
    }

    public void ValidateSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        stores.ValidateSections(sections);
        MovedReferences.NewRows().Validate(sections);
    }

    public Action CaptureShaderRollback() => stores.CaptureShaderRollback();

    public Dictionary<string, byte[]> CaptureSections(double nowSeconds)
    {
        var sections = stores.CaptureSections(nowSeconds);
        foreach (var (name, payload) in MovedReferences.Current.Sections()) sections[name] = payload;
        return sections;
    }

    public void ApplySections(IReadOnlyDictionary<string, byte[]> sections, double nowSeconds)
    {
        stores.ApplySections(sections, nowSeconds);
        MovedReferences.Current.Apply(sections);
    }

    public bool HasAutosaveContent(double nowSeconds) =>
        !MovedReferences.Current.IsEmpty || stores.HasAutosaveContent(nowSeconds);

    public void ResetForNewGame()
    {
        stores.ResetForNewGame();
        MovedReferences.Current.Clear();
    }
}
