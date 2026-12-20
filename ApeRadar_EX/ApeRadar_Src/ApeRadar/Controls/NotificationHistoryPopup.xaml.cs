using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ApeRadar.Controls
{
    internal partial class NotificationHistoryPopup : Popup
    {
        public NotificationHistoryPopup() => InitializeComponent();

        internal void Toggle(Button source)
        {
            if (IsOpen)
            {
                Dismiss();
                return;
            }

            PlacementTarget = source;
            IsOpen = true;
        }

        private void History_Opened(object sender, System.EventArgs e)
        {
            if (!Messages.HasItems)
            {
                CloseHistory.Focus();
                return;
            }

            var latest = Messages.Items[^1];
            Messages.SelectedItem = latest;
            Messages.ScrollIntoView(latest, MessageColumn);
            Messages.CurrentCell = new DataGridCellInfo(latest, MessageColumn);
            Messages.UpdateLayout();
            if (MessageColumn.GetCellContent(latest)?.Parent is DataGridCell cell) cell.Focus();
            else Messages.Focus();
        }

        internal void Dismiss()
        {
            IsOpen = false;
            PlacementTarget?.Focus();
        }

        private void History_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            Dismiss();
            e.Handled = true;
        }

        private void CloseHistory_Click(object sender, RoutedEventArgs e) => Dismiss();
    }
}
