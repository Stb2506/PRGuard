using System.Globalization;

namespace PRGuard;

/// <summary>
/// Niveau de surveillance d'un dépôt (un dépôt ∈ un seul niveau) :
/// Prioritaire = toujours visible, Surveille = silencieux tant que ≤ seuil, Exclu = absent.
/// </summary>
public enum DepotLevel
{
    Prioritaire = 0,
    Surveille = 1,
    Exclu = 2,
}

/// <summary>
/// Registre des dépôts connus (construit depuis le catalogue) : résolution clé stable → dépôt.
/// Clé = node ID GitHub si connu (survit aux renommages), sinon nameWithOwner.
/// </summary>
public sealed class DepotRegistry
{
    private readonly Dictionary<string, CatalogRepo> _byKey;
    private readonly Dictionary<string, CatalogRepo> _byName;

    private DepotRegistry(Dictionary<string, CatalogRepo> byKey, Dictionary<string, CatalogRepo> byName)
    {
        _byKey = byKey;
        _byName = byName;
    }

    public static DepotRegistry Build(IEnumerable<CatalogRepo> catalog)
    {
        var byKey = new Dictionary<string, CatalogRepo>(StringComparer.Ordinal);
        var byName = new Dictionary<string, CatalogRepo>(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in catalog)
        {
            byKey[repo.Key] = repo;
            byName[repo.NameWithOwner] = repo;
        }
        return new DepotRegistry(byKey, byName);
    }

    public IReadOnlyDictionary<string, CatalogRepo> ByKey => _byKey;

    /// <summary>Tous les dépôts, tri alphabétique par nom (insensible à la casse).</summary>
    public List<CatalogRepo> AllByName =>
        _byKey.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public CatalogRepo? FindByKey(string key) => _byKey.GetValueOrDefault(key);

    public CatalogRepo? FindByName(string nameWithOwner) => _byName.GetValueOrDefault(nameWithOwner);

    /// <summary>Clé canonique d'un nom : clé du catalogue si connu, sinon le nom lui-même (repli propre).</summary>
    public string KeyForName(string nameWithOwner) => FindByName(nameWithOwner)?.Key ?? nameWithOwner;
}

/// <summary>
/// Sélection des dépôts (préférence locale d'affichage — jamais une autorisation GitHub) :
/// niveau par clé stable + ordre personnalisé des prioritaires.
/// </summary>
public sealed class DepotSelection
{
    private readonly Dictionary<string, DepotLevel> _levels;
    private readonly List<string> _ordre;

    private DepotSelection(Dictionary<string, DepotLevel> _levels, List<string> _ordre)
    {
        this._levels = _levels;
        this._ordre = _ordre;
    }

    /// <summary>Clés prioritaires dans l'ordre personnalisé.</summary>
    public IReadOnlyList<string> PrioritaireOrder => _ordre;

    public DepotLevel LevelOf(string key) => _levels.GetValueOrDefault(key, DepotLevel.Exclu);

    public int CountOf(DepotLevel level) => _levels.Values.Count(v => v == level);

    public void SetLevel(string key, DepotLevel level)
    {
        if (level == DepotLevel.Exclu)
        {
            _levels.Remove(key);
            _ordre.Remove(key);
            return;
        }
        _levels[key] = level;
        if (level == DepotLevel.Prioritaire && !_ordre.Contains(key))
            _ordre.Add(key);
        else if (level != DepotLevel.Prioritaire)
            _ordre.Remove(key);
    }

    /// <summary>Déplace un prioritaire de <paramref name="direction"/> (-1 haut, +1 bas) dans l'ordre.</summary>
    public void MovePrioritaire(string key, int direction)
    {
        var i = _ordre.IndexOf(key);
        if (i < 0) return;
        var j = i + direction;
        if (j < 0 || j >= _ordre.Count) return;
        (_ordre[i], _ordre[j]) = (_ordre[j], _ordre[i]);
    }

