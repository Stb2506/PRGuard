namespace PRGuard;

/// <summary>Ligne de dépôt prête à afficher (vue principale ou vue globale).</summary>
/// <param name="Info">Dépôt du catalogue.</param>
/// <param name="Count">PR ouvertes ; null = données indisponibles (jamais un faux 0).</param>
/// <param name="Numbers">Numéros des PR (tooltip), vide si inconnu/0.</param>
public readonly record struct DepotRow(CatalogRepo Info, int? Count, IReadOnlyList<int> Numbers)
{
    /// <summary>Libellé lisible (alias sinon nom du repo).</summary>
    public string Label => DepotAliases.DisplayName(Info.NameWithOwner);

    public DepotStatus.Kind Status => DepotStatus.For(Count);

    /// <summary>Comptage « n/3 » ; « —/3 » si données indisponibles.</summary>
    public string CountText => Count is int c ? $"{c}/{PrSource.Threshold}" : $"—/{PrSource.Threshold}";
}

/// <summary>Modèle de vue calculé depuis (catalogue, sélection, PR collectées) — pur, testable.</summary>
public sealed class DepotViewModel
{
    /// <summary>false = aucune collecte valide : totaux inconnus, jamais un faux 0.</summary>
    public bool HasData { get; init; }

    public int TotalPrs { get; init; }

    /// <summary>Dépassements (&gt; seuil) comptés sur N1+N2 uniquement.</summary>
    public int OverCount { get; init; }

    public int PrioritaireCount { get; init; }

    /// <summary>Suivis = N1 + N2.</summary>
    public int SuiviCount { get; init; }

    /// <summary>Prioritaires, ordre personnalisé, toujours affichés (même 0 PR).</summary>
    public IReadOnlyList<DepotRow> Prioritaires { get; init; } = Array.Empty<DepotRow>();

    /// <summary>Section conditionnelle « À traiter » : N2 au-delà du seuil, tri décroissant.</summary>
    public IReadOnlyList<DepotRow> ADelTRaiter { get; init; } = Array.Empty<DepotRow>();

    /// <summary>Vue globale : tous les dépôts avec ≥ 1 PR (exclus compris), tri décroissant.</summary>
    public IReadOnlyList<DepotRow> Global { get; init; } = Array.Empty<DepotRow>();

    /// <summary>false = catalogue indisponible : le nombre de dépôts n'est pas fiable.</summary>
    public bool GlobalRepoCountKnown { get; init; }

    public int GlobalRepoCount => Global.Count;
}

/// <summary>
/// Calcule le modèle de vue à partir des données brutes. La sélection ne filtre JAMAIS
/// les données de la vue globale ; les exclus ne comptent ni dans les alertes ni dans
/// les compteurs prioritaires (N1+N2 uniquement).
/// </summary>
public static class DepotViewBuilder
{
    public static DepotViewModel Build(
        DepotRegistry registry,
        DepotSelection selection,
        IReadOnlyList<RepoPrs> prs,
        bool hasData)
    {
        var counts = new Dictionary<string, (int Count, IReadOnlyList<int> Numbers)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in prs)
            counts[r.Repo] = (r.Count, r.Numbers);

        int? CountFor(string nameWithOwner) =>
            // Collecte réussie : un dépôt absent de la liste = 0 PR (donnée connue).
        // Collecte échouée : état inconnu (null — jamais un faux 0).
        hasData ? (counts.TryGetValue(nameWithOwner, out var c) ? c.Count : 0) : null;

        // Prioritaires : ordre personnalisé, toujours affichés (même 0 PR).
        var prioritaires = new List<DepotRow>();
        foreach (var key in selection.PrioritaireOrder)
        {
            if (selection.LevelOf(key) != DepotLevel.Prioritaire) continue;
            var info = registry.FindByKey(key) ?? SynthesizeFromName(key);
            if (info is null) continue; // orphelin (supprimé) : ignoré
            prioritaires.Add(new DepotRow(info, CountFor(info.NameWithOwner),
                hasData && counts.TryGetValue(info.NameWithOwner, out var c) ? c.Numbers : Array.Empty<int>()));
        }

        // « À traiter » : surveillés silencieux au-delà du seuil, tri décroissant.
        var aTraiter = new List<DepotRow>();
        foreach (var repo in registry.AllByName)
        {
            if (selection.LevelOf(repo.Key) != DepotLevel.Surveille) continue;
            var count = CountFor(repo.NameWithOwner);
            if (count is > PrSource.Threshold)
                aTraiter.Add(new DepotRow(repo, count,
                    counts.TryGetValue(repo.NameWithOwner, out var c) ? c.Numbers : Array.Empty<int>()));
        }
        aTraiter = aTraiter
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Vue globale : tous les dépôts avec ≥ 1 PR (exclus compris), tri décroissant.
        var global = registry.AllByName
            .Select(repo => new DepotRow(repo, CountFor(repo.NameWithOwner),
                counts.TryGetValue(repo.NameWithOwner, out var c) ? c.Numbers : Array.Empty<int>()))
            .Where(r => r.Count is > 0)
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Compteurs : N1+N2 uniquement (un exclu ne déclenche jamais d'alerte principale).
        var suivis = registry.AllByName
            .Where(r => selection.LevelOf(r.Key) is DepotLevel.Prioritaire or DepotLevel.Surveille)
            .ToList();
        var over = suivis.Count(r => CountFor(r.NameWithOwner) is > PrSource.Threshold);
        var prioritaireCount = suivis.Count(r => selection.LevelOf(r.Key) == DepotLevel.Prioritaire);

        return new DepotViewModel
        {
            HasData = hasData,
            TotalPrs = prs.Sum(r => r.Count),
            OverCount = over,
            PrioritaireCount = prioritaireCount,
            SuiviCount = suivis.Count,
            Prioritaires = prioritaires,
            ADelTRaiter = aTraiter,
            Global = global,
            GlobalRepoCountKnown = registry.ByKey.Count > 0,
        };
    }

    /// <summary>
    /// Registre vide (catalogue indisponible) : une clé « nom » des prioritaires est
    /// synthétisée depuis les données PR pour rester affichée (repli propre, pas de faux vide).
    /// </summary>
    private static CatalogRepo? SynthesizeFromName(string key)
    {
        if (!key.Contains('/')) return null;
        var idx = key.IndexOf('/');
        return new CatalogRepo(key[(idx + 1)..], key, false, false, false, "", $"https://github.com/{key}");
    }
}
