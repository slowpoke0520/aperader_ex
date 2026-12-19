using ApeRadar.Utils;
using Xunit;

namespace ApeRadar.Tests;

public sealed class ArenaFileSearchTests
{
    private static readonly DateTimeOffset Stamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ScanRecursesAndDistinguishesManualRefreshFromUnchangedPolling()
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("ApeRadarArena-");
        try
        {
            string first = Path.Combine(temp.CreateSubdirectory("replays").FullName, "tempArenaInfo.json");
            string second = Path.Combine(temp.CreateSubdirectory(@"replays\child").FullName, "tempArenaInfo.json");
            File.WriteAllText(first, "{}");
            File.WriteAllText(second, "{}");
            File.SetLastWriteTimeUtc(first, Stamp.UtcDateTime);
            File.SetLastWriteTimeUtc(second, Stamp.AddMinutes(1).UtcDateTime);
            ArenaFileSearch search = new(() => temp.FullName, path => Task.Run(() => FileUtils.FindLatestArenaFile(path)));
            Assert.Equal(second, await search.GetLatestAsync(true));
            Assert.Empty(await search.GetLatestAsync(true));
            Assert.Equal(second, await search.GetLatestAsync(false));
            File.SetLastWriteTimeUtc(first, Stamp.AddMinutes(2).UtcDateTime);
            Assert.Equal(first, await search.GetLatestAsync(true));
            File.Delete(first);
            File.Delete(second);
            Assert.Empty(await search.GetLatestAsync(true));
            File.WriteAllText(first, "{}");
            File.SetLastWriteTimeUtc(first, Stamp.UtcDateTime);
            Assert.Equal(first, await search.GetLatestAsync(true));
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public async Task PollingDoesNotOverlapOrSupersedeManualRefresh()
    {
        TaskCompletionSource<(string, DateTimeOffset)> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int scans = 0;
        ArenaFileSearch search = new(() => "path", _ => ++scans == 1 ? pending.Task : Task.FromResult(("manual", Stamp)));
        Task<string> stale = search.GetLatestAsync(true);
        Assert.Empty(await search.GetLatestAsync(true));
        Assert.Equal(1, scans);
        Assert.Equal("manual", await search.GetLatestAsync(false));
        pending.SetResult(("old", Stamp.AddMinutes(-1)));
        Assert.Empty(await stale);
        Assert.Empty(await search.GetLatestAsync(true));
    }

    [Fact]
    public async Task ChangedPathOrClosedWindowDiscardsLateResults()
    {
        string path = "old";
        TaskCompletionSource<(string, DateTimeOffset)> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ArenaFileSearch search = new(() => path, _ => result.Task);
        var old = search.GetLatestAsync(true);
        path = "new";
        result.SetResult(("old", Stamp));
        Assert.Empty(await old);
        result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = search.GetLatestAsync(true);
        search.Invalidate();
        result.SetResult(("new", Stamp));
        Assert.Empty(await late);
        Assert.Equal("new", await search.GetLatestAsync(true));
        path = "third";
        result = new();
        result.SetResult(("third", Stamp.AddDays(-1)));
        Assert.Equal("third", await search.GetLatestAsync(true));
    }

    [Fact]
    public async Task MissingPathSkipsScanAndTransientErrorsDoNotBlockNextPoll()
    {
        int calls = 0;
        string path = "";
        ArenaFileSearch search = new(() => path, _ => ++calls switch
        {
            1 => throw new DirectoryNotFoundException(),
            2 => throw new UnauthorizedAccessException(),
            _ => Task.FromResult(("current", Stamp))
        });
        Assert.Empty(await search.GetLatestAsync(true));
        Assert.Equal(0, calls);
        path = "path";
        Assert.Empty(await search.GetLatestAsync(true));
        Assert.Empty(await search.GetLatestAsync(true));
        Assert.Equal("current", await search.GetLatestAsync(true));
    }
}
