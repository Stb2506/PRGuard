// PRGuard — fenêtre widget : garde-fou « 3 PR ouvertes » (SPEC-WIDGETS-ECOSysteme, widget B).
// Collecte gh (PrSource), rendu 1 ligne par repo, alerte rouge au-delà du seuil,
// position persistée via SettingsStore, chrome fenêtre délégué au socle Seb.Wpf.Shared
// (CaptionBar, WindowPlacement, HotkeyRegistry).

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Seb.Wpf.Shared;
using Seb.Wpf.Shared.Interop;
using Seb.Wpf.Shared.Settings;

namespace PRGuard;

public partial class MainWindow : Window
{
    private static readonly SettingsStore Store = new("PRGuard");

    private const int HotkeyId = 0x9002;

    // Brushes sémantiques résolus depuis les tokens de l'application (charte : zéro hex).
    private readonly Brush BrushCrit;
    private readonly Brush BrushWarn;
    private readonly Brush BrushMuted;
    private readonly Brush BrushTextSecondary;

    // Contenus de la CaptionBar : x:Name interdit dans le contenu inline d'un
    // UserControl externe (MC3093), d'où la résolution ci-dessous. L'ordre des
    // enfants du Grid d'en-tête est ancré en commentaire dans MainWindow.xaml.
    private readonly TextBlock _updatedText;

    private readonly DispatcherTimer _timer;
    private HotkeyRegistry? _hotkey;
    private Settings _settings = new();
    private bool _ready;
    private bool _refreshing;
    private DateTime _lastSuccess = DateTime.MinValue;
    private List<RepoPrs> _lastGood = new();

    /// <summary>Préférences persistées (settings.json, camelCase via SettingsStore).</summary>
    private sealed class Settings
    {
        public double? Left { get; set; }
        public double? Top { get; set; }

        /// <summary>
        /// Thème d'application (ids de ThemeManager.Themes). null = charte Seb (défaut).
        /// Lu au démarrage par App.OnStartup (sonde ThemeProbe), appliqué à chaud par
        /// ThemeManager.Apply au clic du sous-menu Thème.
        /// </summary>
        public string? Theme { get; set; }
    }

    public MainWindow()
    {
        InitializeComponent();

        BrushCrit = (Brush)Application.Current.FindResource("Critical");
        BrushWarn = (Brush)Application.Current.FindResource("Warning");
        BrushMuted = (Brush)Application.Current.FindResource("Muted");
        BrushTextSecondary = (Brush)Application.Current.FindResource("TextSecondary");
        var header = (Grid)Caption.Content;
        // Ordre ancré : 0 titre, 1 lien rafraîchir, 2 fraîcheur (cf. MainWindow.xaml).
        _updatedText = (TextBlock)header.Children[2];

        _settings = Store.Load<Settings>();
        SyncThemeChecks();
        _rowFontSize = (double)Application.Current.FindResource("Seb.FontSize.Footnote");

        ContentRendered += OnFirstRender;
        LocationChanged += OnLocationChanged;
        SourceInitialized += OnSourceInitialized;

        // Polling 5 min (SPEC widget B : « la CI/merge ne bouge pas à la seconde »).
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _timer.Tick += (_, _) => _ = RefreshAsync();
        Loaded += (_, _) =>
        {
            _ = RefreshAsync();
            _timer.Start();
        };
    }

    /// <summary>Taille de police des lignes, résolue depuis les tokens (charte règle 1).</summary>
    private readonly double _rowFontSize;

    // ---- Fenêtre : position, DPI, hotkey ----

