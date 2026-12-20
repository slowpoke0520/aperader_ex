using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using FolderBrowserDialog = System.Windows.Forms.FolderBrowserDialog;
using WpfTextBox = System.Windows.Controls.TextBox;
using ApeRadar.Controls;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using Microsoft.Win32;
using System.Linq;

namespace ApeRadar
{
    internal enum SettingsDestination
    {
        General,
        GamePath,
        DataSource,
        RosterAppearance,
        TeamSummary,
        Updates
    }

    partial class ConfigWindow : Window
    {
        private readonly string initialMainInterfaceStyle;
        private readonly SettingsDraft settingsDraft;
        private readonly Battlefield previewBattle;

        private void LoadSettings()
        {
            ComboBoxGamePath.Text = Properties.Settings.Default.GamePath;
            TxtOutputTextTemplateGeneralStatistics.Text = Properties.Settings.Default.OutputTextTemplateGeneralStatistics;
            TxtOutputTextTemplateParticularPlayerStatistics.Text = Properties.Settings.Default.OutputTextTemplateParticularPlayerStatistics;
            ChkBoxSecondaryServerEnabled.IsChecked = Properties.Settings.Default.SecondaryServerEnabled;
            ComboBoxSecondaryServer.SelectedValue = Properties.Settings.Default.SecondaryServer;
            SliderMaximumRetryAttemptsOnError.Value = Properties.Settings.Default.MaximumRetryAttemptsOnError;
            ComboBoxWinrateTypeSelect.SelectedIndex = Properties.Settings.Default.WinrateTypeUsed;
            ComboBoxColorStyle.SelectedIndex = Properties.Settings.Default.ColorStyle;
            TxtApeIcon.Text = Properties.Settings.Default.ApeIcon;
            TxtUnicumIcon.Text = Properties.Settings.Default.UnicumIcon;
            TxtHiddenIcon.Text = Properties.Settings.Default.HiddenIcon;
            TxtWatchIcon.Text = Properties.Settings.Default.WatchIcon;
            SliderPlayerColumnFontSize.Value = Properties.Settings.Default.PlayerColumnFontSize;
            SliderStatisticsColumnFontSize.Value = Properties.Settings.Default.StatisticsColumnFontSize;
            SliderDetailedStatisticsFontSize.Value = Properties.Settings.Default.DetailedStatisticsFontSize;
            SliderOutputTextFontSize.Value = Properties.Settings.Default.OutputTextFontSize;
            ComboBoxAccountWinrateVisibility.SelectedIndex = Properties.Settings.Default.AccountWinrateVisibility;
            ComboBoxWeightedWinrateVisibility.SelectedIndex = Properties.Settings.Default.WeightedWinrateVisibility;
            ComboBoxShipWinrateVisibility.SelectedIndex = Properties.Settings.Default.ShipWinrateVisibility;
            ComboBoxAccountAvgExpVisibility.SelectedIndex = Properties.Settings.Default.AccountAvgExpVisibility;
            ComboBoxShipAvgExpVisibility.SelectedIndex = Properties.Settings.Default.ShipAvgExpVisibility;
            ComboBoxShipAvgDmgVisibility.SelectedIndex = Properties.Settings.Default.ShipAvgDmgVisibility;
            ComboBoxTagVisibility.SelectedIndex = RosterPresentationOptions.BadgeMode(
                Properties.Settings.Default.ShowLegacyPerformanceTag, Properties.Settings.Default.TagVisibility);
            ComboBoxPRVisibility.SelectedIndex = Properties.Settings.Default.PRVisibility;
            ChkBoxShortMode.IsChecked = Properties.Settings.Default.OutputTextShortMode;
            ChkBoxExcludeYourself.IsChecked = Properties.Settings.Default.OutputTextExcludeSelf;
            ChkBoxTextOutputUnlocked.Checked -= ChkBoxTextOutputUnlocked_Checked;
            ChkBoxTextOutputUnlocked.IsChecked = Properties.Settings.Default.OutputTextUnlock;
            ChkBoxTextOutputUnlocked.Checked += ChkBoxTextOutputUnlocked_Checked;
            ChkBoxAutoCopy.IsChecked = Properties.Settings.Default.OutputTextAutoCopy && Properties.Settings.Default.OutputTextUnlock;
            ComboBoxAPIType.SelectedValue = Properties.Settings.Default.APITypeSelection;
            TxtWgApplicationId.Text = Properties.Settings.Default.WgApplicationId;
            ChkBoxEnableYuyukoAPIPush.IsChecked = Properties.Settings.Default.YuyukoAPIPushEnabled;
            ChkBoxEnableDebugMode.IsChecked = Properties.Settings.Default.DebugMode;
            TxtApeWinrateThreshold.Text = Properties.Settings.Default.ApeWinrateThreshold.ToString("f1");
            TxtUnicumWinrateThreshold.Text = Properties.Settings.Default.UnicumWinrateThreshold.ToString("f1");
            TxtApeBattleCountThreshold.Text = Properties.Settings.Default.ApeBattleCountThreshold.ToString();
            TxtUnicumBattleCountThreshold.Text = Properties.Settings.Default.UnicumBattleCountThreshold.ToString();
            TxtWeightedWinrateAccountSoloWeightMultiplier.Text = Properties.Settings.Default.WeightedWinrateAccountSoloWeightMultiplier.ToString("f1");
            TxtWeightedWinrateAccountDiv2WeightMultiplier.Text = Properties.Settings.Default.WeightedWinrateAccountDiv2WeightMultiplier.ToString("f1");
            TxtWeightedWinrateAccountDiv3WeightMultiplier.Text = Properties.Settings.Default.WeightedWinrateAccountDiv3WeightMultiplier.ToString("f1");
            TxtWeightedWinrateShipMaxWeight.Text = Properties.Settings.Default.WeightedWinrateShipMaxWeight.ToString("f1");
            TxtWeightedWinrateShipBattlesAtMaxWeight.Text = Properties.Settings.Default.WeightedWinrateShipBattlesAtMaxWeight.ToString();
            TxtDelimiter.Text = Properties.Settings.Default.OutputTextDelimiter;
            ComboBoxServer.SelectedValue = Properties.Settings.Default.Server;
            ComboBoxShipNameLanguage.SelectedValue = Properties.Settings.Default.ShipNameLanguage;
            ComboBoxSoftwareUpdateChannel.SelectedValue = SoftwareReleaseSelector.NormalizeChannelSetting(Properties.Settings.Default.SoftwareUpdateChannel);
            ComboBoxMainInterfaceStyle.SelectedValue = NormalizeMainInterfaceStyle(Properties.Settings.Default.MainInterfaceStyle);
            ChkBoxCheckForUpdatesOnStartup.IsChecked = Properties.Settings.Default.CheckForUpdatesOnStartup;
            ChkBoxShowExperimentalReplayMetrics.IsChecked = Properties.Settings.Default.ShowExperimentalReplayMetrics;
            ChkBoxShowTierPerformanceStats.IsChecked = Properties.Settings.Default.ShowTierPerformanceStats;
            ChkBoxShowAccountRosterColumn.IsChecked = Properties.Settings.Default.ShowAccountRosterColumn;
            ChkBoxShowShipRosterColumn.IsChecked = Properties.Settings.Default.ShowShipRosterColumn;
            ChkBoxShowPerformanceRosterColumn.IsChecked = Properties.Settings.Default.ShowPerformanceRosterColumn;
            ChkBoxShowRecentEncounterBadges.IsChecked = Properties.Settings.Default.ShowRecentEncounterBadges;
            ChkBoxShowFixedTeammateBadges.IsChecked = Properties.Settings.Default.ShowFixedTeammateBadges;
            ChkBoxShowCachedDataBadges.IsChecked = Properties.Settings.Default.ShowCachedDataBadges;
            ChkBoxShowShipTypeIcon.IsChecked = Properties.Settings.Default.ShowShipTypeIcon;
            ComboBoxRosterDisplayDensity.SelectedValue = RosterDisplayDensityExtensions.Parse(Properties.Settings.Default.RosterDisplayDensity).ToSettingValue();
            ComboBoxRosterPerformanceMetric.SelectedValue = RosterPerformanceMetricExtensions.Parse(Properties.Settings.Default.RosterPerformanceMetric).ToSettingValue();
            LabelShipListVersionDateStr.Content = $"{ShipInfoUtils.GetShipInfoVersion()} ({ShipInfoUtils.GetShipInfoDate()})";
            if (PRUtils.GetExpectedValuesTime() <= 0)
            {
                PRUtils.LoadExpectedValues(@".\Resources\Json\expected_values.json");
            }
            LabelPRDataVersionDateStr.Content = PRUtils.GetExpectedValuesDateString();
            UpdateSoftwareUpdateStatus();
        }

