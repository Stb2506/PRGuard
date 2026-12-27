using Xunit;

namespace PRGuard.Tests;

/// <summary>
/// Scénarios 2, 3, 4, 5, 10 + état inconnu (partie 8) : rendu du modèle de vue
/// depuis (catalogue, sélection, PR collectées). Données 100 % simulées.
/// </summary>
public class DepotViewBuilderTests
{
    private static readonly CatalogRepo[] Catalog =
    {
        TestData.Repo("Prioritaire0", id: "R0"),
        TestData.Repo("Prioritaire3", id: "R3"),
        TestData.Repo("Prioritaire4", id: "R4"),
        TestData.Repo("Surveille3", id: "S3"),
        TestData.Repo("Surveille4", id: "S4"),
        TestData.Repo("Exclu10", id: "E10"),
        TestData.Repo("ParcDesPrinces", id: "R1"),
        TestData.Repo("Seconds_Out", id: "R2"),
        TestData.Repo("Foo", id: "R9"),
    };

    private static DepotRegistry Registry => DepotRegistry.Build(Catalog);

    /// <summary>Sélection vide + entrées explicites (clés = node ID du catalogue factice).</summary>
    private static DepotSelection Selection(params (string Key, DepotLevel Level)[] entries)
    {
        var sel = DepotSelection.Empty();
        foreach (var (key, level) in entries) sel.SetLevel(key, level);
        return sel;
    }

    // ---- Scénario 2 : prioritaires ----

    [Fact]
    public void Prioritaire_0Pr_ToujoursVisible()
    {
        var sel = Selection(("R0", DepotLevel.Prioritaire));
        // Aucune PR collectée pour R0 : 0 PR = donnée connue (pas « inconnu »).
        var model = DepotViewBuilder.Build(Registry, sel, new List<RepoPrs>(), hasData: true);

        var row = Assert.Single(model.Prioritaires);
        Assert.Equal("Prioritaire0", row.Label);
        Assert.Equal(0, row.Count);
        Assert.Equal(DepotStatus.Kind.Neutre, row.Status);
        Assert.Equal("0/3", row.CountText);
    }

    [Theory]
    [InlineData(0, DepotStatus.Kind.Neutre, "TextSecondary", "0/3")]
    [InlineData(1, DepotStatus.Kind.Neutre, "TextSecondary", "1/3")]
    [InlineData(2, DepotStatus.Kind.Neutre, "TextSecondary", "2/3")]
    [InlineData(3, DepotStatus.Kind.Plafond, "Warning", "3/3")]
    [InlineData(4, DepotStatus.Kind.Depassement, "Critical", "4/3")]
    public void Statut_SeuilPlafondDepassement(int count, DepotStatus.Kind expected, string brush, string countText)
    {
        // Signalétique pure (plafond global 3, règle Finish First).
        Assert.Equal(expected, DepotStatus.For(count));
        Assert.Equal(brush, DepotStatus.BrushKey(expected));
        Assert.Equal(countText, new DepotRow(TestData.Repo("X", id: "RX"), count, Array.Empty<int>()).CountText);
    }

    [Fact]
    public void Prioritaire_CompteurColoreSelonStatut()
    {
        var sel = Selection(("R3", DepotLevel.Prioritaire), ("R4", DepotLevel.Prioritaire));
        var prs = new List<RepoPrs> { TestData.Prs("Prioritaire3", 3), TestData.Prs("Prioritaire4", 4) };

        var model = DepotViewBuilder.Build(Registry, sel, prs, hasData: true);

        var row3 = model.Prioritaires.First(r => r.Info.Name == "Prioritaire3");
        var row4 = model.Prioritaires.First(r => r.Info.Name == "Prioritaire4");
        Assert.Equal(DepotStatus.Kind.Plafond, row3.Status);
        Assert.Equal("Warning", DepotStatus.BrushKey(row3.Status));
        Assert.Equal("3/3", row3.CountText);
        Assert.Equal(DepotStatus.Kind.Depassement, row4.Status);
        Assert.Equal("Critical", DepotStatus.BrushKey(row4.Status));
        Assert.Equal("4/3", row4.CountText);
    }

    [Fact]
    public void Prioritaire_OrdrePersonnalise_Respecte()
    {
        var registry = DepotRegistry.Build(new[]
        {
            TestData.Repo("ParcDesPrinces", id: "R1"),
            TestData.Repo("Seconds_Out", id: "R2"),
            TestData.Repo("FinalCommander", id: "R3"),
            TestData.Repo("bosgame-ops", id: "R4"),
            TestData.Repo("WikSEB", id: "R5"),
        });
        var sel = DepotSelection.InitialConfig();
        sel.Normalize(registry); // clés nom → node ID
        sel.MovePrioritaire("R1", 1); // ParcDesPrinces échangé avec le suivant (sémantique boutons ↑/↓)

        var model = DepotViewBuilder.Build(registry, sel, new List<RepoPrs>(), hasData: true);

        Assert.Equal("Seconds_Out", model.Prioritaires[0].Info.Name);
        Assert.Equal("ParcDesPrinces", model.Prioritaires[1].Info.Name);
    }

    // ---- Scénario 3 : silencieux ----

