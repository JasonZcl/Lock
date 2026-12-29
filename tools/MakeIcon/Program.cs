using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

// With no arguments regenerate the project resources. Pass a path ending in
// .ico to preview all three formats and the small tray icon in another folder.
if (args.Length > 1 || (args.Length == 1 && !args[0].EndsWith(".ico", StringComparison.OrdinalIgnoreCase)))
    throw new ArgumentException("Usage: dotnet run --project tools/MakeIcon -- [output.ico]");

var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root != null && !File.Exists(Path.Combine(root.FullName, "Lock.sln"))) root = root.Parent;
var ico = args.Length == 1 ? Path.GetFullPath(args[0]) :
    Path.Combine(root?.FullName ?? throw new DirectoryNotFoundException("Lock.sln"), "src", "Lock", "Assets", "applock.ico");
var icns = args.Length == 1 ? Path.ChangeExtension(ico, ".icns") :
    Path.Combine(root!.FullName, "installer", "macOS", "AppLock.icns");
var png = Path.ChangeExtension(ico, ".png");
var tray = Path.Combine(Path.GetDirectoryName(ico)!, Path.GetFileNameWithoutExtension(ico) + "-tray.png");

using var original = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "applock-master.png"))
    ?? throw new InvalidDataException("Could not decode the icon master");
if (original.Width != original.Height || original.Width < 1024 || original.GetPixel(0, 0).Alpha != 0)
    throw new InvalidDataException("Use a square transparent icon of at least 1024 pixels");

int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
var frames = sizes.ToDictionary(size => size, size => Render(original, size, size));
var mac = new (string Tag, int Size)[]
{
    ("icp4", 16), ("icp5", 32), ("icp6", 64), ("ic07", 128), ("ic08", 256),
    ("ic09", 512), ("ic10", 1024), ("ic11", 32), ("ic12", 64), ("ic13", 256), ("ic14", 512)
};
// Leave room for the Dock's optical margins. The master already has a thin clear rim.
var macFrames = mac.Select(x => x.Size).Distinct().ToDictionary(size => size,
    size => Render(original, size, size - 2 * Math.Max(1, (int)Math.Round(size * 0.08))));

Directory.CreateDirectory(Path.GetDirectoryName(ico)!);
Directory.CreateDirectory(Path.GetDirectoryName(icns)!);
File.WriteAllBytes(png, frames[256]);
File.WriteAllBytes(tray, frames[64]);
using (var file = new BinaryWriter(File.Create(ico)))
{
    file.Write((ushort)0);
    file.Write((ushort)1);
    file.Write((ushort)sizes.Length);
    int offset = 6 + 16 * sizes.Length;
    foreach (int size in sizes)
    {
        // A zero in either ICO dimension represents 256 pixels.
        byte dimension = (byte)(size == 256 ? 0 : size);
        file.Write(new byte[] { dimension, dimension, 0, 0 });
        file.Write((ushort)1);
        file.Write((ushort)32);
        file.Write(frames[size].Length);
        file.Write(offset);
        offset += frames[size].Length;
    }
    foreach (int size in sizes) file.Write(frames[size]);
}
using (var file = new BinaryWriter(File.Create(icns)))
{
    void Header(string type, int size)
    {
        file.Write(Encoding.ASCII.GetBytes(type));
        file.Write(BinaryPrimitives.ReverseEndianness(size));
    }
    Header("icns", 8 + mac.Sum(entry => 8 + macFrames[entry.Size].Length));
    foreach (var (type, size) in mac)
    {
        Header(type, 8 + macFrames[size].Length);
        file.Write(macFrames[size]);
    }
}
Console.WriteLine($"Windows {ico} ({sizes.Length} sizes), desktop {png}, tray {tray}");
Console.WriteLine($"macOS {icns} ({mac.Length} entries up to 1024 px)");

static SKBitmap Resize(SKBitmap input, int size)
{
    // Reduce in stages so the keyhole stays clear on the smallest icons.
    if (input.Width / 2 > size)
    {
        using var half = Resize(input, input.Width / 2);
        return Resize(half, size);
    }
    return input.Resize(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul),
        new SKSamplingOptions(SKCubicResampler.Mitchell)) ?? throw new InvalidDataException("Icon resizing failed");
}

static byte[] Render(SKBitmap input, int canvasSize, int size)
{
    using var scaled = Resize(input, size);
    using var bitmap = new SKBitmap(canvasSize, canvasSize, SKColorType.Rgba8888, SKAlphaType.Premul);
    using (var canvas = new SKCanvas(bitmap))
    {
        canvas.Clear(SKColors.Transparent);
        int offset = (canvasSize - size) / 2;
        canvas.DrawBitmap(scaled, offset, offset);
    }
    using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
    return encoded.ToArray();
}
