using System.Text.Json;
using Xunit;

namespace SimpleFileServer.Tests;

public sealed class SharedFolderStoreTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    private SharedFolderStore Reopen() => new(Path.Combine(_temp.FullName, "settings"));

    [Fact]
    public void RemembersSelectionAndKeepsAliasesAfterRemoval()
    {
        Assert.Empty(Reopen().Load());
        var first = SharedRoot.Create(_temp.CreateSubdirectory("Docs").FullName, [])!;
        var second = SharedRoot.Create(_temp.CreateSubdirectory("Other/Docs").FullName, [first])!;
        Reopen().Save([first, second]);
        Assert.Equal(new[] { first, second }, Reopen().Load());

        Reopen().Save([second]);
        Assert.Equal("Docs (2)", Assert.Single(Reopen().Load()).Name);
        Reopen().Save([]);
        Assert.Empty(Reopen().Load());
    }

    [Fact]
    public void OfflineFolderIsRememberedButStillCheckedBeforeSharing()
    {
        var folder = _temp.CreateSubdirectory("Offline");
        var root = SharedRoot.Create(folder.FullName, [])!;
        Reopen().Save([root]);
        folder.Delete();
        var restored = Assert.Single(Reopen().Load());
        Assert.Equal(root, restored);
        Assert.Throws<DirectoryNotFoundException>(() => restored.Open());
    }

    [Fact]
    public void InvalidSettingsAreRejectedAndCanBeReplaced()
    {
        var directory = _temp.CreateSubdirectory("settings");
        File.WriteAllText(Path.Combine(directory.FullName, "shares.json"), "[");
        Assert.Throws<JsonException>(() => Reopen().Load());
        Reopen().Save([new SharedRoot("..", _temp.FullName)]);
        Assert.Throws<InvalidDataException>(() => Reopen().Load());
        Reopen().Save([]);
        Assert.Empty(Reopen().Load());
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
