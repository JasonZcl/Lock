using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Lock.Core.Ipc;
using Lock.Core.Native;

namespace Lock.Views;

internal sealed class FolderRow(FolderInfo info) : INotifyPropertyChanged
{
    private readonly DateTime? _deadline = info.RelockInSeconds is { } seconds ? DateTime.UtcNow.AddSeconds(seconds) : null;
    public FolderInfo Info => info;
    public bool HasProblem => info.Problem != null;
    public bool HealthyLock => info.Locked && !HasProblem;
    public bool Open => !info.Locked && !HasProblem;
    public string Problem => HasProblem ? Message(info.Problem) : "";
    public string Action => T(info.Locked ? "Unlock" : "Lock");
    public string Relock
    {
        get
        {
            if (_deadline == null) return T("Manual");
            var left = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((_deadline.Value - DateTime.UtcNow).TotalSeconds)));
            return T("RelockAt", left.TotalHours >= 1 ? $"{(int)left.TotalHours}:{left:mm\\:ss}" : left.ToString(@"mm\:ss"));
        }
    }
    public void Tick()
    {
        if (Open && _deadline != null) PropertyChanged?.Invoke(this, new(nameof(Relock)));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class FoldersPage : UserControl
{
    private List<FolderRow> _all = [];
    private int _request;
    internal MainWindow Host { get; set; } = null!;
    public FoldersPage() => InitializeComponent();

    internal async Task LoadAsync()
    {
        var id = ++_request;
        if (Rows.ItemsSource == null) EmptyTitle.Text = T("Loading");
        var result = await Host.Client.FolderListAsync();
        if (id != _request || !await Host.CheckAsync(result) || result.Data == null) return;
        _all = result.Data.Folders.Select(info => new FolderRow(info)).ToList();
        Translate();
    }

    internal void Translate()
    {
        if (OperatingSystem.IsMacOS()) Description.Text = T("FoldersMacHint");
        var query = Search.Text?.Trim() ?? "";
        var items = _all.Where(f => f.Info.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
            || f.Info.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        Rows.ItemsSource = items;
        Tools.IsVisible = _all.Count > 0;
        LockAllButton.IsEnabled = _all.Any(f => !f.Info.Locked);
        TableHeader.IsVisible = items.Count > 0;
        EmptyPanel.IsVisible = items.Count == 0;
        EmptyIcon.Kind = _all.Count == 0 ? Glyph.Folder : Glyph.Search;
        EmptyTitle.Text = T(_all.Count == 0 ? "EmptyFolders" : "NoResults");
        EmptyHint.Text = T(_all.Count == 0 ? "EmptyFoldersHint" : "SearchTip");
        Count.Text = T("FolderCount", _all.Count(f => f.HealthyLock), _all.Count);
        SelectionTools.IsVisible = Rows.SelectedItems!.Count > 1;
    }

    internal void FocusSearch() { if (Tools.IsVisible) { Search.Focus(); Search.SelectAll(); } }
    internal void CountDown() { foreach (var row in _all) row.Tick(); }

    private void Filter(object? sender, TextChangedEventArgs args) => Translate();
    private void Reload(object? sender, RoutedEventArgs args) => _ = LoadAsync();
    private void Selected(object? sender, SelectionChangedEventArgs args) => SelectionTools.IsVisible = Rows.SelectedItems!.Count > 1;

    private async void Add(object? sender, RoutedEventArgs args)
    {
        try
        {
            var selection = await Host.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = T("AddFolder"), AllowMultiple = true,
            });
            var paths = new List<string>();
            foreach (var item in selection)
            {
                using (item)
                    if (item.TryGetLocalPath() is { } path) paths.Add(Path.TrimEndingDirectorySeparator(path));
            }
            if (paths.Count == 0 || !Host.Active) return;
            var text = T("LockConfirm") + "\n\n" + string.Join("\n", paths);
            if (!await Dialog.Confirm(Host, T("LockFolders", paths.Count), text, "Lock")) return;
            Search.Text = "";
            await ExecuteAsync(paths, "Add");
        }
        catch (Exception e) { if (Host.Active) await Dialog.Info(Host, Message(e.Message), T("Error")); }
    }

    private void Toggle(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: FolderRow row }) _ = ExecuteAsync([row.Info.Path], row.Info.Locked ? "Unlock" : "Lock");
    }

    private void RemoveOne(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: FolderRow row }) _ = ExecuteAsync([row.Info.Path], "Remove");
    }

    private void LockAll(object? sender, RoutedEventArgs args)
        => _ = ExecuteAsync(_all.Where(f => !f.Info.Locked).Select(f => f.Info.Path).ToList(), "Lock");

    private void SelectedAction(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string action }) return;
        var paths = Rows.SelectedItems!.OfType<FolderRow>()
            .Where(f => action == "Remove" || (action == "Unlock") == f.Info.Locked)
            .Select(f => f.Info.Path).ToList();
        _ = ExecuteAsync(paths, action);
    }

    private async Task ExecuteAsync(List<string> paths, string action)
    {
        if (paths.Count == 0 || Host.Busy || !Host.Active) return;
        if (action == "Remove" && !await Dialog.Confirm(Host, T("RemoveFolders", paths.Count),
            string.Join("\n", paths), "Remove")) return;
        if (!Host.Active) return;
        Host.SetBusy(true);
        var errors = new List<string>();
        try
        {
            foreach (var path in paths)
            {
                if (!Host.Active) break;
                var result = await (action switch
                {
                    "Add" => Host.Client.FolderAddAsync(path),
                    "Remove" => Host.Client.FolderRemoveAsync(path),
                    "Lock" => Host.Client.FolderLockAsync(path),
                    _ => Host.Client.FolderUnlockAsync(path),
                });
                if (result.Code == "unauthorized") { Host.RequireLogin(); return; }
                if (!result.Ok) errors.Add($"{path}\n{Message(result.Error)}");
                if (OperatingSystem.IsWindows())
                {
                    NativeMethods.NotifyFolderChanged(path);
                    // Large batch selections must stay below the service request rate limit.
                    if (paths.Count > 15) await Task.Delay(45);
                }
            }
        }
        finally { Host.SetBusy(false); }
        if (!Host.Active) return;
        await LoadAsync();
        if (!Host.Active) return;
        if (errors.Count > 0) await Dialog.Info(Host, string.Join("\n\n", errors), T("FolderError"));
        else Host.Notify(T("Success"));
    }
}
