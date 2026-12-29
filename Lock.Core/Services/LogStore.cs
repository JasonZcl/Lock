using System.Text;
using System.Text.Json;
using Lock.Core.Models;

namespace Lock.Core.Services;

/// <summary>Rolling JSONL history. Each index retains byte ranges only, never user data or an open file.</summary>
public static class LogStore
{
    private const int MaxBytes = 5 * 1024 * 1024;
    private static readonly object Sync = new();
    private static readonly LogIndex Current = new(ConfigStore.LogPath);
    private static readonly LogIndex Previous = new(ConfigStore.LogPath + ".1");

    public static void Append(LogEntry entry)
    {
        lock (Sync)
        {
            try
            {
                ConfigStore.EnsureDataDirectory();
                using var guard = OperatingSystem.IsWindows() ? PathGuard.Pin(ConfigStore.DataDirectory) : null;
                var file = new FileInfo(ConfigStore.LogPath);
                if (file.Exists && file.Length > MaxBytes)
                {
                    File.Move(file.FullName, file.FullName + ".1", overwrite: true);
                    Current.Reset();
                    Previous.Reset();
                    file.Refresh();
                }
                var indexed = Current.Matches(file);
                var line = JsonSerializer.Serialize(entry) + Environment.NewLine;
                ConfigStore.AppendLog(file.FullName, line);
                if (indexed) Current.RecordAppend(file, Encoding.UTF8.GetByteCount(line));
            }
            catch (Exception)
            {
                // Logging failures must not interrupt a permission change or an unlock.
            }
        }
    }

    public static (List<LogEntry> Entries, int Total) ReadPage(int offset, int count)
    {
        lock (Sync)
        {
            var entries = new List<LogEntry>();
            offset = Math.Max(0, offset);
            Current.Read(offset, count, entries);
            Previous.Read(Math.Max(0, offset - Current.Count), count, entries);
            return (entries, Current.Count + Previous.Count);
        }
    }

    public static List<LogEntry> ReadLast(int count) => ReadPage(0, count).Entries;

    private sealed class LogIndex(string path)
    {
        private readonly List<(int Start, int Length)> _rows = [];
        private DateTime _modified;
        private int _length = -1;
        private bool _endsInNewline;

        internal int Count => _rows.Count;
        internal bool Matches(FileInfo file) => file.Exists && file.Length == _length && file.LastWriteTimeUtc == _modified;

        internal void Reset()
        {
            _rows.Clear();
            _length = -1;
        }

        internal void RecordAppend(FileInfo file, int bytes)
        {
            file.Refresh();
            if (!_endsInNewline || file.Length != _length + bytes) { Reset(); return; }
            _rows.Add((_length, bytes - Environment.NewLine.Length));
            _length += bytes;
            _modified = file.LastWriteTimeUtc;
        }

        internal void Read(int offset, int count, List<LogEntry> result)
        {
            try
            {
                var file = new FileInfo(path);
                // An intact file only exceeds the rotation threshold by its final record.
                if (!file.Exists || file.Length > MaxBytes * 2 || file.LinkTarget != null) { Reset(); return; }
                if (!Matches(file)) Index(file);
                var take = Math.Min(count - result.Count, Count - offset);
                if (take <= 0) return;
                var last = Count - 1 - offset;
                var first = last - take + 1;
                var start = _rows[first].Start;
                var end = _rows[last].Start + _rows[last].Length;
                using var stream = file.OpenRead();
                stream.Position = start;
                var page = new byte[end - start];
                stream.ReadExactly(page);
                for (int i = last; i >= first; i--)
                {
                    var row = _rows[i];
                    try
                    {
                        var entry = JsonSerializer.Deserialize<LogEntry>(page.AsSpan(row.Start - start, row.Length));
                        if (entry != null) result.Add(entry);
                    }
                    catch (JsonException) { /* Ignore an incompatible historical record. */ }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Reset(); }
        }

        private void Index(FileInfo file)
        {
            Reset();
            var bytes = new byte[(int)file.Length];
            using (var stream = file.OpenRead()) stream.ReadExactly(bytes);
            _modified = file.LastWriteTimeUtc;
            _length = bytes.Length;
            _endsInNewline = bytes.Length == 0 || bytes[^1] == '\n';
            var start = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
            while (start < bytes.Length)
            {
                var end = Array.IndexOf(bytes, (byte)'\n', start);
                if (end < 0) end = bytes.Length;
                var length = end - start;
                // Validate structure without allocating strings for every record. Skip blank,
                // broken or incomplete lines so they do not shift the following page.
                try
                {
                    var reader = new Utf8JsonReader(bytes.AsSpan(start, length));
                    if (reader.Read() && reader.TokenType == JsonTokenType.StartObject && reader.TrySkip() && !reader.Read())
                        _rows.Add((start, length));
                }
                catch (JsonException) { }
                start = end + 1;
            }
        }
    }
}
