using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using Lock.Core.Ipc;
using Lock.Core.Models;
using Lock.Core.Native;
using Lock.Core.Services;
using Lock.Service;
using Lock.Services;

if (args is ["--seed-hosted-folders", var testRoot])
{
    var drive = Path.GetPathRoot(Environment.SystemDirectory)!;
    if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"
        || Environment.GetEnvironmentVariable("APPLOCK_CI_HOST") != "github-hosted"
        || Environment.GetEnvironmentVariable("APPLOCK_DATA") != null
        || !ServiceInstaller.IsAdministrator() || ServiceInstaller.QueryState() != ServiceInstaller.ServiceState.NotInstalled
        || Directory.Exists(ConfigStore.DataDirectory) || Path.GetDirectoryName(testRoot) != drive
        || !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(testRoot), @"^AppLock-Verify-[0-9a-f]{32}$"))
        throw new InvalidOperationException("Folder seeding requires a clean, hosted Windows runner");
    string[] paths = [Path.Combine(testRoot, "Sample"), Path.Combine(testRoot, "Volume", "Archive")];
    if (paths.Any(p => FolderLocker.WhyForbidden(p) != null)) throw new IOException("Invalid disposable path");
    ConfigStore.EnsureSecuredDirectory();
    var fixture = new ConfigManager();
    if (fixture.Setup(Guid.NewGuid().ToString("N")) == null) throw new InvalidOperationException("Expected empty configuration");
    fixture.UpdateFolders(list =>
    {
        foreach (var path in paths) list.Add(new LockedFolder { Path = path, DisplayName = Path.GetFileName(path) });
        return (true, 0);
    });
    Console.WriteLine("Prepared two disposable folder records");
    return;
}

if (args.Length == 4 && args[0] == "--scm-probe")
{
    var lookup = typeof(NativeMethods).Assembly.GetType("Lock.Core.Native.ServiceIdentity")!.GetMethod("Matches")!;
    object?[] parameters = [args[1], uint.Parse(args[2]), args[3], null];
    var matches = (bool)lookup.Invoke(null, parameters)!;
    Console.WriteLine($"Read-only SCM verification: {matches}; {parameters[3]}");
    Environment.ExitCode = matches ? 0 : 1;
    return;
}

static ProcessStartInfo FixtureCommand(string arg)
{
    var info = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    info.ArgumentList.Add(arg);
    return info;
}

if (args is ["--await-release", var signal])
{
    using var gate = EventWaitHandle.OpenExisting(signal);
    Environment.ExitCode = gate.WaitOne(TimeSpan.FromSeconds(30)) ? 0 : 2;
    return;
}
if (args.Contains("--child")) { Thread.Sleep(30000); return; }
if (args.Contains("--launcher"))
{
    using var launched = Process.Start(FixtureCommand("--child"))!;
    Console.WriteLine(launched.Id);
    return;
}

using var runningIdentity = WindowsIdentity.GetCurrent();
var fixtureBase = runningIdentity.IsSystem ? Path.GetPathRoot(Environment.SystemDirectory)! : Path.GetTempPath();
var root = Path.Combine(fixtureBase, "applock-security-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
Environment.SetEnvironmentVariable("APPLOCK_DATA", Path.Combine(root, "data"));
Environment.SetEnvironmentVariable("APPLOCK_PIPE", "AppLock.SecurityTests." + Guid.NewGuid().ToString("N"));
Environment.SetEnvironmentVariable("APPLOCK_ALLOW_DEBUG_CLIENTS", null);
var passed = 0;
var skipped = 0;

void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException("FAIL " + description);
    passed++;
    Console.WriteLine("PASS " + description);
}

void Reject<TException>(Action action, string description) where TException : Exception
{
    try { action(); }
    catch (TException) { Check(true, description); return; }
    throw new InvalidOperationException("FAIL " + description);
}

async Task RejectAsync<TException>(Func<Task> action, string description) where TException : Exception
{
    try { await action(); }
    catch (TException) { Check(true, description); return; }
    throw new InvalidOperationException("FAIL " + description);
}

