using ApeRadar.ViewModels;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ApeRadar.Controls
{
    internal sealed class PlayerDetailPopupController<TRow> where TRow : class
    {
        private readonly Popup popup;
        private readonly Border border;
        private readonly PlayerDetailCard card;
        private readonly FrameworkElement owner;
        private readonly DataGrid alliesGrid;
        private readonly Func<TRow, PlayerDetailCardViewModel> getDetail;
        private readonly bool openIfTargetHovered;
        private readonly bool keepOpenWhileOverRow;
        private readonly DispatcherTimer openTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
        private readonly DispatcherTimer closeTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
        private TRow? pendingRow;
        private DataGridRow? pendingTarget;
        private IInputElement? returnFocus;
        private bool pinned;
        private bool pointerOverRow;
        private bool pointerOverPopup;

        internal PlayerDetailPopupController(Popup popup, Border border, PlayerDetailCard card, FrameworkElement owner,
            DataGrid alliesGrid, DataGrid enemiesGrid, Func<TRow, PlayerDetailCardViewModel> getDetail,
            bool openIfTargetHovered = false, bool keepOpenWhileOverRow = true)
        {
            this.popup = popup;
            this.border = border;
            this.card = card;
            this.owner = owner;
            this.alliesGrid = alliesGrid;
            this.getDetail = getDetail;
            this.openIfTargetHovered = openIfTargetHovered;
            this.keepOpenWhileOverRow = keepOpenWhileOverRow;
            openTimer.Tick += OpenTimer_Tick;
            closeTimer.Tick += CloseTimer_Tick;
            AttachGrid(alliesGrid);
            AttachGrid(enemiesGrid);
            owner.ContextMenuOpening += (_, _) => Close();
            owner.Unloaded += (_, _) => Close();
            owner.PreviewMouseDown += (_, _) =>
            {
                if (pinned && !border.IsMouseOver && pendingTarget?.IsMouseOver != true) Close();
            };
            card.CloseButton.Click += (_, _) => Dismiss();
            card.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape) return;
                Dismiss();
                e.Handled = true;
            };
            popup.CustomPopupPlacementCallback = PlacePopup;
            popup.MouseEnter += PopupEntered;
            popup.MouseLeave += PopupLeft;
            popup.Closed += (_, _) =>
            {
                if (!popup.IsOpen) card.DataContext = null;
            };
        }

        private void AttachGrid(DataGrid grid)
        {
            grid.CommandBindings.Add(new CommandBinding(ApplicationCommands.Properties, (_, e) =>
            {
                if (e.Parameter is not DataGridRow row || ItemsControl.ItemsControlFromItemContainer(row) != grid) return;
                if (e.OriginalSource is DependencyObject source)
                    FindVisualParent<DataGridCell>(source)?.Focus();
                grid.SelectedItem = row.Item;
                TogglePinned(row);
                e.Handled = true;
            }));
            grid.PreviewKeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.None) return;
                if (pinned && ReferenceEquals(grid.CurrentItem, pendingRow))
                {
                    switch (e.Key)
                    {
                        case Key.Tab:
                            returnFocus = Keyboard.FocusedElement;
                            e.Handled = card.CloseButton.Focus();
                            return;
                        case Key.PageDown: card.DetailScroller.PageDown(); e.Handled = true; return;
                        case Key.PageUp: card.DetailScroller.PageUp(); e.Handled = true; return;
                    }
                }
                if (e.Key is not (Key.Enter or Key.Space)) return;
                if (grid.ItemContainerGenerator.ContainerFromItem(grid.CurrentItem ?? grid.SelectedItem) is not DataGridRow row) return;
                e.Handled = true;
                if (!e.IsRepeat) TogglePinned(row);
            };
            grid.CurrentCellChanged += (_, _) =>
            {
                // WPF clears CurrentItem when keyboard focus moves into the popup.
                if (pinned && grid.CurrentItem is TRow current && !ReferenceEquals(current, pendingRow)) Close();
            };
            grid.LoadingRow += (_, e) =>
            {
                // Replacing an item can raise LoadingRow again without an intervening UnloadingRow.
                e.Row.MouseEnter -= RowEntered;
                e.Row.MouseLeave -= RowLeft;
                e.Row.MouseEnter += RowEntered;
                e.Row.MouseLeave += RowLeft;
            };
            grid.UnloadingRow += (_, e) =>
            {
                e.Row.MouseEnter -= RowEntered;
                e.Row.MouseLeave -= RowLeft;
                if (e.Row == pendingTarget) Close();
            };
            grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
            {
                if (e.HorizontalChange != 0 || e.VerticalChange != 0) Close();
            }));
        }

        private void TogglePinned(DataGridRow target)
        {
            if (!target.IsVisible || target.Item is not TRow row || target.ContextMenu?.IsOpen == true) return;
            if (pinned && target == pendingTarget)
            {
                Close();
                return;
            }
            openTimer.Stop();
            pinned = true;
            returnFocus = target.IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
            pendingRow = row;
            pendingTarget = target;
            ShowPendingRow();
        }

        private void RowEntered(object sender, MouseEventArgs e)
        {
            if (pinned || sender is not DataGridRow { Item: TRow row } target) return;
            closeTimer.Stop();
            openTimer.Stop();
            pointerOverRow = true;
            pendingRow = row;
            pendingTarget = target;
            if (popup.IsOpen)
                ShowPendingRow();
            else
                openTimer.Start();
        }

        private void RowLeft(object sender, MouseEventArgs e)
        {
            if (pinned || sender != pendingTarget) return;
            pointerOverRow = false;
            openTimer.Stop();
            closeTimer.Stop();
            closeTimer.Start();
        }

        private void PopupEntered(object sender, MouseEventArgs e)
        {
            pointerOverPopup = true;
            closeTimer.Stop();
        }

        private void PopupLeft(object sender, MouseEventArgs e)
        {
            pointerOverPopup = false;
            if (pinned) return;
            closeTimer.Stop();
            closeTimer.Start();
        }

        internal void UpdateBounds()
        {
            System.Windows.Forms.Screen screen;
            if (pendingTarget is FrameworkElement target && target.IsLoaded && PresentationSource.FromVisual(target) != null)
            {
                Point point = target.PointToScreen(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
                screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)point.X, (int)point.Y));
            }
            else
            {
                screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            }
            DpiScale dpi = VisualTreeHelper.GetDpi(owner);
            border.Width = Math.Min(560, Math.Max(360, screen.WorkingArea.Width / dpi.DpiScaleX - 32));
            border.MaxHeight = Math.Min(720, Math.Max(300, screen.WorkingArea.Height / dpi.DpiScaleY * 0.70));
        }

        internal void Dismiss()
        {
            IInputElement? focus = returnFocus;
            Close();
            if (focus != null) Keyboard.Focus(focus);
        }

        internal void Close()
        {
            openTimer.Stop();
            closeTimer.Stop();
            pendingRow = null;
            pendingTarget = null;
            returnFocus = null;
            pinned = false;
            pointerOverRow = false;
            pointerOverPopup = false;
            popup.IsOpen = false;
            card.DataContext = null;
        }

        private void OpenTimer_Tick(object? sender, EventArgs e)
        {
            openTimer.Stop();
            if (pendingRow == null || pendingTarget == null ||
                (!pointerOverRow && !(openIfTargetHovered && pendingTarget.IsMouseOver))) return;
            ShowPendingRow();
        }

        private void ShowPendingRow()
        {
            if (pendingRow == null || pendingTarget == null || !ReferenceEquals(pendingTarget.Item, pendingRow)
                || !pendingTarget.IsVisible || pendingTarget.ContextMenu?.IsOpen == true) return;
            closeTimer.Stop();
            bool reanchor = popup.IsOpen && !ReferenceEquals(popup.PlacementTarget, pendingTarget);
            PopupAnimation animation = popup.PopupAnimation;
            try
            {
                if (reanchor)
                {
                    // WPF does not reposition an open popup when only PlacementTarget changes.
                    // Reopen without a fade so a different row gets fresh screen coordinates.
                    popup.PopupAnimation = PopupAnimation.None;
                    popup.IsOpen = false;
                }
                if (!popup.IsOpen || reanchor)
                {
                    card.DataContext = getDetail(pendingRow);
                    card.DetailScroller.ScrollToTop();
                }
                card.ModeLabel.SetResourceReference(TextBlock.TextProperty, pinned ? "DetailPinnedMode" : "DetailPinHint");
                card.ModeLabel.SetResourceReference(FrameworkElement.ToolTipProperty, pinned ? "DetailPinnedMode" : "DetailHoverMode");
                popup.PlacementTarget = pendingTarget;
                popup.Placement = PlacementMode.Custom;
                popup.StaysOpen = true;
                UpdateBounds();
                popup.IsOpen = true;
            }
            finally { popup.PopupAnimation = animation; }
            if (!pinned) closeTimer.Start();
        }

        private void CloseTimer_Tick(object? sender, EventArgs e)
        {
            closeTimer.Stop();
            if (pinned) return;
            if ((keepOpenWhileOverRow && pointerOverRow) || pointerOverPopup || border.IsMouseOver || pendingTarget?.IsMouseOver == true)
                closeTimer.Start();
            else
                Close();
        }

        private CustomPopupPlacement[] PlacePopup(Size popupSize, Size targetSize, Point offset)
        {
            double y = targetSize.Height / 2 - popupSize.Height / 2;
            bool ally = FindVisualParent<DataGrid>(pendingTarget) == alliesGrid;
            double preferredX = ally ? targetSize.Width + 8 : -popupSize.Width - 8;
            double fallbackX = ally ? -popupSize.Width - 8 : targetSize.Width + 8;
            return new[]
            {
                new CustomPopupPlacement(new Point(preferredX, y), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(fallbackX, y), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(preferredX, targetSize.Height + 6), PopupPrimaryAxis.Vertical),
                new CustomPopupPlacement(new Point(preferredX, -popupSize.Height - 6), PopupPrimaryAxis.Vertical)
            };
        }

        private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
        {
            while (child != null)
            {
                if (child is T match) return match;
                child = VisualTreeHelper.GetParent(child);
            }
            return null;
        }
    }
}
