using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace GLINT.App;

/// <summary>
/// Custom entry point so GLINT is single-instance: launching it again (Start menu, shortcut) brings the
/// running companion forward instead of spawning a second orb.
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var mainInstance = AppInstance.FindOrRegisterForKey("GLINT.Main");
        if (!mainInstance.IsCurrent)
        {
            var args = AppInstance.GetCurrent().GetActivatedEventArgs();
            // Redirect must not block the STA thread (documented deadlock), so it runs on the thread pool.
            Task.Run(() => mainInstance.RedirectActivationToAsync(args).AsTask()).Wait();
            return 0;
        }

        Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            var app = new App();
            mainInstance.Activated += (_, _) => app.OnRedirectedActivation();
        });
        return 0;
    }
}
