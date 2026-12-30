using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Lock.Views;

public partial class Dialog : Window
{
    private string _choice = "Cancel";

    public Dialog() => InitializeComponent();

    public static Task Info(Window? owner, string text, string? title = null) =>
        Ask(owner, title ?? T("Title"), text, "OK", cancel: false);

    public static async Task<bool> Confirm(Window? owner, string title, string text, string accept = "Confirm") =>
        await Ask(owner, title, text, accept) == accept;

    public static async Task<string> Ask(Window? owner, string title, string text, string accept,
        string? secondary = null, bool cancel = true)
    {
        var dialog = new Dialog();
        dialog.Heading.Text = title;
        dialog.Description.Text = text;
        dialog.Description.IsVisible = text.Length > 0;
        dialog.AcceptButton.Tag = accept;
        dialog.AcceptButton.Content = T(accept);
        dialog.CancelButton.IsVisible = cancel;
        dialog.AcceptButton.IsDefault = !cancel;
        if (secondary != null)
        {
            dialog.SecondaryButton.IsVisible = true;
            dialog.SecondaryButton.Tag = secondary;
            dialog.SecondaryButton.Content = T(secondary);
        }
        await ShowAsync(dialog, owner);
        return dialog._choice;
    }

    private void Choose(object? sender, RoutedEventArgs args)
    {
        _choice = (string)((Button)sender!).Tag!;
        Close();
    }

    internal static Task ShowAsync(Window window, Window? owner)
    {
        if (owner is { IsVisible: true }) return window.ShowDialog(owner);
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => completion.TrySetResult();
        window.Show();
        window.Activate();
        return completion.Task;
    }
}
