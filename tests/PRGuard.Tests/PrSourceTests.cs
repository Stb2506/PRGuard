using Xunit;

namespace PRGuard.Tests;

/// <summary>Scénario 7 : pagination fiable (plus de troncature 100).</summary>
public class PrSourceTests
{
    [Fact]
    public void ParsePage_ExtraitPrsEtCurseur()
    {
        var json = TestData.PageJson(
            new[] { ("RepoA", 1), ("RepoB", 2), ("RepoA", 3) },
            hasNext: true, endCursor: "curseur1");

        var page = PrSource.ParsePage(json);

        Assert.Equal(3, page.Prs.Count);
        Assert.Equal("Stb2506/RepoA", page.Prs[0].Repo);
        Assert.Equal(1, page.Prs[0].Number);
        Assert.True(page.HasNextPage);
        Assert.Equal("curseur1", page.EndCursor);
    }

    [Fact]
    public void Pagination_MultiPages_150Pr_Complet()
    {
        // Page 1 : 100 PR (RepoA ×60, RepoB ×40), hasNext. Page 2 : 50 PR (RepoA ×10, RepoC ×40).
        var page1Prs = Enumerable.Range(1, 60).Select(i => ("RepoA", i))
            .Concat(Enumerable.Range(101, 40).Select(i => ("RepoB", i)));
        var page1 = PrSource.ParsePage(TestData.PageJson(page1Prs, hasNext: true, endCursor: "c1"));
        var page2Prs = Enumerable.Range(61, 10).Select(i => ("RepoA", i))
            .Concat(Enumerable.Range(201, 40).Select(i => ("RepoC", i)));
        var page2 = PrSource.ParsePage(TestData.PageJson(page2Prs, hasNext: false, endCursor: null));

        var all = page1.Prs.Concat(page2.Prs).ToList();
        var grouped = PrSource.Group(all);

        Assert.Equal(150, all.Count); // aucune troncature : 100 + 50
        var repoA = grouped.First(g => g.Repo == "Stb2506/RepoA");
        Assert.Equal(70, repoA.Count); // 60 + 10 sur deux pages
        Assert.Equal(40, grouped.First(g => g.Repo == "Stb2506/RepoB").Count);
        Assert.Equal(40, grouped.First(g => g.Repo == "Stb2506/RepoC").Count);
    }

    [Fact]
    public void Group_TriDecroissantPuisNom()
    {
        var grouped = PrSource.Group(new[]
        {
            new RepoPr("Stb2506/Zeta", 1),
            new RepoPr("Stb2506/Alpha", 5),
            new RepoPr("Stb2506/Beta", 5),
        });

        Assert.Equal(new[] { "Stb2506/Alpha", "Stb2506/Beta", "Stb2506/Zeta" },
            grouped.Select(g => g.Repo).ToArray());
    }

    [Fact]
    public void ParsePage_JsonMalforme_Leve()
    {
        // Scénario 8 (partie parse) : réponse partiellement malformée → exception propre,
        // jamais un faux 0.
        Assert.ThrowsAny<Exception>(() => PrSource.ParsePage("""{"data":{"search":{}}}"""));
        Assert.ThrowsAny<Exception>(() => PrSource.ParsePage("pas du json"));
    }

    [Fact]
    public void ParsePage_PageVide_Valide()
    {
        var page = PrSource.ParsePage(TestData.PageJson(Array.Empty<(string, int)>(), hasNext: false, endCursor: null));

        Assert.Empty(page.Prs);
        Assert.False(page.HasNextPage);
        Assert.Null(page.EndCursor);
    }
}

/// <summary>Catalogue : parse du JSON gh repo list (champs vérifiés : id, isArchived, …).</summary>
public class CatalogSourceTests
{
    [Fact]
    public void Parse_ExtraitTousLesChamps()
    {
        var json = """
        [{"id":"R_kgDOX","name":"MonRepo","nameWithOwner":"Stb2506/MonRepo","isPrivate":true,"isArchived":false,"isFork":false,"url":"https://github.com/Stb2506/MonRepo"}]
        """;

        var repo = Assert.Single(CatalogSource.Parse(json));

        Assert.Equal("MonRepo", repo.Name);
        Assert.Equal("Stb2506/MonRepo", repo.NameWithOwner);
        Assert.True(repo.IsPrivate);
        Assert.False(repo.IsArchived);
        Assert.False(repo.IsFork);
        Assert.Equal("R_kgDOX", repo.Id);
        Assert.Equal("R_kgDOX", repo.Key); // clé stable = node ID
    }

    [Fact]
    public void Parse_ExclutLesForks()
    {
        var json = """
        [{"id":"R1","name":"Fork","nameWithOwner":"Stb2506/Fork","isPrivate":false,"isArchived":false,"isFork":true,"url":"https://github.com/Stb2506/Fork"},
         {"id":"R2","name":"Normal","nameWithOwner":"Stb2506/Normal","isPrivate":false,"isArchived":false,"isFork":false,"url":"https://github.com/Stb2506/Normal"}]
        """;

        var repo = Assert.Single(CatalogSource.Parse(json));

        Assert.Equal("Normal", repo.Name);
    }

    [Fact]
    public void Key_SansId_RepliSurNomExact()
    {
        var repo = TestData.Repo("SansId", id: "");

        Assert.Equal("Stb2506/SansId", repo.Key);
    }
}
