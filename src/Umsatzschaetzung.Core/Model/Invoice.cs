using System.Text.Json.Serialization;

namespace Umsatzschaetzung.Model;

public enum Source
{
    [JsonStringEnumMemberName("ubl")] Ubl,
    [JsonStringEnumMemberName("cii")] Cii,
    [JsonStringEnumMemberName("zugferd")] Zugferd,
    [JsonStringEnumMemberName("scan")] Scan,
}

public sealed class Invoice
{
    public string Id { get; set; } = "";
    public Source Source { get; set; }
    public string FileName { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string Number { get; set; } = "";
    public DateOnly? Date { get; set; }
    public string Currency { get; set; } = "";
    public long NetTotal { get; set; }
    public long GrossTotal { get; set; }
    // What the document prints; the totals above are the sum of the positions.
    public long? StatedNet { get; set; }
    public long? StatedGross { get; set; }
    public List<InvoiceLine> Lines { get; set; } = [];
    public Verification? Verification { get; set; }
}

public sealed class InvoiceLine
{
    public long No { get; set; }
    public string Name { get; set; } = "";
    public string? SellerArticleId { get; set; }
    public string? Gtin { get; set; }
    public long Quantity { get; set; }
    public string UnitCode { get; set; } = "";
    public long UnitPrice { get; set; }
    public long PriceBaseQty { get; set; }
    public long LineNet { get; set; }
    public long Vat { get; set; }
    public string? MappingId { get; set; }
    // Only where the document's prices include VAT, see InvoiceMath.Normalize; the amounts above
    // are net either way.
    public Printed? Printed { get; set; }

    public Printed AsPrinted() => Printed ?? new(UnitPrice, LineNet);

    public void ResetToPrinted()
    {
        (UnitPrice, LineNet) = AsPrinted();
        Printed = null;
    }
}

public sealed record Printed(long UnitPrice, long LineTotal);

// Die Rechnungszeilen, die in die Kalkulation eingegangen sind: ohne die Zeilen ohne
// Zuordnung, die, deren Produkt weder verkauft wird noch in einem verkauften steckt, und Pfand und Leergut.
public sealed record Included(string Number, string FileName, DateOnly? Date, List<InvoiceLine> Lines)
{
    public static List<Included> Of(Case c, Report r)
    {
        HashSet<(string, long)> excluded = [];
        foreach (var l in r.Unmapped) excluded.Add((l.InvoiceId, l.LineNo));
        foreach (var l in r.Unused.Concat(r.Deposits).Concat(r.NoRevenue)) excluded.Add((l.InvoiceId, l.LineNo));
        List<Included> output = [];
        foreach (var inv in c.Invoices.OrderBy(i => i.Date).ThenBy(i => i.Number, StringComparer.Ordinal))
        {
            var lines = inv.Lines.FindAll(l => !excluded.Contains((inv.Id, l.No)));
            if (lines.Count > 0) output.Add(new Included(inv.Number, inv.FileName, inv.Date, lines));
        }
        return output;
    }
}

public sealed class Verification
{
    public DateTimeOffset At { get; set; }
    public bool Auto { get; set; }
}

public enum Field
{
    [JsonStringEnumMemberName("quantity")] Quantity,
    [JsonStringEnumMemberName("unit")] Unit,
    [JsonStringEnumMemberName("name")] Name,
    [JsonStringEnumMemberName("articleId")] ArticleId,
    [JsonStringEnumMemberName("unitPrice")] UnitPrice,
    [JsonStringEnumMemberName("lineNet")] LineNet,
    [JsonStringEnumMemberName("vat")] Vat,
    [JsonStringEnumMemberName("invoiceNumber")] InvoiceNumber,
    [JsonStringEnumMemberName("invoiceDate")] InvoiceDate,
    [JsonStringEnumMemberName("supplier")] Supplier,
    [JsonStringEnumMemberName("netTotal")] NetTotal,
    [JsonStringEnumMemberName("grossTotal")] GrossTotal,

    // In the order of FIELDS in tools/train/schema.py.
    [JsonStringEnumMemberName("numberLabel")] NumberLabel,
    [JsonStringEnumMemberName("dateLabel")] DateLabel,
    [JsonStringEnumMemberName("netLabel")] NetLabel,
    [JsonStringEnumMemberName("grossLabel")] GrossLabel,
    [JsonStringEnumMemberName("vatLabel")] VatLabel,
    [JsonStringEnumMemberName("otherLabel")] OtherLabel,

