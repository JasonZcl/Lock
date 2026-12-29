using Avalonia.Controls;

namespace Lock.Views;

public partial class ConnectionWindow : Window
{
    public ConnectionWindow() => InitializeComponent();

    internal ConnectionWindow(LockClient client) : this()
    {
        void Refresh()
        {
            if (OperatingSystem.IsMacOS()) Heading.Text = T("Attention");
            Service.Refresh(client);
        }
        Opened += (_, _) =>
        {
            Preferences.Changed += Refresh;
            client.ConnectionErrorChanged += Service.UpdateError;
            Refresh();
        };
        Closed += (_, _) =>
        {
            Preferences.Changed -= Refresh;
            client.ConnectionErrorChanged -= Service.UpdateError;
        };
    }
}
