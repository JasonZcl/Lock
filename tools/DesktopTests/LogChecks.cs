using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Lock.Core.Models;
using Lock.Core.Services;

internal static class LogChecks
{
    public static void Run(Action<bool, string> check)
    {
        var path = ConfigStore.LogPath;
        static string Line(int i) => JsonSerializer.Serialize(new LogEntry
        {
            DisplayName = "备份记录 " + i, Pid = (uint)i, User = "Example", Event = LogEvents.Unlocked,
        });
        File.WriteAllText(path + ".1", Line(1) + "\n{invalid}\n  \r\n" + Line(2), new UTF8Encoding(true));
        File.WriteAllText(path, Line(3) + "\r\n" + Line(4) + "\r\n");
        var first = LogStore.ReadPage(0, 3);
        check(first.Total == 4 && first.Entries.Select(e => e.Pid).SequenceEqual(new uint[] { 4, 3, 2 }),
            "history spans both log files, skips corrupt lines and supports UTF-8 BOM");
        check(LogStore.ReadPage(3, 3).Entries.Single().DisplayName == "备份记录 1", "last page does not duplicate rows");
        check(LogStore.ReadPage(int.MaxValue, 50).Entries.Count == 0 && LogStore.ReadPage(-1, 1).Entries.Single().Pid == 4,
            "history handles out-of-range offsets");
        LogStore.Append(new LogEntry { Event = LogEvents.LoginFailed, Pid = 5 });
        check(LogStore.ReadLast(1).Single().Pid == 5 && LogStore.ReadPage(0, 0).Total == 5, "log index includes live appends");
        using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
            for (var i = 1; i <= 32000; i++) writer.WriteLine(Line(i));
        check(new FileInfo(path).Length > 5 * 1024 * 1024, "rotation test exceeds limit");
        LogStore.Append(new LogEntry { Event = LogEvents.SettingsChanged, Pid = 32001 });
        var after = LogStore.ReadPage(0, 2);
        check(after.Total == 32001 && after.Entries[0].Pid == 32001 && after.Entries[1].Pid == 32000,
            "rotation replaces old index, preserves page order and count");
        var timer = Stopwatch.StartNew();
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            var page = LogStore.ReadPage(i * 50, 50);
            if (page.Entries.Count != 50 || page.Entries[0].Pid != 32001 - i * 50) throw new Exception("pagination regression");
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        check(allocated < 32 * 1024 * 1024, "history paging allocations independent of total file size");
        Console.WriteLine($"History · 100 pages of 50 from {after.Total:N0} entries · {timer.ElapsedMilliseconds} ms · {allocated / 1024:N0} KiB allocated");
    }
}
