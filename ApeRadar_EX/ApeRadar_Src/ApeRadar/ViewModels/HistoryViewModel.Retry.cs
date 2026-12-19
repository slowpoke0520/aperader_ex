using ApeRadar.History;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ApeRadar.ViewModels
{
    internal sealed partial class HistoryViewModel
    {
        private PendingResultCheck? pendingCheck;
        private CancellationTokenSource? checkCancellation;
        private CancellationTokenSource? scanCancellation;
        private ReplayImportProgress? replay;

        public bool CanScanReplays => scanCancellation == null;
        public bool ReplayPathProblem => replay is { DirectoryMissing: true } or { ScanError: not null };
        public bool CanPauseReplay => CanScanReplays && !ReplayPathProblem && replay is { Paused: false, Pending: > 0 };
        public bool ShowReplayRetry => CanScanReplays && (ReplayPathProblem || replay is { Paused: true } or { Failed: > 0, Pending: 0 });
        public string ReplayRetryLabel => replay?.Paused == true && !ReplayPathProblem
            ? Resource("HistoryResumeImport", "Resume import") : Resource("HistoryRetryReplay", "Rescan replays");
        public string ReplayStatus { get; private set; } = "";
        public string ReplayInfo => replay?.ScanError ?? ReplayStatus;
        public bool ShowReplayStatus => ReplayStatus.Length > 0;

        public async Task RetryFailedReplaysAsync()
        {
            if (!CanScanReplays) return;
            using var cancellation = new CancellationTokenSource();
            scanCancellation = cancellation;
            var monitor = coordinator.ReplayMonitor;
            UpdateReplayProgress(null);
            try { await monitor.RetryFailedAsync(cancellation.Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested || !ReferenceEquals(monitor, coordinator.ReplayMonitor)) { }
            finally
            {
                scanCancellation = null;
                UpdateReplayProgress(coordinator.ReplayMonitor.Progress, manual: !cancellation.IsCancellationRequested);
            }
        }

        public void PauseReplayImport()
        {
            if (!CanPauseReplay) return;
            coordinator.ReplayMonitor.CancelImport();
        }

        private void ReplayMonitor_ImportProgressChanged(object? sender, ReplayImportProgress e)
        {
            void Apply()
            {
                if (!ReferenceEquals(replay, e) && ReferenceEquals(sender, coordinator.ReplayMonitor) &&
                    ReferenceEquals(e, coordinator.ReplayMonitor.Progress))
                    UpdateReplayProgress(e);
            }
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) Apply();
            else dispatcher.BeginInvoke(Apply);
        }

        private void UpdateReplayProgress(ReplayImportProgress? progress, bool manual = false)
        {
            replay = progress;
            ReplayStatus = progress switch
            {
                _ when !CanScanReplays => Resource("HistoryScanning", "Scanning the replay directory…"),
                null => "",
                { DirectoryMissing: true } => Resource("HistoryReplayPathMissing", "Replay folder not found. Check your game path."),
                { ScanError: not null } => Resource("HistoryScanFailed", "Cannot read replays. Check the folder and its permissions."),
                { Paused: true } => Resource("HistoryImportPaused", "Replay import paused."),
                { Pending: 0, Failed: 0 } when manual => Resource("HistoryReplayNothingPending", "No replays waiting for import."),
                { Total: 0 } => "",
                _ => string.Format(Resource("HistoryImportProgress", "Replays {0}/{1} · imported {2} · skipped {3} · failed {4}"),
                    progress.Processed, progress.Total, progress.Imported, progress.Skipped, progress.Failed)
            };
            OnPropertyChanged(nameof(ReplayStatus));
            OnPropertyChanged(nameof(ReplayInfo));
            OnPropertyChanged(nameof(ShowReplayStatus));
            OnPropertyChanged(nameof(ReplayPathProblem));
            OnPropertyChanged(nameof(CanScanReplays));
            OnPropertyChanged(nameof(CanPauseReplay));
            OnPropertyChanged(nameof(ShowReplayRetry));
            OnPropertyChanged(nameof(ReplayRetryLabel));
        }

        public bool CanRetryPending => !IsBusy && checkCancellation == null;
        public bool HasPendingCheck => pendingCheck != null;
        public bool ShowDataSourceAction => pendingCheck?.LastError is "NetworkError" or "StatisticsUnavailable";
        public string PendingCheckCode => pendingCheck?.LastError ?? "";
        public string PendingCheckText
        {
            get
            {
                if (pendingCheck == null) return "";
                string reason = pendingCheck.LastError switch
                {
                    "NetworkError" => Resource("HistoryCheckNetwork", "Could not reach the service"),
                    "StatisticsUnavailable" => Resource("HistoryCheckUnavailable", "Ship stats unavailable"),
                    "StatisticsNotUpdated" => Resource("HistoryCheckUnchanged", "Ship stats have not updated yet"),
                    "WaitingForBattleCompletion" or "BattleNotFinished" or "BattleExitedAfterDeath" =>
                        Resource("HistoryCheckWaiting", "Waiting for the battle to finish"),
                    _ => Resource("HistoryCheckQueued", "Waiting for battle results")
                };
                var next = pendingCheck.NextAttemptAt.ToLocalTime();
                string schedule = next > DateTimeOffset.Now
                    ? string.Format(Resource("HistoryCheckNext", "Next check at {0:MM-dd HH:mm}"), next)
                    : Resource("HistoryCheckDue", "Automatic check due");
                return reason + " · " + schedule;
            }
        }

        private void SetPendingCheck(PendingResultCheck? value)
        {
            if (ReferenceEquals(pendingCheck, value)) return;
            pendingCheck = value;
            OnPropertyChanged(nameof(HasPendingCheck));
            OnPropertyChanged(nameof(ShowDataSourceAction));
            OnPropertyChanged(nameof(PendingCheckText));
            OnPropertyChanged(nameof(PendingCheckCode));
        }

        public Task RetryPendingAsync() => CheckResultsAsync(null);

        public Task RetrySelectedBattleAsync() =>
            IsBattleDetailOpen && pendingCheck != null && pendingCheck.BattleId == SelectedBattle?.Battle.Id
                ? CheckResultsAsync(pendingCheck.BattleId) : Task.CompletedTask;

        private async Task CheckResultsAsync(long? battleId)
        {
            if (!CanRetryPending) return;
            using var cancellation = new CancellationTokenSource();
            checkCancellation = cancellation;
            OnPropertyChanged(nameof(CanRetryPending));
            StatusText = Resource("HistoryChecking", "Checking battle results…");
            try
            {
                PendingCheckSummary outcome = await coordinator.RetryPendingAsync(battleId, cancellation.Token);
                if (cancellation.IsCancellationRequested) return;
                if (outcome.Busy)
                {
                    StatusText = Resource("HistoryCheckBusy", "A check is already running. Please try again shortly.");
                    return;
                }

                // Do not reset the page or discard edits for a result that has not changed.
                if (outcome.Updated > 0 || outcome.MissingSnapshot > 0 || (battleId.HasValue && outcome == default))
                {
                    if (IsBusy) return;
                    await ReloadAsync();
                    if (RecordsLoadFailed || IsBusy || cancellation.IsCancellationRequested) return;
                    await LoadSessionsAsync();
                }
                else if (pendingCheck is { } visible && (!battleId.HasValue || battleId == visible.BattleId))
                {
                    var latest = await repository.GetPendingCheckAsync(visible.BattleId, cancellation.Token);
                    if (ReferenceEquals(visible, pendingCheck)) SetPendingCheck(latest);
                }
                if (!cancellation.IsCancellationRequested) StatusText = DescribeChecks(outcome);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            finally
            {
                checkCancellation = null;
                OnPropertyChanged(nameof(CanRetryPending));
            }
        }

        private static string DescribeChecks(PendingCheckSummary outcome)
        {
            if (outcome == default) return Resource("HistoryCheckEmpty", "No battles waiting for a check.");
            List<string> parts = new();
            if (outcome.Updated > 0) parts.Add(string.Format(Resource("HistoryCheckUpdated", "Updated {0}"), outcome.Updated));
            if (outcome.Waiting > 0) parts.Add(string.Format(Resource("HistoryCheckStillWaiting", "Still waiting {0}"), outcome.Waiting));
            if (outcome.Failed > 0) parts.Add(string.Format(Resource("HistoryCheckFailed", "Failed {0}, automatic checks retained"), outcome.Failed));
            if (outcome.MissingSnapshot > 0) parts.Add(string.Format(Resource("HistoryCheckMissing", "Missing pre-battle data {0}"), outcome.MissingSnapshot));
            return string.Join(" · ", parts);
        }
    }
}
