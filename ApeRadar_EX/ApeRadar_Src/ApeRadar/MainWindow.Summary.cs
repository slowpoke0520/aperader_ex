using ApeRadar.Models;
using ApeRadar.Utils;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ApeRadar;

partial class MainWindow
{
    private readonly DispatcherTimer copyTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private TextBlock? visibleCopyFeedback;

    private void InitializeSummary()
    {
        Analysis.Summary.IsReadOnly = useDashboardInterface;
        Analysis.SummaryAction.Click += (_, _) =>
        {
            if (!Properties.Settings.Default.OutputTextUnlock)
            {
                OpenSettings(SettingsDestination.TeamSummary);
                return;
            }
            CopySummary(Analysis.Summary.Text, "SummaryCopied", Analysis.SummaryFeedback);
        };
        var card = useDashboardInterface ? DashboardView.PlayerDetailCardContent : PlayerDetailCardContent;
        card.CopyRequested += player => CopyPlayerSummary(player, card.CopyFeedback);
        copyTimer.Tick += (_, _) => ClearCopyFeedback();
    }

    private void RefreshSummary()
    {
        if (DataContext is Battlefield battle && RosterStatus.State != ViewModels.RosterLoadState.Metadata)
            Analysis.SetSummary(TextUtils.GenerateGeneralStatisticsOutputText(battle));
    }

    private void CopyPlayerSummary(Player player, TextBlock? feedback = null) =>
        CopySummary(TextUtils.GenerateParticularPlayerStatisticsOutputText(player), "NotificationMessagePlayerDetailCopied", feedback);

    private void CopySummary(string text, string successKey, TextBlock? feedback = null, bool automatic = false)
    {
        ClearCopyFeedback();
        if (automatic && Analysis.SummaryPanel.IsVisible) feedback = Analysis.SummaryFeedback;
        string key;
        if (string.IsNullOrWhiteSpace(text))
            key = "SummaryEmpty";
        else if (TryWriteSummary(text))
        {
            if (automatic) return;
            key = successKey;
        }
        else key = automatic && feedback == null ? "SummaryAutoCopyFailed" : "SummaryCopyFailed";

        bool success = key == successKey;
        NotificationMessageUtils.CreateMessage(success ? MessageType.INFO : MessageType.ERROR, (string)FindResource(key));
        visibleCopyFeedback = feedback ?? CopyFeedback;
        visibleCopyFeedback.SetResourceReference(TextBlock.ForegroundProperty, success ? "PrimaryBrush" : "ErrorBrush");
        visibleCopyFeedback.SetResourceReference(TextBlock.TextProperty, key);
        visibleCopyFeedback.Visibility = Visibility.Visible;
        copyTimer.Start();
    }

    private bool TryWriteSummary(string text)
    {
        if (writeClipboard == null) return false;
        try
        {
            writeClipboard(text);
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException or System.Security.SecurityException)
        {
            // A busy clipboard must not invalidate loaded player statistics or log summary contents.
            return false;
        }
    }

    private void ClearCopyFeedback()
    {
        copyTimer.Stop();
        if (visibleCopyFeedback == null) return;
        visibleCopyFeedback.Visibility = Visibility.Collapsed;
        visibleCopyFeedback = null;
    }
}
