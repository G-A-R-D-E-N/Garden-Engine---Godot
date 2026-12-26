using LibGit2Sharp;
using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public class GitFetchScopeTests
{
    static readonly Signature Sig = new("t", "t@example.com", DateTimeOffset.Now);

    [Fact]
    public void SourceCheckDownloadsOnlyMain()
    {
        using var t = new TempDir();
        string origin = Path.Combine(t.Path, "origin");
        string work = Path.Combine(t.Path, "work");
        Repository.Init(origin);
        using (var o = new Repository(origin))
        {
            Commit(o, origin, "a.txt");
            if (o.Head.FriendlyName != "main") o.Branches.Rename(o.Head, "main");
        }
        Repository.Clone(origin, work, new CloneOptions { BranchName = "main" });
        ObjectId side;
        using (var o = new Repository(origin))
        {
            Commands.Checkout(o, o.CreateBranch("side"));
            side = Commit(o, origin, "b.txt").Id;
        }

        var s = new GitService(work, origin).CheckSource();

        Assert.Equal(GitService.RemoteReachability.Ok, s.Reach);
        using var r = new Repository(work);
        Assert.Null(r.Lookup(side));
    }

    static Commit Commit(Repository repo, string dir, string file)
    {
        File.WriteAllText(Path.Combine(dir, file), file);
        Commands.Stage(repo, file);
        return repo.Commit(file, Sig, Sig);
    }
}
