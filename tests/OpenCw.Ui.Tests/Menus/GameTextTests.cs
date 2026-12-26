using OpenCommonwealth.Services;
using Xunit;

namespace OpenCw.Ui.Tests
{

[CollectionDefinition(nameof(MenuGameTextTests), DisableParallelization = true)]
public class GameTextCollection;

[Collection(nameof(MenuGameTextTests))]
public class MenuGameTextTests
{
    [Fact]
    public void Prompts_use_the_games_own_text_and_fall_back_when_it_is_missing()
    {
        GameText.Lookup = setting => setting == "sTake" ? "Prendre" : null;
        try
        {
            var prompt = ActivationPrompt.For([], "Pistol", "node", FurnitureUse.None, new(BaseType: "Weapon"))!.Value;
            Assert.Equal("Prendre", prompt.Verb);
            Assert.Equal("Steal", ActivationPrompt.For([], "Pistol", "node", FurnitureUse.None, new(BaseType: "Weapon", Stolen: true))!.Value.Verb);
        }
        finally
        {
            GameText.Lookup = null;
        }
    }
}
}
