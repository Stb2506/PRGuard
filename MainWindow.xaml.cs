// PRGuard — fenêtre widget : garde-fou « 3 PR ouvertes » (SPEC-WIDGETS-ECOSysteme, widget B)
// + V1.1 « sélection des dépôts » : 3 niveaux (Prioritaire / Surveille silencieux / Exclu),
// config initiale au premier lancement uniquement, paramètres « Dépôts GitHub »,
// vue globale dépliable, clic → GitHub pulls.
// Collecte gh : PrSource (PR paginées) + CatalogSource (catalogue + cache horodaté).
// Chrome fenêtre délégué au socle Seb.Wpf.Shared (CaptionBar, WindowPlacement, HotkeyRegistry).
// Couleurs : SetResourceReference (DynamicResource) plutôt que brushes mis en cache — les thèmes
// appliqués à chaud (ThemeManager.Apply) ne rafraîchiraient pas des brushes figés au constructeur.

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

    // Contenus de la CaptionBar : x:Name interdit dans le contenu inline d'un
    // UserControl externe (MC3093), d'où la résolution ci-dessous. L'ordre des
    // enfants du Grid d'en-tête est ancré en commentaire dans MainWindow.xaml.
    private readonly TextBlock _totalText;
    private readonly TextBlock _updatedText;

    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _closeCts = new();
    private HotkeyRegistry? _hotkey;
    private Settings _settings = new();
    private DepotSelection _selection;
    private List<CatalogRepo> _catalog = new();
    private bool _ready;
    private bool _refreshing;
    private DateTime _lastSuccess = DateTime.MinValue;
    private List<RepoPrs> _lastGood = new();
    private bool _hasGoodData;
    private bool _stale;
    private bool _globalOpen;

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

        /// <summary>
        /// Sélection des dépôts (V1.1). null = préférences absentes → config initiale
        /// appliquée AU PREMIER LANCEMENT uniquement ; jamais écrasée ensuite.
        /// </summary>
        public DepotPrefs? Depots { get; set; }

        /// <summary>
        /// Opacité de la fenêtre widget (0.5–1.0). null ou hors bornes = défaut 0.95
        /// (aligné DuMeterSEB/VRAMeter). Réglée dans Paramètres, appliquée à « Appliquer ».
        /// </summary>
        public double? Opacity { get; set; }
    }

    /// <summary>Borne l'opacité persistée : hors bornes/absente → 0.95 (défaut famille widgets).</summary>
    private static double SanitizeOpacity(double? value) =>
        value is double o and >= 0.5 and <= 1.0 ? o : 0.95;

    public MainWindow()
    {
        InitializeComponent();

        var header = (Grid)Caption.Content;
        // Ordre ancré : 0 total, 1 pile label+fraîcheur, 2 lien rafraîchir (cf. MainWindow.xaml).
        _totalText = (TextBlock)header.Children[0];
        _updatedText = (TextBlock)((StackPanel)header.Children[1]).Children[1];

        _settings = Store.Load<Settings>();
        Opacity = SanitizeOpacity(_settings.Opacity);
        // Premier lancement (section depots absente) : config initiale V1.1, ordre spec SEB.
        _selection = _settings.Depots is DepotPrefs prefs
            ? DepotSelection.FromPrefs(prefs)
            : DepotSelection.InitialConfig();
        // Migration clés nom → node ID si le catalogue cache existe déjà (renommages stables).
        var cachedCatalog = CatalogSource.TryLoadCache();
        if (cachedCatalog is not null)
            _selection.Normalize(DepotRegistry.Build(cachedCatalog));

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
        _closeCts.Cancel(); // annule une collecte en cours (fermeture = pas de rendu fantôme)
        _hotkey?.Dispose();
        _closeCts.Dispose();
        base.OnClosed(e);
    }

    private void ToggleVisibility()
    {
        if (IsVisible) Hide();
        else Show();
    }

    // ---- Interactions ----

    // Événements CaptionBar câblés en XAML.
    private void OnCaptionPinnedChanged(object? sender, RoutedEventArgs e) => Topmost = Caption.Pinned;

    private void OnCaptionCloseRequested(object? sender, RoutedEventArgs e) => Close();

    private void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = RefreshAsync();

    private void OnQuitClick(object? sender, RoutedEventArgs e) => Close();

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        // Copie de travail : Annuler jette la copie, Appliquer remplace la sélection courante.
        var win = new SettingsWindow(this, CloneSelection(_selection), _catalog, _lastGood, _hasGoodData,
                SanitizeOpacity(_settings.Opacity))
        {
            Owner = this,
        };
        if (win.ShowDialog() == true)
        {
            _selection = win.Result;
            _selection.Normalize(DepotRegistry.Build(_catalog), complete: _catalog.Count > 0);
            _settings.Depots = _selection.ToPrefs();
            _settings.Opacity = win.ResultOpacity;
            Opacity = win.ResultOpacity; // application immédiate
            Store.Save(_settings);
            Render(_stale); // modifications visibles IMMÉDIATEMENT (dernière collecte + nouvelle sélection)
        }
    }

    private static DepotSelection CloneSelection(DepotSelection sel) =>
        DepotSelection.FromPrefs(sel.ToPrefs());

    /// <summary>Ouvre la page PR du dépôt dans le navigateur par défaut (lecture seule).</summary>
    private static void OpenPulls(CatalogRepo repo)
    {
        try
        {
            Process.Start(new ProcessStartInfo($"{repo.Url.TrimEnd('/')}/pulls") { UseShellExecute = true });
        }
        catch
        {
            // Navigateur indisponible : best effort, le widget continue.
        }
    }

    // ---- Thème ----

    /// <summary>Coche/radio du thème actif dans le sous-menu Thème.</summary>
    private void SyncThemeChecks()
    {
        foreach (var item in new[] { ThemeSeb, ThemeVercel, ThemeGithub, ThemeNord, ThemeDracula })
            item.IsChecked = (item.Tag as string) == (_settings.Theme ?? "seb");
    }

    private void OnThemeClick(object? sender, RoutedEventArgs e)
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
            // Catalogue : cache d'abord (refresh réseau seulement sans cache) — les PR sont la
            // donnée critique ; un catalogue indisponible ne doit pas bloquer l'affichage.
            List<CatalogRepo> catalog;
            try
            {
                catalog = await CatalogSource.LoadOrFetchAsync(force: false, _closeCts.Token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                catalog = _catalog.Count > 0 ? _catalog : new List<CatalogRepo>();
            }

            var repos = await PrSource.FetchAsync(_closeCts.Token);

            _catalog = catalog;
            _lastGood = repos;
            _lastSuccess = DateTime.Now;
            _hasGoodData = true;
            _selection.Normalize(DepotRegistry.Build(catalog), complete: catalog.Count > 0);
            Render(stale: false);
        }
        catch (OperationCanceledException)
        {
            // Fenêtre fermée : on s'arrête net.
        }
        catch
        {
            // gh absent / non authentifié / réseau / limitation API : mode « indisponible » propre.
            Render(stale: true);
        }
        finally
        {
            _refreshing = false;
        }
    }

    // ---- Rendu ----

    private void Render(bool stale)
    {
        _stale = stale;
        var registry = DepotRegistry.Build(_catalog);
        var model = DepotViewBuilder.Build(registry, _selection, _lastGood, hasData: _hasGoodData);

        // Total en grand : Critical dès qu'un repo suivi dépasse le seuil, Accent sinon,
        // Muted si aucune donnée (état inconnu explicite — jamais un faux 0).
        _totalText.Text = !_hasGoodData ? "—" : model.TotalPrs.ToString();
        var totalBrush = !_hasGoodData ? "Muted" : model.OverCount > 0 ? "Critical" : "Accent";
        _totalText.SetResourceReference(TextBlock.ForegroundProperty, totalBrush);

        BuildSummary(model);

        RowsPanel.Children.Clear();

        if (!_hasGoodData)
        {
            RowsPanel.Children.Add(MutedRow("gh indisponible — aucune donnée collectée"));
        }
        else
        {
            if (stale)
                RowsPanel.Children.Add(MutedRow($"⚠ données du {_lastSuccess:HH:mm} (gh indisponible)"));

            // B. Dépôts prioritaires : toujours affichés (même 0 PR), ordre personnalisé.
            foreach (var row in model.Prioritaires)
                RowsPanel.Children.Add(RowHover(BuildDepotRow(row)));

            // C. Section conditionnelle « À traiter » : surveillés au-delà du plafond, décroissant.
            if (model.ADelTRaiter.Count > 0)
            {
                RowsPanel.Children.Add(Separator());
                var header = new TextBlock
                {
                    Text = "À traiter",
                    FontSize = (double)Application.Current.FindResource("Seb.FontSize.Footnote"),
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 2, 0, 2),
                };
                header.SetResourceReference(TextBlock.ForegroundProperty, "Critical");
                RowsPanel.Children.Add(header);
                foreach (var row in model.ADelTRaiter)
                    RowsPanel.Children.Add(RowHover(BuildDepotRow(row)));
            }

            if (model.Prioritaires.Count == 0 && model.ADelTRaiter.Count == 0)
                RowsPanel.Children.Add(MutedRow("aucun dépôt sélectionné — menu contexte → Paramètres…"));
        }

        // D. Accès discret à la vue globale (dynamique, jamais codé en dur).
        GlobalLink.Text = !_hasGoodData
            ? "Vue globale · données indisponibles"
            : model.GlobalRepoCountKnown
                ? $"Vue globale · {model.TotalPrs} PR sur {model.GlobalRepoCount} dépôts"
                : $"Vue globale · {model.TotalPrs} PR";
        GlobalLink.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        GlobalLink.Cursor = _hasGoodData ? Cursors.Hand : Cursors.Arrow;
        RenderGlobal(model);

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

    private void RenderGlobal(DepotViewModel model)
    {
        GlobalScroll.Visibility = _globalOpen && _hasGoodData ? Visibility.Visible : Visibility.Collapsed;
        if (!_globalOpen || !_hasGoodData) return;

        GlobalRowsPanel.Children.Clear();
        foreach (var row in model.Global)
            GlobalRowsPanel.Children.Add(RowHover(BuildDepotRow(row)));
    }

    private void OnGlobalToggle(object sender, MouseButtonEventArgs e)
    {
        if (!_hasGoodData) return;
        _globalOpen = !_globalOpen;
        var registry = DepotRegistry.Build(_catalog);
        RenderGlobal(DepotViewBuilder.Build(registry, _selection, _lastGood, hasData: true));
    }

    /// <summary>Ligne de synthèse : dépassements (N1+N2) · prioritaires · suivis (N1+N2).</summary>
    private void BuildSummary(DepotViewModel model)
    {
        SummaryPanel.Children.Clear();
        var fn = (double)Application.Current.FindResource("Seb.FontSize.Footnote");

        var dep = new TextBlock
        {
            Text = model.OverCount > 0
                ? $"⚠ {model.OverCount} dépassement{(model.OverCount > 1 ? "s" : "")}"
                : "✓ aucun dépassement",
            FontSize = fn,
            FontWeight = FontWeights.SemiBold,
        };
        dep.SetResourceReference(TextBlock.ForegroundProperty, model.OverCount > 0 ? "Critical" : "Success");
        SummaryPanel.Children.Add(dep);

        var sep = new TextBlock
        {
            Text = "·",
            FontSize = fn,
            Margin = new Thickness(6, 0, 6, 0),
        };
        sep.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        SummaryPanel.Children.Add(sep);

        var prior = new TextBlock
        {
            Text = $"{model.PrioritaireCount} prioritaire{(model.PrioritaireCount > 1 ? "s" : "")}",
            FontSize = fn,
        };
        prior.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        SummaryPanel.Children.Add(prior);

        var sep2 = new TextBlock
        {
            Text = "·",
            FontSize = fn,
            Margin = new Thickness(6, 0, 6, 0),
        };
        sep2.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        SummaryPanel.Children.Add(sep2);

        var suivi = new TextBlock
        {
            Text = $"{model.SuiviCount} suivi{(model.SuiviCount > 1 ? "s" : "")}",
            FontSize = fn,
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

    /// <summary>Séparateur fin entre blocs.</summary>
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

    /// <summary>1 ligne dépôt : libellé lisible (alias), compteur « n/3 » coloré par statut,
    /// infobulle = nom GitHub exact + numéros. Clic → page PR du dépôt dans le navigateur.</summary>
    private UIElement BuildDepotRow(DepotRow row)
    {
        var status = row.Status;
        var brushKey = DepotStatus.BrushKey(status);
        var emphasis = status is DepotStatus.Kind.Plafond or DepotStatus.Kind.Depassement;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameBlock = new TextBlock
        {
            Text = row.Label,
            FontSize = _rowFontSize,
            FontWeight = emphasis ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        nameBlock.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        Grid.SetColumn(nameBlock, 0);

        var countBlock = new TextBlock
        {
            Text = row.CountText,
            FontSize = _rowFontSize,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 4, 0),
        };
        countBlock.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        Grid.SetColumn(countBlock, 1);

        grid.Children.Add(nameBlock);
        grid.Children.Add(countBlock);

        var prInfo = row.Count is null
            ? "données indisponibles"
            : row.Count == 0
                ? "0 PR ouverte"
                : "PR #" + string.Join(", #", row.Numbers);
        grid.ToolTip = $"{row.Info.NameWithOwner}\n{prInfo}";

        var border = RowHover(grid);
        border.Tag = row.Info;
        border.Cursor = Cursors.Hand;
        border.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 1 && border.Tag is CatalogRepo repo)
                OpenPulls(repo);
        };
        return border;
    }
}
