using Umsatzschaetzung.App.Ui;
using Umsatzschaetzung.Calc;
using Umsatzschaetzung.Model;

namespace Umsatzschaetzung.Tests.Ui;

public class PurchasesTests
{
    static Invoice Bill(string number, DateOnly? date, params InvoiceLine[] lines) =>
        new() { Id = "inv." + number, Number = number, Date = date, Lines = [.. lines] };

    static InvoiceLine Line(long no, string name, long kilos, long net) =>
        new() { No = no, Name = name, Quantity = kilos * 1000, UnitCode = "KGM", LineNet = net };

    static Report Run()
    {
        var rs = new RuleSet();
        rs.Put(new Category { Id = "cat", Name = "Gemüse", Sparte = Sparte.Speisen });
        rs.Put(new Product { Id = "prod.gurke", Unit = "GRM", Name = "Gurken", CategoryId = "cat" });
        rs.Put(new Product { Id = "prod.dill", Unit = "GRM", Name = "Dill", CategoryId = "cat" });
        rs.Put(new Product { Id = "prod.essig", Unit = "GRM", Name = "Essig", CategoryId = "cat" });
        rs.Put(new Product { Id = "prod.seife", Unit = "GRM", Name = "Seife", CategoryId = "cat" });
        rs.Put(new ArticleMapping { Id = "m1", Name = "Salatgurke", ProductId = "prod.gurke", Confirmed = true });
        rs.Put(new ArticleMapping { Id = "m2", Name = "Dill frisch", ProductId = "prod.dill", Confirmed = true });
        rs.Put(new ArticleMapping { Id = "m3", Name = "Kernseife", ProductId = "prod.seife", Confirmed = true });
        rs.Put(new Product
        {
            Id = "prod.salat", Name = "Gurkensalat", Unit = "H87",
            Recipe = [
                new() { PartId = "prod.gurke", Amount = 200, Unit = "GRM" }, new() { PartId = "prod.dill", Amount = 5, Unit = "GRM" },
                new() { PartId = "prod.essig", Amount = 5, Unit = "GRM" },
            ],
        });
        return Calculation.Run(new Case
        {
            PeriodFrom = new DateOnly(2024, 1, 1),
            PeriodTo = new DateOnly(2024, 12, 31),
            Invoices = [
                Bill("R-3", new DateOnly(2024, 9, 1), Line(1, "Salatgurke", 3, 300)),
                Bill("R-0", null, Line(1, "Salatgurke", 4, 400)),
                Bill("R-1", new DateOnly(2024, 2, 10), Line(2, "Salatgurke", 2, 200), Line(1, "Salatgurke", 1, 100), Line(3, "Dill frisch", 1, 900), Line(4, "Kernseife", 1, 500)),
            ],
            Inventory = [new() { ProductId = "prod.essig", Opening = 1_000, Unit = "KGM" }],
            Products = [new() { ProductId = "prod.salat", GrossPrice = 535, Vat = 700 }],
        }, rs);
    }

    static PurchaseModel Filled(Report r)
    {
        var m = new PurchaseModel();
        Refill(m, r);
        return m;
    }

    static void Refill(PurchaseModel m, Report r, string id = "case")
    {
        m.Fill(id, r);
        m.Show(m.Groups);
    }

    [Fact]
    public void AWareCarriesItsLinesOldestFirstAndItsTotals()
    {
        var m = Filled(Run());

        Assert.Equal(["Dill", "Gurken"], m.Groups.Select(g => g.Name));
        var g = m.Groups[1];
        Assert.Equal(("4 Positionen", "10 kg", "10,00 €"), (g.Count, g.Qty, g.Net));
        Assert.Equal(["1 kg", "2 kg", "3 kg", "4 kg"], g.Lines.Select(l => l.Qty));
        Assert.Equal(["10.02.2024", "10.02.2024", "01.09.2024", ""], g.Lines.Select(l => l.Date));
        Assert.Equal("inv.R-3", g.Lines[2].InvoiceId);
    }

    [Fact]
    public void EverythingStartsFoldedAndOnlyTheToggledWareShowsItsLines()
    {
        var m = Filled(Run());
        Assert.Equal(m.Groups, m.Items);

        m.Toggle(m.Groups[0]);
        Assert.Equal([m.Groups[0], m.Groups[0].Lines[0], m.Groups[1]], m.Items);
        m.Toggle(m.Groups[1]);
        Assert.Equal([m.Groups[0], m.Groups[0].Lines[0], m.Groups[1], .. m.Groups[1].Lines], m.Items);
        m.Toggle(m.Groups[0]);
        Assert.Equal([m.Groups[0], m.Groups[1], .. m.Groups[1].Lines], m.Items);
    }

    [Fact]
    public void AnUnfoldedWareStaysSoWhenCalculatedAnewButNotInAnotherCase()
    {
        var m = Filled(Run());
        m.Toggle(m.Groups[1]);

        Refill(m, Run());
        Assert.Equal([false, true], m.Groups.Select(g => g.Open));
        Assert.Equal(6, m.Items.Count);

        Refill(m, Run(), "other");
        Assert.Equal(m.Groups, m.Items);
    }

    [Fact]
    public void AllAreFoldedOnlyAmongTheWaresShown()
    {
        var m = Filled(Run());
        m.ToggleAll(true);
        Assert.Equal(7, m.Items.Count);

        m.Show([m.Groups[0]]);
        m.ToggleAll(false);
        m.Show(m.Groups);
        Assert.Equal([false, true], m.Groups.Select(g => g.Open));
    }
}
