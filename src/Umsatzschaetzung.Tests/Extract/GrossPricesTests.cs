using Umsatzschaetzung.Casefile;
using Umsatzschaetzung.Extract;
using Umsatzschaetzung.Model;
using Xunit;
using Checks = Umsatzschaetzung.Extract.Check;

namespace Umsatzschaetzung.Tests.Extract;

public class GrossPricesTests
{
    static InvoiceLine Line(long no, long total, long vat = 1900, long quantity = 1000, long? price = null) => new()
    {
        No = no, Name = "Ware", UnitCode = "H87", Quantity = quantity, PriceBaseQty = 1000,
        UnitPrice = price ?? total * 10_000, LineNet = total, Vat = vat,
    };

    static Invoice Scan(long? net, long? gross, params InvoiceLine[] lines)
    {
        var inv = new Invoice
        {
            Id = "i", Source = Source.Scan, Number = "RE-1", SupplierName = "Metro", Date = new DateOnly(2025, 1, 1),
            StatedNet = net, StatedGross = gross, Lines = [.. lines],
        };
        InvoiceMath.Normalize(inv);
        return inv;
    }

    static bool Gross(Invoice inv) => inv.Lines.TrueForAll(l => l.Printed is not null);

    [Fact]
    public void ThePositionsAreNetAndKeepWhatIsPrinted()
    {
        var inv = Scan(null, 372, Line(1, 10), Line(2, 10), Line(3, 333, 700), Line(4, 10), Line(5, 9, 0));
        Assert.Equal((InvoiceMath.WithoutVat(30, 1900) + 311 + 9, 372L), (inv.NetTotal, inv.GrossTotal));
        Assert.Equal(inv.NetTotal, inv.Lines.Sum(l => l.LineNet));
        Assert.Equal([10L, 10, 333, 10, 9], inv.Lines.Select(l => l.Printed!.LineTotal));
        Assert.Equal((InvoiceMath.WithoutVat(3_330_000, 700), 3_330_000L), (inv.Lines[2].UnitPrice, inv.Lines[2].Printed!.UnitPrice));
    }

    [Fact]
    public void NormalizingAgainChangesNothing()
    {
        foreach (var (net, gross) in new (long?, long?)[] { (1_830, 2_100), (null, 2_100), (1_830, null), (2_100, 2_415) })
        {
            var inv = Scan(net, gross, Line(1, 700, 700), Line(2, 1_400));
            var once = Json.Serialize(inv);
            InvoiceMath.Normalize(inv);
            Assert.Equal(once, Json.Serialize(inv));
        }
    }

    [Fact]
    public void CorrectingAMisreadPositionRevealsGrossPricesAndBack()
    {
        var inv = Scan(1_830, 2_100, Line(1, 900, 700), Line(2, 1_400));
        Assert.False(Gross(inv));
        inv.Lines[0].Printed = inv.Lines[0].AsPrinted() with { LineTotal = 700 };
        InvoiceMath.Normalize(inv);
        Assert.True(Gross(inv));
        Assert.Equal([654L, 1176L], inv.Lines.Select(l => l.LineNet));
        inv.Lines[0].Printed = inv.Lines[0].AsPrinted() with { LineTotal = 900 };
        InvoiceMath.Normalize(inv);
        Assert.False(Gross(inv));
        Assert.Equal([900L, 1400L], inv.Lines.Select(l => l.LineNet));
    }

    [Fact]
    public void AnElectronicInvoiceIsNetWhateverItsTotalsSay()
    {
        var inv = Scan(1_830, 2_100, Line(1, 700, 700), Line(2, 1_400));
        inv.Source = Source.Ubl;
        InvoiceMath.Normalize(inv);
        Assert.Equal([700L, 1400L], inv.Lines.Select(l => l.LineNet));
        Assert.All(inv.Lines, l => Assert.Null(l.Printed));
    }

    [Fact]
    public void AMisreadPriceIsReportedInPrintedAmounts()
    {
        var flags = Checks.Invoice(Scan(null, 1_190, Line(1, 1_190, price: 71_900_000)));
        Assert.Contains(flags, f => f is { Code: "line_total", Field: Field.UnitPrice }
            && f.Message.Contains(Format.Cents(7_190)) && f.Message.Contains(Format.Cents(1_190)));
    }

    // From 0.04 EUR: 0.03 gross at 19 % is 0.03 net as well, so it reads as net.
    [Fact]
    public void EveryPrintedGrossPassesTheCheck()
    {
        foreach (var vat in new[] { 700L, 1900L })
            for (var gross = 4L; gross < 2_000; gross++)
                Assert.Empty(Checks.Invoice(Scan(InvoiceMath.WithoutVat(gross, vat), gross, Line(1, gross, vat))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(309L)]
    public void ANetRoundedPerPositionIsRecognisedAndKept(long? gross)
    {
        var inv = Scan(261, gross, Line(1, 103), Line(2, 103), Line(3, 103));
        Assert.True(Gross(inv));
        Assert.Equal((261L, 309L), (inv.NetTotal, inv.GrossTotal));
        Assert.Equal([87L, 87, 87], inv.Lines.Select(l => l.LineNet));
        Assert.Empty(Checks.Invoice(inv));
    }

    [Fact]
    public void PricesTakenAsGrossFromTheGrossAloneArePointedOutWithoutBlocking()
    {
        var inv = Scan(null, 10_000, Line(1, 10_000));
        var flags = Checks.Invoice(inv);
        Assert.Equal([("gross_prices", Field.GrossTotal), ("gross_prices", Field.NetTotal)], flags.Select(f => (f.Code, f.Field!.Value)));
        Assert.DoesNotContain(flags, f => Checks.Blocks(inv, f));
        Assert.Empty(Checks.Invoice(Scan(InvoiceMath.WithoutVat(10_000, 1900), 10_000, Line(1, 10_000))));
        Assert.Empty(Checks.Invoice(Scan(null, 11_900, Line(1, 10_000))));
    }

    [Theory]
    [InlineData(-10_000)]
    [InlineData(-20_000)]
    public void AnImpossibleRateDoesNotStopTheReview(long vat) =>
        Assert.Equal(700, Scan(null, 700, Line(1, 700, vat)).Lines[0].LineNet);

    [Fact]
    public void AMisreadGrossIsReported()
    {
        var flags = Checks.Invoice(Scan(1_830, 2_700, Line(1, 700, 700), Line(2, 1_400)));
        Assert.All(flags, f => Assert.Equal("gross_check", f.Code));
        Assert.NotEmpty(flags);
    }
}
