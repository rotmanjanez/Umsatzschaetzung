using Umsatzschaetzung.Model;

namespace Umsatzschaetzung.App.Ui;

// A row of the list, a heading or a line.
public interface IPurchaseItem
{
    string Spoken { get; }
}

public sealed record PurchaseLine(string InvoiceId, string Date, string Invoice, string Name, string Quantity, string Qty, string Net) : IPurchaseItem
{
    public string OpenTip => $"Rechnung {Invoice} öffnen";
    public string Spoken => string.Join(", ", new[] { Date, Invoice, Name, Quantity, Qty, Net }.Where(s => s != ""));
}

public sealed class PurchaseGroup(string productId, string name, string qty, string net, List<PurchaseLine> lines) : Observable, IPurchaseItem
{
    bool open;

    public string ProductId { get; } = productId;
    public string Name { get; } = name;
    public string Qty { get; } = qty;
    public string Net { get; } = net;
    public List<PurchaseLine> Lines { get; } = lines;
    public string Count => Lines.Count == 1 ? "1 Position" : Format.Group(Lines.Count) + " Positionen";
    public string Search { get; } = string.Join(" ", lines.SelectMany(l => new[] { l.Name, l.Invoice }).Prepend(name).Distinct());
    public bool Open { get => open; set { if (Set(ref open, value)) Raise(nameof(Spoken)); } }
    public string Spoken => $"{Name}, {Count}, {Qty}, {Net}, {(Open ? "aufgeklappt" : "zugeklappt")}";
}

// The purchases the recipes draw on, folded by product. The list is flat, a heading followed by the
// lines of an open group, so that only what is on screen is built however long a group is.
public sealed class PurchaseModel : Observable
{
    readonly HashSet<string> open = new(StringComparer.Ordinal);
    IEnumerable<PurchaseGroup> filtered = [];
    string caseId = "";

    public Rows<PurchaseGroup> Groups { get; } = [];
    public Rows<IPurchaseItem> Items { get; } = [];
    public bool Empty => Groups.Count == 0;

    // What was unfolded stays so when the case is calculated anew; another case starts folded.
    public void Fill(string id, Report r)
    {
        if (caseId != id) open.Clear();
        caseId = id;
        Groups.Replace(r.Supply.Where(s => s.Purchases.Count > 0)
            .OrderBy(s => s.Name, StringComparer.CurrentCulture)
            .Select(s => new PurchaseGroup(s.ProductId, s.Name, Format.Qty(s.Bought, s.Unit), Format.Cents(s.Cost), Lines(s))
            {
                Open = open.Contains(s.ProductId),
            }));
        Raise(nameof(Empty));
    }

    // Oldest first; a line whose invoice has no date comes last.
    static List<PurchaseLine> Lines(SupplyRow s) =>
        [.. s.Purchases.OrderBy(p => p.Date ?? DateOnly.MaxValue).ThenBy(p => p.Invoice, StringComparer.Ordinal).ThenBy(p => p.LineNo)
            .Select(p => new PurchaseLine(p.InvoiceId, Format.Date(p.Date), p.Invoice, p.Name,
                Format.Quantity(p.Quantity, p.UnitCode), Format.Qty(p.Qty, p.Unit), Format.Cents(p.Net)))];

    public void Show(IEnumerable<PurchaseGroup> groups)
    {
        filtered = [.. groups];
        Items.Replace(filtered.SelectMany(g => g.Open ? g.Lines.Prepend<IPurchaseItem>(g) : [g]));
    }

    // Only the group's own rows come and go, the rest of the list keeps its place.
    public void Toggle(PurchaseGroup g)
    {
        var at = Items.IndexOf(g);
        if (at < 0) return;
        Fold(g, !g.Open);
        for (var i = 0; i < g.Lines.Count; i++)
            if (g.Open) Items.Insert(at + 1 + i, g.Lines[i]);
            else Items.RemoveAt(at + 1);
    }

    public void ToggleAll(bool unfold)
    {
        foreach (var g in filtered) Fold(g, unfold);
        Show(filtered);
    }

    void Fold(PurchaseGroup g, bool unfold)
    {
        g.Open = unfold;
        if (unfold) open.Add(g.ProductId);
        else open.Remove(g.ProductId);
    }
}
