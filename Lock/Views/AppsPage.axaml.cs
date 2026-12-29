using Avalonia.Controls;
using Avalonia.Interactivity;
using Lock.Core.Models;

namespace Lock.Views;

internal sealed record AppRow(LockedApp Model, int Index)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Model.DisplayName) ? Model.ExeName : Model.DisplayName;
    public string Path => Model.FullPath ?? Model.ExeName;
    public int Mode => Model.MatchMode == MatchMode.FullPath ? 0 : 1;
    public bool HasPath => !string.IsNullOrWhiteSpace(Model.FullPath);
    public string State => T(Model.Enabled ? "Enabled" : "Disabled");
}

public partial class AppsPage : UserControl
{
    internal MainWindow Host { get; set; } = null!;
    private bool _refreshing;
    private bool? _chinese;

    public AppsPage() => InitializeComponent();

    internal void Refresh()
    {
        if (Host == null || _refreshing) return;
        _refreshing = true;
        if (_chinese != Preferences.Current.Chinese)
        {
            _chinese = Preferences.Current.Chinese;
            var selected = Math.Max(0, Filter.SelectedIndex);
            Filter.ItemsSource = new[] { T("All"), T("Enabled"), T("Disabled") };
            Filter.SelectedIndex = selected;
        }
        var items = Host.Current.LockedApps;
        if (OperatingSystem.IsMacOS()) Description.Text = T("AppsMacHint");
        var query = Search.Text?.Trim() ?? "";
        var filter = Filter.SelectedIndex;
        var rows = items.Select((app, index) => new AppRow(app, index))
            .Where(row => (filter <= 0 || row.Model.Enabled == (filter == 1)) &&
                (row.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                 || row.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
                 || row.Model.ExeName.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        Rows.ItemsSource = rows;
        Tools.IsVisible = items.Count > 0;
        TableHeader.IsVisible = rows.Count > 0;
        EmptyPanel.IsVisible = rows.Count == 0;
        EmptyIcon.Kind = items.Count == 0 ? Glyph.Apps : Glyph.Search;
        EmptyLock.IsVisible = items.Count == 0;
        EmptyTitle.Text = T(items.Count == 0 ? "EmptyApps" : "NoResults");
        EmptyHint.Text = T(items.Count == 0 ? "EmptyAppsHint" : "SearchTip");
        Count.Text = T("RuleCount", items.Count(a => a.Enabled), items.Count);
        RemoveSelected.IsEnabled = Rows.SelectedItems!.Count > 0;
        _refreshing = false;
    }

    internal void FocusSearch() { if (Tools.IsVisible) { Search.Focus(); Search.SelectAll(); } }
    private void SearchChanged(object? sender, TextChangedEventArgs args) => Refresh();
    private void FilterChanged(object? sender, SelectionChangedEventArgs args) => Refresh();
    private void SelectRows(object? sender, SelectionChangedEventArgs args)
    {
        if (args.Source == Rows) RemoveSelected.IsEnabled = Rows.SelectedItems!.Count > 0;
    }

    private async void Add(object? sender, RoutedEventArgs args)
    {
        var picker = new AppPicker();
        await picker.ShowDialog(Host);
        if (picker.Result.Count == 0 || !Host.Active) return;
        var next = Host.Current.Copy();
        var seen = next.LockedApps.Select(a => a.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = picker.Result.Where(c => AppCatalog.Allowed(c.Path)).Select(c => c.Rule())
            .Where(app => seen.Add(app.Key)).ToList();
        if (added.Count == 0) { await Dialog.Info(Host, T("Duplicate")); return; }
        if (next.LockedApps.Count + added.Count > 512) { await Dialog.Info(Host, T("AppLimit")); return; }
        next.LockedApps.AddRange(added);
        if (!await Host.SaveAsync(next, T("Added", added.Count))) return;
        Search.Text = "";
        Filter.SelectedIndex = 0;
        Refresh();
        Rows.ScrollIntoView(next.LockedApps.Count - 1);
        if (added.Any(a => a.MatchMode == MatchMode.ExeName)) await Dialog.Info(Host, T("Alias"));
    }

    private async void Toggle(object? sender, RoutedEventArgs args)
    {
        if (sender is not ToggleSwitch { DataContext: AppRow row } || !IsCurrent(row)) return;
        var next = Host.Current.Copy();
        next.LockedApps[row.Index].Enabled = !row.Model.Enabled;
        await Host.SaveAsync(next);
    }

    private bool IsCurrent(AppRow row) => Host.Active && !Host.Busy
        && ReferenceEquals(Host.Current.LockedApps.ElementAtOrDefault(row.Index), row.Model);

    private async void ModeChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_refreshing || sender is not ComboBox { DataContext: AppRow row, IsLoaded: true } box
            || box.SelectedIndex < 0 || box.SelectedIndex == row.Mode || !IsCurrent(row)) return;
        var next = Host.Current.Copy();
        var changed = next.LockedApps[row.Index];
        changed.MatchMode = box.SelectedIndex == 0 ? MatchMode.FullPath : MatchMode.ExeName;
        if (next.LockedApps.Any(other => other != changed && other.Key == changed.Key))
        {
            Refresh();
            await Dialog.Info(Host, T("Duplicate"));
            return;
        }
        await Host.SaveAsync(next);
    }

    private async void RemoveOne(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: AppRow row }) await RemoveAsync([row]);
    }

    private async void RemoveMany(object? sender, RoutedEventArgs args)
        => await RemoveAsync(Rows.SelectedItems!.OfType<AppRow>().ToList());

    private async Task RemoveAsync(List<AppRow> rows)
    {
        if (rows.Count == 0 || !await Dialog.Confirm(Host, T("Remove"), T("RemoveApps", rows.Count), "Remove")) return;
        if (!rows.All(IsCurrent)) return;
        var next = Host.Current.Copy();
        foreach (var row in rows.OrderByDescending(r => r.Index)) next.LockedApps.RemoveAt(row.Index);
        await Host.SaveAsync(next);
    }
}
