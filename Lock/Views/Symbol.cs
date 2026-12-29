using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Lock.Views;

public enum Glyph
{
    Apps, Folder, History, Settings, Lock, Unlock, Plus, Search, Shield, Trash, More, Chevron, Arrow,
    Browse, Refresh, Monitor, Sun, Moon, Globe, Left, Right, Check, Close, Copy, Key, Warn, Pause, Play, List, Power
}

/// <summary>Outlined 24-unit symbols inherit the surrounding control's theme and interaction state.</summary>
public sealed class Symbol : TemplatedControl
{
    public static readonly StyledProperty<Glyph> KindProperty = AvaloniaProperty.Register<Symbol, Glyph>(nameof(Kind));
    public Glyph Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    private static readonly Dictionary<Glyph, Geometry> GeometryCache = [];

    static Symbol()
    {
        WidthProperty.OverrideDefaultValue<Symbol>(19);
        HeightProperty.OverrideDefaultValue<Symbol>(19);
        AffectsRender<Symbol>(KindProperty, ForegroundProperty);
    }

    public override void Render(DrawingContext context)
    {
        if (!GeometryCache.TryGetValue(Kind, out var geometry))
            GeometryCache[Kind] = geometry = StreamGeometry.Parse(Shape(Kind));
        using var transform = context.PushTransform(Matrix.CreateScale(Bounds.Width / 24, Bounds.Height / 24));
        context.DrawGeometry(null, new Pen(Foreground, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
    }

    private static string Shape(Glyph kind) => kind switch
    {
        Glyph.Apps => "M5 3H8Q10 3 10 5V8Q10 10 8 10H5Q3 10 3 8V5Q3 3 5 3Z M16 3H19Q21 3 21 5V8Q21 10 19 10H16Q14 10 14 8V5Q14 3 16 3Z M5 14H8Q10 14 10 16V19Q10 21 8 21H5Q3 21 3 19V16Q3 14 5 14Z M16 14H19Q21 14 21 16V19Q21 21 19 21H16Q14 21 14 19V16Q14 14 16 14Z",
        Glyph.Folder => "M2 18V6Q2 4 4 4H9L12 7H20Q22 7 22 9V18Q22 20 20 20H4Q2 20 2 18Z M2 10H22",
        Glyph.History => "M3 5V10H8 M3.4 9.6A9 9 0 1 1 4 16 M12 7V12L15.5 14.5",
        Glyph.Settings => "M10 2H14L14.7 4.7L17 6L19.6 5.3L21.6 8.7L19.7 10.8V13.2L21.6 15.3L19.6 18.7L17 18L14.7 19.3L14 22H10L9.3 19.3L7 18L4.4 18.7L2.4 15.3L4.3 13.2V10.8L2.4 8.7L4.4 5.3L7 6L9.3 4.7Z M15.4 12A3.4 3.4 0 1 1 8.6 12A3.4 3.4 0 1 1 15.4 12Z",
        Glyph.Lock or Glyph.Unlock => "M6 10H18Q20 10 20 12V19Q20 21 18 21H6Q4 21 4 19V12Q4 10 6 10Z M12 14V17 M7 10V7A5 5 0 0 1 17 7" + (kind == Glyph.Lock ? "V10" : ""),
        Glyph.Plus => "M12 4V20 M4 12H20",
        Glyph.Search => "M17.5 10A7.5 7.5 0 1 1 2.5 10A7.5 7.5 0 1 1 17.5 10Z M15.5 15.5L21 21",
        Glyph.Shield => "M12 2L21 5.5V11C21 16 16.5 20 12 22C7.5 20 3 16 3 11V5.5Z M8 12L11 15L16 9",
        Glyph.Trash => "M3.5 6H20.5 M9 6V3H15V6 M5.5 6L6.5 19Q6.5 21 8.5 21H15.5Q17.5 21 17.5 19L18.5 6 M10 10V17 M14 10V17",
        Glyph.More => "M5 12H5.3 M12 12H12.3 M19 12H19.3",
        Glyph.Chevron => "M6 9L12 15L18 9",
        Glyph.Arrow => "M4 12H20 M14 6L20 12L14 18",
        Glyph.Browse => "M8 3H4Q2 3 2 5V9 M16 3H20Q22 3 22 5V9 M8 21H4Q2 21 2 19V15 M16 21H20Q22 21 22 19V15 M8 12H16 M12 8V16",
        Glyph.Refresh => "M20.5 4V10H15 M20.5 10A8.7 8.7 0 0 0 4 8 M3.5 20V14H9 M3.5 14A8.7 8.7 0 0 0 20 16",
        Glyph.Monitor => "M4 4H20Q22 4 22 6V15Q22 17 20 17H4Q2 17 2 15V6Q2 4 4 4Z M12 17V21 M8 21H16",
        Glyph.Sun => "M17 12A5 5 0 1 1 7 12A5 5 0 1 1 17 12Z M12 2V4 M12 20V22 M2 12H4 M20 12H22 M5 5L6.5 6.5 M17.5 17.5L19 19 M5 19L6.5 17.5 M17.5 6.5L19 5",
        Glyph.Moon => "M20.7 14.5A9 9 0 1 1 9.5 3.3A8.4 8.4 0 0 0 20.7 14.5Z",
        Glyph.Globe => "M22 12A10 10 0 1 1 2 12A10 10 0 1 1 22 12Z M2 12H22 M12 2C6 8 6 16 12 22C18 16 18 8 12 2Z",
        Glyph.Left => "M15 5L8 12L15 19",
        Glyph.Right => "M9 5L16 12L9 19",
        Glyph.Check => "M4 12L10 18L20 6",
        Glyph.Close => "M6 6L18 18 M6 18L18 6",
        Glyph.Copy => "M10 8H19Q21 8 21 10V19Q21 21 19 21H10Q8 21 8 19V10Q8 8 10 8Z M4 16Q3 16 3 14V5Q3 3 5 3H14Q16 3 16 5",
        Glyph.Key => "M14 13A6 6 0 1 0 11 10L3 18V21H7V18H10V16Z M17 7H17.1",
        Glyph.Warn => "M10 4L2.5 18Q1 21 4 21H20Q23 21 21.5 18L14 4Q12 1 10 4Z M12 9V14 M12 17H12.1",
        Glyph.Pause => "M8 5V19 M16 5V19",
        Glyph.Play => "M6 4V20L20 12Z",
        Glyph.List => "M4 6H4.2 M4 12H4.2 M4 18H4.2 M9 6H20 M9 12H20 M9 18H20",
        Glyph.Power => "M12 2V11 M7 5A9 9 0 1 0 17 5",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
