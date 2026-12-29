using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lock.Platforms.Mac;
using Lock.Platforms.Windows;

namespace Lock.Views;

public partial class AppIcon : UserControl
{
    public static readonly StyledProperty<string?> FilePathProperty = AvaloniaProperty.Register<AppIcon, string?>(nameof(FilePath));
    public string? FilePath { get => GetValue(FilePathProperty); set => SetValue(FilePathProperty, value); }
    private static readonly Dictionary<string, WeakReference<Bitmap>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim ConcurrentReads = new(3);
    private int _load;

    public AppIcon()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Refresh();
        DetachedFromVisualTree += (_, _) => { _load++; Logo.Source = null; };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FilePathProperty && this.IsAttachedToVisualTree()) Refresh();
    }

    private async void Refresh()
    {
        var load = ++_load;
        Fallback.IsVisible = true;
        Logo.Source = null;
        var path = FilePath;
        if (string.IsNullOrEmpty(path) || !AppCatalog.Allowed(path)) return;
        try
        {
            if (!Cache.TryGetValue(path, out var weak) || !weak.TryGetTarget(out var image))
            {
                await ConcurrentReads.WaitAsync();
                try
                {
                    if (load != _load) return;
                    if (OperatingSystem.IsWindows())
                    {
                        var pixels = await Task.Run(() => OperatingSystem.IsWindows() ? FileIcon.Read(path) : null);
                        if (pixels == null || load != _load) return;
                        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                        try
                        {
                            image = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(),
                                new PixelSize(32, 32), new Vector(96, 96), 128);
                        }
                        finally { handle.Free(); }
                    }
                    else if (OperatingSystem.IsMacOS())
                    {
                        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                        if (load != _load || MacWorkspace.Icon(path) is not { } bytes) return;
                        using var stream = new MemoryStream(bytes);
                        image = Bitmap.DecodeToWidth(stream, 64);
                    }
                    else return;
                    if (Cache.Count >= 512) Cache.Clear();
                    Cache[path] = new WeakReference<Bitmap>(image);
                }
                finally { ConcurrentReads.Release(); }
            }
            if (load == _load)
            {
                Logo.Source = image;
                Fallback.IsVisible = false;
            }
        }
        catch (Exception) { /* Missing, unsupported or damaged images use the vector fallback. */ }
    }
}
