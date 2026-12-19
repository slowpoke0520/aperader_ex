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
    private readonly DispatcherTimer feedbackTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private TextBlock? visibleFeedback;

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
        feedbackTimer.Tick += (_, _) => ClearFeedback();
    }

    private void RefreshSummary()
    {
        if (DataContext is Battlefield battle && RosterStatus.State != ViewModels.RosterLoadState.Metadata)
            Analysis.SetSummary(TextUtils.GenerateGeneralStatisticsOutputText(battle, WatchListAvailable));
    }

    private void CopyPlayerSummary(Player player, TextBlock? feedback = null) =>
        CopySummary(TextUtils.GenerateParticularPlayerStatisticsOutputText(player), "NotificationMessagePlayerDetailCopied", feedback);

    private void CopySummary(string text, string successKey, TextBlock? feedback = null, bool automatic = false)
    {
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

        ShowFeedback(key, key == successKey, feedback);
    }

    private void ShowFeedback(string key, bool success, TextBlock? feedback = null)
    {
        ClearFeedback();
        NotificationMessageUtils.CreateMessage(success ? MessageType.INFO : MessageType.ERROR, (string)FindResource(key));
        visibleFeedback = feedback ?? CopyFeedback;
        visibleFeedback.SetResourceReference(TextBlock.ForegroundProperty, success ? "PrimaryBrush" : "ErrorBrush");
        visibleFeedback.SetResourceReference(TextBlock.TextProperty, key);
        visibleFeedback.Visibility = Visibility.Visible;
        feedbackTimer.Start();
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

    private void ClearFeedback()
    {
        feedbackTimer.Stop();
        if (visibleFeedback == null) return;
        visibleFeedback.Visibility = Visibility.Collapsed;
        visibleFeedback = null;
    }
}
