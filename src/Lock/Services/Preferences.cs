using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Lock.Core.Services;

namespace Lock.Services;

[JsonConverter(typeof(JsonStringEnumConverter<Appearance>))]
internal enum Appearance { System, Light, Dark }

[JsonConverter(typeof(JsonStringEnumConverter<Language>))]
internal enum Language { System, Chinese, English }

internal sealed record Preferences(Appearance Theme = Appearance.System, Language Language = Language.System)
{
    private static readonly CultureInfo SystemCulture = CultureInfo.CurrentUICulture;
    private static readonly string FileName = Path.Combine(
        Environment.GetEnvironmentVariable("APPLOCK_DATA") is { Length: > 0 } dir ? Path.GetFullPath(dir) :
        OperatingSystem.IsMacOS() ? ConfigStore.DataDirectory :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppLock"), "ui.json");

    public static Preferences Current { get; private set; } = new();
    public static event Action? Changed;
    public bool Chinese => Language == Language.Chinese || Language == Language.System && SystemCulture.TwoLetterISOLanguageName == "zh";

    public static Preferences Load(string? path = null)
    {
        try
        {
            var file = new FileInfo(path ?? FileName);
            if (!file.Exists || file.Length > 4096) return new();
            var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file.FullName));
            return value != null && Enum.IsDefined(value.Theme) && Enum.IsDefined(value.Language) ? value : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Apply()
    {
        Current = this;
        var app = Application.Current!;
        app.Resources["UiFont"] = OperatingSystem.IsMacOS()
            ? new FontFamily("fonts:Inter#Inter, PingFang SC")
            : new FontFamily("fonts:Inter#Inter, Microsoft YaHei UI, Segoe UI");
        app.RequestedThemeVariant = Theme switch
        {
            Appearance.Dark => ThemeVariant.Dark,
            Appearance.Light => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
        foreach (var (key, pair) in Strings.Catalog)
            app.Resources["L." + key] = Chinese ? pair.Zh : pair.En;
        Changed?.Invoke();
    }

    public void Save(string? path = null)
    {
        var target = path ?? FileName;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, target, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
