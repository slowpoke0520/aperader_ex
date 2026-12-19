using ApeRadar.Controls;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ApeRadar;

partial class MainWindow
{
    private Player? retryPlayer;

    private void NotificationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is { Count: > 0 } && DataGridNotificationMessages.IsVisible)
            DataGridNotificationMessages.ScrollIntoView(e.NewItems[0]);
    }

    private void RecoverySettings_Click(object sender, RoutedEventArgs e) => OpenSettings(RosterStatus.Destination);
    private void RecoverRoster_Click(object sender, RoutedEventArgs e) => RecoverRoster();

    private async void RecoverRoster()
    {
        if (!RosterStatus.NeedsRecovery || !BtnRefresh.IsEnabled) return;
        if (RosterStatus.Destination == SettingsDestination.GamePath) BtnOpen_Click(BtnOpen, new RoutedEventArgs());
        else if (RosterStatus.State == RosterLoadState.Partial && DataContext is Battlefield battle &&
                 (retryPlayer != null || battle.Allies.Concat(battle.Enemies).Any(p => p.Availability.IsPartial)))
            RefreshPlayer(retryPlayer);
        else if (retryFilename.Length > 0) await ReadPlayersListAndGetDataFromServer(retryFilename, forceRefresh: true);
    }

    private static string FailureReasonKey(ApiFailureKind kind) => kind switch
    {
        ApiFailureKind.RateLimited => "RosterRateLimited",
        ApiFailureKind.Network => "RosterNetworkFailure",
        ApiFailureKind.Timeout => "RosterTimedOut",
        ApiFailureKind.Server => "RosterServiceUnavailable",
        ApiFailureKind.Unauthorized => "RosterAccessDenied",
        ApiFailureKind.InvalidResponse => "NotificationMessageJsonError",
        ApiFailureKind.NotFound => "RosterNoMatch",
        _ => "RosterStatusPartial"
    };

    private void ReportRosterIssue(string key, SettingsDestination destination, string? reasonKey = null)
    {
        RosterStatus.Set(RosterLoadState.Failed, key, reasonKey, destination);
        NotificationMessageUtils.CreateMessage(MessageType.ERROR, RosterStatus.Reason);
    }

    private void ReportRosterLoadFailure(Exception exception)
    {
        LogUtils.WriteError("Roster load failed.", exception);
        switch (exception)
        {
            case FileNotFoundException or DirectoryNotFoundException:
                ReportRosterIssue("RosterFileMissing", SettingsDestination.GamePath);
                break;
            case UnauthorizedAccessException:
                ReportRosterIssue("RosterFileAccess", SettingsDestination.GamePath);
                break;
            case { Message: "FileFormatIncorrect" }:
                ReportRosterIssue("NotificationMessageFileError", SettingsDestination.GamePath);
                break;
            case { Message: "ServerAutoDetectionFailed" }:
                ReportRosterIssue("NotificationMessageServerAutoDetectionFailed", SettingsDestination.General);
                break;
            default:
                var reason = exception switch
                {
                    NetworkRequestException network => FailureReasonKey(network.FailureKind),
                    { Message: "HttpRequestFailed" } => FailureReasonKey(ApiFailureKind.Network),
                    { Message: "JsonStringNotValid" } => FailureReasonKey(ApiFailureKind.InvalidResponse),
                    _ => "NotificationMessageOtherError"
                };
                ReportRosterIssue("RosterStatusFailed", SettingsDestination.DataSource, reason);
                break;
        }
    }

    private void SetRosterStatus(BattleRosterLoadResult result, string successKey = "NotificationMessageDataRetrieved")
    {
        if (!result.IsPartial)
        {
            RosterStatus.Set(RosterLoadState.Complete, "RosterStatusComplete");
            NotificationMessageUtils.CreateMessage(MessageType.INFO, (string)FindResource(successKey));
            return;
        }

        int missing = result.Players.Count(p => p.Availability.IsPartial);
        bool retryMissing = !result.IsFailed && missing > 0;
        string message = result.IsFailed ? "RosterStatusFailed" : retryMissing ? "RosterPlayersMissing" : "RosterStatusPartial";
        string? reason = result.Failures.Count > 0 ? FailureReasonKey(result.Failures[0])
            : result.Players.Any(p => p.IsDataStale) ? "RosterKeptCache"
            : result.IsFailed || result.Players.Count == 0 ? "RosterNoMatch" : null;
        RosterStatus.Set(result.IsFailed ? RosterLoadState.Failed : RosterLoadState.Partial, message, reason,
            actionKey: retryMissing ? "RosterRetryMissing" : null, missing: retryMissing ? missing : null);
        if (successKey == "RosterPlayerUpdated")
            NotificationMessageUtils.CreateMessage(MessageType.INFO, (string)FindResource(successKey));
        NotifyRosterFailure();
    }

    private void NotifyRosterFailure()
    {
        string text = RosterStatus.Text;
        string reason = RosterStatus.Reason;
        NotificationMessageUtils.CreateMessage(MessageType.ERROR, reason == text ? text : $"{text} {reason}");
    }

    private async Task ApplyBackgroundRefreshAsync(Task<RosterRefreshResult?> task, Battlefield battlefield, long generation)
    {
        try
        {
            var refresh = await task;
            if (refresh == null || generation != rosterUiGeneration || !ReferenceEquals(DataContext, battlefield)) return;
            if (refresh.UpdatedCount > 0)
            {
                UpdateRosterStatistics(battlefield, refresh.RosterResult, "NotificationMessageBackgroundUpdateComplete");
                return;
            }
            string cause = refresh.RosterResult.Failures.Count == 0 ? "" : FailureReasonKey(refresh.RosterResult.Failures[0]);
            ReportCachedFailure(cause);
        }
        catch (Exception ex)
        {
            if (generation != rosterUiGeneration) return;
            LogUtils.WriteError("Background data refresh failed.", ex);
            ReportCachedFailure(ex is NetworkRequestException network ? FailureReasonKey(network.FailureKind) : "");
        }
        finally
        {
            if (generation == rosterUiGeneration) SetPlayerRetryEnabled(BtnRefresh.IsEnabled && !RosterStatus.IsBusy);
        }
    }

    private void ReportCachedFailure(string causeKey)
    {
        RosterStatus.Set(RosterLoadState.Partial, "RosterKeptCache", causeKey, actionKey: "RosterRetryMissing");
        NotificationMessageUtils.CreateMessage(MessageType.ERROR, RosterStatus.Reason);
    }

    private void SetPlayerRetryEnabled(bool enabled)
    {
        PlayerDetailCardContent.RetryPlayerButton.IsEnabled = enabled;
        DashboardView.PlayerDetailCardContent.RetryPlayerButton.IsEnabled = enabled;
    }

    private async void RefreshPlayer(Player? player)
    {
        if (!BtnRefresh.IsEnabled || RosterStatus.IsBusy || DataContext is not Battlefield battle) return;
        var entries = battle.Allies.Concat(battle.Enemies)
            .Where(p => p.CanRefreshData && (player == null ? p.Availability.IsPartial : ReferenceEquals(player, p)))
            .Select(p => p.Identity).ToArray();
        if (entries.Length == 0) return;
        ClosePlayerDetail();
        DashboardView.CloseTransientUi();
        using var cancellation = new CancellationTokenSource();
        playerRefresh = cancellation;
        SetRosterInputEnabled(false);
        RosterStatus.Set(RosterLoadState.Refreshing, player == null ? "RosterCheckingMissing" : "RosterCheckingPlayer");
        retryPlayer = player;
        try
        {
            var command = RosterLoadSettings.Capture(retryFilename, forceRefresh: true, WatchListPath);
            var refresh = await rosterLoadUseCase.RefreshPlayersAsync(battle, currentBattleID, entries, command, cancellation.Token);
            if (cancellation.IsCancellationRequested || !ReferenceEquals(DataContext, battle)) return;
            var result = refresh.RosterResult;
            if (refresh.UpdatedCount == 0)
            {
                if (player != null) ReportPlayerFailure(result.Failures.FirstOrDefault());
                else SetRosterStatus(result);
                return;
            }
            retryPlayer = null;
            if (refresh.WatchListUnavailable) SetWatchAvailability(false);
            if (refresh.EncounterMarkersAvailable is bool available) SaveRecentBattle(result.Players, available);
            UpdateRosterStatistics(battle, result, player == null ? "NotificationMessageDataRetrieved" : "RosterPlayerUpdated");
        }
        catch (Exception ex)
        {
            if (cancellation.IsCancellationRequested) return;
            LogUtils.WriteError("Player refresh failed.", ex);
            var kind = ex is NetworkRequestException network ? network.FailureKind : ApiFailureKind.Unknown;
            if (player != null) ReportPlayerFailure(kind);
            else ReportCachedFailure(FailureReasonKey(kind));
        }
        finally
        {
            if (ReferenceEquals(playerRefresh, cancellation))
            {
                playerRefresh = null;
                if (!cancellation.IsCancellationRequested) SetRosterInputEnabled(true);
            }
        }
    }

    private void ReportPlayerFailure(ApiFailureKind failure)
    {
        string? reason = failure is ApiFailureKind.None or ApiFailureKind.Unknown ? null : FailureReasonKey(failure);
        RosterStatus.Set(RosterLoadState.Partial, "RosterPlayerFailed", reason, actionKey: "RosterRetryPlayer");
        NotifyRosterFailure();
    }

    private void UpdateRosterStatistics(Battlefield battle, BattleRosterLoadResult result, string successKey)
    {
        currentDashboardMetadata = currentDashboardMetadata with
        {
            UpdatedAt = DateTimeOffset.Now,
            Source = result.Provider == currentDashboardMetadata.Source ? result.Provider : null
        };
        var updated = new Battlefield(battle.BattleType, battle.BattleStartTime, result.Players.ToList());
        RosterSelection.Preserve(() => ApplyBattlefieldToUI(updated), AllyRoster, EnemyRoster);
        if (runtimeEnabled) statsCache.Save();
        SetRosterStatus(result, successKey);
    }
}