    // A word inside the item table; its column decides the field, in Extract/Table.cs.
    [JsonStringEnumMemberName("cell")] Cell,
}

public sealed record Box(int X, int Y, int W, int H);

public sealed class OcrWord
{
    public string Text { get; set; } = "";
    public Box Box { get; set; } = new(0, 0, 0, 0);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float Confidence { get; set; }
}

public sealed class Flag
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long LineNo { get; set; }
    public Field? Field { get; set; }
}

public sealed class OcrLine
{
    public Dictionary<Field, OcrWord> Cells { get; set; } = [];
    public InvoiceLine Parsed { get; set; } = new();
    public List<Flag> Flags { get; set; } = [];
}

// How a page was brought upright before it was read, in order: scaled, straightened, turned
// and straightened again. A fresh render of the document replays it to sit under the boxes.
public sealed class Correction
{
    public double Scale { get; set; } = 1;
    public double Skew { get; set; }
    public int Turn { get; set; }
    public double Settle { get; set; }
}

// Pixels as the screen takes them: BGRA, premultiplied, rows back to back. Nothing is encoded
// between the renderer and the view.
public sealed record Raster(int Width, int Height, byte[] Pixels);

public sealed class OcrPage
{
    public Raster? Image { get; set; }

    // The page as it is kept beside the reading, made from the pixels that were read.
    public byte[]? Kept { get; set; }

    public int Width { get; set; }
    public int Height { get; set; }
    public Correction Correction { get; set; } = new();
    public List<OcrWord> Words { get; set; } = [];
    public Dictionary<Field, OcrWord> Header { get; set; } = [];
    public List<OcrLine> Lines { get; set; } = [];
    public List<Flag> Flags { get; set; } = [];
}

public static class InvoiceMath
{
    public static (long Net, long Gross) LineTotals(IEnumerable<InvoiceLine> lines)
    {
        long net = 0;
        var vatBase = new Dictionary<long, long>();
        foreach (var l in lines)
        {
            net += l.LineNet;
            vatBase[l.Vat] = vatBase.GetValueOrDefault(l.Vat) + l.LineNet;
        }
        long gross = net;
        foreach (var (rate, b) in vatBase)
            gross += RoundDiv(b * rate, Bp.Full);
        return (net, gross);
    }

    // A scan is stored and shown as the document prints it, and calculated with net amounts. Whether
    // the prices include VAT is not stored: it follows from the printed totals, where the net reading
    // meets neither and the gross one meets one to the cent. So this runs on loading and after edits.
    public static void Normalize(Invoice inv)
    {
        foreach (var l in inv.Lines) l.ResetToPrinted();
        if (inv.Source != Source.Scan) return;
        (inv.NetTotal, inv.GrossTotal) = LineTotals(inv.Lines);
        var sum = inv.NetTotal;
        var net = inv.Lines.GroupBy(l => l.Vat).Sum(g => WithoutVat(g.Sum(l => l.LineNet), g.Key));
        // As with the tax, some suppliers round each position instead and add those up.
        var each = inv.Lines.Sum(l => WithoutVat(l.LineNet, l.Vat));
        if (inv.StatedNet == sum || inv.StatedGross == inv.GrossTotal
            || (inv.StatedNet != net && inv.StatedNet != each && inv.StatedGross != sum)) return;
        var perLine = inv.StatedNet == each && each != net;
        (inv.NetTotal, inv.GrossTotal) = (perLine ? each : net, sum);
        // Otherwise each position takes what the net of its rate's running total grows by, so
        // together they are the net total to the cent.
        var sums = new Dictionary<long, long>();
        foreach (var l in inv.Lines)
        {
            l.Printed = l.AsPrinted();
            var before = sums.GetValueOrDefault(l.Vat);
            var after = sums[l.Vat] = before + l.LineNet;
            l.LineNet = perLine ? WithoutVat(l.LineNet, l.Vat) : WithoutVat(after, l.Vat) - WithoutVat(before, l.Vat);
            l.UnitPrice = WithoutVat(l.UnitPrice, l.Vat);
        }
    }

    // A rate of -100 % or below is a typing error and leaves nothing to divide by.
    public static long WithoutVat(long gross, long vat) =>
        vat <= -Bp.Full ? gross : RoundDiv(gross * Bp.Full, Bp.Full + vat);

    // Quantity in milli, unit price in micro per PriceBaseQty milli, net in cents.
    public static long LineNet(long quantity, long unitPrice, long priceBaseQty) =>
        RoundDiv(quantity * unitPrice, (priceBaseQty > 0 ? priceBaseQty : 1000) * 10000);

    public static long RoundDiv(long num, long den) =>
        den < 0 ? RoundDiv(-num, -den)
        : num < 0 ? -((-num + den / 2) / den) : (num + den / 2) / den;
}
