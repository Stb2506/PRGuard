// PRGuard — fenêtre Paramètres « Dépôts GitHub » (V1.1) + opacité du widget.
// Zéro logique métier ici : niveaux/règles de cases/valeur par défaut vivent dans
// DepotSelection / DepotCheckboxRules (testables). Cette fenêtre ne fait que piloter
// la sélection de travail (Result) et le rendu de la liste.
// Catalogue : actualisation à l'ouverture (force) + bouton manuel ; cache si échec réseau.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PRGuard;

public partial class SettingsWindow : Window
{
    private readonly List<CatalogRepo> _fallbackCatalog;
    private List<CatalogRepo> _catalog;
    private readonly Dictionary<string, (int Count, IReadOnlyList<int> Numbers)> _prCounts;
    private readonly bool _hasPrData;
    private readonly CancellationTokenSource _closeCts = new();

    private DepotSelection _working;
    private CatalogRepo? _selected;
    private bool _syncing;

    /// <summary>Sélection de travail remise à MainWindow si Appliquer (sinon jetée).</summary>
    public DepotSelection Result => _working;

    /// <summary>Opacité choisie (0.5–1.0), remise à MainWindow si Appliquer.</summary>
    public double ResultOpacity => OpacitySlider.Value;

    public SettingsWindow(
        Window owner,
        DepotSelection working,
        List<CatalogRepo> fallbackCatalog,
        List<RepoPrs> prs,
        bool hasPrData,
        double initialOpacity)
    {
        InitializeComponent();
        Owner = owner;
        _working = working;
        _fallbackCatalog = fallbackCatalog;
        _catalog = fallbackCatalog.Count > 0 ? new List<CatalogRepo>(fallbackCatalog) : new List<CatalogRepo>();
        _hasPrData = hasPrData;
        _prCounts = prs.ToDictionary(
            r => r.Repo,
            r => (r.Count, (IReadOnlyList<int>)r.Numbers),
            StringComparer.OrdinalIgnoreCase);

        SortBox.SelectedIndex = 0;
        FilterBox.SelectedIndex = 0;
        OpacitySlider.Value = initialOpacity; // déclenche ValueChanged → libellé
        Loaded += (_, _) => _ = LoadCatalogAsync(force: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closeCts.Cancel();
        _closeCts.Dispose();
        base.OnClosed(e);
    }

    // ---- Catalogue ----

    private async Task LoadCatalogAsync(bool force)
    {
        RefreshCatalogButton.IsEnabled = false;
        CatalogStatus.Text = "Actualisation du catalogue…";
        try
        {
            _catalog = await CatalogSource.LoadOrFetchAsync(force, _closeCts.Token);
            CatalogStatus.Text = $"Catalogue : {_catalog.Count} dépôts (MAJ {DateTime.Now:HH:mm})";
        }
        catch (OperationCanceledException)
        {
            return; // fenêtre fermée
        }
        catch
        {
            if (_catalog.Count == 0) _catalog = _fallbackCatalog;
            CatalogStatus.Text = "Catalogue indisponible — dernières données connues";
        }
        finally
        {
            RefreshCatalogButton.IsEnabled = true;
        }
        RebuildList();
    }

    private void OnRefreshCatalogClick(object sender, RoutedEventArgs e) => _ = LoadCatalogAsync(force: true);

    // ---- Liste ----

    private List<CatalogRepo> FilteredSorted()
    {
        var query = SearchBox.Text.Trim();
        IEnumerable<CatalogRepo> repos = _catalog;

        if (query.Length > 0)
            repos = repos.Where(r =>
                r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.NameWithOwner.Contains(query, StringComparison.OrdinalIgnoreCase));

        var filter = FilterBox.SelectedIndex;
        repos = filter switch
        {
            1 => repos.Where(r => _working.LevelOf(r.Key) == DepotLevel.Prioritaire),
            2 => repos.Where(r => _working.LevelOf(r.Key) == DepotLevel.Surveille),
            3 => repos.Where(r => _working.LevelOf(r.Key) == DepotLevel.Exclu),
            _ => repos,
        };

        return SortBox.SelectedIndex == 1
            ? repos
                .OrderByDescending(r => _prCounts.TryGetValue(r.NameWithOwner, out var c) ? c.Count : -1)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : repos.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void RebuildList()
    {
        RepoList.Children.Clear();

        if (_catalog.Count == 0)
        {
            RepoList.Children.Add(MutedNote("Catalogue indisponible — actualisez avec « ⟳ Catalogue »."));
            UpdateCountLabel();
            UpdateMoveButtons();
            return;
        }

        foreach (var repo in FilteredSorted())
            RepoList.Children.Add(BuildRow(repo));

        // La sélection doit survivre aux reconstructions (filtre/tri/coches).
        if (_selected is not null && FilteredSorted().Any(r => r.Key == _selected.Key))
            HighlightSelected();
        else
            _selected = null;

        UpdateCountLabel();
        UpdateMoveButtons();
    }

    private TextBlock MutedNote(string text)
    {
        var note = new TextBlock
        {
            Text = text,
            FontSize = (double)Application.Current.FindResource("Seb.FontSize.Footnote"),
            Foreground = (Brush)Application.Current.FindResource("Muted"),
            Margin = new Thickness(0, 8, 0, 8),
            TextWrapping = TextWrapping.Wrap,
        };
        return note;
    }

    /// <summary>1 ligne : Nom (+ alias/privé/archivé en infobulle) · PR ouvertes · Suivre · Toujours afficher.</summary>
    private Border BuildRow(CatalogRepo repo)
    {
        var level = _working.LevelOf(repo.Key);
        var suivre = level != DepotLevel.Exclu;
        var toujours = level == DepotLevel.Prioritaire;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });

        var name = new TextBlock
        {
            FontSize = (double)Application.Current.FindResource("Seb.FontSize.Body"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        name.Inlines.Add(new System.Windows.Documents.Run(repo.Name));
        var alias = DepotAliases.DisplayName(repo.NameWithOwner);
        if (!string.Equals(alias, repo.Name, StringComparison.OrdinalIgnoreCase))
            name.Inlines.Add(new System.Windows.Documents.Run($" → {alias}") { Foreground = (Brush)Application.Current.FindResource("Muted") });
        name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        Grid.SetColumn(name, 0);

        var countText = new TextBlock
        {
            Text = _hasPrData && _prCounts.TryGetValue(repo.NameWithOwner, out var c) ? c.Count.ToString() : "—",
            FontSize = (double)Application.Current.FindResource("Seb.FontSize.Body"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 8, 0),
        };
        countText.SetResourceReference(TextBlock.ForegroundProperty,
            _hasPrData && _prCounts.ContainsKey(repo.NameWithOwner) ? "Text" : "Muted");
        Grid.SetColumn(countText, 1);

        var followCheck = new CheckBox
        {
            IsChecked = suivre,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = repo,
            ToolTip = "Suivre ce dépôt (compté dans la surveillance)",
        };
        followCheck.Checked += OnFollowChecked;
        followCheck.Unchecked += OnFollowUnchecked;
        Grid.SetColumn(followCheck, 2);

        var alwaysCheck = new CheckBox
        {
            IsChecked = toujours,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = repo,
            ToolTip = "Toujours afficher dans la vue principale (coche automatiquement « Suivre »)",
        };
        alwaysCheck.Checked += OnAlwaysChecked;
        alwaysCheck.Unchecked += OnAlwaysUnchecked;
        Grid.SetColumn(alwaysCheck, 3);

        grid.Children.Add(name);
        grid.Children.Add(countText);
        grid.Children.Add(followCheck);
        grid.Children.Add(alwaysCheck);

        var flags = new List<string>();
        if (repo.IsPrivate) flags.Add("privé");
        if (repo.IsArchived) flags.Add("archivé");
        grid.ToolTip = flags.Count > 0
            ? $"{repo.NameWithOwner} ({string.Join(", ", flags)})"
            : repo.NameWithOwner;

        var border = new Border
        {
            Style = (Style)FindResource("RowHover"),
            Child = grid,
            Tag = repo,
            Padding = new Thickness(4, 5, 4, 5),
            Margin = new Thickness(0, 0, 0, 2),
        };
        border.MouseLeftButtonDown += (_, _) => SelectRow(repo);
        return border;
    }

    private void SelectRow(CatalogRepo repo)
    {
        _selected = repo;
        HighlightSelected();
        UpdateMoveButtons();
    }

    private void HighlightSelected()
    {
        foreach (var child in RepoList.Children.OfType<Border>())
        {
            if (ReferenceEquals(child.Tag, _selected))
                child.Background = (Brush)Application.Current.FindResource("Widget.Hover");
            else
                child.ClearValue(BackgroundProperty); // le style RowHover (hover) reprend la main
        }
    }

    private void UpdateMoveButtons()
    {
        var movable = _selected is not null && _working.LevelOf(_selected.Key) == DepotLevel.Prioritaire;
        MoveUpButton.IsEnabled = movable;
        MoveDownButton.IsEnabled = movable;
    }

    private void UpdateCountLabel()
    {
        var prefs = _working.ToPrefs();
        CountLabel.Text =
            $"{prefs.Prioritaires.Count + prefs.Surveilles.Count} sélectionné{(prefs.Prioritaires.Count + prefs.Surveilles.Count > 1 ? "s" : "")}" +
            $" · {prefs.Prioritaires.Count} prioritaire{(prefs.Prioritaires.Count > 1 ? "s" : "")}" +
            $" · {prefs.Surveilles.Count} surveillé{(prefs.Surveilles.Count > 1 ? "s" : "")}";
    }

    // ---- Cases à cocher (règles dans DepotCheckboxRules) ----

    private void OnFollowChecked(object sender, RoutedEventArgs e) =>
        ApplyRules((CatalogRepo)((CheckBox)sender).Tag!, true, null);

    private void OnFollowUnchecked(object sender, RoutedEventArgs e) =>
        ApplyRules((CatalogRepo)((CheckBox)sender).Tag!, false, null);

    private void OnAlwaysChecked(object sender, RoutedEventArgs e) =>
        ApplyRules((CatalogRepo)((CheckBox)sender).Tag!, null, true);

    private void OnAlwaysUnchecked(object sender, RoutedEventArgs e) =>
        ApplyRules((CatalogRepo)((CheckBox)sender).Tag!, null, false);

    /// <summary>
    /// Applique la règle des cases au dépôt concerné : newVal null = l'autre case garde son état.
    /// Recale visuellement l'autre case (OFF+ON impossible) puis reconstruit si le filtre
    /// par niveau est actif (l'appartenance à la vue peut changer).
    /// </summary>
    private void ApplyRules(CatalogRepo repo, bool? suivreChange, bool? toujoursChange)
    {
        if (_syncing) return;
        var level = _working.LevelOf(repo.Key);
        var suivre = level != DepotLevel.Exclu;
        var toujours = level == DepotLevel.Prioritaire;

        (suivre, toujours) = toujoursChange is bool t
            ? DepotCheckboxRules.OnToujoursChanged(suivre, toujours, t)
            : DepotCheckboxRules.OnSuivreChanged(suivre, toujours, suivreChange!.Value);

        _working.SetLevel(repo.Key, DepotCheckboxRules.LevelFrom(suivre, toujours));

        _syncing = true;
        foreach (var child in RepoList.Children.OfType<Border>())
        {
            if (!ReferenceEquals(child.Tag, repo)) continue;
            var grid = (Grid)child.Child;
            var follow = (CheckBox)grid.Children[2];
            var always = (CheckBox)grid.Children[3];
            follow.IsChecked = suivre;
            always.IsChecked = toujours;
        }
        _syncing = false;

        UpdateCountLabel();
        UpdateMoveButtons();
        if (FilterBox.SelectedIndex > 0) RebuildList();
    }

    // ---- Ordre des prioritaires ----

    private void OnMoveUpClick(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void OnMoveDownClick(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveSelected(int direction)
    {
        if (_selected is null) return;
        _working.MovePrioritaire(_selected.Key, direction);
        RebuildList(); // l'ordre visible change ; la sélection est restaurée par RebuildList
    }

    // ---- Restauration / vue ----

    private void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Restaurer la configuration initiale ?\n\n" +
            "Les choix actuels seront remplacés par la configuration V1.1 " +
            "(5 dépôts prioritaires, 7 surveillés).\nRien n'est persisté avant « Appliquer ».",
            "PRGuard", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        var restored = DepotSelection.InitialConfig();
        restored.Normalize(DepotRegistry.Build(_catalog), complete: _catalog.Count > 0);
        _working = restored;
        _selected = null;
        RebuildList();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => RebuildList();

    private void OnViewOptionsChanged(object sender, SelectionChangedEventArgs e) => RebuildList();

    // ---- Opacité ----

    private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        OpacityLabel.Text = $"{OpacitySlider.Value * 100:0}%";

    // ---- Appliquer / Annuler ----

    private void OnApplyClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
