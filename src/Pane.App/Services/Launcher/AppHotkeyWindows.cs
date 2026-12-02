using Pane.Contracts;
using Pane.Gestures;

namespace Pane.Services.Launcher;

internal sealed partial class LauncherSearch
{
    readonly AppWindows appWindows;

    List<nint> FindAppWindows(IndexedApp app, string? target)
    {
        string? identity = app.Packaged ? app.Launch : string.IsNullOrEmpty(app.Target) ? target : app.Target;
        return string.IsNullOrEmpty(identity) ? [] : appWindows.Find(identity, app.Packaged);
    }

    bool SwitchToApp(IndexedApp app, CancellationToken token)
    {
        var windows = FindAppWindows(app, IndexedTarget(app)?.Path);
        token.ThrowIfCancellationRequested();
        return appWindows.TrySwitch(windows);
    }

    internal async Task PressHotkeyAsync(IndexedApp app)
    {
        var token = lifetime.Token;
        if (await Task.Run(() => SwitchToApp(app, token), token).ConfigureAwait(false)) return;
        await ExecuteCoreAsync(ApplicationSource.Item(app, LauncherGroups.Applications), null, token, false).ConfigureAwait(false);
    }
}