    private void OnFirstRender(object? sender, EventArgs e)
    {
        ContentRendered -= OnFirstRender;
        _ready = true;
        if (_settings.Left is not double left || _settings.Top is not double top)
        {
            var wa = SystemParameters.WorkArea;
            _settings.Left = wa.Right - Width - 24;
            _settings.Top = wa.Bottom - ActualHeight - 48;
        }
        else
        {
            Left = left;
            Top = top;
        }
        WindowPlacement.ClampToVirtualScreen(this);
    }

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        if (!_ready) return;
        _settings.Left = Left;
        _settings.Top = Top;
        Store.Save(_settings);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            _hotkey = new HotkeyRegistry(this, HotkeyId, ModifierKeys.Control | ModifierKeys.Alt, Key.P, ToggleVisibility);
        }
        catch
        {
            // Hotkey déjà prise par un autre processus : best effort, on continue sans.
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _hotkey?.Dispose();
        base.OnClosed(e);
    }

    private void ToggleVisibility()
    {
        if (IsVisible) Hide();
        else Show();
    }

    // ---- Interactions ----

    // Événements CaptionBar câblés en XAML.
    private void OnCaptionPinnedChanged(object sender, RoutedEventArgs e) => Topmost = Caption.Pinned;

    private void OnCaptionCloseRequested(object sender, RoutedEventArgs e) => Close();

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    private void OnQuitClick(object sender, RoutedEventArgs e) => Close();

    // ---- Thème ----

    /// <summary>Coche/radio du thème actif dans le sous-menu Thème.</summary>
    private void SyncThemeChecks()
    {
        foreach (var item in new[] { ThemeSeb, ThemeVercel, ThemeGithub, ThemeNord, ThemeDracula })
            item.IsChecked = (item.Tag as string) == (_settings.Theme ?? "seb");
    }

    private void OnThemeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not string id) return;
        _settings.Theme = id;
        Store.Save(_settings);
        ThemeManager.Apply(id);
        SyncThemeChecks();
    }

    // ---- Collecte ----

    private async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var repos = await PrSource.FetchAsync();
            _lastGood = repos;
            _lastSuccess = DateTime.Now;
            Render(repos, stale: false);
        }
        catch
        {
            // gh absent / non authentifié / réseau : mode « indisponible » propre (dernières données).
            Render(_lastGood, stale: true);
        }
        finally
        {
            _refreshing = false;
        }
    }

    // ---- Rendu ----

    private void Render(List<RepoPrs> repos, bool stale)
    {
        RowsPanel.Children.Clear();

        if (repos.Count == 0)
        {
            RowsPanel.Children.Add(MutedRow("gh indisponible — aucune donnée collectée"));
        }
        else if (stale)
        {
            RowsPanel.Children.Add(MutedRow($"⚠ données du {_lastSuccess:HH:mm} (gh indisponible)"));
        }

        foreach (var r in repos)
            RowsPanel.Children.Add(RowHover(BuildRepoRow(r)));

        _updatedText.Text = _lastSuccess == DateTime.MinValue
            ? ""
            : stale
                ? $"périmé {_lastSuccess:HH:mm}"
                : $"MAJ {_lastSuccess:HH:mm}";
        _updatedText.Foreground = stale ? BrushWarn : BrushMuted;
        _updatedText.ToolTip = stale
            ? "gh indisponible : dernières données connues, non rafraîchies depuis " + _lastSuccess.ToString("HH:mm")
            : "Dernière collecte réussie";
    }

    private static Border RowHover(UIElement child) => new()
    {
        Style = (Style)Application.Current.MainWindow.FindResource("RowHover"),
        Child = child,
        Margin = new Thickness(0, 1, 0, 1),
    };

    private TextBlock MutedRow(string text) => new()
    {
        Text = text,
        FontSize = (double)Application.Current.FindResource("Seb.FontSize.Caption"),
        Foreground = BrushMuted,
        Margin = new Thickness(0, 2, 0, 2),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>1 ligne par repo (SPEC) : « repo : n PR ouvertes », rouge au-delà du seuil.</summary>
    private TextBlock BuildRepoRow(RepoPrs r)
    {
        var name = r.Repo.Contains('/') ? r.Repo[(r.Repo.IndexOf('/') + 1)..] : r.Repo;
        var over = r.Count > PrSource.Threshold;
        return new TextBlock
        {
            Text = $"{name} : {r.Count} PR {(r.Count > 1 ? "ouvertes" : "ouverte")}",
            FontSize = _rowFontSize,
            FontWeight = over ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = over ? BrushCrit : BrushTextSecondary,
            Margin = new Thickness(0, 2, 0, 2),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = $"{r.Repo}\nPR #{string.Join(", #", r.Numbers)}",
        };
    }
}
