using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Lock;

public sealed partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Preferences.Load().Apply();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            StartDesktop(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    partial void StartDesktop(IClassicDesktopStyleApplicationLifetime desktop);
}