    /// <summary>
    /// Normalise les clés après chargement du catalogue : les clés « nom » qui correspondent
    /// à un dépôt du catalogue migrent vers la clé stable (node ID) ; les clés orphelines
    /// (dépôt supprimé/renommé sans ID connu) sont supprimées — uniquement si le registre
    /// est COMPLET (vrai catalogue) : avec un registre de repli (catalogue indisponible),
    /// les clés inconnues sont conservées (pas de perte de sélection).
    /// </summary>
    public void Normalize(DepotRegistry registry, bool complete = true)
    {
        if (registry.ByKey.Count == 0) return;

        var remap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in _levels.Keys.Concat(_ordre).Distinct().ToList())
        {
            if (registry.FindByKey(key) is not null) continue; // déjà stable
            var byName = registry.FindByName(key);
            if (byName is not null)
                remap[key] = byName.Key; // nom → clé stable
            else if (complete)
                remap[key] = ""; // orphelin : suppression
        }

        foreach (var (old, target) in remap)
        {
            if (_levels.TryGetValue(old, out var level))
            {
                _levels.Remove(old);
                if (target.Length > 0) _levels[target] = level;
            }
            var idx = _ordre.IndexOf(old);
            if (idx >= 0)
            {
                _ordre.RemoveAt(idx);
                if (target.Length > 0 && !_ordre.Contains(target))
                    _ordre.Insert(idx, target);
            }
        }
    }

    /// <summary>Sélection vide (tout exclu) — base des tests et de toute réinitialisation.</summary>
    public static DepotSelection Empty() => new(new(StringComparer.Ordinal), new List<string>());

    /// <summary>
    /// Config initiale V1.1 (noms vérifiés GitHub 27/12/2026) : clés = noms tant que le
    /// catalogue n'a pas été résolu (Normalize migre vers les node ID ensuite).
    /// </summary>
    public static DepotSelection InitialConfig()
    {
        var sel = new DepotSelection(new(StringComparer.Ordinal), new List<string>());
        foreach (var name in InitialPrioritaires) sel.SetLevel(name, DepotLevel.Prioritaire);
        foreach (var name in InitialSurveilles) sel.SetLevel(name, DepotLevel.Surveille);
        return sel;
    }

    /// <summary>Ordre initial des prioritaires (spec SEB V1.1).</summary>
    public static IReadOnlyList<string> InitialPrioritaires { get; } = new[]
    {
        "Stb2506/ParcDesPrinces",
        "Stb2506/Seconds_Out",
        "Stb2506/FinalCommander",
        "Stb2506/bosgame-ops",
        "Stb2506/WikSEB",
    };

    /// <summary>Dépôts surveillés silencieux initiaux (spec SEB V1.1).</summary>
    public static IReadOnlyList<string> InitialSurveilles { get; } = new[]
    {
        "Stb2506/VRAMeter",
        "Stb2506/DuMeterSEB",
        "Stb2506/PRGuard",
        "Stb2506/OneNoteMdExporter",
        "Stb2506/agent-instructions",
        "Stb2506/streamdeck-agent-cockpit",
        "Stb2506/la-garde",
    };

    public DepotPrefs ToPrefs() => new()
    {
        Version = 1,
        Prioritaires = _levels.Where(kv => kv.Value == DepotLevel.Prioritaire).Select(kv => kv.Key).ToList(),
        Surveilles = _levels.Where(kv => kv.Value == DepotLevel.Surveille).Select(kv => kv.Key).ToList(),
        Ordre = _ordre.ToList(),
    };

    public static DepotSelection FromPrefs(DepotPrefs prefs)
    {
        var sel = new DepotSelection(new(StringComparer.Ordinal), new List<string>());
        foreach (var key in prefs.Prioritaires) sel.SetLevel(key, DepotLevel.Prioritaire);
        foreach (var key in prefs.Surveilles) sel.SetLevel(key, DepotLevel.Surveille);
        // Ordre personnalisé : on réapplique l'ordre sauvegardé sur les prioritaires présents.
        sel._ordre.Clear();
        foreach (var key in prefs.Ordre)
            if (sel.LevelOf(key) == DepotLevel.Prioritaire && !sel._ordre.Contains(key))
                sel._ordre.Add(key);
        foreach (var key in sel._levels.Keys.Where(k => sel.LevelOf(k) == DepotLevel.Prioritaire).ToList())
            if (!sel._ordre.Contains(key)) sel._ordre.Add(key);
        return sel;
    }
}

