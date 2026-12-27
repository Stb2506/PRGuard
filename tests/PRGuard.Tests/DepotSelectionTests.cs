using System.IO;
using Xunit;

namespace PRGuard.Tests;

/// <summary>
/// Scénarios 1, 6, 9 : config initiale, logique des cases, persistance absente/corrompue,
/// normalisation des clés (renommages).
/// </summary>
public class DepotSelectionTests
{
    [Fact]
    public void PremierLancement_ConfigInitiale_5PrioritairesOrdre_7Surveilles()
    {
        var sel = DepotSelection.InitialConfig();

        // N1 dans l'ordre exact de la spec SEB.
        Assert.Equal(DepotSelection.InitialPrioritaires, sel.PrioritaireOrder);
        foreach (var name in DepotSelection.InitialPrioritaires)
            Assert.Equal(DepotLevel.Prioritaire, sel.LevelOf(name));

        // N2 silencieux.
        foreach (var name in DepotSelection.InitialSurveilles)
            Assert.Equal(DepotLevel.Surveille, sel.LevelOf(name));

        // Tout le reste = Exclu par défaut.
        Assert.Equal(DepotLevel.Exclu, sel.LevelOf("Stb2506/Autre"));
        Assert.Equal(5, sel.CountOf(DepotLevel.Prioritaire));
        Assert.Equal(7, sel.CountOf(DepotLevel.Surveille));
    }

    [Fact]
    public void Relancement_AvecPrefsExistantes_NonEcrasees()
        // La config initiale ne s'applique qu'en l'absence de préférences :
        // des prefs persistées (ici volontairement différentes) sont relues telles quelles.
    {
        var prefs = new DepotPrefs
        {
            Version = 1,
            Prioritaires = new List<string> { "Stb2506/MonoPrioritaire" },
            Surveilles = new List<string> { "Stb2506/MonoSurveille" },
            Ordre = new List<string> { "Stb2506/MonoPrioritaire" },
        };

        var sel = DepotSelection.FromPrefs(prefs);

        Assert.Equal(DepotLevel.Prioritaire, sel.LevelOf("Stb2506/MonoPrioritaire"));
        Assert.Equal(DepotLevel.Surveille, sel.LevelOf("Stb2506/MonoSurveille"));
        Assert.Equal(DepotLevel.Exclu, sel.LevelOf("Stb2506/ParcDesPrinces")); // initiale NON réappliquée
        Assert.Equal(new[] { "Stb2506/MonoPrioritaire" }, sel.PrioritaireOrder);
    }

    [Fact]
    public void RoundTrip_ToPrefsFromPrefs_PreserveNiveauxEtOrdre()
    {
        var sel = DepotSelection.InitialConfig();
        sel.MovePrioritaire("Stb2506/ParcDesPrinces", 1); // ordre modifié

        var round = DepotSelection.FromPrefs(sel.ToPrefs());

        Assert.Equal(sel.PrioritaireOrder, round.PrioritaireOrder);
        Assert.Equal(5, round.CountOf(DepotLevel.Prioritaire));
        Assert.Equal(7, round.CountOf(DepotLevel.Surveille));
    }

    [Fact]
    public void Cases_OnToujoursCoche_CocheSuivreAuto()
    {
        var (suivre, toujours) = DepotCheckboxRules.OnToujoursChanged(suivre: false, toujours: false, newVal: true);

        Assert.True(suivre);   // OFF+ON impossible : Suivre coché automatiquement
        Assert.True(toujours);
        Assert.Equal(DepotLevel.Prioritaire, DepotCheckboxRules.LevelFrom(suivre, toujours));
    }

    [Fact]
    public void Cases_SuivreDecoche_ToujoursDecocheAuto()
    {
        // Départ Prioritaire (ON+ON) : décocher Suivre force (OFF,OFF) = Exclu.
        var (suivre, toujours) = DepotCheckboxRules.OnSuivreChanged(suivre: true, toujours: true, newVal: false);

        Assert.False(suivre);
        Assert.False(toujours);
        Assert.Equal(DepotLevel.Exclu, DepotCheckboxRules.LevelFrom(suivre, toujours));
    }

    [Fact]
    public void Cases_Combinaisons_Niveaux()
    {
        Assert.Equal(DepotLevel.Exclu, DepotCheckboxRules.LevelFrom(false, false));
        Assert.Equal(DepotLevel.Surveille, DepotCheckboxRules.LevelFrom(true, false));
        Assert.Equal(DepotLevel.Prioritaire, DepotCheckboxRules.LevelFrom(true, true));
        // État impossible normalisé (ne survit pas aux handlers grâce aux auto-coches).
        Assert.Equal(DepotLevel.Prioritaire, DepotCheckboxRules.LevelFrom(false, true));

        // Séquence complète : Exclu → Toujours coché → Prioritaire → Suivre décoché → Exclu.
        var (s1, t1) = DepotCheckboxRules.OnToujoursChanged(false, false, true);
        Assert.Equal(DepotLevel.Prioritaire, DepotCheckboxRules.LevelFrom(s1, t1));
        var (s2, t2) = DepotCheckboxRules.OnSuivreChanged(s1, t1, false);
        Assert.Equal(DepotLevel.Exclu, DepotCheckboxRules.LevelFrom(s2, t2));
    }

