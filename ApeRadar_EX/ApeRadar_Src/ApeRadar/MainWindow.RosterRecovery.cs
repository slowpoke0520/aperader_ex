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

    private string FailureReason(ApiFailureKind kind) => (string)FindResource(kind switch
    {
        ApiFailureKind.RateLimited => "RosterRateLimited",
        ApiFailureKind.Network => "RosterNetworkFailure",
        ApiFailureKind.Timeout => "RosterTimedOut",
        ApiFailureKind.Server => "RosterServiceUnavailable",
        ApiFailureKind.Unauthorized => "RosterAccessDenied",
        ApiFailureKind.InvalidResponse => "NotificationMessageJsonError",
        ApiFailureKind.NotFound => "RosterNoMatch",
        _ => "RosterStatusPartial"
    });

    private void ReportRosterIssue(string key, SettingsDestination destination, string? reason = null)
    {
        var text = (string)FindResource(key);
        RosterStatus.Set(RosterLoadState.Failed, text, reason, destination);
        NotificationMessageUtils.CreateMessage(MessageType.ERROR, reason ?? text);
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
                    NetworkRequestException network => FailureReason(network.FailureKind),
                    { Message: "HttpRequestFailed" } => FailureReason(ApiFailureKind.Network),
                    { Message: "JsonStringNotValid" } => FailureReason(ApiFailureKind.InvalidResponse),
                    _ => (string)FindResource("NotificationMessageOtherError")
                };
                ReportRosterIssue("RosterStatusFailed", SettingsDestination.DataSource, reason);
                break;
        }
    }

    private void SetRosterStatus(BattleRosterLoadResult result, string successKey = "NotificationMessageDataRetrieved")
    {
        if (!result.IsPartial)
        {
            RosterStatus.Set(RosterLoadState.Complete, (string)FindResource("RosterStatusComplete"));
            NotificationMessageUtils.CreateMessage(MessageType.INFO, (string)FindResource(successKey));
            return;
        }

        int missing = result.Players.Count(p => p.Availability.IsPartial);
        string text = result.IsFailed ? (string)FindResource("RosterStatusFailed")
            : missing > 0 ? string.Format((string)FindResource("RosterPlayersMissing"), missing)
            : (string)FindResource("RosterStatusPartial");
        string reason = result.Failures.Count > 0 ? FailureReason(result.Failures[0])
            : result.Players.Any(p => p.IsDataStale) ? (string)FindResource("RosterKeptCache")
            : result.IsFailed || result.Players.Count == 0 ? (string)FindResource("RosterNoMatch") : text;
        RosterStatus.Set(result.IsFailed ? RosterLoadState.Failed : RosterLoadState.Partial, text, reason,
            actionKey: !result.IsFailed && missing > 0 ? "RosterRetryMissing" : null);
        if (successKey == "RosterPlayerUpdated")
            NotificationMessageUtils.CreateMessage(MessageType.INFO, (string)FindResource(successKey));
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
            string cause = refresh.RosterResult.Failures.Count == 0 ? "" : FailureReason(refresh.RosterResult.Failures[0]);
            ReportCachedFailure(cause);
        }
        catch (Exception ex)
        {
            if (generation != rosterUiGeneration) return;
            LogUtils.WriteError("Background data refresh failed.", ex);
            ReportCachedFailure(ex is NetworkRequestException network ? FailureReason(network.FailureKind) : "");
        }
        finally
        {
            if (generation == rosterUiGeneration) SetPlayerRetryEnabled(BtnRefresh.IsEnabled && !RosterStatus.IsBusy);
        }
    }

    private void ReportCachedFailure(string cause)
    {
        string text = (string)FindResource("RosterKeptCache");
        string detail = string.IsNullOrWhiteSpace(cause) ? text : $"{text} {cause}";
        RosterStatus.Set(RosterLoadState.Partial, text, detail, actionKey: "RosterRetryMissing");
        NotificationMessageUtils.CreateMessage(MessageType.ERROR, detail);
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
        RosterStatus.Set(RosterLoadState.Refreshing,
            (string)FindResource(player == null ? "RosterCheckingMissing" : "RosterCheckingPlayer"));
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
            else ReportCachedFailure(FailureReason(kind));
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
        string text = (string)FindResource("RosterPlayerFailed");
        string reason = failure is ApiFailureKind.None or ApiFailureKind.Unknown ? text : FailureReason(failure);
        RosterStatus.Set(RosterLoadState.Partial, text, reason, actionKey: "RosterRetryPlayer");
        NotificationMessageUtils.CreateMessage(MessageType.ERROR, text == reason ? text : $"{text} {reason}");
    }

    private void UpdateRosterStatistics(Battlefield battle, BattleRosterLoadResult result, string successKey)
    {
        string provider = APITypeExt.GetNameByAPIType(result.Provider);
        currentDashboardMetadata = currentDashboardMetadata with
        {
            UpdatedAt = DateTimeOffset.Now,
            Provider = provider == currentDashboardMetadata.Provider ? provider : (string)FindResource("RosterMixedSources")
        };
        ApplyBattlefieldToUI(new Battlefield(battle.BattleType, battle.BattleStartTime, result.Players.ToList()));
        if (runtimeEnabled) statsCache.Save();
        SetRosterStatus(result, successKey);
    }
}
