using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Lock.Views;

public partial class AppPicker : Window
{
    private int _revision;
    private bool _running, _refreshing, _closed, _loading;
    private IReadOnlyList<Candidate> _all = [];
    private readonly Dictionary<string, Candidate> _selected = new(StringComparer.OrdinalIgnoreCase);
    internal List<Candidate> Result { get; private set; } = [];

    private readonly Func<bool, Task<IReadOnlyList<Candidate>>> _catalog;

    public AppPicker() : this(AppCatalog.GetAsync) { }

    internal AppPicker(Func<bool, Task<IReadOnlyList<Candidate>>> catalog)
    {
        _catalog = catalog;
        InitializeComponent();
        Opened += (_, _) => { Search.Focus(); _ = LoadAsync(); };
        Closed += (_, _) => { _closed = true; _revision++; };
        UpdateButton();
    }

    private async Task LoadAsync()
    {
        var revision = ++_revision;
        _loading = true;
        _all = [];
        ShowMatches();
        try
        {
            var items = await _catalog(_running);
            if (_closed || revision != _revision) return;
            _all = items.Select(item => item.Source == null ? item : item with { Source = Message(item.Source) }).ToList();
        }
        catch (Exception ex)
        {
            if (!_closed && revision == _revision) await Dialog.Info(this, Message(ex.Message), T("Error"));
        }
        finally
        {
            if (!_closed && revision == _revision)
            {
                _loading = false;
                ShowMatches();
            }
        }
    }

    private void ShowMatches()
    {
        var query = Search.Text?.Trim() ?? "";
        var items = _all.Where(a => a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || a.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        _refreshing = true;
        // Avalonia retains items that are present in the new source. Rebuild selection
        // exactly once from the path set, including items temporarily hidden by search.
        Options.SelectedItems!.Clear();
        Options.ItemsSource = items;
        foreach (var candidate in items.Where(a => _selected.ContainsKey(a.Path))) Options.SelectedItems.Add(candidate);
        _refreshing = false;
        State.IsVisible = items.Count == 0;
        State.Text = T(_loading ? "Loading" : _all.Count == 0 ? "NoCandidates" : "NoResults");
        UpdateButton();
    }

    private void SelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_refreshing) return;
        foreach (Candidate c in args.RemovedItems) _selected.Remove(c.Path);
        foreach (Candidate c in args.AddedItems) _selected[c.Path] = c;
        UpdateButton();
    }

    private void UpdateButton()
    {
        Accept.Content = T("AddSelection", _selected.Count);
        Accept.IsEnabled = _selected.Count > 0;
    }

    private void SwitchSource(object? sender, RoutedEventArgs args)
    {
        if (_running == (sender == Running)) return;
        _running = sender == Running;
        Installed.Classes.Set("active", !_running);
        Running.Classes.Set("active", _running);
        _ = LoadAsync();
    }

    private void Filter(object? sender, TextChangedEventArgs args) => ShowMatches();
    private void Reload(object? sender, RoutedEventArgs args) => _ = LoadAsync();
    private void Cancel(object? sender, RoutedEventArgs args) => Close();
    private void Confirm(object? sender, RoutedEventArgs args) => Finish();

    private void AcceptDouble(object? sender, TappedEventArgs args)
    {
        if (args.Source is Control { DataContext: Candidate candidate })
        {
            _selected[candidate.Path] = candidate;
            Finish();
        }
    }

    private async void Browse(object? sender, RoutedEventArgs args)
    {
        try
        {
            var files = await AppCatalog.BrowseAsync(this);
            if (files.Count == 0) return;
            foreach (var f in files) _selected[f.Path] = f;
            Finish();
        }
        catch (Exception e) { if (!_closed) await Dialog.Info(this, Message(e.Message), T("Error")); }
    }

    private void Finish()
    {
        if (_selected.Count == 0) return;
        Result = [.. _selected.Values];
        Close();
    }
}
