using System.Windows;
using Seb.Wpf.Shared.Interop;

namespace PRGuard;

public partial class App : Application
{
    private SingleInstanceGuard? _guard;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!SingleInstanceGuard.TryAcquire("PRGuard-SingleInstance", out _guard))
        {
            // Une instance tourne déjà : on quitte silencieusement.
            Shutdown();
            return;
        }

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _guard?.Dispose();
        _guard = null;
        base.OnExit(e);
    }
}
