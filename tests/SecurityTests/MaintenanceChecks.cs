using Lock.Core.Models;
using Lock.Core.Services;
using State = Lock.Core.Services.ServiceInstaller.ServiceState;

internal static class MaintenanceChecks
{
    public static void Run(Action<bool, string> check)
    {
        foreach (var initial in new[] { State.NotInstalled, State.Stopped, State.Running })
        {
            var calls = new List<string>();
            ServiceInstaller.WithStoppedService(initial, () => calls.Add("stop"), () => calls.Add("apply"), () => calls.Add("restart"));
            check(string.Join(",", calls) == (initial == State.Running ? "stop,apply" : "apply"),
                $"successful maintenance never restarts a removed service ({initial})");

            calls.Clear();
            var fault = new IOException("disposable folder missing");
            try
            {
                ServiceInstaller.WithStoppedService(initial, () => calls.Add("stop"), () =>
                {
                    calls.Add("apply");
                    throw fault;
                }, () => calls.Add("restart"));
                throw new InvalidOperationException("failure was swallowed");
            }
            catch (IOException ex) when (ex == fault)
            {
                check(string.Join(",", calls) == (initial == State.Running ? "stop,apply,restart" : "apply"),
                    $"a failed uninstall preserves the original service state ({initial})");
            }
        }

        var recovered = 0;
        try
        {
            ServiceInstaller.WithStoppedService(State.Running, () => throw new TimeoutException(),
                () => throw new InvalidOperationException("Must not touch files after failed stop"), () => recovered++);
        }
        catch (TimeoutException) { }
        check(recovered == 1, "stop timeout still attempts recovery and skips data changes");

        var attempted = false;
        try
        {
            ServiceInstaller.WithStoppedService(State.Other, () => attempted = true, () => attempted = true, () => attempted = true);
            throw new Exception("Accepted an unstable service");
        }
        catch (InvalidOperationException) { }
        check(!attempted, "unstable service state prevents all mutations");

        try
        {
            ServiceInstaller.WithStoppedService(State.Running, () => { }, () => throw new IOException("original"),
                () => throw new TimeoutException("restart"));
            throw new InvalidOperationException("missing combined error");
        }
        catch (AggregateException ex)
        {
            check(ex.InnerExceptions is [IOException, TimeoutException], "report initial and rollback failures together");
        }

        ServiceInstaller.ValidateRecoveryPaths([new LockedFolder { Path = "removed" }], _ => false);
        check(true, "missing unprotected paths do not prevent uninstall");
        var protectedFolders = new[]
        {
            new LockedFolder { Path = "locked", Locked = true },
            new LockedFolder { Path = "pending", LockPending = true },
            new LockedFolder { Path = "present", Locked = true },
        };
        try
        {
            ServiceInstaller.ValidateRecoveryPaths(protectedFolders, path => path == "present");
            throw new InvalidOperationException("lost the restoration journal");
        }
        catch (IOException e)
        {
            check(e.Message.Contains("locked") && e.Message.Contains("pending") && !e.Message.Contains("present")
                && protectedFolders[0].Locked && protectedFolders[1].LockPending,
                "preflight reports all missing locked and pending paths without changing their records");
        }
    }
}