        private void UpdateSoftwareUpdateStatus(SoftwareUpdateCheckResult? result = null)
        {
            if (result == null)
            {
                string initialFormat = TryFindResource("SoftwareUpdateStatusInitial") as string ?? "Current version: {0}. Not checked yet.";
                TxtSoftwareUpdateStatus.Text = string.Format(initialFormat, Properties.Settings.Default.SoftwareVersion);
                TxtSoftwareUpdateStatus.ToolTip = null;
                return;
            }

            string resourceKey = result.Status switch
            {
                SoftwareUpdateCheckStatus.UpToDate => "SoftwareUpdateStatusUpToDate",
                SoftwareUpdateCheckStatus.UpdateAvailable => "SoftwareUpdateStatusAvailable",
                SoftwareUpdateCheckStatus.UpdateStarted => "SoftwareUpdateStatusStarted",
                SoftwareUpdateCheckStatus.AlreadyRunning => "SoftwareUpdateStatusAlreadyRunning",
                SoftwareUpdateCheckStatus.NetworkError => "SoftwareUpdateStatusNetworkError",
                SoftwareUpdateCheckStatus.RateLimited => "SoftwareUpdateStatusRateLimited",
                SoftwareUpdateCheckStatus.InvalidFeed => "SoftwareUpdateStatusInvalidFeed",
                SoftwareUpdateCheckStatus.MissingAsset => "SoftwareUpdateStatusMissingAsset",
                SoftwareUpdateCheckStatus.HashInvalid => "SoftwareUpdateStatusHashInvalid",
                SoftwareUpdateCheckStatus.Cancelled => "SoftwareUpdateStatusCancelled",
                _ => "SoftwareUpdateStatusInvalidFeed"
            };
            string format = TryFindResource(resourceKey) as string ?? "Current {0}; available {1}; checked {2}.";
            TxtSoftwareUpdateStatus.Text = string.Format(format,
                result.CurrentVersion,
                result.AvailableVersion ?? "-",
                result.CheckedAt.ToLocalTime().ToString("g"),
                result.PublishedAt?.ToLocalTime().ToString("g") ?? "-");
            TxtSoftwareUpdateStatus.ToolTip = string.IsNullOrWhiteSpace(result.ReleaseNotes) ? null : result.ReleaseNotes;
        }

        private WpfTextBox? invalidField;

        private bool TryThresholds(out WinrateThresholds thresholds, bool showError)
        {
            thresholds = default;
            if (!TryRate(TxtApeWinrateThreshold, out var low, showError: showError) ||
                !TryGames(TxtApeBattleCountThreshold, out var lowGames, showError) ||
                !TryRate(TxtUnicumWinrateThreshold, out var high, showError: showError) ||
                !TryGames(TxtUnicumBattleCountThreshold, out var highGames, showError)) return false;
            thresholds = new(low, lowGames, high, highGames);
            return true;
        }

        private bool TryRate(WpfTextBox field, out double value, double limit = 100, bool showError = true)
        {
            if (double.TryParse(field.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) &&
                value >= 0 && value <= limit) return true;
            if (showError) ShowNumericError(field, limit == 100 ? "InvalidPercent" : "InvalidWeight");
            return false;
        }

        private bool TryGames(WpfTextBox field, out int value, bool showError = true)
        {
            if (int.TryParse(field.Text, out value) && value >= 0) return true;
            if (showError) ShowNumericError(field, "InvalidBattles");
            return false;
        }

        private void ShowNumericError(WpfTextBox field, string messageKey)
        {
            ClearNumericError();
            invalidField = field;
            var message = field.Name.StartsWith("TxtWeighted", StringComparison.Ordinal) ? WeightError : ThresholdError;
            message.Text = (string)FindResource(messageKey);
            message.Visibility = Visibility.Visible;
            field.BorderBrush = message.Foreground;
            field.ToolTip = message.Text;
            navigationTarget = field;
            navigationPage = WinrateSettingsTab;
            ConfigTabs.SelectedItem = navigationPage;
            FocusNavigationTarget();
            field.SelectAll();
            message.BringIntoView();
        }

        private void ClearNumericError()
        {
            if (invalidField == null) return;
            invalidField.ClearValue(WpfTextBox.BorderBrushProperty);
            invalidField.ClearValue(ToolTipProperty);
            invalidField = null;
            WeightError.Visibility = ThresholdError.Visibility = Visibility.Collapsed;
        }

