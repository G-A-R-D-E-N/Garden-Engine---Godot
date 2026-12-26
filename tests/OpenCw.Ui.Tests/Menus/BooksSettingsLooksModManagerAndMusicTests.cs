using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Books;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Service;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests.Menus;

public sealed class BooksSettingsLooksModManagerAndMusicTests
{
    private sealed class MonoFont : IBookFont
    {
        public double BookFontWidth(BookStyle style, string text) => text.Length * 10;
        public double BookFontHeight(BookStyle style) => style.Size;
    }

    private sealed class MemoryStore : IFileStore
    {
        private readonly Dictionary<string, string> _files = new();
        public bool Exists(string name) => _files.ContainsKey(name);
        public string? ReadAllText(string name) => _files.GetValueOrDefault(name);
        public bool WriteAllText(string name, string contents) { _files[name] = contents; return true; }
    }

    [Fact]
    public void BooksKeyBindingsLooksHoldAndMusicLifecycleWorkCleanly()
    {
        var field = new SwfTextField(2, 2, 296, 468.95, 22, 0, "$Page");
        var book = BookModel.Create(new BookContent("[PAGEBREAK]\nSecond page text", 0, 0, 0), null, field, new MonoFont(), canTake: true);
        Assert.Equal(2, book.Pages.Count);
        Assert.Empty(book.PageLines());
        Assert.True(book.Turn(1));
        Assert.Equal("Second page text", Assert.Single(book.PageLines()).Text);

        var actions = new[] { new BindableAction("move.forward", "Forward", "General", KeyboardPrimary: "W"), new BindableAction("move.back", "Back", "General", KeyboardPrimary: "S") };
        var keys = new KeyBindingModel(actions, new MemoryStore());
        Assert.True(keys.BeginCapture("move.forward", InputDevice.Keyboard, BindingSlot.Primary));
        Assert.Equal(CaptureOutcome.Conflict, keys.Capture("S"));
        CaptureState? during = null;
        keys.Changed += () => during = keys.State;
        Assert.True(keys.Resolve(ConflictResolution.Swap));
        Assert.Equal(CaptureState.Idle, during);

        var catalog = new CharGenCatalog([], [], [], [], [], [], [], [], new Dictionary<FaceMorphRegion, IReadOnlyList<string>>());
        var looks = new LooksModeController(new CharacterCreatorController(catalog, CharGenAppearanceState.Default("male", "Nate", "m1")));
        looks.BeginHold();
        looks.HoldRepeat("Right", double.NaN);
        looks.HoldRepeat("Right", double.PositiveInfinity);
        looks.HoldRepeat("Right", 1e9);
        Assert.Equal(LooksMode.Start, looks.Mode);

        int plays = 0, exhausted = 0;
        Action? cb = null;
        var life = new MusicLifecycle<object>(2, _ => { plays++; return new object(); }, (_, f) => cb = f, (_, _) => { }, _ => { }, () => exhausted++);
        life.Start(0);
        life.Stop();
        cb!();
        Assert.Equal(1, plays);
        Assert.Equal(0, exhausted);
    }

    [Fact]
    public void CharGenPromptSettingsRevertAndModManagerBehaveCleanly()
    {
        var creator = new CharacterCreatorController();
        Assert.True(creator.SetPlayerName("CustomHero"));
        creator.NameModel.BeginEdit();
        creator.ResetToOpening();
        Assert.False(creator.NameModel.IsEditing);
        Assert.Equal(creator.Catalog.DefaultNameFor(creator.SelectedSex), creator.PlayerName);
        Assert.True(creator.TryConfirm());
        string? lockedEye = creator.SelectedEyePresetId;
        creator.SetEyePreset("eye.after.finish");
        Assert.Equal(lockedEye, creator.SelectedEyePresetId);

        var prompt = new TextPromptModel("Hello");
        prompt.SetComposition("kanji");
        prompt.ReplaceAll("Updated", 7);
        Assert.False(prompt.IsComposing);
        Assert.True(prompt.CanConfirm);

        var store = new MemoryStore();
        var settings = new SettingsModel(DefaultSettingDefs.All, store, revertSeconds: 10.0);
        var keys = new KeyBindingModel([new BindableAction("move.forward", "Forward", "General", KeyboardPrimary: "W")], store);
        var page = new SettingsPageModel(settings, keys);
        var row = page.Rows.First(r => r.IsBinding && r.Device == InputDevice.Keyboard);
        keys.BeginCapture(row.Action!.Id, InputDevice.Keyboard, BindingSlot.Primary);
        keys.Capture("F9");
        var risky = DefaultSettingDefs.All.First(d => d.Risky && d.Kind == SettingKind.Choice && d.Choices.Count > 1);
        settings.Set(risky.Id, SettingValue.Choice(risky.Choices.First(c => c.Id != settings.Value(risky.Id).Text).Id));
        settings.Apply();
        page.ClearBinding(row);
        Assert.Equal("F9", keys.Get(row.Action.Id, InputDevice.Keyboard, BindingSlot.Primary));
        Assert.Equal(0, page.ResetToDefaults(SettingCategory.Controls));

        var lib = new InMemoryModLibrary([
            new ModEntry("Fallout4.esm", ModKind.Master, true, "Data/Fallout4.esm", Array.Empty<string>(), 100, Mandatory: true),
            new ModEntry("CustomMod.esp", ModKind.Plugin, false, "Data/CustomMod.esp", ["fallout4.esm"], 12),
        ]);
        Assert.True(lib.IsEnabled("fallout4.esm"));
        var mods = new ModManagerModel(lib);
        Assert.True(mods.Focus("custommod.esp"));
        Assert.True(mods.ToggleSelected());
        Assert.True(mods.Apply());
    }
}