    [Fact]
    public void Normalize_ClesNom_MigrentVersIdCatalogue()
    {
        var sel = DepotSelection.InitialConfig(); // clés = noms (premier lancement sans catalogue)
        var registry = DepotRegistry.Build(new[]
        {
            TestData.Repo("ParcDesPrinces", id: "R1"),
            TestData.Repo("VRAMeter", id: "R2"),
        });

        sel.Normalize(registry);

        Assert.Equal(DepotLevel.Prioritaire, sel.LevelOf("R1"));
        Assert.Equal("R1", sel.PrioritaireOrder.First());
        Assert.Equal(DepotLevel.Surveille, sel.LevelOf("R2"));
        Assert.DoesNotContain("Stb2506/ParcDesPrinces", sel.PrioritaireOrder);
    }

    [Fact]
    public void Normalize_Orphelins_SupprimesSiCatalogueComplet()
    {
        var sel = DepotSelection.InitialConfig();
        sel.SetLevel("Stb2506/RepoSupprime", DepotLevel.Prioritaire);
        var registry = DepotRegistry.Build(new[] { TestData.Repo("Existant", id: "R1") });

        sel.Normalize(registry, complete: true);

        Assert.Equal(DepotLevel.Exclu, sel.LevelOf("Stb2506/RepoSupprime"));
        Assert.DoesNotContain("Stb2506/RepoSupprime", sel.PrioritaireOrder);
    }

    [Fact]
    public void Normalize_CatalogueIncomplet_ConserveLesClesInconnues()
    {
        // Catalogue partiel/indisponible : aucune sélection ne doit être perdue.
        var sel = DepotSelection.InitialConfig();
        sel.SetLevel("Stb2506/Inconnu", DepotLevel.Prioritaire);
        var registry = DepotRegistry.Build(new[] { TestData.Repo("Existant", id: "R1") });

        sel.Normalize(registry, complete: false);

        Assert.Equal(DepotLevel.Prioritaire, sel.LevelOf("Stb2506/Inconnu"));
        Assert.Contains("Stb2506/Inconnu", sel.PrioritaireOrder);
    }

    [Fact]
    public void MovePrioritaire_EchangesEtBornes()
    {
        var sel = DepotSelection.InitialConfig();

        sel.MovePrioritaire("Stb2506/ParcDesPrinces", 1);
        Assert.Equal("Stb2506/Seconds_Out", sel.PrioritaireOrder[0]);

        sel.MovePrioritaire("Stb2506/WikSEB", -99); // hors bornes : no-op
        sel.MovePrioritaire("Stb2506/VRAMeter", 1);  // non prioritaire : no-op

        Assert.Equal(5, sel.PrioritaireOrder.Count);
    }

    [Fact]
    public void Persistance_FichierAbsent_OuCorrompu_DefaultsSansPlantage()
    {
        // Scénario 9 : SettingsStore sur fichier absent ou corrompu → defaults, pas d'exception.
        // Miroir du POCO Settings de MainWindow (section depots optionnelle).
        var appName = "PRGuard.Tests-" + Guid.NewGuid().ToString("N");
        var store = new Seb.Wpf.Shared.Settings.SettingsStore(appName);
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), appName);

        try
        {
            // Fichier absent → objet default, section depots NULL = premier lancement → config initiale.
            var absent = store.Load<PocosSettings>();
            Assert.Null(absent.Depots);

            // Fichier corrompu → même repli (defaults), pas de plantage.
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{{{pas du json");
            var corrompu = store.Load<PocosSettings>();
            Assert.Null(corrompu.Depots);

            // JSON existant sans clé depots → Depots null (config initiale NON écrasée par la suite).
            File.WriteAllText(path, """{"left":10,"top":20}""");
            Assert.Null(store.Load<PocosSettings>().Depots);

            // Section depots présente mais vide → respectée (tout exclu), pas d'écrasement par l'initiale.
            File.WriteAllText(path, """{"depots":{"version":1}}""");
            var avecSection = store.Load<PocosSettings>();
            Assert.NotNull(avecSection.Depots);
            var sel = DepotSelection.FromPrefs(avecSection.Depots!);
            Assert.Equal(0, sel.CountOf(DepotLevel.Prioritaire));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* test : nettoyage best effort */ }
        }
    }
}

/// <summary>Miroir du POCO Settings de MainWindow (section depots optionnelle).</summary>
internal sealed class PocosSettings
{
    public PocosSettings() { }

    public double? Left { get; set; }
    public double? Top { get; set; }
    public DepotPrefs? Depots { get; set; }
}
