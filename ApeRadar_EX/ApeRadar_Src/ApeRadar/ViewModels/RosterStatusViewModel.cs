using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace ApeRadar.ViewModels
{
    public enum RosterLoadState
    {
        Idle,
        Metadata,
        Refreshing,
        Complete,
        Partial,
        Failed
    }

    public sealed class RosterStatusViewModel : INotifyPropertyChanged
    {
        private RosterLoadState state;
        private string text = "";

        public event PropertyChangedEventHandler? PropertyChanged;

        public RosterLoadState State
        {
            get => state;
            private set
            {
                if (state == value) return;
                state = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(NeedsRecovery));
                OnPropertyChanged(nameof(Accent));
                OnPropertyChanged(nameof(Background));
            }
        }

        public string Text
        {
            get => text;
            private set
            {
                if (text == value) return;
                text = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsVisible));
            }
        }

        public bool IsBusy => State is RosterLoadState.Metadata or RosterLoadState.Refreshing;
        public bool IsVisible => !string.IsNullOrWhiteSpace(Text);
        public bool NeedsRecovery => State is RosterLoadState.Failed or RosterLoadState.Partial;
        public string Reason { get; private set; } = "";
        internal SettingsDestination Destination { get; private set; } = SettingsDestination.DataSource;
        public string SettingsLabel => Label(Destination switch
        {
            SettingsDestination.GamePath => "LabelGamePath",
            SettingsDestination.General => "LabelServer",
            _ => "HistoryCheckSource"
        });
        public string ActionLabel { get; private set; } = "";
        private static string Label(string key) => Application.Current?.TryFindResource(key) as string ?? key;

        public Brush Accent => State switch
        {
            RosterLoadState.Complete => new SolidColorBrush(Color.FromRgb(38, 115, 77)),
            RosterLoadState.Partial => new SolidColorBrush(Color.FromRgb(148, 98, 0)),
            RosterLoadState.Failed => new SolidColorBrush(Color.FromRgb(179, 38, 30)),
            _ => new SolidColorBrush(Color.FromRgb(36, 107, 206))
        };

        public Brush Background => State switch
        {
            RosterLoadState.Complete => new SolidColorBrush(Color.FromRgb(235, 247, 240)),
            RosterLoadState.Partial => new SolidColorBrush(Color.FromRgb(255, 247, 226)),
            RosterLoadState.Failed => new SolidColorBrush(Color.FromRgb(253, 238, 237)),
            _ => new SolidColorBrush(Color.FromRgb(234, 242, 253))
        };

        internal void Set(RosterLoadState newState, string message, string? reason = null,
            SettingsDestination destination = SettingsDestination.DataSource, string? actionKey = null)
        {
            Reason = reason ?? message;
            Destination = destination;
            ActionLabel = Label(actionKey ?? (destination == SettingsDestination.GamePath ? "BtnOpen" : "DashboardAgain"));
            State = newState;
            Text = message;
            OnPropertyChanged(nameof(Reason));
            OnPropertyChanged(nameof(SettingsLabel));
            OnPropertyChanged(nameof(ActionLabel));
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
