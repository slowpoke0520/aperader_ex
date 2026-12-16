using System.Windows;

namespace ApeRadar
{
    internal partial class ConfirmActionWindow : Window
    {
        internal ConfirmActionWindow(string title, string message, string accept, string dismiss, bool destructive = false)
        {
            InitializeComponent();
            Title = (string)FindResource(title);
            Message.Text = message;
            Accept.Content = FindResource(accept);
            Dismiss.Content = FindResource(dismiss);
            if (destructive) Accept.SetResourceReference(StyleProperty, "DangerButtonStyle");
            Loaded += (_, _) => Dismiss.Focus();
        }

        private void Accept_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    }
}
