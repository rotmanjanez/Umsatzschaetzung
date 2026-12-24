using Umsatzschaetzung.Calc;
using Umsatzschaetzung.Model;
using Umsatzschaetzung.Rules;
using Umsatzschaetzung.Rulestore;

namespace Umsatzschaetzung.Tests.Rulestore;

public class RuleStoreTests
{
    static RuleStore Open(TempDir tmp) => new(tmp.Path, TestData.Seed());

    // Nach Schlüssel geordnet, damit zwei gleiche Regelsätze gleich geschrieben werden.
    static string Dump(RuleSet rs) => Json.Serialize(new RuleSet
    {
        Version = rs.Version,
        Categories = Sorted(rs.Categories),
        Mappings = Sorted(rs.Mappings),
        Products = Sorted(rs.Products),
        YieldRules = Sorted(rs.YieldRules),
        Gewerbezweige = Sorted(rs.Gewerbezweige),
        Templates = Sorted(rs.Templates),
    });

    static Dictionary<string, T> Sorted<T>(Dictionary<string, T> d) =>
        d.OrderBy(e => e.Key, StringComparer.Ordinal).ToDictionary(e => e.Key, e => e.Value);

    static Meta Stamped(long rev = 0) => new()
    {
        ValidFrom = new DateOnly(2024, 1, 1),
        ValidTo = new DateOnly(2025, 1, 1),
        ChangedAt = new DateTimeOffset(2024, 3, 4, 5, 6, 7, TimeSpan.FromHours(1)),
        Rev = rev,
    };

    [Fact]
    public void AFreshStoreHoldsTheSeedAtVersionZero()
    {
        using var tmp = new TempDir();
        var seed = TestData.Seed();
        seed.Version = 0;

        Assert.Equal(Dump(seed), Dump(Open(tmp).Load()));
    }

    [Fact]
    public void SaveBumpsTheVersionAndStampsTheEntity()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        var korn = store.Load().Products["prod.korn.4cl"];
        korn.Meta.ValidTo = new DateOnly(2024, 6, 30);

        var saved = store.Save(korn);