        private int SaveSettings()
        {
            try
            {
                ClearNumericError();
                if (TryThresholds(out var thresholds, showError: true) &&
                    TryRate(TxtWeightedWinrateAccountSoloWeightMultiplier, out double WeightedWinrateAccountSoloWeightMultiplier, 10000) &&
                    TryRate(TxtWeightedWinrateAccountDiv2WeightMultiplier, out double WeightedWinrateAccountDiv2WeightMultiplier, 10000) &&
                    TryRate(TxtWeightedWinrateAccountDiv3WeightMultiplier, out double WeightedWinrateAccountDiv3WeightMultiplier, 10000) &&
                    TryRate(TxtWeightedWinrateShipMaxWeight, out double WeightedWinrateShipMaxWeight) &&
                    TryGames(TxtWeightedWinrateShipBattlesAtMaxWeight, out int WeightedWinrateShipBattlesAtMaxWeight))
                {
                    if (WeightedWinrateAccountSoloWeightMultiplier + WeightedWinrateAccountDiv2WeightMultiplier + WeightedWinrateAccountDiv3WeightMultiplier == 0)
                    {
                        ShowNumericError(TxtWeightedWinrateAccountSoloWeightMultiplier, "InvalidTotal");
                        return -2;
                    }

                    if (!Directory.Exists(ComboBoxGamePath.Text) || !File.Exists($@"{ComboBoxGamePath.Text}\WorldOfWarships.exe"))
                    {
                        if (System.Windows.MessageBox.Show(TryFindResource("MsgBoxGamePathErrorConfirmation") as string, TryFindResource("MsgBoxConfirmation") as string, MessageBoxButton.YesNo, MessageBoxImage.Exclamation) == MessageBoxResult.No)
                        {
                            return -2;
                        }
                    }

                    settingsDraft.Set(nameof(Properties.Settings.GamePath), ComboBoxGamePath.Text);
                    settingsDraft.Set(nameof(Properties.Settings.OutputTextTemplateGeneralStatistics), TxtOutputTextTemplateGeneralStatistics.Text);
                    settingsDraft.Set(nameof(Properties.Settings.OutputTextTemplateParticularPlayerStatistics), TxtOutputTextTemplateParticularPlayerStatistics.Text);
                    settingsDraft.Set(nameof(Properties.Settings.SecondaryServerEnabled), ChkBoxSecondaryServerEnabled.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.SecondaryServer), ComboBoxSecondaryServer.SelectedValue.ToString());
                    settingsDraft.Set(nameof(Properties.Settings.MaximumRetryAttemptsOnError), Convert.ToInt32(SliderMaximumRetryAttemptsOnError.Value));
                    settingsDraft.Set(nameof(Properties.Settings.WinrateTypeUsed), ComboBoxWinrateTypeSelect.SelectedIndex);
                    settingsDraft.Set(nameof(Properties.Settings.ColorStyle), ComboBoxColorStyle.SelectedIndex);
                    settingsDraft.Set(nameof(Properties.Settings.ApeIcon), TxtApeIcon.Text);
                    settingsDraft.Set(nameof(Properties.Settings.UnicumIcon), TxtUnicumIcon.Text);
                    settingsDraft.Set(nameof(Properties.Settings.HiddenIcon), TxtHiddenIcon.Text);
                    settingsDraft.Set(nameof(Properties.Settings.WatchIcon), TxtWatchIcon.Text);
                    settingsDraft.Set(nameof(Properties.Settings.PlayerColumnFontSize), SliderPlayerColumnFontSize.Value);
                    settingsDraft.Set(nameof(Properties.Settings.StatisticsColumnFontSize), SliderStatisticsColumnFontSize.Value);
                    settingsDraft.Set(nameof(Properties.Settings.DetailedStatisticsFontSize), SliderDetailedStatisticsFontSize.Value);
                    settingsDraft.Set(nameof(Properties.Settings.OutputTextFontSize), SliderOutputTextFontSize.Value);
                    settingsDraft.Set(nameof(Properties.Settings.AccountWinrateVisibility), ComboBoxAccountWinrateVisibility.SelectedIndex);
                    settingsDraft.Set(nameof(Properties.Settings.WeightedWinrateVisibility), ComboBoxWeightedWinrateVisibility.SelectedIndex);
                    settingsDraft.Set(nameof(Properties.Settings.ShipWinrateVisibility), ComboBoxShipWinrateVisibility.SelectedIndex);
                    settingsDraft.Set(nameof(Properties.Settings.AccountAvgExpVisibility), ComboBoxAccountAvgExpVisibility.SelectedIndex);
                    settingsDraft.Set(nameof(Properties.Settings.ShipAvgExpVisibility), ComboBoxShipAvgExpVisibility.SelectedIndex);
                    settingsDraft.Set(nameof(Properties.Settings.ShipAvgDmgVisibility), ComboBoxShipAvgDmgVisibility.SelectedIndex);
                    int badge = ComboBoxTagVisibility.SelectedIndex;
                    var saved = Properties.Settings.Default;
                    bool changed = badge != RosterPresentationOptions.BadgeMode(saved.ShowLegacyPerformanceTag, saved.TagVisibility);
                    settingsDraft.Set(nameof(Properties.Settings.TagVisibility), changed ? badge : saved.TagVisibility);
                    settingsDraft.Set(nameof(Properties.Settings.ShowLegacyPerformanceTag), changed ? badge != 2 : saved.ShowLegacyPerformanceTag);
                    settingsDraft.Set(nameof(Properties.Settings.PRVisibility), ComboBoxPRVisibility.SelectedIndex);
                    settingsDraft.Set(nameof(Properties.Settings.OutputTextShortMode), ChkBoxShortMode.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.OutputTextExcludeSelf), ChkBoxExcludeYourself.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.OutputTextAutoCopy), ChkBoxAutoCopy.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.APITypeSelection), ComboBoxAPIType.SelectedValue.ToString());
                    settingsDraft.Set(nameof(Properties.Settings.WgApplicationId), TxtWgApplicationId.Text.Trim());
                    settingsDraft.Set(nameof(Properties.Settings.YuyukoAPIPushEnabled), ChkBoxEnableYuyukoAPIPush.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.DebugMode), ChkBoxEnableDebugMode.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.ApeWinrateThreshold), thresholds.LowPercent);
                    settingsDraft.Set(nameof(Properties.Settings.UnicumWinrateThreshold), thresholds.HighPercent);
                    settingsDraft.Set(nameof(Properties.Settings.ApeBattleCountThreshold), thresholds.LowGames);
                    settingsDraft.Set(nameof(Properties.Settings.UnicumBattleCountThreshold), thresholds.HighGames);
                    settingsDraft.Set(nameof(Properties.Settings.WeightedWinrateAccountSoloWeightMultiplier), WeightedWinrateAccountSoloWeightMultiplier);
                    settingsDraft.Set(nameof(Properties.Settings.WeightedWinrateAccountDiv2WeightMultiplier), WeightedWinrateAccountDiv2WeightMultiplier);
                    settingsDraft.Set(nameof(Properties.Settings.WeightedWinrateAccountDiv3WeightMultiplier), WeightedWinrateAccountDiv3WeightMultiplier);
                    settingsDraft.Set(nameof(Properties.Settings.WeightedWinrateShipMaxWeight), WeightedWinrateShipMaxWeight);
                    settingsDraft.Set(nameof(Properties.Settings.WeightedWinrateShipBattlesAtMaxWeight), WeightedWinrateShipBattlesAtMaxWeight);
                    settingsDraft.Set(nameof(Properties.Settings.OutputTextDelimiter), TxtDelimiter.Text);
                    settingsDraft.Set(nameof(Properties.Settings.Server), ComboBoxServer.SelectedValue.ToString());
                    settingsDraft.Set(nameof(Properties.Settings.ShipNameLanguage), ComboBoxShipNameLanguage.SelectedValue.ToString());
                    settingsDraft.Set(nameof(Properties.Settings.SoftwareUpdateChannel), ComboBoxSoftwareUpdateChannel.SelectedValue?.ToString()
                        ?? SoftwareReleaseSelector.StableSettingValue);
                    settingsDraft.Set(nameof(Properties.Settings.MainInterfaceStyle), NormalizeMainInterfaceStyle(ComboBoxMainInterfaceStyle.SelectedValue?.ToString()));
                    settingsDraft.Set(nameof(Properties.Settings.CheckForUpdatesOnStartup), ChkBoxCheckForUpdatesOnStartup.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.ShowExperimentalReplayMetrics), ChkBoxShowExperimentalReplayMetrics.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.ShowTierPerformanceStats), ChkBoxShowTierPerformanceStats.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.ShowAccountRosterColumn), ChkBoxShowAccountRosterColumn.IsChecked ?? true);
                    settingsDraft.Set(nameof(Properties.Settings.ShowShipRosterColumn), ChkBoxShowShipRosterColumn.IsChecked ?? true);
                    settingsDraft.Set(nameof(Properties.Settings.ShowPerformanceRosterColumn), ChkBoxShowPerformanceRosterColumn.IsChecked ?? true);
                    settingsDraft.Set(nameof(Properties.Settings.ShowRecentEncounterBadges), ChkBoxShowRecentEncounterBadges.IsChecked ?? true);
                    settingsDraft.Set(nameof(Properties.Settings.ShowFixedTeammateBadges), ChkBoxShowFixedTeammateBadges.IsChecked ?? true);
                    settingsDraft.Set(nameof(Properties.Settings.ShowCachedDataBadges), ChkBoxShowCachedDataBadges.IsChecked ?? true);
                    settingsDraft.Set(nameof(Properties.Settings.ShowShipTypeIcon), ChkBoxShowShipTypeIcon.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.RosterDisplayDensity), RosterDisplayDensityExtensions.Parse(ComboBoxRosterDisplayDensity.SelectedValue?.ToString()).ToSettingValue());
                    settingsDraft.Set(nameof(Properties.Settings.RosterPerformanceMetric), RosterPerformanceMetricExtensions.Parse(ComboBoxRosterPerformanceMetric.SelectedValue?.ToString()).ToSettingValue());
                    settingsDraft.Set(nameof(Properties.Settings.OutputTextUnlock), ChkBoxTextOutputUnlocked.IsChecked ?? false);
                    settingsDraft.Set(nameof(Properties.Settings.NoteQuickOptions),
                        pendingQuickOptions ?? Properties.Settings.Default.NoteQuickOptions);
                    try
                    {
                        settingsDraft.Commit(() => watchDraft.Save(watchListPath, Properties.Settings.Default.Save));
                    }
                    catch (Exception ex) when (watchDraft.Changes.Any())
                    {
                        LogUtils.WriteError("Watch list save failed", ex);
                        ConfigTabs.SelectedItem = WatchListTab;
                        System.Windows.MessageBox.Show(this, (string)FindResource("WatchSaveFailed"), (string)FindResource("MsgBoxError"),
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                        return -2;
                    }
                    UpdateCurrentWatchPlayers();
                    if (Properties.Settings.Default.DebugMode)
                    {
                        LogUtils.SetLogLevel(log4net.Core.Level.Debug);
                    }
                    else
                    {
                        LogUtils.SetLogLevel(log4net.Core.Level.Info);
                    }
                    return 0;
                }
                else
                {
                    return -2;
                }
            }
            catch (Exception ex)
            {
                LogUtils.WriteError("", ex);
                return -1;
            }
        }

        private WatchListDraft watchDraft = new(Array.Empty<Player>());
        private string? pendingQuickOptions;

        private readonly string watchListPath;
        private bool watchListUnavailable;

        private void LoadWatchList()
        {
            try
            {
                var list = WatchListUtils.ReadWatchList(watchListPath);
                watchListUnavailable = false;
                SetWatchListPlayers(WatchListDraft.ReadPlayers(list));
            }
            catch (Exception ex) when (JsonUtils.IsLocalDataError(ex))
            {
                watchListUnavailable = true;
                RefreshWatchList();
            }
        }

        private void RetryWatchLoad_Click(object sender, RoutedEventArgs e)
        {
            LoadWatchList();
            if (watchListUnavailable) WatchReadMessage.SetResourceReference(TextBlock.TextProperty, "WatchReadRetryFailed");
            else WatchSearchBox.Focus();
        }

        internal void SetWatchListPlayers(IEnumerable<Player> players)
        {
            watchDraft = new WatchListDraft(players);
            RefreshWatchList();
        }

        private void RefreshWatchList()
        {
            if (WatchListGrid == null || WatchUndoButton == null) return;
            WatchReadError.Visibility = watchListUnavailable ? Visibility.Visible : Visibility.Collapsed;
            WatchSearchPanel.Visibility = watchListUnavailable ? Visibility.Collapsed : Visibility.Visible;
            WatchFilters.Visibility = WatchListGrid.Visibility = watchListUnavailable ? Visibility.Collapsed : Visibility.Visible;
            if (watchListUnavailable)
            {
                WatchEmptyMessage.Visibility = WatchUndoButton.Visibility = Visibility.Collapsed;
                WatchResultCount.Text = "";
                WatchSaveMessage.Text = (string)FindResource("WatchSettingsUnavailable");
                return;
            }
            Player[] matches = watchDraft.Search(WatchSearchBox.Text).ToArray();
            Player[] filtered = matches;
            void Filter(System.Windows.Controls.RadioButton button, string label, Func<Player, bool> include)
            {
                Player[] group = matches.Where(include).ToArray();
                button.Content = $"{FindResource(label)}  {group.Length}";
                if (button.IsChecked == true) filtered = group;
            }
            Filter(WatchFilterAll, "DashboardFilterAll", _ => true);
            Filter(WatchFilterPositive, "LabelPositive", p => p.WatchStatus == WatchStatus.POSITIVE);
            Filter(WatchFilterNegative, "LabelNegtive", p => p.WatchStatus == WatchStatus.NEGTIVE);
            Filter(WatchFilterCheater, "LabelCheater", p => p.WatchStatus == WatchStatus.CHEATER);
            Filter(WatchFilterNotes, "WatchFilterNotes", p => p.WatchStatus == WatchStatus.NONE && !p.IsCustomMarked && p.Note.Length > 0);
            Filter(WatchFilterMarked, "WatchFilterMarked", p => p.IsCustomMarked);

            WatchListGrid.ItemsSource = filtered;
            int total = watchDraft.Search("").Count();
            WatchResultCount.Text = string.Format((string)FindResource("WatchResultFormat"), filtered.Length, total);
            WatchSearchHint.Visibility = WatchSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            WatchClearSearch.Visibility = WatchSearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            WatchEmptyMessage.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            WatchEmptyMessage.Text = (string)FindResource(total == 0 ? "WatchEmpty" : "WatchNotFound");
            bool pending = watchDraft.Changes.Any() || pendingQuickOptions != null;
            WatchSaveMessage.Text = (string)FindResource(pending ? "WatchPending" : "WatchSaveHint");
            WatchUndoButton.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        }

        private void WatchSearch_Changed(object sender, TextChangedEventArgs e) => RefreshWatchList();
        private void WatchFilter_Checked(object sender, RoutedEventArgs e) => RefreshWatchList();

        private void WatchClearSearch_Click(object sender, RoutedEventArgs e)
        {
            WatchSearchBox.Clear();
            WatchSearchBox.Focus();
        }

        private void WatchUndo_Click(object sender, RoutedEventArgs e)
        {
            watchDraft.Revert();
            pendingQuickOptions = null;
            RefreshWatchList();
        }

        private void UpdateCurrentWatchPlayers()
        {
            if (Owner?.DataContext is not Battlefield battle) return;
            foreach (Player edited in watchDraft.Changes)
            {
                foreach (Player active in battle.Allies.Concat(battle.Enemies).Where(p => p.Server == edited.Server && p.ID == edited.ID))
                {
                    active.WatchStatus = edited.WatchStatus;
                    active.Note = edited.Note;
                    active.IsCustomMarked = edited.IsCustomMarked;
                }
            }
        }

        private void AutoDetectGamePath()
        {
            ComboBoxGamePath.Items.Clear();
            RegistryKey hkcuUninstall = Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall")!;
            RegistryKey hklmUninstall = Registry.LocalMachine.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall")!;

            foreach (string subKeyName in hkcuUninstall.GetSubKeyNames())
            {
                RegistryKey key = hkcuUninstall.OpenSubKey(subKeyName)!;
                string publisher = (key.GetValue("Publisher") ?? "").ToString()!;
                if (publisher == "Wargaming.net" || publisher == "Wargaming Group Limited" || publisher == "360.cn" || publisher == "Lesta Games")
                {
                    string installLocation = (key.GetValue("InstallLocation") ?? "").ToString()!;
                    if (Directory.Exists(installLocation))
                    {
                        if (File.Exists($@"{installLocation}\WorldOfWarships.exe"))
                        {
                            ComboBoxGamePath.Items.Add(installLocation);
                        }
                    }
                }
            }
            foreach (string subKeyName in hklmUninstall.GetSubKeyNames())
            {
                RegistryKey key = hklmUninstall.OpenSubKey(subKeyName)!;
                string publisher = (key.GetValue("Publisher") ?? "").ToString()!;
                if (publisher == "Wargaming.net" || publisher == "Wargaming Group Limited" || publisher == "360.cn" || publisher == "Lesta Games")
                {
                    string installLocation = (key.GetValue("InstallLocation") ?? "").ToString()!;
                    if (Directory.Exists(installLocation))
                    {
                        if (File.Exists($@"{installLocation}\WorldOfWarships.exe"))
                        {
                            ComboBoxGamePath.Items.Add(installLocation);
                        }
                    }
                }
            }
        }

        public ConfigWindow() : this(initializeRuntime: true)
        {
        }

        internal ConfigWindow(bool initializeRuntime, string? watchListPath = null,
            PlayerDataCache? statsCache = null, PlayerIDCache? idCache = null)
        {
            this.statsCache = statsCache ?? PlayerDataCache.Default;
            this.idCache = idCache ?? PlayerIDCache.Default;
            this.watchListPath = watchListPath ?? WatchListUtils.DefaultPath;
            initialMainInterfaceStyle = NormalizeMainInterfaceStyle(Properties.Settings.Default.MainInterfaceStyle);
            settingsDraft = new SettingsDraft(Properties.Settings.Default);
            InitializeComponent();
            PlayerMenu.Attach(WatchListGrid, ApplyWatchAction);
            Loaded += (_, _) => QueueNavigationFocus();
            if (initializeRuntime)
            {
                LoadSettings();
                AutoDetectGamePath();
            }
            previewBattle = CreatePreviewBattle((string)FindResource("SamplePlayerNote"));
            InitializePreviews();
            if (initializeRuntime || watchListPath != null) LoadWatchList();
            else RefreshWatchList();
        }

        private sealed record SettingMatch(TabItem Page, Control Target, Expander? Group, string Caption, string Section);

        private WpfTextBox SettingsSearchBox => (WpfTextBox)ConfigTabs.Template.FindName("SettingsSearchBox", ConfigTabs);
        private ListBox SettingsMatches => (ListBox)ConfigTabs.Template.FindName("SettingsMatches", ConfigTabs);

        // Walk the declared panels, including inactive tabs. Do not index user input or watch-list data.
        private IEnumerable<SettingMatch> SearchableSettings(TabItem page, Panel panel, Expander? group = null)
        {
            string section = page.Header is TextBlock header ? header.Text.ReplaceLineEndings(" ") : (string)page.Header;
            if (group != null) section += " · " + group.Header;
            foreach (UIElement child in panel.Children)
            {
                if (child is Panel nested)
                {
                    foreach (var item in SearchableSettings(page, nested, group)) yield return item;
                }
                else if (child is Expander { Content: Panel body } expander)
                {
                    foreach (var item in SearchableSettings(page, body, expander)) yield return item;
                }
                else if (child is Control control && control != WatchClearSearch)
                {
                    string caption = control switch
                    {
                        CheckBox { Content: string text } => text,
                        Button { Content: string text } => text,
                        Button { Content: TextBlock label } => label.Text.ReplaceLineEndings(" "),
                        _ => AutomationProperties.GetName(control)
                    };
                    if (string.IsNullOrWhiteSpace(caption)) continue;
                    if (control is Slider && group != null) caption = FindResource("LabelFontSize") + " · " + caption;
                    if (control == TxtApeWinrateThreshold || control == TxtApeBattleCountThreshold)
                        caption = FindResource("LabelApeIcon") + " · " + caption;
                    if (control == TxtUnicumWinrateThreshold || control == TxtUnicumBattleCountThreshold)
                        caption = FindResource("LabelUnicumIcon") + " · " + caption;
                    yield return new SettingMatch(page, control, group, caption, section);
                }
            }
        }

        private void SettingsSearch_Changed(object sender, TextChangedEventArgs e)
        {
            var results = SettingsMatches;
            string query = ((WpfTextBox)sender).Text.Trim();
            if (query.Length == 0)
            {
                results.ItemsSource = null;
                return;
            }

            bool Matches(SettingMatch item)
            {
                bool Contains(string? text) => text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
                if (Contains(item.Caption) || Contains(item.Section) || Contains(AutomationProperties.GetHelpText(item.Target))) return true;
                return item.Target is ComboBox combo && combo.Items.Cast<object>().Any(option => option switch
                {
                    ComboBoxItem choice => Contains(choice.Content as string),
                    ListItem choice => Contains(choice.Content as string),
                    _ => false
                });
            }

            results.ItemsSource = ConfigTabs.Items.Cast<TabItem>()
                .SelectMany(page => SearchableSettings(page, (Panel)page.Content))
                .Where(Matches)
                .OrderByDescending(item => item.Caption.Equals(query, StringComparison.CurrentCultureIgnoreCase))
                .ThenByDescending(item => item.Caption.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .ToArray();
            if (results.HasItems)
            {
                results.SelectedIndex = 0;
                results.ScrollIntoView(results.SelectedItem);
            }
        }

        private void SettingsClearSearch_Click(object sender, RoutedEventArgs e)
        {
            SettingsSearchBox.Clear();
            SettingsSearchBox.Focus();
        }

        private void Settings_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SettingsSearchBox.Focus();
                SettingsSearchBox.SelectAll();
                e.Handled = true;
                return;
            }
            if (!SettingsSearchBox.IsKeyboardFocusWithin && !SettingsMatches.IsKeyboardFocusWithin) return;
            var results = SettingsMatches;
            if (e.Key == Key.Escape)
                SettingsClearSearch_Click(sender, e);
            else if (e.Key == Key.Enter && results.SelectedItem is SettingMatch selected)
                OpenSetting(selected);
            else if (e.Key is Key.Down or Key.Up && results.HasItems && SettingsSearchBox.IsKeyboardFocusWithin)
            {
                int offset = e.Key == Key.Down ? 1 : -1;
                results.SelectedIndex = Math.Clamp(results.SelectedIndex + offset, 0, results.Items.Count - 1);
                results.ScrollIntoView(results.SelectedItem);
            }
            else return;
            e.Handled = true;
        }

        private void SettingsMatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: SettingMatch match }) OpenSetting(match);
        }

        private void OpenSetting(SettingMatch match)
        {
            if (match.Group != null) match.Group.IsExpanded = true;
            Control target = match.Target;
            if (!target.IsEnabled)
            {
                if (target == ChkBoxAutoCopy) target = ChkBoxTextOutputUnlocked;
                if (target == TxtWgApplicationId) target = ComboBoxAPIType;
                if (target == ComboBoxRosterPerformanceMetric || target == ComboBoxTagVisibility)
                    target = ChkBoxShowPerformanceRosterColumn;
            }
            NavigateTo(match.Page, target);
        }

        private Control? navigationTarget;
        private TabItem? navigationPage;

        internal void NavigateTo(SettingsDestination destination)
        {
            (TabItem Page, Control Target) navigation = destination switch
            {
                SettingsDestination.GamePath => (GeneralSettingsTab, ComboBoxGamePath),
                SettingsDestination.DataSource => (AdvancedSettingsTab, ComboBoxAPIType),
                SettingsDestination.RosterAppearance => (AppearanceSettingsTab, ChkBoxShowAccountRosterColumn),
                SettingsDestination.TeamSummary => (TeamSummarySettingsTab, ChkBoxTextOutputUnlocked),
                SettingsDestination.Updates => (GeneralSettingsTab, ComboBoxSoftwareUpdateChannel),
                _ => (GeneralSettingsTab, ComboBoxServer)
            };
            NavigateTo(navigation.Page, navigation.Target);
        }

        private void NavigateTo(TabItem page, Control target)
        {
            navigationTarget = target;
            navigationPage = page;
            ConfigTabs.SelectedItem = page;
            if (IsLoaded) QueueNavigationFocus();
        }

        private void QueueNavigationFocus() =>
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(FocusNavigationTarget));

        private void FocusNavigationTarget()
        {
            if (navigationTarget == null || !IsLoaded) return;
            SettingsSearchBox.Clear();
            // Window activation can restore focus to a control on the previous tab.
            // Reapply the destination after that restoration, before focusing it.
            ConfigTabs.SelectedItem = navigationPage;
            UpdateLayout();
            navigationPage?.BringIntoView();
            if (!navigationTarget.IsVisible) return;
            navigationTarget.BringIntoView();
            navigationTarget.Focus();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            settingsDraft.Cancel();
            this.Close();
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            FolderBrowserDialog dialog = new();
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                ComboBoxGamePath.Text = dialog.SelectedPath;
            }
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            string selectedInterfaceStyle = NormalizeMainInterfaceStyle(ComboBoxMainInterfaceStyle.SelectedValue?.ToString());
            int result = SaveSettings();
            if (result == 0)
            {
                if (!string.Equals(selectedInterfaceStyle, initialMainInterfaceStyle, StringComparison.Ordinal))
                {
                    System.Windows.MessageBox.Show(
                        TryFindResource("MsgBoxMainInterfaceRestart") as string ?? "The main interface style will be applied after ApeRadar restarts.",
                        TryFindResource("MsgBoxConfirmation") as string,
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                DialogResult = true;
            }
            else if (result == -1)
            {
                System.Windows.MessageBox.Show(TryFindResource("MsgBoxInputError") as string, TryFindResource("MsgBoxError") as string, MessageBoxButton.OK, MessageBoxImage.Exclamation);
            }

        }

        private void BtnDefault_Click(object sender, RoutedEventArgs e)
        {
            ApplyDefaultsForSelectedPage();
        }

        internal void ApplyDefaultsForSelectedPage()
        {
            switch (ConfigTabs.SelectedIndex)
            {
                case 0:
                    ChkBoxCheckForUpdatesOnStartup.IsChecked = Default<bool>(nameof(Properties.Settings.CheckForUpdatesOnStartup));
                    ComboBoxSoftwareUpdateChannel.SelectedValue = SoftwareReleaseSelector.NormalizeChannelSetting(Default<string>(nameof(Properties.Settings.SoftwareUpdateChannel)));
                    ComboBoxGamePath.Text = Default<string>(nameof(Properties.Settings.GamePath));
                    ChkBoxSecondaryServerEnabled.IsChecked = Default<bool>(nameof(Properties.Settings.SecondaryServerEnabled));
                    ComboBoxSecondaryServer.SelectedValue = Default<string>(nameof(Properties.Settings.SecondaryServer));
                    SliderMaximumRetryAttemptsOnError.Value = Default<int>(nameof(Properties.Settings.MaximumRetryAttemptsOnError));
                    ComboBoxServer.SelectedValue = Default<string>(nameof(Properties.Settings.Server));
                    ComboBoxShipNameLanguage.SelectedValue = Default<string>(nameof(Properties.Settings.ShipNameLanguage));
                    break;
                case 1:
                    ComboBoxMainInterfaceStyle.SelectedValue = NormalizeMainInterfaceStyle(Default<string>(nameof(Properties.Settings.MainInterfaceStyle)));
                    ComboBoxColorStyle.SelectedIndex = Default<int>(nameof(Properties.Settings.ColorStyle));
                    TxtApeIcon.Text = Default<string>(nameof(Properties.Settings.ApeIcon));
                    TxtUnicumIcon.Text = Default<string>(nameof(Properties.Settings.UnicumIcon));
                    TxtHiddenIcon.Text = Default<string>(nameof(Properties.Settings.HiddenIcon));
                    TxtWatchIcon.Text = Default<string>(nameof(Properties.Settings.WatchIcon));
                    SliderPlayerColumnFontSize.Value = Default<double>(nameof(Properties.Settings.PlayerColumnFontSize));
                    SliderStatisticsColumnFontSize.Value = Default<double>(nameof(Properties.Settings.StatisticsColumnFontSize));
                    SliderDetailedStatisticsFontSize.Value = Default<double>(nameof(Properties.Settings.DetailedStatisticsFontSize));
                    SliderOutputTextFontSize.Value = Default<double>(nameof(Properties.Settings.OutputTextFontSize));
                    ComboBoxAccountWinrateVisibility.SelectedIndex = Default<int>(nameof(Properties.Settings.AccountWinrateVisibility));
                    ComboBoxWeightedWinrateVisibility.SelectedIndex = Default<int>(nameof(Properties.Settings.WeightedWinrateVisibility));
                    ComboBoxShipWinrateVisibility.SelectedIndex = Default<int>(nameof(Properties.Settings.ShipWinrateVisibility));
                    ComboBoxAccountAvgExpVisibility.SelectedIndex = Default<int>(nameof(Properties.Settings.AccountAvgExpVisibility));
                    ComboBoxShipAvgExpVisibility.SelectedIndex = Default<int>(nameof(Properties.Settings.ShipAvgExpVisibility));
                    ComboBoxShipAvgDmgVisibility.SelectedIndex = Default<int>(nameof(Properties.Settings.ShipAvgDmgVisibility));
                    ComboBoxTagVisibility.SelectedIndex = RosterPresentationOptions.BadgeMode(
                        Default<bool>(nameof(Properties.Settings.ShowLegacyPerformanceTag)), Default<int>(nameof(Properties.Settings.TagVisibility)));
                    ComboBoxPRVisibility.SelectedIndex = Default<int>(nameof(Properties.Settings.PRVisibility));
                    ChkBoxShowShipTypeIcon.IsChecked = Default<bool>(nameof(Properties.Settings.ShowShipTypeIcon));
                    ComboBoxRosterDisplayDensity.SelectedValue = RosterDisplayDensityExtensions.Parse(Default<string>(nameof(Properties.Settings.RosterDisplayDensity))).ToSettingValue();
                    ComboBoxRosterPerformanceMetric.SelectedValue = RosterPerformanceMetricExtensions.Parse(Default<string>(nameof(Properties.Settings.RosterPerformanceMetric))).ToSettingValue();
                    ChkBoxShowAccountRosterColumn.IsChecked = Default<bool>(nameof(Properties.Settings.ShowAccountRosterColumn));
                    ChkBoxShowShipRosterColumn.IsChecked = Default<bool>(nameof(Properties.Settings.ShowShipRosterColumn));
                    ChkBoxShowTierPerformanceStats.IsChecked = Default<bool>(nameof(Properties.Settings.ShowTierPerformanceStats));
                    ChkBoxShowPerformanceRosterColumn.IsChecked = Default<bool>(nameof(Properties.Settings.ShowPerformanceRosterColumn));
                    ChkBoxShowRecentEncounterBadges.IsChecked = Default<bool>(nameof(Properties.Settings.ShowRecentEncounterBadges));
                    ChkBoxShowFixedTeammateBadges.IsChecked = Default<bool>(nameof(Properties.Settings.ShowFixedTeammateBadges));
                    ChkBoxShowCachedDataBadges.IsChecked = Default<bool>(nameof(Properties.Settings.ShowCachedDataBadges));
                    break;
                case 2:
                    ComboBoxWinrateTypeSelect.SelectedIndex = Default<int>(nameof(Properties.Settings.WinrateTypeUsed));
                    TxtApeWinrateThreshold.Text = Default<double>(nameof(Properties.Settings.ApeWinrateThreshold)).ToString("f1", CultureInfo.CurrentCulture);
                    TxtUnicumWinrateThreshold.Text = Default<double>(nameof(Properties.Settings.UnicumWinrateThreshold)).ToString("f1", CultureInfo.CurrentCulture);
                    TxtApeBattleCountThreshold.Text = Default<int>(nameof(Properties.Settings.ApeBattleCountThreshold)).ToString(CultureInfo.CurrentCulture);
                    TxtUnicumBattleCountThreshold.Text = Default<int>(nameof(Properties.Settings.UnicumBattleCountThreshold)).ToString(CultureInfo.CurrentCulture);
                    TxtWeightedWinrateAccountSoloWeightMultiplier.Text = Default<double>(nameof(Properties.Settings.WeightedWinrateAccountSoloWeightMultiplier)).ToString("f1", CultureInfo.CurrentCulture);
                    TxtWeightedWinrateAccountDiv2WeightMultiplier.Text = Default<double>(nameof(Properties.Settings.WeightedWinrateAccountDiv2WeightMultiplier)).ToString("f1", CultureInfo.CurrentCulture);
                    TxtWeightedWinrateAccountDiv3WeightMultiplier.Text = Default<double>(nameof(Properties.Settings.WeightedWinrateAccountDiv3WeightMultiplier)).ToString("f1", CultureInfo.CurrentCulture);
                    TxtWeightedWinrateShipMaxWeight.Text = Default<double>(nameof(Properties.Settings.WeightedWinrateShipMaxWeight)).ToString("f1", CultureInfo.CurrentCulture);
                    TxtWeightedWinrateShipBattlesAtMaxWeight.Text = Default<int>(nameof(Properties.Settings.WeightedWinrateShipBattlesAtMaxWeight)).ToString(CultureInfo.CurrentCulture);
                    break;
                case 3:
                    TxtOutputTextTemplateGeneralStatistics.Text = Default<string>(nameof(Properties.Settings.OutputTextTemplateGeneralStatistics));
                    TxtDelimiter.Text = Default<string>(nameof(Properties.Settings.OutputTextDelimiter));
                    ChkBoxShortMode.IsChecked = Default<bool>(nameof(Properties.Settings.OutputTextShortMode));
                    ChkBoxExcludeYourself.IsChecked = Default<bool>(nameof(Properties.Settings.OutputTextExcludeSelf));
                    ChkBoxTextOutputUnlocked.Checked -= ChkBoxTextOutputUnlocked_Checked;
                    ChkBoxTextOutputUnlocked.IsChecked = Default<bool>(nameof(Properties.Settings.OutputTextUnlock));
                    ChkBoxTextOutputUnlocked.Checked += ChkBoxTextOutputUnlocked_Checked;
                    ChkBoxAutoCopy.IsChecked = Default<bool>(nameof(Properties.Settings.OutputTextAutoCopy)) && (ChkBoxTextOutputUnlocked.IsChecked ?? false);
                    break;
                case 4:
                    TxtOutputTextTemplateParticularPlayerStatistics.Text = Default<string>(nameof(Properties.Settings.OutputTextTemplateParticularPlayerStatistics));
                    break;
                case 6:
                    ComboBoxAPIType.SelectedValue = Default<string>(nameof(Properties.Settings.APITypeSelection));
                    TxtWgApplicationId.Text = Default<string>(nameof(Properties.Settings.WgApplicationId));
                    ChkBoxEnableYuyukoAPIPush.IsChecked = Default<bool>(nameof(Properties.Settings.YuyukoAPIPushEnabled));
                    ChkBoxEnableDebugMode.IsChecked = Default<bool>(nameof(Properties.Settings.DebugMode));
                    ChkBoxShowExperimentalReplayMetrics.IsChecked = Default<bool>(nameof(Properties.Settings.ShowExperimentalReplayMetrics));
                    break;
            }
        }

        private T Default<T>(string propertyName)
        {
            return settingsDraft.Default<T>(propertyName);
        }

        private void ConfigTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (BtnDefault != null) BtnDefault.IsEnabled = ConfigTabs.SelectedIndex != 5;
        }

        internal static string NormalizeMainInterfaceStyle(string? value) =>
            string.Equals(value, "Legacy", StringComparison.OrdinalIgnoreCase) ? "Legacy" : "Dashboard";

        private void ChkBoxTextOutputUnlocked_Checked(object sender, RoutedEventArgs e)
        {
            if (System.Windows.MessageBox.Show(TryFindResource("MsgBoxOutputTextboxUnlockConfirmation") as string, TryFindResource("MsgBoxConfirmation") as string, MessageBoxButton.YesNo, MessageBoxImage.Exclamation) == MessageBoxResult.No)
            {
                ChkBoxTextOutputUnlocked.IsChecked = false;
            };
        }

        private void ChkBoxTextOutputUnlocked_Unchecked(object sender, RoutedEventArgs e)
        {
            ChkBoxAutoCopy.IsChecked = false;
        }

        private void BtnInsertGeneralStatistics_Click(object sender, RoutedEventArgs e) =>
            InsertTag(TxtOutputTextTemplateGeneralStatistics, ComboBoxTagInsertGeneralStatistics.SelectedValue);

        private void BtnInsertParticularPlayerStatistics_Click(object sender, RoutedEventArgs e) =>
            InsertTag(TxtOutputTextTemplateParticularPlayerStatistics, ComboBoxTagInsertParticularPlayerStatistics.SelectedValue);

        internal static void InsertTag(WpfTextBox editor, object? value)
        {
            if (value is not string tag || tag.Length == 0) return;
            int start = editor.SelectionStart;
            string token = $"{{{tag}}}";
            editor.SelectedText = token;
            editor.Focus();
            editor.Select(start + token.Length, 0);
        }

        private void InitializePreviews()
        {
            void UpdateApplicationId()
            {
                bool direct = ComboBoxAPIType.SelectedValue is "WG_PUBLIC";
                TxtWgApplicationId.IsEnabled = direct;
                TxtWgApplicationId.Visibility = direct ? Visibility.Visible : Visibility.Collapsed;
                WgHint.SetResourceReference(TextBlock.TextProperty, direct ? "ToolTipWgApplicationId" : "WgIdNotUsed");
            }
            ComboBoxAPIType.SelectionChanged += (_, _) => UpdateApplicationId();
            UpdateApplicationId();
            ComboBoxMainInterfaceStyle.SelectionChanged += (_, _) => UpdateSkillPreview();
            ComboBoxRosterPerformanceMetric.SelectionChanged += (_, _) => UpdateSkillPreview();
            ComboBoxTagVisibility.SelectionChanged += (_, _) => UpdateSkillPreview();
            TxtApeIcon.TextChanged += (_, _) => UpdateSkillPreview();
            TxtUnicumIcon.TextChanged += (_, _) => UpdateSkillPreview();
            ComboBoxWinrateTypeSelect.SelectionChanged += (_, _) =>
            {
                UpdateSkillPreview();
                UpdateTextPreviews();
            };
            ChkBoxShowPerformanceRosterColumn.Checked += (_, _) => UpdateSkillPreview();
            ChkBoxShowPerformanceRosterColumn.Unchecked += (_, _) => UpdateSkillPreview();
            ComboBoxSoftwareUpdateChannel.SelectionChanged += (_, _) => UpdateSoftwareUpdateStatus();
            WinrateSettingsTab.AddHandler(WpfTextBox.TextChangedEvent, new TextChangedEventHandler((_, e) =>
            {
                if (e.OriginalSource == invalidField || invalidField?.Name.StartsWith("TxtWeighted", StringComparison.Ordinal) == true)
                    ClearNumericError();
                UpdateSkillPreview();
                UpdateTextPreviews();
            }));
            foreach (var editor in new[] { TxtOutputTextTemplateGeneralStatistics, TxtOutputTextTemplateParticularPlayerStatistics, TxtDelimiter })
                editor.TextChanged += (_, _) => UpdateTextPreviews();
            foreach (var option in new[] { ChkBoxShortMode, ChkBoxExcludeYourself })
            {
                option.Checked += (_, _) => UpdateTextPreviews();
                option.Unchecked += (_, _) => UpdateTextPreviews();
            }
            UpdateSkillPreview();
            UpdateTextPreviews();
        }

        private void UpdateSkillPreview()
        {
            string selected = NormalizeMainInterfaceStyle(ComboBoxMainInterfaceStyle.SelectedValue?.ToString());
            ActiveInterfaceHint.Text = string.Format((string)FindResource("InterfaceInUse"), FindResource("CurrentStyle" + initialMainInterfaceStyle));
            if (selected != initialMainInterfaceStyle)
                ActiveInterfaceHint.Text += " · " + FindResource("MainInterfaceRestartHint");
            bool visible = ChkBoxShowPerformanceRosterColumn.IsChecked == true;
            ComboBoxRosterPerformanceMetric.IsEnabled = ComboBoxTagVisibility.IsEnabled = visible;
            BadgePreview.Visibility = visible && ComboBoxTagVisibility.SelectedIndex is 0 or 1 ? Visibility.Visible : Visibility.Collapsed;
            bool usePr = !Equals(ComboBoxRosterPerformanceMetric.SelectedValue, "Winrate");
            bool weighted = ComboBoxWinrateTypeSelect.SelectedIndex == 1;
            Player sample = previewBattle.Allies[0];
            double rate = weighted ? sample.WeightedWinrate : sample.AccountWinrate;
            bool valid = TryThresholds(out var thresholds, showError: false);
            string icon = valid ? thresholds.Badge(rate, sample.Battles, TxtApeIcon.Text, TxtUnicumIcon.Text) : "";
            BadgePreview.Text = icon.Length > 0 ? icon : (string)FindResource(valid ? "SampleWithoutBadge" : "CheckThresholds");
            BadgePreview.Opacity = icon.Length > 0 && ComboBoxTagVisibility.SelectedIndex == 1 ? 0.55 : 1;
            string number = usePr ? $"PR {sample.PR:0}" : $"{(weighted ? "WWR" : "WR")} {rate:p1}";
            var band = usePr ? PlayerSkillBandUtils.FromPr(sample.PR) : PlayerSkillBandUtils.FromWinrate(rate);
            SkillPreviewValue.Text = visible
                ? $"{number}   ·   {RosterPresentationService.SkillBandText(band)}"
                : (string)FindResource("HiddenSkillPreview");
        }

        private static Battlefield CreatePreviewBattle(string note)
        {
            static Player Sample(string name, string ship, string relation, double battles, double account,
                double weighted, double pr, WatchStatus status = WatchStatus.NONE) =>
                new(name, "1", Server.ASIA, status)
                {
                    ShipName = ship, Relation = relation, Battles = battles,
                    AccountWinrate = account, WeightedWinrate = weighted, PR = pr
                };

            var self = Sample("Sora", "Yamato", "0", 5200, .602, .581, 1920);
            self.ClanTag = "[SEA]";
            self.ShipBattles = 165;
            self.ShipWinrate = .576;
            self.ShipAvgDmgPerBattle = 86400;
            self.Note = note;
            var hidden = Sample("Reef", "Hipper", "2", -1, -1, -1, -1);
            hidden.IsHidden = true;
            return new Battlefield(
                [
                    self,
                    Sample("Echo", "Kongo", "1", 780, .46, .48, 870),
                    Sample("Wave", "Mogami", "1", 2900, .59, .57, 1620, WatchStatus.POSITIVE)
                ],
                [
                    Sample("Sky", "Fuso", "2", 240, .45, .43, 770, WatchStatus.NEGTIVE),
                    Sample("Cloud", "Zao", "2", 6200, .61, .60, 1810),
                    Sample("Rain", "Fuso", "2", 1400, .49, .51, 955, WatchStatus.CHEATER),
                    hidden
                ]);
        }

        private void UpdateTextPreviews()
        {
            var team = TxtOutputTextTemplateGeneralStatistics.Text;
            bool empty = string.IsNullOrWhiteSpace(team);
            bool valid = TryThresholds(out var thresholds, showError: false);
            GeneralStatisticsPreview.Text = empty ? (string)FindResource("TemplateEmptyHint")
                : !valid ? (string)FindResource("PreviewThresholdError")
                : TextUtils.FormatTeamSummary(previewBattle, new(team, TxtDelimiter.Text,
                    ChkBoxShortMode.IsChecked == true, ChkBoxExcludeYourself.IsChecked == true,
                    ComboBoxWinrateTypeSelect.SelectedIndex == 1, thresholds));
            TeamPreviewAction.Visibility = empty || !valid ? Visibility.Visible : Visibility.Collapsed;
            TeamPreviewAction.Content = FindResource(empty ? "UseSampleTemplate" : "CheckThresholds");

            var player = TxtOutputTextTemplateParticularPlayerStatistics.Text;
            bool blank = string.IsNullOrWhiteSpace(player);
            ParticularPlayerStatisticsPreview.Text = blank ? (string)FindResource("TemplateEmptyHint")
                : TextUtils.FormatPlayerSummary(previewBattle.Allies[0], player);
            PlayerPreviewAction.Visibility = blank ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PreviewAction_Click(object sender, RoutedEventArgs e)
        {
            bool team = sender == TeamPreviewAction;
            var editor = team ? TxtOutputTextTemplateGeneralStatistics : TxtOutputTextTemplateParticularPlayerStatistics;
            if (!string.IsNullOrWhiteSpace(editor.Text))
            {
                if (team) TryThresholds(out _, showError: true);
                return;
            }

            editor.Text = team
                ? $"{FindResource("ListItemAllyAvgAccountWinrate")} {{AllyAvgAccountWinrate}} · {FindResource("ListItemEnemyAvgAccountWinrate")} {{EnemyAvgAccountWinrate}}"
                : $"{{PlayerName}} · {{ShipName}} · {FindResource("ListItemShipWinrate")} {{ShipWinrate}}";
            editor.Focus();
            editor.CaretIndex = editor.Text.Length;
        }

        private void WatchEdit_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: Player player } && PlayerMenu.DisabledReason(player, PlayerAction.EditNote) == null)
                ApplyWatchAction(player, PlayerAction.EditNote);
        }

        private void ApplyWatchAction(Player player, PlayerAction action)
        {
            if (PlayerMenu.WatchValue(action) is WatchStatus status)
                player.WatchStatus = status;
            else if (action == PlayerAction.CustomMarker)
                player.IsCustomMarked = !player.IsCustomMarked;
            else if (action == PlayerAction.EditNote)
            {
                NoteEditWindow editor = new(player.Name) { Owner = this, NoteText = player.Note };
                editor.BeginWatchEdit(player, pendingQuickOptions ?? Properties.Settings.Default.NoteQuickOptions);
                if (editor.ShowDialog() != true) return;
                player.Note = editor.NoteText;
                player.WatchStatus = editor.SelectedWatchStatus;
                player.IsCustomMarked = editor.IsMarked;
                pendingQuickOptions = editor.QuickOptionsValue == Properties.Settings.Default.NoteQuickOptions
                    ? null : editor.QuickOptionsValue;
            }
            else if (action == PlayerAction.ClearNote)
            {
                if (!NoteEditWindow.ConfirmClear(this, player.Name)) return;
                player.Note = "";
            }
            else return;

            RefreshWatchList();
        }

        private async void BtnCheckForUpdates_Click(object sender, RoutedEventArgs e)
        {
            BtnCheckForUpdates.IsEnabled = ComboBoxSoftwareUpdateChannel.IsEnabled = false;
            string checkingFormat = TryFindResource("SoftwareUpdateStatusChecking") as string ?? "Checking from {0}…";
            TxtSoftwareUpdateStatus.Text = string.Format(checkingFormat, Properties.Settings.Default.SoftwareVersion);
            try
            {
                SoftwareUpdateCheckResult result = await SoftwareUpdateUtils.CheckForSoftwareUpdates(
                    installWhenFound: false, channelOverride: ComboBoxSoftwareUpdateChannel.SelectedValue?.ToString());
                if (!IsVisible) return;
                UpdateSoftwareUpdateStatus(result);
                if (result.Status == SoftwareUpdateCheckStatus.UpToDate)
                {
                    System.Windows.MessageBox.Show(System.Windows.Application.Current.FindResource("MsgBoxSoftwareUpdateNotFound") as string, System.Windows.Application.Current.FindResource("MsgBoxUpdate") as string, MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            finally
            {
                BtnCheckForUpdates.IsEnabled = ComboBoxSoftwareUpdateChannel.IsEnabled = true;
            }
        }

        private void BtnViewChangelog_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = SoftwareUpdateUtils.ReleaseNotesUrl,
                UseShellExecute = true
            });
        }

        private async void BtnUpdateShipList_Click(object sender, RoutedEventArgs e)
        {
            BtnUpdateShipList.IsEnabled = false;
            if (await SoftwareUpdateUtils.CheckForShipListUpdates() == false)
            {
                System.Windows.MessageBox.Show(System.Windows.Application.Current.FindResource("MsgBoxShipListUpdateNotFound") as string, System.Windows.Application.Current.FindResource("MsgBoxUpdate") as string, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            BtnUpdateShipList.IsEnabled = true;
            LabelShipListVersionDateStr.Content = $"{ShipInfoUtils.GetShipInfoVersion()} ({ShipInfoUtils.GetShipInfoDate()})";
        }

        private async void BtnUpdatePRData_Click(object sender, RoutedEventArgs e)
        {
            BtnUpdatePRData.IsEnabled = false;
            try
            {
                NotificationMessageUtils.CreateMessage(MessageType.INFO, FindResource("NotificationMessagePRDataUpdateDownloading") as string);
                await NetworkUtils.HttpDownloadFile(PRUtils.ExpectedValuesDownloadUrl, @".\Resources\Json\expected_values.json");
                PRUtils.LoadExpectedValues(@".\Resources\Json\expected_values.json");
                LabelPRDataVersionDateStr.Content = PRUtils.GetExpectedValuesDateString();
                NotificationMessageUtils.CreateMessage(MessageType.INFO, FindResource("NotificationMessagePRDataUpdateComplete") as string);
            }
            catch
            {
                NotificationMessageUtils.CreateMessage(MessageType.ERROR, FindResource("NotificationMessageUpdateConnectionError") as string);
            }
            BtnUpdatePRData.IsEnabled = true;
        }

        private readonly PlayerDataCache statsCache;
        private readonly PlayerIDCache idCache;
        private bool retryStats;
        private bool retryIds;

        private void BtnClearCache_Click(object sender, RoutedEventArgs e)
        {
            // A retry should not clear entries already refreshed in the successful cache.
            bool retrying = retryStats || retryIds;
            retryStats = (!retrying || retryStats) && !statsCache.TryClear();
            retryIds = (!retrying || retryIds) && !idCache.TryClear();
            string key = (retryStats, retryIds) switch
            {
                (true, true) => "CacheClearFailed",
                (true, false) => "CacheClearStatsFailed",
                (false, true) => "CacheClearIdsFailed",
                _ => retrying ? "CacheRetryComplete" : "NotificationMessageCacheCleared"
            };
            bool failed = retryStats || retryIds;
            BtnClearCache.SetResourceReference(ContentControl.ContentProperty, failed ? "CacheRetry" : "BtnClearCache");
            CacheStatus.SetResourceReference(TextBlock.TextProperty, key);
            CacheStatus.SetResourceReference(TextBlock.ForegroundProperty, failed ? "ErrorBrush" : "TextSecondaryBrush");
            CacheStatus.Visibility = Visibility.Visible;
            CacheStatus.BringIntoView();
            NotificationMessageUtils.CreateMessage(failed ? MessageType.ERROR : MessageType.INFO, CacheStatus.Text);
        }
    }
}
