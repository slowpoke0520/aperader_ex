using ApeRadar.Utils;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ApeRadar.History
{
    internal sealed class BattleTrackingCoordinator : IBattleTrackingCoordinator
    {
        // The first check is queued one minute after a replay becomes available.
        // These following gaps produce checks at roughly 1, 3, 7 and 15 minutes.
        private static readonly TimeSpan[] RetryDelays =
        {
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(8)
        };

        private readonly IHistoryRepository repository;
        private readonly ITrackedPlayerStatsProvider statsProvider;
        private readonly CancellationTokenSource lifetime = new();
        private Task? retryLoop;

        public BattleTrackingCoordinator(IHistoryRepository repository, IReplayMonitor replayMonitor, ITrackedPlayerStatsProvider statsProvider)
        {
            this.repository = repository;
            ReplayMonitor = replayMonitor;
            this.statsProvider = statsProvider;
        }

        public IReplayMonitor ReplayMonitor { get; }

        public async Task InitializeAsync(string gamePath, CancellationToken cancellationToken = default)
        {
            await repository.InitializeAsync(cancellationToken);
            await ReplayMonitor.StartAsync(gamePath, cancellationToken);
            retryLoop = RetryLoopAsync(lifetime.Token);
        }

        public async Task CapturePreBattleAsync(BattleRecord battle, IReadOnlyCollection<BattlePlayerRecord> players, ShipStatSnapshot? snapshot, CancellationToken cancellationToken = default)
        {
            try
            {
                snapshot ??= await statsProvider.GetCurrentShipStatsAsync(battle, cancellationToken);
            }
            catch (Exception ex) { LogUtils.WriteError("Unable to capture fresh pre-battle ship statistics.", ex); }

            long id = await repository.UpsertDraftAsync(battle, players, snapshot, cancellationToken);
            if (snapshot != null)
            {
                await repository.AddOrUpdatePendingCheckAsync(new PendingResultCheck
                {
                    BattleId = id,
                    Attempt = 0,
                    // A random battle can last up to 20 minutes. When no replay event is
                    // available, use that upper bound and begin the same retry sequence.
                    NextAttemptAt = battle.StartedAt.AddMinutes(21),
                    LastError = "WaitingForBattleCompletion"
                }, cancellationToken);
            }
        }

        private readonly SemaphoreSlim checkGate = new(1, 1);

        public Task<PendingCheckSummary> RetryPendingAsync(long? battleId = null, CancellationToken cancellationToken = default) =>
            CheckPendingAsync(manual: true, battleId, cancellationToken);

        internal Task<PendingCheckSummary> CheckDueAsync(CancellationToken cancellationToken = default) =>
            CheckPendingAsync(manual: false, null, cancellationToken);

        private async Task<PendingCheckSummary> CheckPendingAsync(bool manual, long? battleId, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
            CancellationToken token = linked.Token;
            if (!await checkGate.WaitAsync(0, token).ConfigureAwait(false))
                return new PendingCheckSummary(Busy: true);
            try
            {
                IReadOnlyList<PendingResultCheck> checks;
                if (battleId.HasValue)
                {
                    var single = await repository.GetPendingCheckAsync(battleId.Value, token).ConfigureAwait(false);
                    if (single == null) return default;
                    checks = new[] { single };
                }
                else
                {
                    var cutoff = manual ? DateTimeOffset.MaxValue : DateTimeOffset.UtcNow;
                    checks = await repository.GetDuePendingChecksAsync(cutoff, token).ConfigureAwait(false);
                }

                int updated = 0, waiting = 0, failed = 0, missing = 0;
                foreach (PendingResultCheck check in checks)
                {
                    token.ThrowIfCancellationRequested();
                    BattleRecord? battle = await repository.GetBattleAsync(check.BattleId, token).ConfigureAwait(false);
                    ShipStatSnapshot? before = await repository.GetPreBattleSnapshotAsync(check.BattleId, token).ConfigureAwait(false);
                    if (battle == null || before == null)
                    {
                        check.LastError = "MissingPreBattleSnapshot";
                        await repository.MarkPendingAttemptAsync(check, true, token).ConfigureAwait(false);
                        missing++;
                        continue;
                    }

                    ShipStatSnapshot? after;
                    try
                    {
                        after = await statsProvider.GetCurrentShipStatsAsync(battle, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        LogUtils.WriteError($"Post-battle statistics check failed for battle {check.BattleId}.", ex);
                        check.LastError = "NetworkError";
                        if (!manual) check.NextAttemptAt = DateTimeOffset.UtcNow.AddMinutes(15);
                        await repository.AddOrUpdatePendingCheckAsync(check, token).ConfigureAwait(false);
                        failed++;
                        continue;
                    }

                    token.ThrowIfCancellationRequested();
                    if (after != null && after.Battles > before.Battles)
                    {
                        await repository.ResolveFromApiAsync(battle.Id, before, after, token).ConfigureAwait(false);
                        updated++;
                        continue;
                    }

                    check.LastError = after == null ? "StatisticsUnavailable" : "StatisticsNotUpdated";
                    // A manual check must not consume the remaining automatic attempts, even during a battle.
                    if (!manual) check.Attempt++;
                    bool exhausted = !manual && check.Attempt >= RetryDelays.Length;
                    if (!manual && !exhausted) check.NextAttemptAt = DateTimeOffset.UtcNow.Add(RetryDelays[check.Attempt]);
                    await repository.MarkPendingAttemptAsync(check, exhausted, token).ConfigureAwait(false);
                    if (after == null || exhausted) failed++;
                    else waiting++;
                }
                return new PendingCheckSummary(updated, waiting, failed, missing);
            }
            finally { checkGate.Release(); }
        }

        private async Task RetryLoopAsync(CancellationToken cancellationToken)
        {
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(30));
            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    try { await CheckDueAsync(cancellationToken).ConfigureAwait(false); }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        LogUtils.WriteError("Could not process scheduled battle checks. Will retry on the next tick.", ex);
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel();
            if (retryLoop != null)
            {
                try { await retryLoop.ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            await ReplayMonitor.DisposeAsync().ConfigureAwait(false);
            lifetime.Dispose();
        }
    }
}
