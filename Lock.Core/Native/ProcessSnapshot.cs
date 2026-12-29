using System.Runtime.InteropServices;

namespace Lock.Core.Native;

/// <summary>
/// Single-reader process list. Newer Windows versions expose names and IDs in a
/// compact snapshot. Older versions use EnumProcesses plus staggered identity checks.
/// Every action still verifies the creation time on the actual process handle.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed partial class ProcessSnapshot
{
    // winternl.h: SYSTEM_INFORMATION_CLASS and SYSTEM_BASICPROCESS_INFORMATION.
    private const int BasicProcessInformation = 252;
    private const int InfoLengthMismatch = unchecked((int)0xC0000004);
    private byte[] _buffer = new byte[128 * 1024];
    private uint[] _ids = new uint[1024];
    private int _tick;
    private bool _useBasic = Environment.Is64BitProcess;

    public void Read(HashSet<string> names, Dictionary<uint, long>? previous, Dictionary<uint, long> result)
    {
        result.Clear();
        if (names.Count == 0) return;
        if (_useBasic)
        {
            try
            {
                if (TryReadBasic(names, result)) return;
            }
            catch (EntryPointNotFoundException) { }
            _useBasic = false;
            result.Clear();
        }
        ReadLegacy(previous, result);
    }

    // In the fallback the caller filters names on newly observed PIDs. Remember
    // all IDs between scans so unchanged processes need no image path lookup.
    internal void ReadLegacy(Dictionary<uint, long>? previous, Dictionary<uint, long> result)
    {
        var count = NativeMethods.EnumProcessIds(ref _ids);
        if (count == 0) throw new IOException("无法枚举系统进程");
        var group = (uint)_tick++ & 3;
        for (var i = 0; i < count; i++)
        {
            var pid = _ids[i];
            if (pid == 0) continue;
            // See new IDs on every tick. Rotate through retained IDs to detect
            // rapid reuse at the former 200 ms cadence without opening all at once.
            if (previous != null && ((pid >> 2) & 3) != group && previous.TryGetValue(pid, out var prior))
                result[pid] = prior;
            else if (NativeMethods.GetProcessCreationTime(pid) is { } created)
                result[pid] = created;
        }
    }

    private unsafe bool TryReadBasic(HashSet<string> names, Dictionary<uint, long> result)
    {
        var lookup = names.GetAlternateLookup<ReadOnlySpan<char>>();
        while (true)
        {
            fixed (byte* start = _buffer)
            {
                var status = NtQuerySystemInformation(BasicProcessInformation, start, _buffer.Length, out var length);
                if (status == InfoLengthMismatch && _buffer.Length < 16 * 1024 * 1024)
                {
                    _buffer = new byte[_buffer.Length * 2];
                    continue;
                }
                if (status != 0 || length <= 0 || length > _buffer.Length) return false;
                var end = start + length;
                for (var p = start; end - p >= sizeof(BasicEntry);)
                {
                    var entry = (BasicEntry*)p;
                    if (entry->NameLength != 0)
                    {
                        var text = entry->Name;
                        if ((entry->NameLength & 1) != 0 || text < start || text > end - entry->NameLength)
                            return false;
                        var name = new ReadOnlySpan<char>(text, entry->NameLength / sizeof(char));
                        var pid = (uint)entry->Id;
                        if (pid != 0 && lookup.Contains(name) && NativeMethods.GetProcessCreationTime(pid) is { } created)
                            result[pid] = created;
                    }
                    if (entry->Next == 0) return true;
                    if (entry->Next < sizeof(BasicEntry) || entry->Next > end - p) return false;
                    p += entry->Next;
                }
                return false;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct BasicEntry
    {
        public uint Next;
        public nuint Id, ParentId;
        public ulong Sequence;
        public ushort NameLength, MaximumLength;
        public byte* Name;
    }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQuerySystemInformation(int kind, byte* buffer, int size, out int length);
}
