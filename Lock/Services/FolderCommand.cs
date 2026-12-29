using System.Runtime.Versioning;
using Lock.Core.Native;
using Lock.Views;

namespace Lock.Services;

[SupportedOSPlatform("windows")]
internal static class FolderCommand
{
    public static async Task RunAsync(ServiceClient client, string path)
    {
        client.Start();
        if (!await client.WaitConnectedAsync(TimeSpan.FromSeconds(5)))
        {
            await Dialog.Info(null, T("ServiceOffline") + "\n" + T("ServiceHint"));
            return;
        }
        if (client.Hello?.HasPassword != true)
        {
            await Dialog.Info(null, T("SetupFirst"));
            return;
        }
        var status = await client.FolderStatusAsync(path);
        if (!status.Ok || status.Data == null)
        {
            await Dialog.Info(null, Message(status.Error), T("Error"));
            return;
        }
        var state = status.Data;
        if (!state.Managed && state.ForbiddenReason != null)
        {
            await Dialog.Info(null, Message(state.ForbiddenReason), T("Error"));
            return;
        }
        var unlock = state.Folder?.Locked == true;
        if (!state.Managed || unlock)
        {
            var prompt = new AccessWindow(client, unlock ? AccessMode.UnlockFolder : AccessMode.AddFolder, folder: path);
            await Dialog.ShowAsync(prompt, null);
            await client.LogoutAsync();
            if (!prompt.Successful) return;
        }
        else
        {
            var result = await client.FolderLockAsync(path);
            if (!result.Ok)
            {
                await Dialog.Info(null, Message(result.Error), T("Error"));
                return;
            }
        }
        NativeMethods.NotifyFolderChanged(path);
        var text = unlock && state.RelockMinutes > 0 ? T("ShellUnlockTime", state.RelockMinutes) : T(unlock ? "Unlocked" : "Locked");
        await Dialog.Info(null, path, text);
    }
}
