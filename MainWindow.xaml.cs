// PRGuard — fenêtre widget : garde-fou « 3 PR ouvertes » (SPEC-WIDGETS-ECOSysteme, widget B).
// Collecte gh (PrSource), dashboard de synthèse : total en grand, ligne dépassements/repos suivis,
// liste scrollable triée décroissant. Position persistée via SettingsStore, chrome fenêtre délégué
// au socle Seb.Wpf.Shared (CaptionBar, WindowPlacement, HotkeyRegistry).
// Couleurs : SetResourceReference (DynamicResource) plutôt que brushes mis en cache — les thèmes
// appliqués à chaud (ThemeManager.Apply) ne rafraîchiraient pas des brushes figés au constructeur.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Seb.Wpf.Shared;
using Seb.Wpf.Shared.Interop;
using Seb.Wpf.Shared.Settings;

namespace PRGuard;

public partial class MainWindow : Window
{
    private static readonly SettingsStore Store = new("PRGuard");

    private const int HotkeyId = 0x9002;

    // Contenus de la CaptionBar : x:Name interdit dans le contenu inline d'un
    // UserControl externe (MC3093), d'où la résolution ci-dessous. L'ordre des
    // enfants du Grid d'en-tête est ancré en commentaire dans MainWindow.xaml.
    private readonly TextBlock _totalText;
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

        var header = (Grid)Caption.Content;
        // Ordre ancré : 0 total, 1 pile label+fraîcheur, 2 lien rafraîchir (cf. MainWindow.xaml).
        _totalText = (TextBlock)header.Children[0];
        _updatedText = (TextBlock)((StackPanel)header.Children[1]).Children[1];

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
        var total = repos.Sum(r => r.Count);
        var over = repos.Count(r => r.Count > PrSource.Threshold);

        // Total en grand : Critical dès qu'un repo dépasse le seuil, Accent sinon.
        _totalText.Text = repos.Count == 0 && _lastSuccess == DateTime.MinValue ? "—" : total.ToString();
        _totalText.SetResourceReference(TextBlock.ForegroundProperty, over > 0 ? "Critical" : "Accent");

        BuildSummary(over, repos.Count);

        RowsPanel.Children.Clear();

        if (repos.Count == 0)
        {
            RowsPanel.Children.Add(MutedRow("gh indisponible — aucune donnée collectée"));
        }
        else if (stale)
        {
            RowsPanel.Children.Add(MutedRow($"⚠ données du {_lastSuccess:HH:mm} (gh indisponible)"));
        }

        // Tri décroissant garanti par PrSource.Parse : les dépassements occupent le préfixe.
        // Séparateur entre le bloc dépassements et le bloc sous le seuil.
        for (var i = 0; i < repos.Count; i++)
        {
            if (i == over && over > 0 && over < repos.Count)
                RowsPanel.Children.Add(Separator());
            RowsPanel.Children.Add(RowHover(BuildRepoRow(repos[i])));
        }

        _updatedText.Text = _lastSuccess == DateTime.MinValue
            ? ""
            : stale
                ? $"périmé {_lastSuccess:HH:mm}"
                : $"MAJ {_lastSuccess:HH:mm}";
        _updatedText.SetResourceReference(TextBlock.ForegroundProperty, stale ? "Warning" : "Muted");
        _updatedText.ToolTip = stale
            ? "gh indisponible : dernières données connues, non rafraîchies depuis " + _lastSuccess.ToString("HH:mm")
            : "Dernière collecte réussie";
    }

    /// <summary>Ligne de synthèse : dépassements (Critical/Success) + repos suivis (TextSecondary).</summary>
    private void BuildSummary(int over, int repoCount)
    {
        SummaryPanel.Children.Clear();

        var dep = new TextBlock
        {
            Text = over > 0 ? $"⚠ {over} dépassement{(over > 1 ? "s" : "")}" : "✓ aucun dépassement",
            FontSize = (double)Application.Current.FindResource("Seb.FontSize.Footnote"),
            FontWeight = FontWeights.SemiBold,
        };
        dep.SetResourceReference(TextBlock.ForegroundProperty, over > 0 ? "Critical" : "Success");
        SummaryPanel.Children.Add(dep);

        var sep = new TextBlock
        {
            Text = "·",
            FontSize = (double)Application.Current.FindResource("Seb.FontSize.Footnote"),
            Margin = new Thickness(6, 0, 6, 0),
        };
        sep.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        SummaryPanel.Children.Add(sep);

        var suivi = new TextBlock
        {
            Text = repoCount > 0
                ? $"{repoCount} repo{(repoCount > 1 ? "s" : "")} suivi{(repoCount > 1 ? "s" : "")}"
                : "aucun repo suivi",
            FontSize = (double)Application.Current.FindResource("Seb.FontSize.Footnote"),
        };
        suivi.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        SummaryPanel.Children.Add(suivi);
    }

    private static Border RowHover(UIElement child) => new()
    {
        Style = (Style)Application.Current.MainWindow.FindResource("RowHover"),
        Child = child,
        Margin = new Thickness(0, 0, 0, 2),
    };

    /// <summary>Séparateur fin entre dépassements et sous le seuil.</summary>
    private static Border Separator()
    {
        var border = new Border { Height = 1, Margin = new Thickness(0, 3, 0, 3) };
        border.SetResourceReference(Border.BackgroundProperty, "BorderSubtle");
        return border;
    }

    private TextBlock MutedRow(string text)
    {
        var row = new TextBlock
        {
            Text = text,
            FontSize = (double)Application.Current.FindResource("Seb.FontSize.Caption"),
            Margin = new Thickness(0, 2, 0, 2),
            TextWrapping = TextWrapping.Wrap,
        };
        row.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return row;
    }

    /// <summary>1 ligne par repo : nom tronqué (ToolTip complet) + compteur aligné à droite,
    /// rouge/gras au-delà du seuil.</summary>
    private UIElement BuildRepoRow(RepoPrs r)
    {
        var name = r.Repo.Contains('/') ? r.Repo[(r.Repo.IndexOf('/') + 1)..] : r.Repo;
        var over = r.Count > PrSource.Threshold;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameBlock = new TextBlock
        {
            Text = name,
            FontSize = _rowFontSize,
            FontWeight = over ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        nameBlock.SetResourceReference(TextBlock.ForegroundProperty, over ? "Critical" : "TextSecondary");
        Grid.SetColumn(nameBlock, 0);

        var countBlock = new TextBlock
        {
            Text = r.Count.ToString(),
            FontSize = _rowFontSize,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        countBlock.SetResourceReference(TextBlock.ForegroundProperty, over ? "Critical" : "Text");
        Grid.SetColumn(countBlock, 1);

        grid.Children.Add(nameBlock);
        grid.Children.Add(countBlock);
        grid.ToolTip = $"{r.Repo}\nPR #{string.Join(", #", r.Numbers)}";
        return grid;
    }
}