        Assert.True(saved.Version > 0);
        Assert.Equal(saved.Version, korn.Meta.Rev);
        Assert.Equal(saved.Version, saved.Products["prod.korn.4cl"].Meta.Rev);
        Assert.Equal(Environment.UserName, saved.Products["prod.korn.4cl"].Meta.ChangedBy);
        Assert.Null(saved.Products["prod.korn.2cl"].Meta.ChangedBy);
        Assert.Equal(new DateOnly(2024, 6, 30), saved.Products["prod.korn.4cl"].Meta.ValidTo);
        Assert.Equal(Dump(saved), Dump(store.Load()));
    }

    [Fact]
    public void ASetIsReadAgainOnlyOnceAnotherProgramChangedTheStore()
    {
        using var tmp = new TempDir();
        var here = Open(tmp);
        var read = here.Load();
        Assert.Same(read, here.Load());
        var file = Path.Combine(tmp.Path, "rules.db");
        var length = new FileInfo(file).Length;
        var written = File.GetLastWriteTimeUtc(file);

        var there = Open(tmp);
        var korn = there.Load().Products["prod.korn.4cl"];
        korn.Meta.ValidTo = new DateOnly(2024, 6, 30);
        var saved = there.Save(korn);
        File.SetLastWriteTimeUtc(file, written);
        Assert.Equal(length, new FileInfo(file).Length);

        var now = here.Load();
        Assert.NotSame(read, now);
        Assert.Equal(Dump(saved), Dump(now));
    }

    [Fact]
    public void WhatThisStoreWritesIsKeptAsAFreshReadWouldHaveIt()
    {
        using var tmp = new TempDir();
        var seed = TestData.Seed();
        seed.Put(new ReportTemplate { Id = "tpl.a", Name = "A", Source = "alt", Default = true });
        var store = new RuleStore(tmp.Path, seed);
        var read = store.Load();

        var korn = Json.Copy(read.Products["prod.korn.4cl"]);
        korn.Meta.ValidTo = new DateOnly(2024, 6, 30);
        store.Save(korn);
        var ware = Json.Copy(read.Products.Values.First());
        ware.Aliases = [.. ware.Aliases, "noch ein Name"];
        store.Save(ware);
        var mapping = Json.Copy(read.Mappings.Values.First());
        mapping.Name = "anders";
        store.Save(mapping);
        store.Save(new ReportTemplate { Id = "tpl.b", Name = "B", Source = "neu", Default = true });
        var kept = store.Delete(Entity.Product, "prod.korn.2cl");

        Assert.NotSame(read, kept);
        Assert.Same(kept, store.Load());
        var untouched = read.Categories.Keys.First();
        Assert.Same(read.Categories[untouched], kept.Categories[untouched]);
        Assert.Equal(Dump(new RuleStore(tmp.Path, seed).Load()), Dump(kept));
        Assert.False(kept.Templates["tpl.a"].Default);
        Assert.True(read.Templates["tpl.a"].Default);
        Assert.True(read.Products.ContainsKey("prod.korn.2cl"));
    }

    [Fact]
    public void AWriteAfterAnotherProgramsWriteReadsEverythingAgain()
    {
        using var tmp = new TempDir();
        var here = Open(tmp);
        var read = here.Load();
        var there = Open(tmp);

        var theirs = Json.Copy(read.Products["prod.korn.4cl"]);
        theirs.Meta.ValidTo = new DateOnly(2024, 6, 30);
        there.Save(theirs);
        var ours = Json.Copy(read.Products["prod.korn.2cl"]);
        ours.Meta.ValidTo = new DateOnly(2024, 7, 31);
        var saved = here.Save(ours);

        Assert.Equal(new DateOnly(2024, 6, 30), saved.Products["prod.korn.4cl"].Meta.ValidTo);
        Assert.Equal(new DateOnly(2024, 7, 31), saved.Products["prod.korn.2cl"].Meta.ValidTo);
        var untouched = read.Categories.Keys.First();
        Assert.NotSame(read.Categories[untouched], saved.Categories[untouched]);
        Assert.Equal(Dump(Open(tmp).Load()), Dump(saved));
    }

    [Fact]
    public void SavesAccumulatePerEntity()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        var korn = store.Load().Products["prod.korn.4cl"];
        korn.Meta.ValidTo = new DateOnly(2024, 6, 30);
        var first = store.Save(korn).Version;
        var second = store.Save(new Category { Id = "cat.alkoholfrei", Name = "Alkoholfrei" }).Version;
        var merged = store.Save(new Product { Id = "prod.wasser", Unit = "H87", Name = "Mineralwasser", CategoryId = "cat.alkoholfrei" });

        Assert.True(first < second && second < merged.Version);
        Assert.Equal((first, second, merged.Version), (merged.Products["prod.korn.4cl"].Meta.Rev, merged.Categories["cat.alkoholfrei"].Meta.Rev, merged.Products["prod.wasser"].Meta.Rev));
        Assert.NotNull(merged.Products["prod.korn.4cl"].Meta.ValidTo);
        Assert.Equal(0, merged.Products["prod.korn.2cl"].Meta.Rev);
    }

    public static TheoryData<string> Kinds => ["category", "ware", "mapping", "product", "yield_rule", "gewerbe", "template"];

    static IRuleEntity Full(string kind) => kind switch
    {
        "category" => new Category { Id = "e", Name = "Café & Bar", Gewerbe = ["561", "56101.0"], Gebinde = ["XKG", "XBA"], Sparte = Sparte.Speisen, Meta = Stamped() },
        "ware" => new Product { Id = "e", Name = "Gouda", Unit = "H87", CategoryId = "cat.x", Aliases = ["Schnittkäse", "Käse jung"], Piece = new(250, Unit.G), Meta = Stamped() },
        "mapping" => new ArticleMapping
        {
            Id = "e", SupplierName = "Rheinland", SupplierArticleId = "31090", Gtin = "4001234567890", Name = "Pils Fass",
            Observed = "Pils Fass 50 l", UnitCode = "XKG", ProductId = "prod.bier.fass", Factor = 50000, Confirmed = true, Meta = Stamped(),
        },
        "product" => new Product
        {
            Id = "e", Name = "Radler", Unit = "H87", Meta = Stamped(),
            Recipe = [new() { PartId = "prod.b", Amount = 250, Unit = "MLT" }, new() { PartId = "prod.a", Amount = 250, Unit = "MLT" }, new() { PartId = "prod.x", Amount = 2, Unit = "H87" }],
        },
        "gewerbe" => new Gewerbezweig { Id = "e", Kennzahl = "56101.0", Name = "Gast-, Speise- und Schankwirtschaften", Meta = Stamped() },
        "template" => new ReportTemplate { Id = "e", Name = "Kurz & knapp", Source = "<h1>{{ case.label }}</h1>\n", Default = true, Meta = Stamped() },
        _ => new YieldRule
        {
            Id = "e", Name = "Schwund", CategoryId = "cat.x", ProductId = "prod.y", Deduction = 1_000, Default = true,
            Meta = Stamped(),
        },
    };

    static IRuleEntity Sparse(string kind) => kind switch
    {
        "category" => new Category { Id = "e", Name = "n" },
        "ware" => new Product { Id = "e", Name = "n", Unit = "H87" },
        "mapping" => new ArticleMapping { Id = "e", ProductId = "i", Confirmed = true },
        "product" => new Product { Id = "e", Name = "n", Unit = "H87" },
        "gewerbe" => new Gewerbezweig { Id = "e", Kennzahl = "k", Name = "n" },
        "template" => new ReportTemplate { Id = "e", Name = "n" },
        _ => new YieldRule { Id = "e", Name = "n" },
    };

    static string One(RuleSet rs, IRuleEntity e)
    {
        var only = new RuleSet();
        only.Put(rs.Find(Kind(e), e.Id)!);
        return Json.Serialize(only);
    }

    static Entity Kind(IRuleEntity e) => e switch
    {
        Category => Entity.Category,
        ArticleMapping => Entity.Mapping,
        Product => Entity.Product,
        Gewerbezweig => Entity.Gewerbezweig,
        ReportTemplate => Entity.Template,
        _ => Entity.YieldRule,
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void EveryFieldOfAnEntityRoundTrips(string kind)
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        var e = Full(kind);
        store.Save(e);
        var expected = new RuleSet();
        expected.Put(e);

        Assert.Equal(Json.Serialize(expected), One(new RuleStore(tmp.Path, TestData.Seed()).Load(), e));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void AnEntityWithOnlyItsRequiredFieldsRoundTrips(string kind)
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        var e = Sparse(kind);
        store.Save(e);
        var expected = new RuleSet();
        expected.Put(e);

        Assert.Equal(Json.Serialize(expected), One(store.Load(), e));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void SavingAgainReplacesTheEntityWholly(string kind)
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        store.Save(Full(kind));
        var e = Sparse(kind);
        store.Save(e);
        var expected = new RuleSet();
        expected.Put(e);

        Assert.Equal(Json.Serialize(expected), One(store.Load(), e));
    }

    [Theory]
    [InlineData(Sparte.Unbestimmt)]
    [InlineData(Sparte.Getränke)]
    [InlineData(Sparte.Speisen)]
    [InlineData(Sparte.Handelsware)]
    public void TheSparteOfACategoryRoundTrips(Sparte sparte)
    {
        using var tmp = new TempDir();
        var store = Open(tmp);

        Assert.Equal(sparte, store.Save(new Category { Id = "c", Name = "n", Sparte = sparte }).Categories["c"].Sparte);
    }

    [Fact]
    public void DeleteDropsTheEntityAndBumpsTheVersion()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        var before = store.Load();

        var pruned = store.Delete(Entity.Product, "prod.korn.2cl");

        Assert.True(pruned.Version > before.Version);
        Assert.False(pruned.Products.ContainsKey("prod.korn.2cl"));
        Assert.Equal(before.Products.Count - 1, pruned.Products.Count);
        Assert.Equal(Dump(pruned), Dump(store.Load()));
    }

    [Theory]
    [InlineData(Entity.Category, "cat.bier.flasche")]
    [InlineData(Entity.Product, "prod.korn")]
    [InlineData(Entity.Mapping, "map.korn07")]
    [InlineData(Entity.Product, "prod.pils.03")]
    [InlineData(Entity.YieldRule, "yr.bier.fass")]
    [InlineData(Entity.Gewerbezweig, "gw.56101.0")]
    public void EachKindCanBeDeletedAndStaysDeletedAcrossTheSeed(Entity kind, string id)
    {
        using var tmp = new TempDir();
        Assert.NotNull(TestData.Seed().Find(kind, id));
        Open(tmp).Delete(kind, id);

        Assert.Null(Open(tmp).Load().Find(kind, id));
    }

    [Fact]
    public void ADeletedEntitySavedAgainComesBack()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        var pils = store.Load().Products["prod.pils.03"];
        var deleted = store.Delete(Entity.Product, "prod.pils.03").Version;

        var back = store.Save(pils);

        Assert.True(back.Version > deleted);
        Assert.Equal(pils.Recipe.Count, back.Products["prod.pils.03"].Recipe.Count);
    }

    [Fact]
    public void TheSeedDoesNotOverwriteAnEditedEntity()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        var pils = store.Load().Products["prod.pils.03"];
        pils.Name = "Pils klein";
        var saved = store.Save(pils).Version;

        var reopened = Open(tmp).Load();

        Assert.Equal("Pils klein", reopened.Products["prod.pils.03"].Name);
        Assert.Equal(saved, reopened.Version);
    }

    [Fact]
    public void AnEntityNewInTheSeedArrivesOnTheNextStartWithoutABump()
    {
        using var tmp = new TempDir();
        var saved = Open(tmp).Save(new Category { Id = "cat.eigen", Name = "Eigen" }).Version;
        var seed = TestData.Seed();
        seed.Put(new Category { Id = "cat.neu", Name = "Neu" });

        var rs = new RuleStore(tmp.Path, seed).Load();

        Assert.True(rs.Categories.ContainsKey("cat.neu"));
        Assert.True(rs.Categories.ContainsKey("cat.eigen"));
        Assert.Equal(saved, rs.Version);
    }

    [Theory]
    [InlineData("Dose")]
    [InlineData("XCX")]
    [InlineData("Glas")]
    [InlineData("Tray")]
    public void BottledBeerInTheSeedAlsoComesInCansGlassAndTrays(string container) =>
        Assert.False(RuleStore.Seed().Categories["cat.bier.flasche"].Contradicts(new HashSet<string> { Units.Lookup(container)!.Code }));

    [Fact]
    public void ASeedPieceWeightFillsOnlyAProductWithoutOne()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        store.Save(new Product { Id = "prod.gurke", Unit = "H87", Name = "Gurken" });
        var saved = store.Save(new Product { Id = "prod.ei", Unit = "H87", Name = "Ei", Piece = new(55, Unit.G) }).Version;
        var seed = TestData.Seed();
        seed.Put(new Product { Id = "prod.gurke", Unit = "H87", Name = "Gurke", Piece = new(400, Unit.G) });
        seed.Put(new Product { Id = "prod.ei", Unit = "H87", Name = "Ei", Piece = new(60, Unit.G) });

        var rs = new RuleStore(tmp.Path, seed).Load();

        Assert.Equal((new Piece(400, Unit.G), "Gurken"), (rs.Products["prod.gurke"].Piece, rs.Products["prod.gurke"].Name));
        Assert.Equal(new Piece(55, Unit.G), rs.Products["prod.ei"].Piece);
        Assert.Equal(saved, rs.Version);
    }

    [Fact]
    public void SeedAliasesAndGebindeReachOnlyRowsNobodyEdited()
    {
        using var tmp = new TempDir();
        RuleSet Seed(string[] fass, string[] flasche, List<string> gebinde)
        {
            var seed = TestData.Seed();
            seed.Put(new Category { Id = "cat.fass", Name = "Bier vom Fass", Gebinde = gebinde });
            seed.Put(new Product { Id = "prod.fass", Unit = "H87", Name = "Fassbier", CategoryId = "cat.fass", Aliases = [.. fass] });
            seed.Put(new Product { Id = "prod.flasche", Unit = "H87", Name = "Flaschenbier", Aliases = [.. flasche] });
            return seed;
        }
        var store = new RuleStore(tmp.Path, Seed(["Fassbier"], ["Pils"], []));
        var saved = store.Save(new Product { Id = "prod.flasche", Unit = "H87", Name = "Flaschenbier", Aliases = ["Pils", "Hausmarke"] }).Version;

        var rs = new RuleStore(tmp.Path, Seed(["Fassbier", "Pils Fass"], ["Pils", "Helles"], ["XKG"])).Load();

        Assert.Equal(["Fassbier", "Pils Fass"], rs.Products["prod.fass"].Aliases);
        Assert.Equal(["Pils", "Hausmarke"], rs.Products["prod.flasche"].Aliases);
        Assert.Equal(["XKG"], rs.Categories["cat.fass"].Gebinde);
        Assert.Equal(saved, rs.Version);
    }

    [Fact]
    public void ReopeningRunsNoMigrationTwice()
    {
        using var tmp = new TempDir();
        var saved = Open(tmp).Save(new Category { Id = "c", Name = "n" }).Version;
        var file = tmp.Sub("rules.db");
        var schema = Sql.UserVersion(file);

        var rs = Open(tmp).Load();
        Open(tmp);

        Assert.True(schema > 0);
        Assert.Equal(schema, Sql.UserVersion(file));
        Assert.Equal(saved, rs.Version);
        Assert.Equal(Dump(rs), Dump(Open(tmp).Load()));
    }

    [Fact]
    public void AnUntouchedYieldRuleFollowsTheSeedAnEditedOneKeepsItsOwn()
    {
        using var tmp = new TempDir();
        Open(tmp);
        Sql.Exec(tmp.Sub("rules.db"), "UPDATE yield_rule SET name = 'Alt – 5 % Alt', deduction = 1 WHERE id = 'yr.bier.fass';"
            + "UPDATE yield_rule SET name = 'Eigen', deduction = 2, rev = 1 WHERE id = 'yr.spirituosen'");

        var rules = Open(tmp).Load().YieldRules;

        Assert.Equal((TestData.Seed().YieldRules["yr.bier.fass"].Name, 500L), (rules["yr.bier.fass"].Name, rules["yr.bier.fass"].Deduction));
        Assert.Equal(("Eigen", 2L), (rules["yr.spirituosen"].Name, rules["yr.spirituosen"].Deduction));
    }

    [Fact]
    public void AnUntouchedTemplateFollowsTheSeedAnEditedOneKeepsItsOwn()
    {
        using var tmp = new TempDir();
        var seed = TestData.Seed();
        seed.Put(new ReportTemplate { Id = "tpl.a", Name = "A", Source = "alt", Default = true });
        seed.Put(new ReportTemplate { Id = "tpl.b", Name = "B", Source = "alt" });
        new RuleStore(tmp.Path, seed);
        Sql.Exec(tmp.Sub("rules.db"), "UPDATE template SET source = 'eigen', rev = 1 WHERE id = 'tpl.b'");
        seed.Templates["tpl.a"].Source = seed.Templates["tpl.b"].Source = "neu";

        var templates = new RuleStore(tmp.Path, seed).Load().Templates;

        Assert.Equal(("neu", "eigen"), (templates["tpl.a"].Source, templates["tpl.b"].Source));
    }

    [Fact]
    public void ANewDefaultTemplateTakesTheDefaultFromTheOld()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        store.Save(new ReportTemplate { Id = "tpl.a", Name = "A", Default = true });

        var rs = store.Save(new ReportTemplate { Id = "tpl.b", Name = "B", Default = true });

        Assert.Equal(["tpl.b"], rs.Templates.Values.Where(t => t.Default).Select(t => t.Id));
        Assert.Equal("tpl.b", rs.Template(null)!.Id);
        Assert.Equal("tpl.a", rs.Template("tpl.a")!.Id);
        Assert.Equal("tpl.b", rs.Template("tpl.gelöscht")!.Id);
    }

    [Fact]
    public void TheShippedSeedCarriesTheReportAsItsDefaultTemplate()
    {
        var t = RuleStore.Seed().Template(null);

        Assert.NotNull(t);
        Assert.Equal(Umsatzschaetzung.Reports.Html.BuiltinId, t.Id);
        Assert.Equal(File.ReadAllText(Path.Combine(TestData.Repo, "src/Umsatzschaetzung.Core/Reports/bericht.html")), t.Source);
    }

    [Fact]
    public void AStoreFromANewerProgramIsUnavailable()
    {
        using var tmp = new TempDir();
        Open(tmp);
        Sql.Exec(tmp.Sub("rules.db"), "PRAGMA user_version = 999");

        var e = Assert.Throws<StoreUnavailableException>(() => Open(tmp));
        Assert.IsType<SchemaTooNewException>(e.InnerException);
        Assert.Equal("Die Datenbank stammt von einer neueren Version der Software. (Schema 999, diese Version kennt bis Schema 1)", e.Message);
        Assert.Equal(999, Sql.UserVersion(tmp.Sub("rules.db")));
    }

    [Fact]
    public void ADirectoryThatCannotBeCreatedMakesTheStoreUnavailable()
    {
        using var tmp = new TempDir();
        File.WriteAllText(tmp.Sub("datei"), "");

        Assert.Throws<StoreUnavailableException>(() => new RuleStore(tmp.Sub("datei"), TestData.Seed()));
    }

    [Fact]
    public void TheFirstStartTakesNoSnapshotAndTheSecondOne()
    {
        using var tmp = new TempDir();
        var snapshots = tmp.Sub("snapshots");
        Open(tmp);
        Assert.Empty(Directory.GetFiles(snapshots));

        Open(tmp);

        var snapshot = Assert.Single(Directory.GetFiles(snapshots));
        Assert.Matches(@"rules-\d{8}-\d{6}-\d{3}\.db$", snapshot);
        Assert.Equal(Sql.UserVersion(tmp.Sub("rules.db")), Sql.UserVersion(snapshot));
    }

    [Fact]
    public void OnlyTheTenNewestSnapshotsAreKept()
    {
        using var tmp = new TempDir();
        var snapshots = Directory.CreateDirectory(tmp.Sub("snapshots")).FullName;
        Open(tmp);
        for (var i = 0; i < 12; i++) File.WriteAllText(Path.Combine(snapshots, $"rules-20200101-0000{i:D2}-000.db"), "");

        Open(tmp);

        var kept = Directory.GetFiles(snapshots).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(10, kept.Count);
        Assert.Equal("rules-20200101-000003-000.db", kept[0]);
        Assert.DoesNotContain("rules-20200101-000002-000.db", kept);
        Assert.StartsWith($"rules-{DateTime.Now.Year}", kept[^1]);
    }

    [Fact]
    public void AHealthyStoreHasNoNotice()
    {
        using var tmp = new TempDir();
        Open(tmp);

        Assert.Null(Open(tmp).Notice);
    }

    [Fact]
    public void ACorruptStoreIsRestoredFromTheSnapshotAndKeptAside()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        store.Save(new Category { Id = "c1", Name = "eins" });
        var backedUp = store.Delete(Entity.Product, "prod.korn.2cl").Version;
        Open(tmp);
        Open(tmp).Save(new Category { Id = "c2", Name = "nach der Sicherung" });
        File.WriteAllText(tmp.Sub("rules.db"), "kaputt");

        var restored = new RuleStore(tmp.Path, TestData.Seed(), recheck: TimeSpan.Zero);
        var rs = restored.Load();

        Assert.NotNull(restored.Notice);
        Assert.Contains("wiederhergestellt", restored.Notice);
        Assert.Equal(backedUp, rs.Version);
        Assert.True(rs.Categories.ContainsKey("c1"));
        Assert.False(rs.Categories.ContainsKey("c2"));
        Assert.False(rs.Products.ContainsKey("prod.korn.2cl"));
        var aside = Assert.Single(Directory.GetFiles(tmp.Path, "rules.db.defekt-*"));
        Assert.Equal("kaputt", File.ReadAllText(aside));
    }

    [Fact]
    public void AStoreCopiedBackByHandNeverReissuesAVersion()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        store.Save(new Category { Id = "c1", Name = "eins" });
        var file = tmp.Sub("rules.db");
        File.Copy(file, tmp.Sub("kopie.db"));
        var latest = store.Save(new Category { Id = "c2", Name = "zwei" }).Version;
        File.Copy(tmp.Sub("kopie.db"), file, overwrite: true);
        Thread.Sleep(2);

        Assert.True(store.Save(new Category { Id = "c3", Name = "drei" }).Version > latest);
    }

    [Fact]
    public void ACorruptStoreWithoutSnapshotStartsAfreshFromTheSeed()
    {
        using var tmp = new TempDir();
        Open(tmp).Save(new Category { Id = "c1", Name = "eins" });
        File.WriteAllText(tmp.Sub("rules.db"), "kaputt, und nie gesichert");

        var fresh = new RuleStore(tmp.Path, TestData.Seed(), recheck: TimeSpan.Zero);
        var seed = TestData.Seed();
        seed.Version = 0;

        Assert.Contains("neu angelegt", fresh.Notice);
        Assert.Equal(Dump(seed), Dump(fresh.Load()));
        Assert.Single(Directory.GetFiles(tmp.Path, "rules.db.defekt-*"));
    }

    [Fact]
    public async Task AStoreThatReadsDamagedOnlyOnceIsNotRestored()
    {
        using var tmp = new TempDir();
        Open(tmp).Save(new Category { Id = "c1", Name = "eins" });
        Open(tmp);
        var file = tmp.Sub("rules.db");
        var good = File.ReadAllBytes(file);
        File.WriteAllText(file, "kurz nicht lesbar");

        var opening = Task.Run(() => new RuleStore(tmp.Path, TestData.Seed(), recheck: TimeSpan.FromSeconds(1)));
        await Task.Delay(200, TestContext.Current.CancellationToken);
        File.WriteAllBytes(file, good);
        var store = await opening;

        Assert.Null(store.Notice);
        Assert.Empty(Directory.GetFiles(tmp.Path, "rules.db.defekt-*"));
        Assert.True(store.Load().Categories.ContainsKey("c1"));
    }

    [Fact]
    public void AStartThatChangesNothingLeavesTheFileAlone()
    {
        using var tmp = new TempDir();
        Open(tmp).Save(new Category { Id = "c1", Name = "eins" });
        var file = tmp.Sub("rules.db");
        var written = File.GetLastWriteTimeUtc(file);
        Thread.Sleep(20);

        Open(tmp).Load();

        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
    }

    [Fact]
    public void AWriteLeavesNothingBesideTheFile()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);

        store.Save(new Category { Id = "c1", Name = "eins" });

        Assert.Equal(["rules.db", "rules.lock"], Directory.GetFiles(tmp.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AWriterWaitsWhileAnotherHoldsTheLock()
    {
        using var tmp = new TempDir();
        var store = new RuleStore(tmp.Path, TestData.Seed(), lockWait: TimeSpan.FromSeconds(10));
        var other = new FileStream(tmp.Sub("rules.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var saving = Task.Run(() => store.Save(new Category { Id = "c1", Name = "eins" }));
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(saving.IsCompleted);
        other.Dispose();

        Assert.True((await saving).Categories.ContainsKey("c1"));
    }

    [Fact]
    public void AWriterGivesUpOnALockHeldTooLongAndSaysWhy()
    {
        using var tmp = new TempDir();
        var store = new RuleStore(tmp.Path, TestData.Seed(), lockWait: TimeSpan.FromMilliseconds(200));
        var before = store.Load();
        using var other = new FileStream(tmp.Sub("rules.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var e = Assert.Throws<StoreUnavailableException>(() => store.Save(new Category { Id = "c1", Name = "eins" }));

        Assert.Contains("an einem anderen Arbeitsplatz geändert", e.Message);
        Assert.Equal(Dump(before), Dump(store.Load()));
        Assert.Throws<StoreUnavailableException>(() => new RuleStore(tmp.Path, TestData.Seed(), lockWait: TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public void AWriteThatCannotReplaceTheFileIsNotKept()
    {
        using var tmp = new TempDir();
        var store = Open(tmp);
        var before = store.Load();
        Directory.CreateDirectory(tmp.Sub("rules.db.neu"));

        Assert.Throws<StoreUnavailableException>(() => store.Save(new Category { Id = "c1", Name = "eins" }));

        Assert.Equal(Dump(before), Dump(store.Load()));
        Assert.Equal(Dump(before), Dump(Open(tmp).Load()));
    }

    [Fact]
    public void WritersOnManyStoresAtOnceLoseNoWrite()
    {
        using var tmp = new TempDir();
        Open(tmp);
        var stores = Enumerable.Range(0, 4).Select(_ => Open(tmp)).ToList();

        Parallel.ForEach(stores, new ParallelOptions { MaxDegreeOfParallelism = stores.Count }, (store, _, i) =>
        {
            for (var j = 0; j < 10; j++) store.Save(new Category { Id = $"c{i}.{j}", Name = "n" });
        });

        var rs = Open(tmp).Load();
        for (var i = 0; i < stores.Count; i++)
            for (var j = 0; j < 10; j++)
                Assert.True(rs.Categories.ContainsKey($"c{i}.{j}"), $"c{i}.{j}");
        Assert.All(stores, s => Assert.Equal(Dump(rs), Dump(s.Load())));
    }

    [Fact]
    public void TwoStoresOpeningOneNewDirectoryAtOnceBothSeeTheWholeSeed()
    {
        using var tmp = new TempDir();
        var seed = TestData.Seed();
        var start = new Barrier(2);
        var dumps = new string[2];
        var errors = new List<Exception>();
        var threads = Enumerable.Range(0, 2).Select(i => new Thread(() =>
        {
            try
            {
                start.SignalAndWait();
                dumps[i] = Dump(new RuleStore(tmp.Path, TestData.Seed()).Load());
            }
            catch (Exception e)
            {
                lock (errors) errors.Add(e);
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.Empty(errors);
        seed.Version = 0;
        Assert.Equal(Dump(seed), dumps[0]);
        Assert.Equal(Dump(seed), dumps[1]);
    }

    [Fact]
    public void TheShippedSeedNamesEveryEntityByItsKeyAndPassesTheRuleCheck()
    {
        var seed = RuleStore.Seed();
        IEnumerable<(string Key, IRuleEntity E)> all =
        [
            .. seed.Categories.Select(e => (e.Key, (IRuleEntity)e.Value)),
            .. seed.Mappings.Select(e => (e.Key, (IRuleEntity)e.Value)),
            .. seed.Products.Select(e => (e.Key, (IRuleEntity)e.Value)),
            .. seed.YieldRules.Select(e => (e.Key, (IRuleEntity)e.Value)),
            .. seed.Gewerbezweige.Select(e => (e.Key, (IRuleEntity)e.Value)),
            .. seed.Templates.Select(e => (e.Key, (IRuleEntity)e.Value)),
        ];

        Assert.NotEmpty(all);
        Assert.All(all, x => Assert.Equal(x.Key, x.E.Id));
        Assert.All(all, x => Assert.NotEqual(default, x.E.Meta.ChangedAt));
        RuleCheck.Validate(seed);
    }

    // Zutaten und Produkte sind ein Baum: jedes Produkt zählt in seiner eigenen Einheit.
    [Fact]
    public void TheShippedSeedIsOneTreeOfProductsEachCountedInItsOwnUnit()
    {
        var seed = RuleStore.Seed();

        Assert.All(seed.Products.Keys, id => Assert.StartsWith("prod.", id));
        Assert.All(seed.Products.Values, p => Assert.NotNull(Scale.Of(p)));
        Assert.All(seed.Products.Values.SelectMany(p => p.Recipe), l => Assert.Contains(l.PartId, seed.Products.Keys));
        Assert.All(seed.YieldRules.Values, y => Assert.True(y.ProductId is null || seed.Products.ContainsKey(y.ProductId), y.Id));
        Assert.All(seed.Mappings.Values, m => Assert.Contains(m.ProductId, seed.Products.Keys));
        Assert.Contains(seed.Products.Values, p => p.Recipe.Count == 0 && p.CategoryId is not null);
        Assert.Contains(seed.Products.Values, p => p.Recipe.Exists(l => seed.Products[l.PartId].Recipe.Count > 0));
    }

    [Fact]
    public void NoFileNamesAnIdFromBeforeTheTree()
    {
        var seed = RuleStore.Seed();
        var old = new System.Text.RegularExpressions.Regex(@"(?<![\w.])ing\.[a-z0-9]");
        string[] files =
        [
            "src/Umsatzschaetzung.Core/Rulestore/seed.json", "src/Umsatzschaetzung.Core/Calc/Normalize.cs",
            "tools/pieces/pieces.tsv", "tools/pieces/overrides.tsv", "fixtures/dataset/schedule.json",
            .. Directory.EnumerateFiles(Path.Combine(TestData.Repo, "fixtures/dataset"), "*.expected.json", SearchOption.AllDirectories),
        ];

        Assert.All(files, f => Assert.False(old.IsMatch(File.ReadAllText(Path.Combine(TestData.Repo, f))), f));
        Assert.Contains(Normalize.Deposit, seed.Products.Keys);
    }

    [Fact]
    public void EveryKennzahlOfTheShippedSammlungenIsSeeded()
    {
        using var tmp = new TempDir();
        var store = new RuleStore(tmp.Path, RuleStore.Seed());
        var listed = store.Sammlungen().SelectMany(i => store.Sammlung(i.Year)!.Klassen).SelectMany(k => k.Kennzahlen).ToHashSet();

        Assert.Equal(listed.Order(), store.Load().Gewerbezweige.Values.Select(g => g.Kennzahl).Order());
    }

    [Fact]
    public void TheShippedSeedFillsAFreshStore()
    {
        using var tmp = new TempDir();
        var rs = new RuleStore(tmp.Path, RuleStore.Seed()).Load();
        var seed = RuleStore.Seed();
        seed.Version = 0;

        Assert.Equal(Dump(seed), Dump(rs));
    }
}