    [Fact]
    public void Surveille_3Pr_Masque_4Pr_Visible__retourAuSilence()
    {
        var sel = Selection(("S3", DepotLevel.Surveille), ("S4", DepotLevel.Surveille));

        // 3 PR : masqué (pas de section « À traiter »).
        var masque = DepotViewBuilder.Build(Registry, sel,
            new List<RepoPrs> { TestData.Prs("Surveille3", 3) }, hasData: true);
        Assert.Empty(masque.ADelTRaiter);

        // 4 PR : visible « À traiter », tri décroissant.
        var visible = DepotViewBuilder.Build(Registry, sel,
            new List<RepoPrs> { TestData.Prs("Surveille3", 3), TestData.Prs("Surveille4", 5) }, hasData: true);
        var row = Assert.Single(visible.ADelTRaiter);
        Assert.Equal("Surveille4", row.Label);
        Assert.Equal(5, row.Count);

        // Résolu (retour à 3) : disparaît automatiquement.
        var resolu = DepotViewBuilder.Build(Registry, sel,
            new List<RepoPrs> { TestData.Prs("Surveille3", 3), TestData.Prs("Surveille4", 3) }, hasData: true);
        Assert.Empty(resolu.ADelTRaiter);
    }

    // ---- Scénario 4 : exclu ----

    [Fact]
    public void Exclu_10Pr_AucuneAlertePrincipale_VueGlobaleLeMontre()
    {
        var sel = Selection(("E10", DepotLevel.Exclu));
        var prs = new List<RepoPrs> { TestData.Prs("Exclu10", 10) };

        var model = DepotViewBuilder.Build(Registry, sel, prs, hasData: true);

        Assert.Equal(0, model.OverCount);      // aucune alerte principale
        Assert.Equal(0, model.SuiviCount);      // pas compté dans les suivis (N1+N2)
        Assert.DoesNotContain(model.Prioritaires, r => r.Info.Name == "Exclu10");
        Assert.Empty(model.ADelTRaiter);

        // La vue globale le montre (tri décroissant).
        var global = model.Global.First(r => r.Info.Name == "Exclu10");
        Assert.Equal(10, global.Count);
    }

    // ---- Scénario 5 : compteurs en-tête sans double comptage ----

    [Fact]
    public void Compteurs_EnTete_N1N2Uniquement_PasDeDoubleComptage()
    {
        var sel = Selection(
            ("R0", DepotLevel.Prioritaire), ("R3", DepotLevel.Prioritaire), ("R4", DepotLevel.Prioritaire),
            ("S3", DepotLevel.Surveille), ("S4", DepotLevel.Surveille));
        // R4 = 4 PR (dépassement N1), S4 = 5 PR (dépassement N2), E10 = 9 PR (exclu, ignoré).
        var prs = new List<RepoPrs>
        {
            TestData.Prs("Prioritaire4", 4),
            TestData.Prs("Surveille4", 5),
            TestData.Prs("Exclu10", 9),
        };

        var model = DepotViewBuilder.Build(Registry, sel, prs, hasData: true);

        Assert.Equal(2, model.OverCount);    // R4 + S4 — E10 exclu jamais compté
        Assert.Equal(3, model.PrioritaireCount);
        Assert.Equal(5, model.SuiviCount);   // N1+N2, chaque dépôt compté une seule fois
        Assert.Equal(18, model.TotalPrs);    // total toutes PR (4+5+9), information globale
    }

    // ---- Scénario 10 : alias + repli ----

    [Theory]
    [InlineData("Stb2506/ParcDesPrinces", "TerraceCraft")]
    [InlineData("Stb2506/Seconds_Out", "Seconds Out")]
    [InlineData("Stb2506/bosgame-ops", "Bosgame Ops")]
    [InlineData("Stb2506/Foo", "Foo")] // défaut = nom du repo
    public void Alias_Affichage(string nameWithOwner, string expected) =>
        Assert.Equal(expected, DepotAliases.DisplayName(nameWithOwner));

    [Fact]
    public void Ligne_Label_AliasSinonNomExact()
    {
        var sel = Selection(("R1", DepotLevel.Prioritaire), ("R9", DepotLevel.Prioritaire));
        var model = DepotViewBuilder.Build(Registry, sel, new List<RepoPrs>(), hasData: true);

        Assert.Contains(model.Prioritaires, r => r.Label == "TerraceCraft");
        Assert.Contains(model.Prioritaires, r => r.Label == "Foo");
    }

    // ---- Scénario 8 (partie modèle) : état inconnu, jamais un faux 0 ----

    [Fact]
    public void SansDonnees_EtatInconnu_Explicite()
    {
        var sel = Selection(("R0", DepotLevel.Prioritaire));

        var model = DepotViewBuilder.Build(Registry, sel, new List<RepoPrs>(), hasData: false);

        Assert.False(model.HasData);
        var row = Assert.Single(model.Prioritaires);
        Assert.Null(row.Count);                       // jamais un faux 0
        Assert.Equal(DepotStatus.Kind.Inconnu, row.Status);
        Assert.Equal("Muted", DepotStatus.BrushKey(row.Status));
        Assert.Equal("—/3", row.CountText);
        Assert.Empty(model.Global);                   // pas de vue globale sans donnée
    }

    [Fact]
    public void VueGlobale_TriDecroissant_TousDepotsAvecPr()
    {
        var sel = Selection(("E10", DepotLevel.Exclu));
        var prs = new List<RepoPrs>
        {
            TestData.Prs("Exclu10", 10),
            TestData.Prs("Foo", 2),
            TestData.Prs("Prioritaire0", 1),
        };

        var model = DepotViewBuilder.Build(Registry, sel, prs, hasData: true);

        Assert.Equal(new[] { "Exclu10", "Foo", "Prioritaire0" }, model.Global.Select(r => r.Info.Name).ToArray());
        Assert.Equal(3, model.GlobalRepoCount);
    }
}
