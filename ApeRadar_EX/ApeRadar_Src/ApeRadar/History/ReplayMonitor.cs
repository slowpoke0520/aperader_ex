using ApeRadar.Models;
using ApeRadar.Utils;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApeRadar.History
{
    internal sealed class ReplayMonitor : IReplayMonitor
    {
        private static readonly TimeSpan MaximumRandomBattleDuration = TimeSpan.FromMinutes(20);
        private static readonly TimeSpan ResultPublicationBuffer = TimeSpan.FromMinutes(1);
        private readonly IHistoryRepository repository;
        private readonly IReplayParser parser;
        private readonly ConcurrentDictionary<string, CandidateState> candidates = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte> completedPaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource lifetime = new();
        private FileSystemWatcher? watcher;
        private Task? processingTask;
        private string replayDirectory = "";
        private int imported;
        private int skipped;
        private readonly SemaphoreSlim scanGate = new(1, 1);
        private int scanTicks;
        private volatile bool importPaused;

        public ReplayMonitor(IHistoryRepository repository, IReplayParser parser)
        {
            this.repository = repository;
            this.parser = parser;
        }

        public event EventHandler<ReplayImportProgress>? ImportProgressChanged;

        public ReplayImportProgress? Progress { get; private set; }

        public Task StartAsync(string gamePath, CancellationToken cancellationToken = default)
        {
            replayDirectory = string.IsNullOrWhiteSpace(gamePath) ? "" : Path.Combine(gamePath, "replays");
            return ScanAsync(false, cancellationToken);
        }

        public Task RetryFailedAsync(CancellationToken cancellationToken = default) => ScanAsync(true, cancellationToken);

        private async Task ScanAsync(bool retry, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
            var token = linked.Token;
            await scanGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // Directory enumeration and file attributes can block the UI on large or remote folders.
                await Task.Run(() =>
                {
                    if (!Directory.Exists(replayDirectory))
                    {
                        watcher?.Dispose();
                        watcher = null;
                        PublishProgress(directoryMissing: true);
                        return;
                    }
                    if (watcher == null)
                    {
                        watcher = new FileSystemWatcher(replayDirectory, "*.wowsreplay")
                        {
                            IncludeSubdirectories = true,
                            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
                        };
                        watcher.Created += OnReplayChanged;
                        watcher.Changed += OnReplayChanged;
                        watcher.Deleted += OnReplayDeleted;
                        watcher.Renamed += OnReplayRenamed;
                        watcher.Error += OnWatcherError;
                        watcher.EnableRaisingEvents = true;
                    }

                    // The processing loop already sorts candidates by modification time.
                    foreach (string path in Directory.EnumerateFiles(replayDirectory, "*.wowsreplay", SearchOption.AllDirectories))
                    {
                        token.ThrowIfCancellationRequested();
                        Queue(path, false, retry);
                    }
                    token.ThrowIfCancellationRequested();
                    if (retry)
                    {
                        foreach (string path in candidates.Keys)
                            if (!File.Exists(path)) candidates.TryRemove(path, out _);
                        importPaused = false;
                    }
                    processingTask ??= ProcessLoopAsync(lifetime.Token);
                    PublishProgress();
                }, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                watcher?.Dispose();
                watcher = null;
                LogUtils.WriteError("Could not scan the replay directory.", ex);
                PublishProgress(scanError: ex.Message);
            }
            finally { scanGate.Release(); }
        }

        public void CancelImport()
        {
            importPaused = true;
            PublishProgress();
        }

        private void OnReplayChanged(object sender, FileSystemEventArgs e)
        {
            Queue(e.FullPath, true);
            if (Progress?.Pending == 0) PublishProgress();
        }

        private void OnReplayRenamed(object sender, RenamedEventArgs e)
        {
            completedPaths.TryRemove(e.OldFullPath, out _);
            candidates.TryRemove(e.OldFullPath, out _);
            OnReplayChanged(sender, e);
        }

        private void OnReplayDeleted(object sender, FileSystemEventArgs e)
        {
            completedPaths.TryRemove(e.FullPath, out _);
            if (candidates.TryRemove(e.FullPath, out _)) PublishProgress();
        }
        private async void OnWatcherError(object sender, ErrorEventArgs e)
        {
            LogUtils.WriteError("Replay watcher missed an event; rescanning.", e.GetException());
            try { await ScanAsync(false, lifetime.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }

        private void Queue(string path, bool changed, bool retry = false)
        {
            if (changed) completedPaths.TryRemove(path, out _);
            if (completedPaths.ContainsKey(path)) return;
            candidates.AddOrUpdate(path,
                _ => new CandidateState(0, DateTime.MinValue, 0, false),
                (_, state) => changed ? state with { StableChecks = 0, Failed = false }
                    : retry && state.Failed ? state with { Failed = false } : state);
        }

        private async Task ProcessLoopAsync(CancellationToken cancellationToken)
        {
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(3));
            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (importPaused) continue;
                    if (++scanTicks >= 300)
                    {
                        scanTicks = 0;
                        await ScanAsync(false, cancellationToken).ConfigureAwait(false);
                    }
                    // Failed files stay available for an explicit retry or a file change, without
                    // reading their attributes on every three-second tick.
                    var ready = candidates.Where(item => !item.Value.Failed).Select(item => item.Key);
                    foreach (string path in ready.OrderBy(GetLastWriteTimeUtcSafe))
                    {
                        if (cancellationToken.IsCancellationRequested) return;
                        if (importPaused) break;
                        await TryProcessAsync(path, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        private async Task TryProcessAsync(string path, CancellationToken cancellationToken)
        {
            if (!candidates.TryGetValue(path, out CandidateState? state) || state == null || state.Failed) return;
            FileInfo info = new(path);
            if (!info.Exists)
            {
                if (candidates.TryRemove(path, out _)) PublishProgress();
                return;
            }
            bool unchanged = state.Length == info.Length && state.LastWriteUtc == info.LastWriteTimeUtc;
            int stableChecks = unchanged ? state.StableChecks + 1 : 0;
            var current = state with { Length = info.Length, LastWriteUtc = info.LastWriteTimeUtc, StableChecks = stableChecks };
            if (!candidates.TryUpdate(path, current, state)) return;
            state = current;
            if (stableChecks < 2 || !CanOpenExclusively(path)) return;

            bool completed = false;
            try
            {
                ReplayParseResult replay = await parser.ParseAsync(path, cancellationToken);
                if (replay.ErrorCode == "NotRandomBattle")
                {
                    Interlocked.Increment(ref skipped);
                    completed = true;
                    return;
                }
                if (await repository.HasReplayAsync(replay.FileHash, replay.ParserVersion, cancellationToken))
                {
                    Interlocked.Increment(ref skipped);
                    completed = true;
                    return;
                }

                replay.Server = ResolveServer();
                if (string.IsNullOrEmpty(replay.AccountId))
                    replay.AccountId = ResolveAccountId(replay.Server, replay.AccountName);
                BattleRecord? battle = await repository.FindDraftForReplayAsync(replay, cancellationToken);
                if (battle == null && replay.StartedAt.HasValue && !string.IsNullOrWhiteSpace(replay.AccountName) && !string.IsNullOrWhiteSpace(replay.ShipId))
                {
                    battle = new BattleRecord
                    {
                        BattleKey = replay.BattleKey,
                        StartedAt = replay.StartedAt.Value,
                        Server = replay.Server,
                        Mode = replay.Mode,
                        MapName = replay.MapName,
                        AccountId = replay.AccountId,
                        AccountName = replay.AccountName,
                        ShipId = replay.ShipId,
                        ShipName = ResolveShipName(replay.ShipId),
                        ShipType = ShipInfoUtils.TryGetShipTypeByID(replay.ShipId),
                        RosterSignature = replay.RosterSignature,
                        Completeness = BattleCompleteness.Pending
                    };
                    battle.Id = await repository.UpsertDraftAsync(battle, Array.Empty<BattlePlayerRecord>(), null, cancellationToken);
                }

                if (battle != null)
                {
                    await repository.CompleteFromReplayAsync(battle.Id, replay, path, cancellationToken);
                    if (!replay.HasCompleteMetrics && battle.Completeness != BattleCompleteness.Complete &&
                        await repository.GetPreBattleSnapshotAsync(battle.Id, cancellationToken) != null)
                    {
                        // Re-reading a failed file must not reset the retry count or resurrect an exhausted task.
                        var pending = await repository.GetPendingCheckAsync(battle.Id, cancellationToken);
                        if (pending?.LastError == "WaitingForBattleCompletion" ||
                            (pending == null && battle.ReplayHash != replay.FileHash))
                        {
                            await repository.AddOrUpdatePendingCheckAsync(new PendingResultCheck
                            {
                                BattleId = battle.Id,
                                NextAttemptAt = CalculateNextResultCheckAt(battle, replay, DateTimeOffset.UtcNow),
                                LastError = replay.ErrorCode
                            }, cancellationToken);
                        }
                    }
                    // The header may have identified a battle even if the parser rejected the replay.
                    if (replay.Status is ReplayParseStatus.Invalid or ReplayParseStatus.Unsupported) return;
                    Interlocked.Increment(ref imported);
                    completed = true;
                }
                else
                {
                    await repository.RecordReplayFailureAsync(replay, path, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                LogUtils.WriteError($"Replay import failed: {path}", ex);
            }
            finally
            {
                if (completed)
                {
                    completedPaths[path] = 0;
                    candidates.TryRemove(path, out _);
                }
                else if (!cancellationToken.IsCancellationRequested)
                    candidates.TryUpdate(path, state with { Failed = true }, state);
                PublishProgress();
            }
        }

        private static bool CanOpenExclusively(string path)
        {
            try
            {
                using FileStream _ = new(path, FileMode.Open, FileAccess.Read, FileShare.None);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static DateTimeOffset CalculateNextResultCheckAt(BattleRecord battle, ReplayParseResult replay, DateTimeOffset now)
        {
            bool battleIsStillRunning = replay.ErrorCode is "BattleNotFinished" or "BattleExitedAfterDeath";
            if (!battleIsStillRunning) return now.Add(ResultPublicationBuffer);

            DateTimeOffset notBefore = battle.StartedAt.Add(MaximumRandomBattleDuration).Add(ResultPublicationBuffer);
            return notBefore > now ? notBefore : now;
        }

        private static DateTime GetLastWriteTimeUtcSafe(string path)
        {
            try { return File.GetLastWriteTimeUtc(path); }
            catch { return DateTime.MaxValue; }
        }

        private static string ResolveServer()
        {
            string configured = Properties.Settings.Default.Server;
            if (!configured.Equals("AUTO", StringComparison.OrdinalIgnoreCase)) return configured;
            try
            {
                string log = Path.Combine(Properties.Settings.Default.GamePath, "profile", "clientrunner.log");
                return ServerExt.GetNameByServer(ServerExt.AutoDetectServer(log));
            }
            catch { return "AUTO"; }
        }

        private static string ResolveAccountId(string server, string accountName)
        {
            try
            {
                if (server != "AUTO" && PlayerIDCache.Default.TryGetID(ServerExt.GetServerByName(server), accountName, out string id)) return id;
            }
            catch { }
            return $"name:{accountName.ToLowerInvariant()}";
        }

        private static string ResolveShipName(string shipId)
        {
            try { return ShipInfoUtils.GetShipNameByID(shipId, LanguageExt.GetLanguageByName(Properties.Settings.Default.ShipNameLanguage)); }
            catch { return shipId; }
        }

        private void PublishProgress(bool directoryMissing = false, string? scanError = null)
        {
            var current = candidates.Values;
            int failed = current.Count(candidate => candidate.Failed);
            var progress = new ReplayImportProgress
        {
                Pending = current.Count - failed,
            Imported = imported,
            Skipped = skipped,
            Failed = failed,
                Paused = importPaused,
                DirectoryMissing = directoryMissing,
                ScanError = scanError
            };
            Progress = progress;
            ImportProgressChanged?.Invoke(this, progress);
        }

        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel();
            await scanGate.WaitAsync().ConfigureAwait(false);
            try { watcher?.Dispose(); }
            finally { scanGate.Release(); }
            if (processingTask != null)
            {
                try { await processingTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            lifetime.Dispose();
            if (parser is IDisposable disposable) disposable.Dispose();
        }

        private sealed record CandidateState(long Length, DateTime LastWriteUtc, int StableChecks, bool Failed);
    }
}
