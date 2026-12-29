using Avalonia.Controls;
using Avalonia.Interactivity;
using Lock.Core.Models;

namespace Lock.Views;

internal sealed record LogRow(LogEntry Entry)
{
    public string User => string.IsNullOrWhiteSpace(Entry.User) ? "—" :
        Entry.User is "服务启动" or "托盘程序断开" or "到期" ? Message(Entry.User) : Entry.User;
    public string Name => !string.IsNullOrWhiteSpace(Entry.DisplayName) ? Entry.DisplayName
        : !string.IsNullOrWhiteSpace(Entry.ExeName) ? Entry.ExeName : "AppLock";
    public string Event => Message(Entry.Event);
    public string Time => Entry.Time.ToLocalTime().ToString("HH:mm:ss");
    public string Date => Entry.Time.ToLocalTime().ToString("yyyy-MM-dd");
    public bool Failure => Entry.Event is LogEvents.AttemptsExceeded or LogEvents.LoginFailed or LogEvents.WrongPassword
        or LogEvents.FolderUnlockFailed or LogEvents.FolderError or LogEvents.HideFailed or LogEvents.SuspendFailed
        or LogEvents.AgentLost or LogEvents.NoAgent;
    public bool Success => Entry.Event is LogEvents.Unlocked or LogEvents.FolderUnlocked or LogEvents.FolderLocked
        or LogEvents.FolderRelocked or LogEvents.FolderAdded;
    public Glyph Kind => Failure ? Glyph.Warn : Entry.Event switch
    {
        LogEvents.SettingsChanged => Glyph.Settings,
        LogEvents.Unlocked or LogEvents.FolderUnlocked => Glyph.Unlock,
        LogEvents.PasswordChanged or LogEvents.PasswordReset => Glyph.Key,
        LogEvents.FolderLocked or LogEvents.FolderRelocked => Glyph.Lock,
        LogEvents.FolderAdded or LogEvents.FolderRemoved => Glyph.Folder,
        LogEvents.Cancelled => Glyph.Close,
        _ => Glyph.Apps,
    };
}

public partial class ActivityPage : UserControl
{
    private int _page, _total, _request;
    private int PageSize => SizeBox.SelectedIndex switch { 0 => 20, 2 => 100, 3 => 200, _ => 50 };
    private int Pages => Math.Max(1, (_total + PageSize - 1) / PageSize);
    private List<LogEntry> _entries = [];
    internal MainWindow Host { get; set; } = null!;
    public ActivityPage() => InitializeComponent();

    internal async Task LoadAsync(int page)
    {
        var request = ++_request;
        var size = PageSize;
        var result = await Host.Client.GetLogAsync(Math.Max(0, page) * size, size);
        if (request != _request || !await Host.CheckAsync(result) || result.Data == null) return;
        _total = result.Data.Total;
        _page = Math.Clamp(page, 0, Pages - 1);
        if (_page != page) { await LoadAsync(_page); return; }
        _entries = result.Data.Entries;
        Translate();
        if (_entries.Count > 0) Rows.ScrollIntoView(0);
    }

    internal void Translate()
    {
        Header.IsVisible = _entries.Count > 0;
        EmptyPanel.IsVisible = _entries.Count == 0;
        Rows.ItemsSource = _entries.Select(e => new LogRow(e)).ToList();
        Count.Text = T("Total", _total);
        PageLabel.Text = T("Page", _page + 1, Pages);
        First.IsEnabled = Prev.IsEnabled = _page > 0;
        Next.IsEnabled = Last.IsEnabled = _page < Pages - 1;
    }

    private void Navigate(object? sender, RoutedEventArgs args) => _ = LoadAsync(((Button)sender!).Tag switch
    {
        "First" or "Refresh" => 0, "Prev" => _page - 1, "Next" => _page + 1, _ => Pages - 1,
    });

    private void Resize(object? sender, SelectionChangedEventArgs args)
    {
        if (Host != null && IsVisible) _ = LoadAsync(0);
    }

    private async void Details(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: LogRow row }) return;
        var e = row.Entry;
        var lines = new List<string> { row.Name, $"{row.Date}  {row.Time}", T("User") + " · " + row.User };
        if (e.SessionId != 0) lines.Add(T("Session") + " · " + e.SessionId);
        if (e.Pid != 0) lines.Add("PID · " + e.Pid);
        if (!string.IsNullOrWhiteSpace(e.FullPath)) lines.Add(e.FullPath);
        if (!string.IsNullOrWhiteSpace(e.Detail)) lines.Add(Message(e.Detail));
        await Dialog.Info(Host, string.Join("\n", lines), row.Event);
    }
}
