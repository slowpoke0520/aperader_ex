using ApeRadar.History;
using Xunit;

namespace ApeRadar.Tests;

public sealed class ReplayMonitorTests
{
    [Fact]
    public async Task RescanAfterMissingFolder_ResumesInOrderAndClearsRecoveredFailures()
    {
        using EncounterTestHistory fixture = new();
        string game = Path.GetDirectoryName(fixture.Repository.DatabasePath)!;
        var parser = new PausingParser();
        await using var monitor = new ReplayMonitor(fixture.Repository, parser);
        parser.Pause = monitor.CancelImport;
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.ImportProgressChanged += (_, progress) =>
        {
            if (progress is { Paused: true, Failed: 1, Pending: 1 }) paused.TrySetResult();
            if (progress is { Paused: false, Pending: 0, Skipped: 1, Imported: 1 }) done.TrySetResult();
        };
        await monitor.StartAsync(game);
        Assert.True(monitor.Progress?.DirectoryMissing);
        string folder = Directory.CreateDirectory(Path.Combine(game, "replays", "archive")).FullName;
        string old = Path.Combine(folder, "older.wowsreplay");
        string recent = Path.Combine(folder, "newer.wowsreplay");
        await File.WriteAllTextAsync(recent, "second");
        await File.WriteAllTextAsync(old, "first");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-2));
        await monitor.RetryFailedAsync();
        Assert.Equal(2, monitor.Progress!.Pending);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(25));
        Assert.Equal(old, Assert.Single(parser.Files));
        Assert.Equal(2, monitor.Progress.Total);
        Assert.False(await fixture.Repository.HasReplayAsync("retry-hash", "test"));

        await monitor.RetryFailedAsync();
        Assert.False(monitor.Progress.Paused);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(25));
        Assert.Equal(0, monitor.Progress.Failed);
        Assert.Equal(2, monitor.Progress.Total);
        Assert.Equal(new[] { old, old, recent }, parser.Files);
        await monitor.RetryFailedAsync();
        Assert.Equal(0, monitor.Progress.Pending);
        Assert.Equal(1, monitor.Progress.Skipped);
        Assert.True(await fixture.Repository.HasReplayAsync("retry-hash", "test"));
        var battle = Assert.Single(await fixture.Repository.GetBattlesAsync(new HistoryQuery()));
        Assert.Equal(42_000, battle.Damage);
    }

    private sealed class PausingParser : IReplayParser
    {
        public Action? Pause { get; set; }
        public List<string> Files { get; } = new();
        private readonly DateTimeOffset started = DateTimeOffset.UtcNow.AddHours(-2);
        public string ParserVersion => "test";
        public Task<ReplayParseResult> ParseAsync(string path, CancellationToken cancellationToken = default)
        {
            Files.Add(path);
            if (Files.Count == 3) return Task.FromResult(new ReplayParseResult { ErrorCode = "NotRandomBattle" });
            bool unsupported = Files.Count == 1;
            if (unsupported) Pause!();
            return Task.FromResult(new ReplayParseResult
            {
                Status = unsupported ? ReplayParseStatus.Unsupported : ReplayParseStatus.Parsed,
                Source = unsupported ? BattleMetricSource.MetadataOnly : BattleMetricSource.ReplayExact,
                ErrorCode = unsupported ? "ReplayVersionUnsupported" : "", ParserVersion = ParserVersion,
                StartedAt = started, Mode = "random", FileHash = "retry-hash", BattleKey = "test-replay",
                AccountId = "123456", AccountName = "Tester", ShipId = "101", MapName = "test",
                Result = unsupported ? BattleResult.Unknown : BattleResult.Win,
                Damage = unsupported ? null : 42_000, Frags = unsupported ? null : 2
            });
        }
    }

    [Fact]
    public void EarlyExitAfterDeath_WaitsUntilBattleCanActuallyFinishBeforeApiCheck()
    {
        DateTimeOffset started = new(2026, 9, 11, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset exited = started.AddMinutes(7);
        BattleRecord battle = new() { StartedAt = started };
        ReplayParseResult replay = new() { ErrorCode = "BattleExitedAfterDeath", ExitedAfterDeath = true };

        DateTimeOffset next = ReplayMonitor.CalculateNextResultCheckAt(battle, replay, exited);

        Assert.Equal(started.AddMinutes(21), next);
    }

    [Fact]
    public void OldIncompleteReplay_CanBeCheckedImmediatelyBecauseBattleMustBeOver()
    {
        DateTimeOffset started = new(2026, 9, 11, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset imported = started.AddHours(1);
        BattleRecord battle = new() { StartedAt = started };
        ReplayParseResult replay = new() { ErrorCode = "BattleNotFinished" };

        DateTimeOffset next = ReplayMonitor.CalculateNextResultCheckAt(battle, replay, imported);

        Assert.Equal(imported, next);
    }
}
