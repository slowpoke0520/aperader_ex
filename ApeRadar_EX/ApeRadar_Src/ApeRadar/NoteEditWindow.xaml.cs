using ApeRadar.Utils;
using ApeRadar.Models;
using ApeRadar.Services;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace ApeRadar
{
    partial class NoteEditWindow : Window
    {
        private IReadOnlyList<string> quickOptions = Array.Empty<string>();

        private readonly string playerName;
        private string originalNote = "";
        private bool editingList;
        internal Func<string, bool>? TrySaveNote { get; init; }
        internal string QuickOptionsValue { get; private set; } = Properties.Settings.Default.NoteQuickOptions;
        internal WatchStatus SelectedWatchStatus => (WatchStatus)WatchCategoryBox.SelectedValue;
        internal bool IsMarked => WatchMarkedBox.IsChecked == true;

        public string NoteText
        {
            get { return TxtNote.Text; }
            set { originalNote = TxtNote.Text = value; }
        }

        public NoteEditWindow(string playerName)
        {
            this.playerName = playerName;
            InitializeComponent();
            TxtNotePlayerName.Text = $"{Application.Current.FindResource("NoteEditWindowPlayerName")}{playerName}";
            LoadQuickOptions();
            TxtNote.Focus();
        }

        internal void BeginWatchEdit(Player player, string quickOptionsValue)
        {
            editingList = true;
            SaveNoteButton.SetResourceReference(ContentControl.ContentProperty, "BtnOK");
            WatchFields.Visibility = Visibility.Visible;
            WatchCategoryBox.SelectedValue = player.WatchStatus;
            WatchMarkedBox.IsChecked = player.IsCustomMarked;
            QuickOptionsValue = quickOptionsValue;
            LoadQuickOptions();
            EditHint.Text = (string)FindResource("WatchDraftHint");
            EditHint.Visibility = Visibility.Visible;
        }

        internal static bool ConfirmClear(Window owner, string name) =>
            new ConfirmActionWindow("RemoveNoteTitle", string.Format((string)owner.FindResource("RemoveNoteBody"), name),
                "RemoveNoteAccept", "ConfirmDismiss", true) { Owner = owner }.ShowDialog() == true;

        private void LoadQuickOptions()
        {
            quickOptions = NoteQuickOptionUtils.GetOptions(QuickOptionsValue);
            QuickOptionsPanel.Children.Clear();
            foreach (string option in quickOptions)
            {
                Button button = new()
                {
                    Content = option,
                    Tag = option,
                    MinHeight = 28,
                    Padding = new Thickness(9, 3, 9, 3),
                    Margin = new Thickness(3)
                };
                button.Click += QuickOption_Click;
                QuickOptionsPanel.Children.Add(button);
            }
        }

        private void QuickOption_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string option }) return;
            string existing = TxtNote.Text.TrimEnd();
            string updated = existing.Length == 0 ? option : $"{existing} {option}";
            if (updated.Length > TxtNote.MaxLength)
            {
                TxtNote.Focus();
                TxtNote.CaretIndex = TxtNote.Text.Length;
                EditHint.Text = string.Format((string)FindResource("WatchNoteLimit"), TxtNote.MaxLength);
                EditHint.Visibility = Visibility.Visible;
                return;
            }
            TxtNote.Text = updated;
            TxtNote.CaretIndex = TxtNote.Text.Length;
            TxtNote.Focus();
        }

        private void BtnManageQuickOptions_Click(object sender, RoutedEventArgs e)
        {
            bool show = QuickOptionsEditor.Visibility != Visibility.Visible;
            QuickOptionsEditor.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show)
            {
                TxtQuickOptions.Text = string.Join(Environment.NewLine, quickOptions);
                TxtQuickOptions.Focus();
                if (!editingList)
                {
                    EditHint.Text = (string)FindResource("WatchQuickHint");
                    EditHint.Visibility = Visibility.Visible;
                }
            }
        }

        private void BtnSaveQuickOptions_Click(object sender, RoutedEventArgs e)
        {
            IReadOnlyList<string> options = NoteQuickOptionUtils.Normalize(
                TxtQuickOptions.Text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None));
            string serialized = NoteQuickOptionUtils.Serialize(options);
            QuickOptionsValue = serialized == NoteQuickOptionUtils.Serialize(NoteQuickOptionUtils.GetOptions("")) ? "" : serialized;
            LoadQuickOptions();
            QuickOptionsEditor.Visibility = Visibility.Collapsed;
        }

        private void BtnResetQuickOptions_Click(object sender, RoutedEventArgs e)
        {
            TxtQuickOptions.Text = string.Join(Environment.NewLine, NoteQuickOptionUtils.GetOptions(""));
            TxtQuickOptions.Focus();
        }

        private void BtnOK_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(originalNote) && string.IsNullOrWhiteSpace(NoteText))
            {
                if (!ConfirmClear(this, playerName)) return;
                TxtNote.Clear();
            }
            if (QuickOptionsEditor.Visibility == Visibility.Visible)
                BtnSaveQuickOptions_Click(sender, e);
            if (!editingList && QuickOptionsValue != Properties.Settings.Default.NoteQuickOptions)
            {
                SettingsDraft draft = new(Properties.Settings.Default);
                draft.Set(nameof(Properties.Settings.NoteQuickOptions), QuickOptionsValue);
                try { draft.Commit(Properties.Settings.Default.Save); }
                catch (Exception ex)
                {
                    LogUtils.WriteError("Quick note options save failed", ex);
                    EditHint.Text = (string)FindResource("WatchQuickSaveFailed");
                    EditHint.Visibility = Visibility.Visible;
                    return;
                }
            }
            if (TrySaveNote?.Invoke(NoteText) == false)
            {
                SaveNoteButton.SetResourceReference(ContentControl.ContentProperty, "PlayerActionRetrySave");
                EditHint.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
                EditHint.SetResourceReference(TextBlock.TextProperty, "PlayerActionSaveFailed");
                EditHint.Visibility = Visibility.Visible;
                TxtNote.Focus();
                return;
            }
            DialogResult = true;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
