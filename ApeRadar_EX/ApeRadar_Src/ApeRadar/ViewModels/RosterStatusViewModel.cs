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
        private string messageKey = "";
        private string? reasonKey;
        private string actionKey = "";
        private int? missing;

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

        public string Text => missing.HasValue ? string.Format(Label(messageKey), missing.Value) : Label(messageKey);

        public bool IsBusy => State is RosterLoadState.Metadata or RosterLoadState.Refreshing;
        public bool IsVisible => !string.IsNullOrWhiteSpace(Text);
        public bool NeedsRecovery => State is RosterLoadState.Failed or RosterLoadState.Partial;
        public string Reason => string.IsNullOrEmpty(reasonKey) ? Text :
            messageKey == "RosterKeptCache" ? $"{Text} {Label(reasonKey)}" : Label(reasonKey);
        internal SettingsDestination Destination { get; private set; } = SettingsDestination.DataSource;
        public string SettingsLabel => Label(Destination switch
        {
            SettingsDestination.GamePath => "LabelGamePath",
            SettingsDestination.General => "LabelServer",
            _ => "HistoryCheckSource"
        });
        public string ActionLabel => Label(actionKey);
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

        internal void Set(RosterLoadState newState, string messageKey, string? reasonKey = null,
            SettingsDestination destination = SettingsDestination.DataSource, string? actionKey = null, int? missing = null)
        {
            this.messageKey = messageKey;
            this.reasonKey = reasonKey;
            this.missing = missing;
            Destination = destination;
            this.actionKey = actionKey ?? (destination == SettingsDestination.GamePath ? "BtnOpen" : "DashboardAgain");
            State = newState;
            RefreshLanguage();
        }

        internal void RefreshLanguage()
        {
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(IsVisible));
            OnPropertyChanged(nameof(Reason));
            OnPropertyChanged(nameof(SettingsLabel));
            OnPropertyChanged(nameof(ActionLabel));
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
