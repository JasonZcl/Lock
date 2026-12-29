using Avalonia.Controls;

namespace Lock.Views;

public partial class PreferenceControls : UserControl
{
    private bool _updating = true;

    public PreferenceControls()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            Preferences.Changed += Refresh;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) => Preferences.Changed -= Refresh;
    }

    private void Refresh()
    {
        _updating = true;
        ThemeBox.SelectedIndex = (int)Preferences.Current.Theme;
        LanguageBox.SelectedIndex = (int)Preferences.Current.Language;
        _updating = false;
    }

    private async void SelectPreference(object? sender, SelectionChangedEventArgs args)
    {
        if (_updating || ThemeBox.SelectedIndex < 0 || LanguageBox.SelectedIndex < 0) return;
        var value = new Preferences((Appearance)ThemeBox.SelectedIndex, (Language)LanguageBox.SelectedIndex);
        if (value == Preferences.Current) return;
        value.Apply();
        try { value.Save(); }
        catch (Exception)
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
                await Dialog.Info(owner, T("PreferencesError"));
        }
    }
}
