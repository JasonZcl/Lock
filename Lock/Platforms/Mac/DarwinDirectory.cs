using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Lock.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace Lock.Platforms.Mac;

internal interface IDirectoryHandle : IDisposable
{
    MacPermission Read();
    void Apply(int mode);
    bool CanTraverse { get; }
}

/// <summary>
/// Pin the directory, including when its mode is 000. No permission write ever follows
/// a pathname. Refuse links in any component, special mode bits and other users' files.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class DarwinDirectory : IDirectoryHandle
{
    private const string Lib = "/usr/lib/libSystem.B.dylib";
    private const int EventOnly = 0x8000, DirectoryOnly = 0x100000, CloseOnExec = 0x1000000, NoFollowAny = 0x20000000;
    private readonly SafeFileHandle _handle;
    private readonly string _path;

    public DarwinDirectory(string path)
    {
        _path = path;
        var fd = open(path, EventOnly | DirectoryOnly | CloseOnExec | NoFollowAny);
        if (fd < 0) throw Error();
        _handle = new SafeFileHandle(fd, ownsHandle: true);
    }

    public MacPermission Read()
    {
        Stat stat;
        var status = RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? fstat64(_handle, out stat) : fstat(_handle, out stat);
        if (status != 0) throw Error();
        if ((stat.Mode & 0xF000) != 0x4000 || stat.Owner != geteuid() || stat.Owner == 0 || (stat.Mode & 0xE00) != 0)
            throw new UnauthorizedAccessException("MacDirectoryOwner");
        // Device numbers may change between boots. The policy only accepts paths inside
        // this user's home. Check inode, birth timestamp and owner across every operation.
        var identity = FormattableString.Invariant($"{stat.Owner}:{stat.Inode}:{stat.BirthSeconds}:{stat.BirthNanos}");
        return new MacPermission(identity, stat.Mode & 0x1FF);
    }

    public bool CanTraverse => access(_path, 1) == 0 || access(_path, 4) == 0;

    public void Apply(int mode)
    {
        if (mode is < 0 or > 511) throw new ArgumentOutOfRangeException(nameof(mode));
        if (fchmod(_handle, (ushort)mode) != 0) throw Error();
        if (Read().Mode != mode) throw new IOException("MacModeMismatch");
    }

    public void Dispose() => _handle.Dispose();

    private static IOException Error() => new("MacDirectoryAccess", new Win32Exception(Marshal.GetLastPInvokeError()));

    // Darwin struct stat, 64-bit inode layout on both supported ABIs.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct Stat
    {
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(16)] public uint Owner;
        [FieldOffset(80)] public long BirthSeconds;
        [FieldOffset(88)] public long BirthNanos;
    }

    [DllImport(Lib, SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport(Lib, SetLastError = true)]
    private static extern int fstat(SafeFileHandle fd, out Stat stat);
    [DllImport(Lib, EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int fstat64(SafeFileHandle fd, out Stat stat);
    [DllImport(Lib, SetLastError = true)]
    private static extern int fchmod(SafeFileHandle fd, ushort mode);
    [DllImport(Lib)] private static extern uint geteuid();
    [DllImport(Lib)] private static extern int access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
}