try
{
    MaintenanceChecks.Run(Check);
    Check(!Protocol.IsolatedPipe("appLOCK.V1") && !Protocol.IsolatedPipe("AppLock.v1 ") &&
        !Protocol.IsolatedPipe(@"nested\pipe") && Protocol.IsolatedPipe(Protocol.PipeName),
        "debug pipe names must be separate from the case-insensitive production pipe");
    Check(!ConfigStore.Load().HasPassword, "fresh isolated data is uninitialized");
    var manager = new ConfigManager();
    Reject<ArgumentException>(() => manager.Setup("1234"), "new short passwords rejected");
    Check(manager.Setup("test1234") != null, "initial password saved");
    var throttle = new ConfigManager();
    for (int attempt = 0; attempt < 6; attempt++)
        if (throttle.VerifyPassword("invalid")) throw new InvalidOperationException("Wrong password accepted");
    Check(throttle.LockoutRemainingSeconds > 0 && !throttle.VerifyPassword("test1234"),
        "temporary lockout also blocks the correct password until the wait expires");
    Check(PasswordHasher.NewPasswordError(new string('a', 257)) != null, "oversized passwords rejected");
    var appendPath = Path.Combine(ConfigStore.DataDirectory, "append-test.log");
    ConfigStore.AppendLog(appendPath, "first\n");
    ConfigStore.AppendLog(appendPath, "second\n");
    Check(File.ReadAllText(appendPath) == "first\nsecond\n", "safe log handles append without overwriting");
    Check(!PasswordHasher.Verify(new SecretRecord { Salt = "", Hash = "", Iterations = 100000 }, "anything"), "empty password hash rejected");
    var legacySalt = RandomNumberGenerator.GetBytes(16);
    var legacy = new SecretRecord
    {
        Salt = Convert.ToBase64String(legacySalt), Iterations = 100000,
        Hash = Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2("1234", legacySalt, 100000, HashAlgorithmName.SHA256, 32)),
    };
    Check(PasswordHasher.Verify(legacy, "1234"), "existing four-character passwords remain verifiable");

    foreach (var minutes in new[] { 0, 1, 37 })
    {
        var settings = manager.GetSettings();
        settings.FolderRelockMinutes = minutes;
        manager.SetSettings(settings);
        Check(manager.GetSettings().FolderRelockMinutes == minutes && ConfigStore.Load().Settings.FolderRelockMinutes == minutes,
            $"relock interval {minutes} survives snapshots and persistence");
    }
    var invalid = manager.GetSettings();
    invalid.FolderRelockMinutes = -1;
    Reject<ArgumentException>(() => manager.SetSettings(invalid), "invalid relock interval rejected server-side");
    Check(manager.GetSettings().FolderRelockMinutes == 37, "failed settings update leaves memory unchanged");
    var backupBeforeFailure = File.ReadAllBytes(ConfigStore.BackupPath);
    using (var blockedPrimary = new FileStream(ConfigStore.ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        var uncommitted = manager.GetSettings();
        uncommitted.FolderRelockMinutes = 91;
        Reject<UnauthorizedAccessException>(() => manager.SetSettings(uncommitted), "primary replacement failure rejects settings update");
    }
    Check(manager.GetSettings().FolderRelockMinutes == 37, "primary failure leaves current settings unchanged");
    Check(File.ReadAllBytes(ConfigStore.BackupPath).SequenceEqual(backupBeforeFailure), "primary failure rolls back backup to committed settings");
    File.WriteAllText(ConfigStore.ConfigPath, "{ interrupted primary");
    Check(ConfigStore.Load().Settings.FolderRelockMinutes == 37, "backup recovery cannot activate rejected settings");
    var token = manager.Login("test1234", 100)!;
    Check(manager.ValidateToken(token, 100) && !manager.ValidateToken(token, 200), "tokens bound to issuing connection");
    manager.Logout(token, 200);
    Check(manager.ValidateToken(token, 100), "other connection cannot log out token");
    manager.RevokeClientTokens(100);
    Check(!manager.ValidateToken(token, 100), "disconnect revokes tokens");

    File.WriteAllText(ConfigStore.ConfigPath, "{ broken json");
    Check(ConfigStore.Load().HasPassword, "corrupt primary restored from valid backup");
    Check(new ConfigManager().Setup("replacement") == null, "corrupt primary cannot reopen initial setup");
    var validConfig = File.ReadAllText(ConfigStore.ConfigPath);
    File.WriteAllText(ConfigStore.ConfigPath, "{}");
    Check(ConfigStore.Load().HasPassword, "truncated valid JSON cannot erase protection");
    File.WriteAllText(ConfigStore.ConfigPath, "null");
    File.WriteAllText(ConfigStore.BackupPath, "null");
    Reject<InvalidDataException>(() => ConfigStore.Load(), "unusable primary and backup fail closed");
    File.WriteAllText(ConfigStore.ConfigPath, validConfig);
    File.WriteAllText(ConfigStore.BackupPath, validConfig);
    File.Delete(ConfigStore.ConfigPath);
    File.Delete(ConfigStore.BackupPath);
    Reject<InvalidDataException>(() => ConfigStore.Load(), "missing initialized config cannot reset password");
    File.WriteAllText(ConfigStore.ConfigPath, validConfig);
    File.WriteAllText(ConfigStore.BackupPath, validConfig);

    var target = Path.Combine(root, "target");
    Directory.CreateDirectory(target);
    var baseline = new DirectoryInfo(target).GetAccessControl(AccessControlSections.All & ~AccessControlSections.Audit).GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
    using (var pathGuard = PathGuard.Pin(target)) Check(FolderLocker.WhyForbidden(target) == null, "ordinary local test folder allowed");
    Reject<ArgumentException>(() => FolderLocker.Normalize(@"\\?\C:\Windows"), "device paths rejected");
    Reject<ArgumentException>(() => FolderLocker.Normalize(@"C:\example:stream"), "alternate data streams rejected");
    Reject<ArgumentException>(() => FolderLocker.Normalize(@"C:\example.\child"), "ambiguous path components rejected");
    Check(FolderLocker.WhyForbidden(Path.GetPathRoot(Environment.SystemDirectory)!) != null, "drive root rejected");
    var alias = Path.Combine(root, "alias");
    using (var junction = Process.Start(new ProcessStartInfo("powershell.exe")
    {
        UseShellExecute = false, CreateNoWindow = true,
        ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", $"New-Item -ItemType Junction -Path '{alias.Replace("'", "''")}' -Target '{target.Replace("'", "''")}' | Out-Null" },
    })!)
    {
        await junction.WaitForExitAsync();
        Check(junction.ExitCode == 0, "isolated junction fixture created");
    }
    try
    {
        Check(FolderLocker.WhyForbidden(alias) != null, "junction root rejected");
        Directory.CreateDirectory(Path.Combine(target, "child"));
        Check(FolderLocker.WhyForbidden(Path.Combine(alias, "child")) != null, "junction in ancestor path rejected");
        Reject<IOException>(() => { using var guard = PathGuard.Pin(Path.Combine(alias, "child")); }, "operation handles reject junction ancestors");
    }
    finally { Directory.Delete(alias); }

    var fileSecurityType = typeof(NativeMethods).Assembly.GetType("Lock.Core.Native.FileSecurity")!;
    string rootIdentity;
    using (var pinnedFile = (IDisposable)fileSecurityType.GetMethod("Open")!.Invoke(null, [target, true, 0u, false])!)
    {
        var original = (string)fileSecurityType.GetMethod("ReadSddl")!.Invoke(pinnedFile, null)!;
        rootIdentity = (string)fileSecurityType.GetProperty("Identity")!.GetValue(pinnedFile)!;
        Check(original == baseline, "native handle reads complete security descriptor");
        ((Lock.Core.Native.FileSecurity)pinnedFile).RestoreSddl(original);
        Check((string)fileSecurityType.GetMethod("ReadSddl")!.Invoke(pinnedFile, null)! == original, "handle ACL restore preserves descriptor");
    }

    const string ordinary = "O:BAG:SYD:P(A;OICI;FA;;;BA)";
    var equivalent = Lock.Core.Native.FileSecurity.SamePermissions;
    Check(equivalent(ordinary, "O:BAG:SYD:PAI(A;OICI;FA;;;BA)"), "Windows inheritance conversion marker alone does not change permissions");
    foreach (var differentAcl in new[] { "O:SYG:SYD:P(A;OICI;FA;;;BA)", "O:BAG:BAD:P(A;OICI;FA;;;BA)",
        "O:BAG:SYD:(A;OICI;FA;;;BA)", "O:BAG:SYD:P(A;OICI;FR;;;BA)", "O:BAG:SYD:P(A;OI;FA;;;BA)",
        "O:BAG:SYD:P(A;OICI;FA;;;BA)(A;;FA;;;AU)" })
        Check(!equivalent(ordinary, differentAcl), "owner, group, protection, access mask, inheritance and extra rules are checked");
    var roundTrip = Directory.CreateDirectory(Path.Combine(root, "acl-roundtrip"));
    using (var handle = Lock.Core.Native.FileSecurity.Open(roundTrip.FullName, true))
    {
        var saved = handle.ReadSddl();
        var descriptor = new RawSecurityDescriptor(saved);
        handle.WriteSddl($"O:{descriptor.Owner}G:{descriptor.Group}D:P(A;;FA;;;{runningIdentity.User})");
        Check(!equivalent(saved, handle.ReadSddl()), "disposable ACL really changed before restoration");
        handle.RestoreSddl(saved);
        Check(equivalent(saved, handle.ReadSddl()), "restored ACL is verified from the same pinned object");
    }

    manager.UpdateFolders(list =>
    {
        list.Add(new LockedFolder { Path = target, OriginalSddl = baseline, AclEntries = [new FolderAclEntry { RelativePath = "", Identity = rootIdentity, Sddl = baseline }] });
        return (true, 0);
    });
    var savedBackup = ConfigStore.BackupPath + ".saved";
    File.Move(ConfigStore.BackupPath, savedBackup);
    Directory.CreateDirectory(ConfigStore.BackupPath);
    try
    {
        Reject<UnauthorizedAccessException>(() => manager.UpdateFolders(list => { list[0].LockPending = true; return (true, 0); }), "ACL journal cannot commit if durable backup fails");
        Check(!manager.GetFoldersSnapshot()[0].LockPending, "failed journal write leaves in-memory recovery state unchanged");
        Check(new DirectoryInfo(target).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access)
            .GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access) == baseline,
            "failed journal write leaves filesystem ACL unchanged");
    }
    finally
    {
        Directory.Delete(ConfigStore.BackupPath);
        File.Move(savedBackup, ConfigStore.BackupPath);
    }
    manager.UpdateFolders(list => { list.Clear(); return (true, 0); });

    var timerSettings = manager.GetSettings();
    timerSettings.FolderRelockMinutes = 1;
    manager.SetSettings(timerSettings);
    var missingFolder = Path.Combine(root, "missing-relock-fixture");
    manager.UpdateFolders(list =>
    {
        list.Add(new LockedFolder { Path = missingFolder, UnlockedAtUtc = DateTime.UtcNow.AddMinutes(-3) });
        return (true, 0);
    });
    using (var timerFolders = new FolderManager(manager, new AgentHub()))
    {
        var operationLock = typeof(FolderManager).GetField("_opLock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(timerFolders)!;
        var relock = typeof(FolderManager).GetMethod("RelockExpired", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Exception? timerFailure = null;
        var timerThread = new Thread(() =>
        {
            try { relock.Invoke(timerFolders, null); }
            catch (Exception exception) { timerFailure = exception; }
        });
        Monitor.Enter(operationLock);
        try
        {
            timerThread.Start();
            Check(SpinWait.SpinUntil(() => (timerThread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(5)),
                "relock timer waits for current folder operation");
            manager.UpdateFolders(list => { list[0].UnlockedAtUtc = DateTime.UtcNow; return (true, 0); });
        }
        finally { Monitor.Exit(operationLock); }
        Check(timerThread.Join(TimeSpan.FromSeconds(5)) && timerFailure == null, "concurrent relock timer finishes cleanly");
        Check(!LogStore.ReadPage(0, 500).Entries.Any(entry => entry.FullPath == missingFolder),
            "relock timer rechecks latest unlock time after waiting");
        manager.UpdateFolders(list => { list[0].UnlockedAtUtc = DateTime.UtcNow.AddMinutes(-3); return (true, 0); });
        relock.Invoke(timerFolders, null);
        relock.Invoke(timerFolders, null);
        Check(timerFolders.List().Folders.Single().Problem != null && timerFolders.Status(missingFolder).Folder!.Problem != null,
            "failed relock is visible in folder list and Explorer status");
        Check(LogStore.ReadPage(0, 500).Entries.Count(entry => entry.FullPath == missingFolder) == 1,
            "repeated missing-folder relock does not flood activity");
        Check(timerFolders.Remove(missingFolder, null) == null && timerFolders.List().Folders.Count == 0,
            "unlocked, missing folder can be retired");
    }
    manager.UpdateFolders(list => { list.Clear(); return (true, 0); });
    timerSettings.FolderRelockMinutes = 37;
    manager.SetSettings(timerSettings);

    if (!runningIdentity.IsSystem && !ServiceInstaller.IsAdministrator())
    {
        var privilegeCache = typeof(FolderLocker).GetField("_privilegesEnabled", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previousCache = privilegeCache.GetValue(null);
        try
        {
            privilegeCache.SetValue(null, true);
            using var folders = new FolderManager(manager, new AgentHub());
            Check(folders.Add(target, null) != null, "kernel rejects unprivileged SYSTEM ownership change");
            var recovery = manager.GetFoldersSnapshot().Single();
            Check(recovery.AclEntries.Count == 2 && !recovery.Locked && !recovery.LockPending,
                "ACL failure rolls back and preserves per-object recovery journal");
            Check(ConfigStore.Load().Folders[0].AclEntries.Count == 2, "recovery journal persisted before rejected ACL operation");
            Check(new DirectoryInfo(target).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access)
                .GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access) == baseline,
                "ACL failure restores original root security descriptor");
            manager.UpdateFolders(list =>
            {
                list.Clear();
                list.Add(new LockedFolder { Path = target, OriginalSddl = baseline, Locked = true });
                return (true, 0);
            });
            Check(folders.Lock(target, null) != null, "legacy unlocked folder still respects kernel ownership privileges");
            var legacyRecovery = manager.GetFoldersSnapshot().Single();
            Check(legacyRecovery.AclEntries.Count == 2 && !legacyRecovery.Locked && !legacyRecovery.LockPending,
                "legacy stale lock flag upgrades recovery entries before attempted lock");
        }
        finally { privilegeCache.SetValue(null, previousCache); }
        manager.UpdateFolders(list => { list.Clear(); return (true, 0); });
    }

    using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("{\"id\":1}\r\n{\"id\":2}\n")))
    using (var channel = new JsonLineChannel(stream))
    {
        Check((await channel.ReadAsync(default))!["id"]!.GetValue<int>() == 1, "CRLF message supported");
        Check((await channel.ReadAsync(default))!["id"]!.GetValue<int>() == 2, "buffered messages remain separated");
        Check(await channel.ReadAsync(default) == null, "clean end of stream supported");
    }
    foreach (var payload in new[] { "{broken}\n", "null\n", "[]\n", "{}", new string('x', JsonLineChannel.MaxMessageChars + 1) })
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        using var channel = new JsonLineChannel(stream);
        await RejectAsync<InvalidDataException>(async () => { await channel.ReadAsync(default); }, "malformed or oversized message rejected");
    }
    var boundaryMessage = "{\"value\":\"" + new string('x', JsonLineChannel.MaxMessageChars - 12) + "\"}";
    using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(boundaryMessage + "\r\n")))
    using (var channel = new JsonLineChannel(stream))
        Check(await channel.ReadAsync(default) != null, "maximum-size JSON accepts CRLF framing");
    using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(boundaryMessage + " \r\n")))
    using (var channel = new JsonLineChannel(stream))
        await RejectAsync<InvalidDataException>(async () => { await channel.ReadAsync(default); }, "CRLF framing cannot bypass JSON size limit");

    var fakePipeName = "AppLock.Fake." + Guid.NewGuid().ToString("N");
    using (var serverPipe = new NamedPipeServerStream(fakePipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
    {
        using var clientPipe = new NamedPipeClientStream(".", fakePipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        var connected = serverPipe.WaitForConnectionAsync();
        await clientPipe.ConnectAsync(2000);
        await connected;
        using var session = new ClientSession(serverPipe);
        var hub = new AgentHub();
        hub.Add(session);
        Check(!AgentHub.IsGenuine(session) && hub.Find(session.SessionId) == null, "impostor tray client never selected");
        Check(!PipeTrust.IsTrustedServer(clientPipe, Path.Combine(AppContext.BaseDirectory, "SysGuardSvc.exe"), out var trustError), "fake server rejected before handshake");
        Check(!string.IsNullOrWhiteSpace(trustError), "server identity rejection includes diagnostic reason");
        if (Environment.UserInteractive)
        {
            Environment.SetEnvironmentVariable("APPLOCK_ALLOW_DEBUG_CLIENTS", "1");
            try
            {
                Check(hub.Find(session.SessionId) == session && PipeTrust.IsTrustedServer(clientPipe, Environment.ProcessPath!),
                    "same-user isolated debug clients require explicit opt-in");
            }
            finally { Environment.SetEnvironmentVariable("APPLOCK_ALLOW_DEBUG_CLIENTS", null); }
        }
        using var messages = new JsonLineChannel(clientPipe, leaveOpen: true);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var handled = 0;
        var serving = session.RunAsync((_, _) =>
        {
            handled++;
            return Task.FromResult(new JsonObject { ["ok"] = true });
        }, cancellation.Token);
        for (var requestIndex = 1; requestIndex <= 31; requestIndex++)
        {
            await messages.SendAsync(new JsonObject { ["id"] = requestIndex, ["type"] = "hello" }, cancellation.Token);
            if (requestIndex <= 30) await messages.ReadAsync(cancellation.Token);
        }
        await RejectAsync<InvalidDataException>(() => serving, "request flood disconnects bounded session");
        Check(handled == 30, "only bounded requests reach handler");
    }

    var createPipe = typeof(PipeServer).GetMethod("CreatePipe", BindingFlags.NonPublic | BindingFlags.Static)!;
    var createSecurity = typeof(PipeServer).GetMethod("CreateSecurity", BindingFlags.NonPublic | BindingFlags.Static)!;
    var systemOwner = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
    var systemSecurity = (PipeSecurity)createSecurity.Invoke(null, [systemOwner])!;
    Check(systemSecurity.GetOwner(typeof(SecurityIdentifier))!.Equals(systemOwner), "SYSTEM pipe owner is explicit rather than token default");
    var serviceIdentity = typeof(NativeMethods).Assembly.GetType("Lock.Core.Native.ServiceIdentity")!;
    var matchesBinary = serviceIdentity.GetMethod("MatchesBinaryPath")!;
    var expectedServicePath = Path.Combine(root, "installed", "SysGuardSvc.exe");
    Check((bool)matchesBinary.Invoke(null, ["\"" + expectedServicePath + "\"", expectedServicePath])!, "quoted SCM binary path matches expected service");
    Check((bool)matchesBinary.Invoke(null, [expectedServicePath.ToUpperInvariant(), expectedServicePath])!, "SCM binary path comparison is case insensitive");
    Check(!(bool)matchesBinary.Invoke(null, ["\"" + expectedServicePath + "\" run", expectedServicePath])!, "SCM binary path rejects unexpected command arguments");
    Check(!(bool)matchesBinary.Invoke(null, [Path.Combine(root, "impostor.exe"), expectedServicePath])!, "SCM binary path rejects another executable");
    try
    {
        serviceIdentity.GetMethod("Matches")!.Invoke(null, ["AppLock.Absent." + Guid.NewGuid().ToString("N"), (uint)Environment.ProcessId, expectedServicePath, null]);
        Check(false, "SCM identity lookup must reject nonexistent service");
    }
    catch (TargetInvocationException exception) when (exception.InnerException is System.ComponentModel.Win32Exception native && native.NativeErrorCode == 1060)
    {
        Check(true, "SCM lookup works without elevation and rejects nonexistent service");
    }
    using (var reserved = (NamedPipeServerStream)createPipe.Invoke(null, [true])!)
    {
        Reject<TargetInvocationException>(() => createPipe.Invoke(null, [true]), "first pipe instance prevents name squatting");
    }
    using (var engine = new LockEngine(manager, new AgentHub()))
    using (var folders = new FolderManager(manager, new AgentHub()))
    using (var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
    {
        var server = new PipeServer(manager, new AgentHub(), engine, folders);
        var running = server.RunAsync(cancellation.Token);
        for (var index = 0; index < 20; index++)
        {
            using var client = new NamedPipeClientStream(".", Protocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(2000, cancellation.Token);
            using var channel = new JsonLineChannel(client, leaveOpen: true);
            Check(await channel.ReadAsync(cancellation.Token) == null, "production server rejects arbitrary executable and reuses instance");
        }
        cancellation.Cancel();
        await RejectAsync<OperationCanceledException>(() => running, "pipe pool shuts down cleanly");
    }

    var scope = typeof(LockEngine).GetMethod("ScopeKey", BindingFlags.NonPublic | BindingFlags.Static)!;
    if (Environment.UserInteractive)
    {
        Environment.SetEnvironmentVariable("APPLOCK_ALLOW_DEBUG_CLIENTS", "1");
        try
        {
            using var positiveAgents = new AgentHubFixture(manager);
            using var positiveClient = new ServiceClient(action => action());
            var positiveServer = positiveAgents.Server.RunAsync(positiveAgents.Cancellation.Token);
            positiveClient.Start();
            var connectDeadline = DateTime.UtcNow.AddSeconds(5);
            while (!positiveClient.IsConnected && DateTime.UtcNow < connectDeadline) await Task.Delay(50);
            Check(positiveClient.IsConnected, "real tray ServiceClient completes hello handshake: " + positiveClient.ConnectionError);
            Check(positiveClient.Hello?.HasPassword == true && positiveClient.ConnectionError == null, "tray handshake publishes status and clears errors");
            Check((await positiveClient.LoginAsync("test1234")).Ok, "real tray ServiceClient logs in");
            Check((await positiveClient.GetSettingsAsync()).Ok, "real tray ServiceClient sends authenticated settings request");
            var promptAgent = positiveAgents.Agents.Find(positiveClient.Hello!.SessionId);
            Check(promptAgent?.CanPrompt == true, "long-lived tray client can display prompts");
            await AppFlowChecks.Run(positiveAgents.Engine, positiveClient, Check);
            using (var shell = new ServiceClient(action => action(), folderCommand: true))
            {
                shell.Start();
                Check(await shell.WaitConnectedAsync(TimeSpan.FromSeconds(4)), "Explorer client connects concurrently");
                Check(positiveAgents.Agents.All().Count(c => !c.CanPrompt) == 1, "Explorer client declines application prompts");
                Check(positiveAgents.Agents.Find(positiveClient.Hello!.SessionId) == promptAgent,
                    "opening Explorer does not steal application prompts from the tray");
                Check((await shell.GetSettingsAsync()).Code == "unauthorized", "Explorer does not share a management login");
                Check((await shell.FolderUnlockAsync("X:\\unused-test-path")).Code == "unauthorized",
                    "expired manager session cannot be confused with a failed password attempt");
            }
            Check((await positiveClient.GetSettingsAsync()).Ok, "closing Explorer preserves the tray session");
            using (var peer = new ServiceClient(action => action()))
            {
                peer.Start();
                Check(await peer.WaitConnectedAsync(TimeSpan.FromSeconds(4)), "second session connects");
                var invalidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                positiveClient.CredentialsChanged += () => invalidated.TrySetResult();
                Check((await peer.LoginAsync("test1234")).Ok, "second session signs in independently");
                var change = await peer.ChangePasswordAsync("temp-new-test-password");
                Check(change.Ok && change.Data != null && peer.Token == null, "changing credentials ends issuing session");
                await invalidated.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(positiveClient.Token == null && !(await positiveClient.GetSettingsAsync()).Ok,
                    "password change notifies and revokes other clients");
                Check((await positiveClient.ChangePasswordAsync("stale-test")).Code == "unauthorized",
                    "stale session cannot commit a second password change");
                Check((await positiveClient.LoginAsync("temp-new-test-password")).Ok, "other session can sign in again");
                var reset = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                positiveClient.CredentialsChanged += () => reset.TrySetResult();
                Check((await peer.ResetPasswordAsync(change.Data!.RecoveryKey, "test1234")).Ok, "second client can perform recovery");
                await reset.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(positiveClient.Token == null && (await positiveClient.LoginAsync("test1234")).Ok,
                    "password recovery immediately revokes other clients");
            }
            // A disconnected client can leave a pipe in the Broken state. Exercise more
            // than one pool's worth of churn, then require every slot to still accept.
            for (var i = 0; i < 36; i++)
            {
                using var transient = new NamedPipeClientStream(".", Protocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await transient.ConnectAsync(2500);
                using var channel = new JsonLineChannel(transient, leaveOpen: true);
                await channel.SendAsync(new JsonObject { ["id"] = 1, ["type"] = Protocol.Hello }, CancellationToken.None);
                if (i % 2 == 0) await channel.ReadAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
            }
            var peers = new List<NamedPipeClientStream>();
            try
            {
                for (var i = 0; i < 15; i++)
                {
                    var slot = new NamedPipeClientStream(".", Protocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    peers.Add(slot);
                    await slot.ConnectAsync(3000);
                    using var channel = new JsonLineChannel(slot, leaveOpen: true);
                    await channel.SendAsync(new JsonObject { ["id"] = 1, ["type"] = Protocol.Hello }, CancellationToken.None);
                    var hello = await channel.ReadAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
                    if (hello?["ok"]?.GetValue<bool>() != true) throw new IOException("Missing hello reply");
                }
                Check(peers.All(slot => slot.IsConnected) && (await positiveClient.GetSettingsAsync()).Ok,
                    "all 16 slots still accept after 36 quick disconnects with replies in flight");
            }
            finally { foreach (var peer in peers) peer.Dispose(); }
            positiveAgents.Cancellation.Cancel();
            await RejectAsync<OperationCanceledException>(() => positiveServer, "positive pipe server stops cleanly");
            var disconnectDeadline = DateTime.UtcNow.AddSeconds(5);
            while (positiveClient.IsConnected && DateTime.UtcNow < disconnectDeadline) await Task.Delay(50);
            Check(!positiveClient.IsConnected && positiveClient.Token == null, "tray disconnect clears connection-bound token");
            using var restart = new AgentHubFixture(manager);
            var restartedServer = restart.Server.RunAsync(restart.Cancellation.Token);
            var reconnectDeadline = DateTime.UtcNow.AddSeconds(7);
            while (!positiveClient.IsConnected && DateTime.UtcNow < reconnectDeadline) await Task.Delay(50);
            Check(positiveClient.IsConnected && positiveClient.Token == null, "real tray ServiceClient reconnects without reusing old token");
            Check((await positiveClient.LoginAsync("test1234")).Ok && (await positiveClient.GetSettingsAsync()).Ok,
                "real tray ServiceClient can authenticate again after restart");
            restart.Cancellation.Cancel();
            await RejectAsync<OperationCanceledException>(() => restartedServer, "restarted positive pipe server stops cleanly");
        }
        finally { Environment.SetEnvironmentVariable("APPLOCK_ALLOW_DEBUG_CLIENTS", null); }
    }
    else
    {
        skipped++;
        Console.WriteLine("SKIP isolated foreground tray client integration requires interactive debug mode");
    }
    Check((string)scope.Invoke(null, ["app", 1u])! != (string)scope.Invoke(null, ["app", 2u])!, "grace state isolated by terminal session");
    var processSettings = manager.GetSettings();
    processSettings.LockedApps = [new LockedApp { ExeName = Path.GetFileName(Environment.ProcessPath!).ToLowerInvariant(), FullPath = Environment.ProcessPath! }];
    processSettings.UnlockGraceSeconds = 0;
    manager.SetSettings(processSettings);
    var originalRule = processSettings.LockedApps[0];
    var match = manager.MatchApplication(originalRule.ExeName, originalRule.FullPath);
    Check(match.App != null && match.MaxAttempts == processSettings.MaxAttempts && match.UnlockGraceSeconds == 0,
        "rule lookup returns one consistent rule and policy snapshot");
    match.App!.Enabled = false;
    Check(manager.MatchApplication(originalRule.ExeName, originalRule.FullPath).App?.Enabled == true,
        "changing an app match cannot mutate active rules");
    var different = manager.MatchApplication(originalRule.ExeName, Path.Combine(root, originalRule.ExeName));
    Check(different.App == null && different.NameMatched, "full path mismatch keeps diagnostic context only");
    Check(!manager.MatchApplication("unrelated.example.exe", null).NameMatched, "unrelated process has no match");
    var nameRule = processSettings.Copy();
    nameRule.LockedApps[0].MatchMode = MatchMode.ExeName;
    manager.SetSettings(nameRule);
    Check(manager.MatchApplication(originalRule.ExeName, Path.Combine(root, originalRule.ExeName)).App != null,
        "file-name rule allows a different install location");
    nameRule.Paused = true;
    manager.SetSettings(nameRule);
    Check(manager.MatchApplication(originalRule.ExeName, originalRule.FullPath).App == null,
        "paused protection skips matching");
    manager.SetSettings(processSettings);
    using (var engine = new LockEngine(manager, new AgentHub()))
    {
        var recent = (Dictionary<string, DateTime>)typeof(LockEngine).GetField("_lastUnlock", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine)!;
        using var launcher = Process.Start(FixtureCommand("--launcher"))!;
        var pidText = await launcher.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        if (!int.TryParse(pidText, out var childId)) throw new InvalidOperationException("Test launcher did not return a PID");
        await launcher.WaitForExitAsync();
        using var child = Process.GetProcessById(childId);
        try
        {
            var sessionId = NativeMethods.GetProcessSessionId((uint)childId)!.Value;
            recent[(string)scope.Invoke(null, [processSettings.LockedApps[0].Key, sessionId])!] = DateTime.UtcNow;
            var info = new ProcessMonitor.ProcessInfo((uint)childId, processSettings.LockedApps[0].ExeName, Environment.ProcessPath!, NativeMethods.GetProcessCreationTime((uint)childId));
            typeof(LockEngine).GetMethod("OnProcessStarted", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(engine, [info]);
            Check(child.WaitForExit(3000), "orphan launcher cannot bypass zero grace period");
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    using var identity = WindowsIdentity.GetCurrent();
    if (identity.IsSystem)
    {
        File.WriteAllText(Path.Combine(target, "secret.txt"), "fixture");
        var childSecurity = new DirectoryInfo(Path.Combine(target, "child")).GetAccessControl();
        childSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
        childSecurity.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        new DirectoryInfo(Path.Combine(target, "child")).SetAccessControl(childSecurity);
        using var session = FolderLockSession.Capture(target);
        var snapshots = session.Entries;
        try
        {
            session.Lock();
            Check(snapshots.All(entry => FolderLocker.IsLockedOnDisk(Path.Combine(target, entry.RelativePath))), "every file and directory receives protected SYSTEM ACL");
        }
        finally { session.Restore(); }
        using var restored = FolderLockSession.Capture(target);
        Check(restored.Entries.All(entry => snapshots.Any(saved => saved.Identity == entry.Identity && equivalent(saved.Sddl, entry.Sddl))), "all original ACLs restored, including protected child");
    }
    else
    {
        skipped++;
        Console.WriteLine("SKIP SYSTEM-only full ACL lock/restore test (no elevation or installed service used)");
    }
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    Console.Error.WriteLine("Isolated fixtures preserved: " + root);
    Environment.ExitCode = 1;
    return;
}

// Only clean up this run, after all test handles have closed. On unexpected
// files, redirects or an active handle, leave the remaining data for inspection.
try
{
    var fixture = new DirectoryInfo(root);
    string[] subdirs = ["data", "target", Path.Combine("target", "child"), "acl-roundtrip"];
    if (fixture.Parent?.FullName != Path.TrimEndingDirectorySeparator(fixtureBase) || fixture.LinkTarget != null
        || subdirs.Any(path => new DirectoryInfo(Path.Combine(root, path)).LinkTarget != null))
        throw new IOException("Unexpected fixture directory");
    foreach (var entry in new[] { "config.json", "config.json.bak", "config.json.corrupt.bak", "initialized",
                                  "append-test.log", "service.log", "unlock.log" })
        File.Delete(Path.Combine(root, "data", entry));
    if (runningIdentity.IsSystem) File.Delete(Path.Combine(root, "target", "secret.txt"));
    foreach (var path in subdirs.Reverse()) Directory.Delete(Path.Combine(root, path));
    fixture.Delete();
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Could not finish cleanup of {root}: {error.Message}");
    Environment.ExitCode = 1;
    return;
}
Console.WriteLine($"RESULT {passed} passed; {skipped} skipped. Temporary data removed.");

sealed class AgentHubFixture : IDisposable
{
    private readonly LockEngine _engine;
    private readonly FolderManager _folders;
    public LockEngine Engine => _engine;
    public CancellationTokenSource Cancellation { get; } = new(TimeSpan.FromSeconds(60));
    public PipeServer Server { get; }
    public AgentHub Agents { get; } = new();

    public AgentHubFixture(ConfigManager manager)
    {
        var agents = Agents;
        _engine = new LockEngine(manager, agents);
        _folders = new FolderManager(manager, agents);
        Server = new PipeServer(manager, agents, _engine, _folders);
    }

    public void Dispose()
    {
        Cancellation.Cancel();
        _folders.Dispose();
        _engine.Dispose();
        Cancellation.Dispose();
    }
}
