using Lock.Core.Ipc;
using Lock.Core.Models;
using Lock.Core.Services;

namespace Lock.Platforms.Mac;

/// <summary>Serializes permission changes and durably records how to undo them first.</summary>
internal sealed class MacFolders(ConfigManager config, string home, Func<string, IDirectoryHandle> open)
{
    private readonly object _sync = new();
    private readonly Dictionary<string, string> _problems = new(StringComparer.OrdinalIgnoreCase);
    private const StringComparison Compare = StringComparison.OrdinalIgnoreCase;
    private volatile bool _hasProblems;

    public event Action? Changed;
    public bool HasProblems => _hasProblems;

    internal static bool Allowed(string path, string home)
    {
        if (!Path.IsPathFullyQualified(path) || path != Path.GetFullPath(path)
            || !path.StartsWith(Path.TrimEndingDirectorySeparator(home) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return false;
        var parts = Path.GetRelativePath(home, path).Split(Path.DirectorySeparatorChar);
        if (parts.Any(part => string.IsNullOrEmpty(part) || part.StartsWith('.') || part.EndsWith(".app", Compare))
            || parts[0].Equals("Library", Compare) || parts[0].Equals("Applications", Compare))
            return false;
        if (parts.Length == 1 && new[] { "Desktop", "Documents", "Downloads", "Movies", "Music", "Pictures", "Public", "Sites" }
            .Contains(parts[0], StringComparer.OrdinalIgnoreCase)) return false;
        return !AppContext.BaseDirectory.StartsWith(path + Path.DirectorySeparatorChar, Compare)
            && !ConfigStore.DataDirectory.StartsWith(path + Path.DirectorySeparatorChar, Compare);
    }

    private static bool Overlap(string a, string b) => a.Equals(b, Compare)
        || a.StartsWith(b + Path.DirectorySeparatorChar, Compare)
        || b.StartsWith(a + Path.DirectorySeparatorChar, Compare);

    public FolderListData List()
    {
        lock (_sync)
        {
            var minutes = config.FolderRelockMinutes;
            return new FolderListData
            {
                Folders = config.GetFoldersSnapshot().OrderBy(f => f.DisplayName).Select(f => new FolderInfo
                {
                    Path = f.Path, DisplayName = f.DisplayName, Locked = f.Locked,
                    Problem = _problems.GetValueOrDefault(f.Path) ?? (f.LockPending ? "PermissionPending" : null),
                    RelockInSeconds = f.Locked || minutes == 0 || f.UnlockedAtUtc == null ? null
                        : Math.Max(0, (int)(f.UnlockedAtUtc.Value.AddMinutes(minutes) - DateTime.UtcNow).TotalSeconds),
                }).ToList(),
            };
        }
    }

    public void Lock(string path, bool add = false) => Execute(path, () => LockCore(path, add, automatic: false));

    public void Unlock(string path, bool remove = false) => Execute(path, () =>
    {
        var folder = Find(path) ?? throw new InvalidOperationException("FolderMissing");
        var saved = folder.MacPermission ?? throw new InvalidDataException("PermissionPending");
        using var handle = OpenChecked(path);
        var current = handle.Read();
        VerifyIdentity(current, saved);
        if (folder.Locked || folder.LockPending)
        {
            if (current.Mode != 0 && current.Mode != saved.Mode) throw new IOException("MacModeMismatch");
            if (current.Mode == 0) handle.Apply(saved.Mode);
        }
        // If the commit fails the original recovery record still exists, so retry is safe.
        folder.LockPending = folder.Locked = false;
        folder.UnlockedAtUtc = DateTime.UtcNow;
        Store(folder, remove);
        Log(remove ? LogEvents.FolderRemoved : LogEvents.FolderUnlocked, path);
    });

    public void Relock(bool all)
    {
        lock (_sync)
        {
            var minutes = config.FolderRelockMinutes;
            foreach (var folder in config.GetFoldersSnapshot())
            {
                if (!all && !folder.LockPending && (folder.Locked
                    ? !_problems.ContainsKey(folder.Path)
                    : minutes == 0 || folder.UnlockedAtUtc?.AddMinutes(minutes) > DateTime.UtcNow)) continue;
                try { Execute(folder.Path, () => LockCore(folder.Path, add: false, automatic: true), automatic: true); }
                catch (Exception) { /* Keep the record. List() exposes the failed operation for recovery. */ }
            }
        }
    }

    private void Execute(string path, Action operation, bool automatic = false)
    {
        lock (_sync)
        {
            try
            {
                operation();
                _problems.Remove(path);
                _hasProblems = _problems.Count > 0;
                Changed?.Invoke();
            }
            catch (Exception error)
            {
                // A rejected duplicate add must never change an existing unlock timer.
                var repeated = _problems.GetValueOrDefault(path) == error.Message;
                if (!repeated && error.Message != "FolderOverlap" && Find(path) != null)
                {
                    _problems[path] = error.Message;
                    _hasProblems = true;
                    Changed?.Invoke();
                }
                if (!automatic || !repeated) Log(LogEvents.FolderError, path, error.Message);
                throw;
            }
        }
    }

    private void LockCore(string path, bool add, bool automatic)
    {
        var existing = config.GetFoldersSnapshot();
        var previous = existing.FirstOrDefault(f => f.Path == path);
        if (add && existing.Any(f => Overlap(f.Path, path))) throw new InvalidOperationException("FolderOverlap");
        if (add && existing.Count >= 128) throw new InvalidOperationException("FolderLimit");
        if (!add && previous == null) throw new InvalidOperationException("FolderMissing");
        using var handle = OpenChecked(path);
        var before = handle.Read();
        if (previous?.MacPermission is { } saved) VerifyIdentity(before, saved);
        if (add && existing.Any(f => f.MacPermission?.Identity == before.Identity)) throw new IOException("FolderOverlap");

        if (before.Mode == 0)
        {
            if (previous is not { MacPermission: not null } || (!previous.LockPending && !previous.Locked))
                throw new UnauthorizedAccessException("MacDirectoryAccess");
            if (handle.CanTraverse) throw new IOException("MacModeMismatch");
            if (previous.LockPending)
            {
                previous.LockPending = false;
                previous.Locked = true;
                previous.UnlockedAtUtc = null;
                Store(previous);
            }
            return;
        }
        if ((before.Mode & 0x140) != 0x140) throw new UnauthorizedAccessException("MacDirectoryAccess");
        if (previous is { Locked: true } && previous.MacPermission?.Mode != before.Mode)
            throw new IOException("MacModeMismatch");

        var record = new LockedFolder
        {
            Path = path, DisplayName = Path.GetFileName(path), MacPermission = before, LockPending = true, Locked = true,
        };
        Store(record);
        try
        {
            handle.Apply(0);
            // Ensure the owner can still reopen it for recovery after the current descriptor is closed.
            using var check = OpenChecked(path);
            var locked = check.Read();
            VerifyIdentity(locked, before);
            if (locked.Mode != 0 || check.CanTraverse) throw new IOException("MacModeMismatch");
            record.LockPending = false;
            Store(record);
        }
        catch
        {
            // Never discard the journal if either permission restoration or the save fails.
            if (handle.Read().Mode != before.Mode) handle.Apply(before.Mode);
            // Retain the exact former state and deadline when an existing lock fails.
            Store(previous ?? record, remove: add);
            throw;
        }
        Log(add ? LogEvents.FolderAdded : automatic ? LogEvents.FolderRelocked : LogEvents.FolderLocked, path);
    }

    private IDirectoryHandle OpenChecked(string path) => Allowed(path, home) ? open(path)
        : throw new UnauthorizedAccessException("MacFolderLocation");

    private static void VerifyIdentity(MacPermission actual, MacPermission saved)
    {
        if (actual.Identity != saved.Identity) throw new IOException("MacIdentityMismatch");
    }

    private LockedFolder? Find(string path) => config.GetFoldersSnapshot().FirstOrDefault(f => f.Path == path);

    private void Store(LockedFolder folder, bool remove = false) => config.UpdateFolders(list =>
    {
        list.RemoveAll(f => f.Path == folder.Path);
        if (!remove) list.Add(folder);
        return (true, 0);
    });

    private static void Log(string evt, string path, string? detail = null) =>
        LogStore.Append(new LogEntry { Event = evt, FullPath = path, DisplayName = Path.GetFileName(path),
            User = Environment.UserName, Detail = detail });
}
