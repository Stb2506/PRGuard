using System.Windows;
using Seb.Wpf.Shared;
using Seb.Wpf.Shared.Interop;
using Seb.Wpf.Shared.Settings;

namespace PRGuard;

public partial class App : Application
{
    private SingleInstanceGuard? _guard;

    /// <summary>Sonde de lecture : seul Theme importe avant la création de la fenêtre.</summary>
    private sealed class ThemeProbe
    {
        public string? Theme { get; set; }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!SingleInstanceGuard.TryAcquire("PRGuard-SingleInstance", out _guard))
        {
            // Une instance tourne déjà : on quitte silencieusement.
            Shutdown();
            return;
        }

        // Thème persisté : mergé APRÈS Tokens.xaml avant la création de MainWindow
        // (StartupUri), pour que les brushes résolus au construct soient déjà ceux du thème.
        ThemeManager.Apply(new SettingsStore("PRGuard").Load<ThemeProbe>().Theme);

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _guard?.Dispose();
        _guard = null;
        base.OnExit(e);
    }
}
