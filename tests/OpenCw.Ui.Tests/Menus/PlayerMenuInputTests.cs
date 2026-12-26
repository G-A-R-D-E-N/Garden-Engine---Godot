using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Settings;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PlayerMenuInputTests
{
    [Fact]
    public void FavouritesCrossUsesAKeyNoGameplayActionHolds()
    {
        var key = FavouritesCrossModel.OpenKey.ToString();

        Assert.DoesNotContain(DefaultBindableActions.All,
            action => action.KeyboardPrimary == key || action.KeyboardSecondary == key);
    }

    [Fact]
    public void SaveFavouritesSurviveANewStore()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            Assert.Empty(new FileFavouriteStore(path).Load());
            new FileFavouriteStore(path).Save(new[] { "quicksave", "autosave1" });
            Assert.Equal(new[] { "autosave1", "quicksave" }, new FileFavouriteStore(path).Load().Order());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Favourites_that_could_not_be_read_are_not_overwritten()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            File.WriteAllLines(path, new[] { "quicksave" });
            var store = new FileFavouriteStore(path);

            var list = new MenuList<string>(new[] { "autosave1" }, key => key, key => key, store: new LockedOnLoad(store, path));
            Assert.False(list.ToggleFavouriteCurrent());

            Assert.False(list.IsFavourite("autosave1"));
            Assert.Equal(new[] { "quicksave" }, File.ReadAllLines(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_favourites_file_that_cannot_be_read_is_never_written_over()
    {
        var path = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = new FileFavouriteStore(path);
            Assert.Empty(store.Load());

            Assert.Throws<IOException>(() => store.Save(new[] { "autosave1" }));

            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            Directory.Delete(path);
            File.Delete(path + ".tmp");
        }
    }

    [Fact]
    public void A_favourite_that_cannot_be_written_is_not_kept()
    {
        var path = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var list = new MenuList<string>(new[] { "autosave1" }, key => key, key => key, store: new FileFavouriteStore(path));

            Assert.False(list.ToggleFavouriteCurrent());

            Assert.False(list.IsFavourite("autosave1"));
        }
        finally
        {
            Directory.Delete(path);
        }
    }

    private sealed class LockedOnLoad(FileFavouriteStore store, string path) : IFavouriteStore
    {
        public IReadOnlyCollection<string> Load()
        {
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                return store.Load();
        }

        public void Save(IReadOnlyCollection<string> keys) => store.Save(keys);
    }
}