/// <summary>Section « depots » du settings.json (versionnée ; clés = node ID ou nom exact).</summary>
public sealed class DepotPrefs
{
    public int Version { get; set; } = 1;
    public List<string> Prioritaires { get; set; } = new();
    public List<string> Surveilles { get; set; } = new();
    public List<string> Ordre { get; set; } = new();
}

/// <summary>
/// Logique des cases à cocher des paramètres (pure, testable) :
/// Suivre+Toujours = (OFF,OFF) Exclu · (ON,OFF) Silencieux · (ON,ON) Prioritaire ;
/// (OFF,ON) impossible : cocher « Toujours afficher » coche « Suivre »,
/// décocher « Suivre » décoche « Toujours afficher ».
/// </summary>
public static class DepotCheckboxRules
{
    public static (bool Suivre, bool Toujours) OnSuivreChanged(bool suivre, bool toujours, bool newVal) =>
        newVal ? (true, toujours) : (false, false);

    public static (bool Suivre, bool Toujours) OnToujoursChanged(bool suivre, bool toujours, bool newVal) =>
        newVal ? (true, true) : (suivre, false);

    /// <summary>Niveau déduit des cases (état impossible normalisé en Surveille).</summary>
    public static DepotLevel LevelFrom(bool suivre, bool toujours) =>
        (suivre, toujours) switch
        {
            (false, false) => DepotLevel.Exclu,
            (true, false) => DepotLevel.Surveille,
            _ => DepotLevel.Prioritaire, // (true,true) ; (false,true) normalisé ici
        };
}

/// <summary>Alias d'affichage des dépôts (défaut = nom du repo).</summary>
public static class DepotAliases
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ParcDesPrinces"] = "TerraceCraft",
        ["Seconds_Out"] = "Seconds Out",
        ["bosgame-ops"] = "Bosgame Ops",
    };

    /// <summary>Nom lisible : alias connu sinon nom du repo (sans le owner).</summary>
    public static string DisplayName(string nameWithOwner)
    {
        var repo = nameWithOwner.Contains('/') ? nameWithOwner[(nameWithOwner.IndexOf('/') + 1)..] : nameWithOwner;
        return Map.GetValueOrDefault(repo, repo);
    }
}

/// <summary>
/// Signalétique (plafond global 3, règle Finish First) : 0-2 neutre, 3 = plafond atteint
/// (Warning), ≥ 4 = dépassement (Critical), données absentes = état inconnu explicite.
/// </summary>
public static class DepotStatus
{
    public enum Kind
    {
        Inconnu,
        Neutre,
        Plafond,
        Depassement,
    }

    /// <summary>Statut d'un comptage ; null = données indisponibles (jamais un faux 0).</summary>
    public static Kind For(int? count) => count switch
    {
        null => Kind.Inconnu,
        <= PrSource.Threshold - 1 => Kind.Neutre,
        PrSource.Threshold => Kind.Plafond,
        _ => Kind.Depassement,
    };

    /// <summary>Clé du token de couleur du socle pour un statut.</summary>
    public static string BrushKey(Kind kind) => kind switch
    {
        Kind.Inconnu => "Muted",
        Kind.Neutre => "TextSecondary",
        Kind.Plafond => "Warning",
        _ => "Critical",
    };
}
