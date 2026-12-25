using System.Text.RegularExpressions;
using Umsatzschaetzung.Model;
using Umsatzschaetzung.Tagging;

namespace Umsatzschaetzung.Extract;

// The item table of one page, from the model's structure heads: cells from the cell starts,
// columns from the cells' x-overlap, one meaning per column, one item per line-item row. The
// model's column index only breaks ties; it is off by one on wide tables.
public sealed class Table
{
    sealed class Cell
    {
        public required List<TaggedWord> Words;
        public required Box Box;
        public required Role Role;
        public int Col;
        public Column? Column;
        public string Text => string.Join(" ", Words.Select(w => w.Word.Text));
    }

    sealed class Column
    {
        public int X0, X1;
        public Field? Meaning;
        public bool Decided;
        public readonly List<Cell> Cells = [];
        public int Width => X1 - X0;
        public IEnumerable<Cell> Head => Cells.Where(c => c.Role == Role.ColumnHeader);
        public IEnumerable<Cell> Body => Cells.Where(c => c.Role == Role.LineItem);
        public int Col => Cells.Count == 0 ? 0
            : Cells.GroupBy(c => c.Col).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        public string HeadText => string.Join(" ", Head.Select(c => c.Text));
        // Also where the heading stands on an earlier page.
        public bool Headed { get => field || HeadText != ""; init; }
    }

    readonly List<Column> columns = [];

    public List<Dictionary<Field, OcrWord>> Items { get; } = [];
    public bool HasColumns => columns.Count > 0;

    // A page without a column-header row continues the previous page's columns.
    public static Table Read(List<TaggedWord> page, Table? previous)
    {
        var rows = ByRow(page);
        var table = new Table();
        if (previous is not null && !rows.Any(r => r[0].Role == Role.ColumnHeader))
            foreach (var c in previous.columns)
                table.columns.Add(new Column { X0 = c.X0, X1 = c.X1, Meaning = c.Meaning, Decided = c.Decided, Headed = c.Headed });

        var cells = rows.Select(r => (Role: r[0].Role, Cells: Cells(r))).ToList();
        foreach (var (role, list) in cells)
            if (role is Role.ColumnHeader or Role.LineItem) table.Place(list, extend: true);
        table.MergeHeaders();
        foreach (var (role, list) in cells)
            if (role is Role.LineWrap or Role.Continuation) table.Place(list, extend: false);
        table.columns.Sort((a, b) => a.X0.CompareTo(b.X0));
        table.Decide();
        table.Build(cells);
        return table;
    }

    static List<List<TaggedWord>> ByRow(List<TaggedWord> page) =>
        [.. page.GroupBy(w => w.Row).OrderBy(g => g.Key).Select(g => g.OrderBy(w => w.Word.Box.X).ToList())];

    // A word this many line heights off the one before it stands in another column, whatever the
    // model says: with the quantity unread, the unit alone was taken for the end of the name.
    const int Apart = 4;

    static bool Far(Box a, Box b) => b.X - (a.X + a.W) > Apart * Math.Max(a.H, b.H);

    static List<Cell> Cells(List<TaggedWord> row)
    {
        var cells = new List<Cell>();
        foreach (var w in row)
        {
            if (cells.Count == 0 || w.CellStart || Far(cells[^1].Words[^1].Word.Box, w.Word.Box))
                cells.Add(new Cell { Words = [], Box = w.Word.Box, Role = row[0].Role });
            cells[^1].Words.Add(w);
            cells[^1].Box = Rows.Union(cells[^1].Box, w.Word.Box);
        }
        foreach (var c in cells)
            c.Col = c.Words.GroupBy(w => w.Col).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        return cells;
    }

    // Only header and line-item cells open columns; a wrap cell that fits nowhere hangs off
    // the item as name text.
    void Place(List<Cell> row, bool extend)
    {
        foreach (var cell in row)
        {
            var column = Best(cell);
            if (column is null)
            {
                if (!extend) continue;
                column = new Column { X0 = cell.Box.X, X1 = cell.Box.X + cell.Box.W };
                columns.Add(column);
            }
            else if (extend)
            {
                column.X0 = Math.Min(column.X0, cell.Box.X);
                column.X1 = Math.Max(column.X1, cell.Box.X + cell.Box.W);
            }
            column.Cells.Add(cell);
            cell.Column = column;
        }
    }

    // Most overlap; among near-equal overlaps the model's column index, then the narrower one.
    Column? Best(Cell cell)
    {
        var scored = columns.Select(c => (Column: c, Overlap: Overlap(c, cell))).Where(x => x.Overlap > 0).ToList();
        if (scored.Count == 0) return null;
        var most = scored.Max(x => x.Overlap);
        return scored.Where(x => x.Overlap >= 0.75 * most)
            .OrderByDescending(x => x.Column.Col == cell.Col)
            .ThenBy(x => x.Column.Width)
            .ThenByDescending(x => x.Overlap)
            .First().Column;
    }

    static int Overlap(Column c, Cell cell) =>
        Math.Min(c.X1, cell.Box.X + cell.Box.W) - Math.Max(c.X0, cell.Box.X);

    // A left-aligned header over right-aligned amounts overlaps none of them: a header-only
    // column joins the body-only neighbour with the same model index, else its only one.
    void MergeHeaders()
    {
        for (var again = true; again;)
        {
            again = false;
            columns.Sort((a, b) => a.X0.CompareTo(b.X0));
            for (var i = 0; i < columns.Count && !again; i++)
            {
                var h = columns[i];
                if (!h.Head.Any() || h.Body.Any()) continue;
                var near = new[] { i - 1, i + 1 }
                    .Where(j => j >= 0 && j < columns.Count && columns[j].Body.Any() && !columns[j].Head.Any())
                    .Select(j => columns[j]).ToList();
                var into = near.FirstOrDefault(c => c.Col == h.Col) ?? (near.Count == 1 ? near[0] : null);
                if (into is null) continue;
                into.X0 = Math.Min(into.X0, h.X0);
                into.X1 = Math.Max(into.X1, h.X1);
                foreach (var c in h.Cells) c.Column = into;
                into.Cells.AddRange(h.Cells);
                columns.RemoveAt(i);
                again = true;
            }
        }
    }

    static readonly Regex Punct = new(@"[\s.\-/:_]");

    static string Norm(string s) => Punct.Replace(s.ToLowerInvariant(), "");

    // "Einzelpreis" over "€", "USt." over "%": the mark says what the column counts in, not what it is.
    static readonly Regex Marks = new("(?:%|€|eur)+$");

    // Longest key first, so "Artikelnummer" is the article id and "Artikel" the name.
    static readonly (string Key, Field? Meaning)[] Headings = Keys(
        (Field.Quantity, "Menge Anz Anzahl Stk Stück Mge Liefermenge Qty"),
        (Field.ArticleId, "Art.-Nr ArtNr Artikelnummer Art.Nr Artikel-Nr Nr"),
        (Field.Name, "Bezeichnung Artikelbezeichnung Artikel Beschreibung Text Produkt Warenbezeichnung"),
        (Field.Unit, "Einheit ME Einh EH Gebinde"),
        (Field.UnitPrice, "Einzelpreis E-Preis EP Preis Stückpreis Einzel à"),
        (Field.LineNet, "Betrag Summe Gesamt Gesamtpreis Netto Wert Nettobetrag GP"),
        (Field.Vat, "MwSt USt Steuer Satz St. % Tax"),
        (null, "Pos Position # Zeile Datum Lieferdatum MHD"));

    static (string, Field?)[] Keys(params (Field? Meaning, string Words)[] groups) =>
        [.. groups.SelectMany(g => g.Words.Split(' ').Select(w => (Norm(w), g.Meaning)))
            .OrderByDescending(k => k.Item1.Length)];

    // Exact, then a key opening the text ("Menge/Stk"), then one character off ("Eirheit").
    // A short key such as ME or EP only matches exactly: as a prefix it claims "Merge".
    static (bool Hit, Field? Meaning) Heading(string text)
    {
        var key = Norm(text);
        if (key == "") return (false, null);
        if (Marks.Match(key) is { Success: true, Index: > 0 } mark)
        {
            var (hit, meaning) = Named(key[..mark.Index]);
            if (mark.Value.Contains('%')) return (hit, meaning);
            // The tax in money is neither the rate nor a price, and "Stk. €" is a price, not a count.
            return meaning switch
            {
                Field.Vat => (true, null),
                Field.Quantity or Field.Unit => (false, null),
                _ => (hit, meaning),
            };
        }
        return Named(key);
    }

    static (bool Hit, Field? Meaning) Named(string key)
    {
        foreach (var (k, meaning) in Headings)
            if (key == k) return (true, meaning);
        foreach (var (k, meaning) in Headings)
            if (k.Length >= 4 && key.StartsWith(k, StringComparison.Ordinal)) return (true, meaning);
        foreach (var (k, meaning) in Headings)
            if (k.Length >= 5 && OneEdit(key, k)) return (true, meaning);
        return (false, null);
    }

    static bool OneEdit(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        int i = 0, j = 0, edits = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j]) { i++; j++; continue; }
            if (++edits > 1) return false;
            if (a.Length > b.Length) i++;
            else if (a.Length < b.Length) j++;
            else { i++; j++; }
        }
        return edits + (a.Length - i) + (b.Length - j) <= 1;
    }

    // Two decimals, or the four some suppliers print unit prices with. Those only after a comma:
    // "104.2310" is an article number.
    static readonly Regex Amount = new(@"^[-€]?\s*\d{1,3}(?:[.\s]\d{3})*(?:[,.]\d{2}|,\d{4})\s*(?:€|EUR)?-?$");
    static readonly Regex Bare = new(@"^\d{1,2}(?:[,.]\d{1,4})?$");
    static readonly Regex Count = new(@"^\d{1,4}(?:[,.]\d{1,3})?(?:\s+\p{L}+\.?)?$");
    static readonly Regex Code = new(@"^(?=.*\d)[A-Za-z0-9][A-Za-z0-9.\-/]+$");
    static readonly Regex Integer = new(@"^\d{1,4}$");

    enum Shape { Empty, Rate, Position, Unit, Amount, Count, Code, Words, Other }

    static Shape ShapeOf(List<string> texts)
    {
        if (texts.Count == 0) return Shape.Empty;
        if (Mostly(texts, t => t.Contains('%'))) return Shape.Rate;
        if (Sequential(texts)) return Shape.Position;
        if (Alphabetic(texts) && Mostly(texts, t => Model.Units.Lookup(t) is not null)) return Shape.Unit;
        if (Mostly(texts, Amount.IsMatch)) return Shape.Amount;
        if (Mostly(texts, Count.IsMatch)) return Shape.Count;
        if (Mostly(texts, Code.IsMatch)) return Shape.Code;
        if (Alphabetic(texts)) return Shape.Words;
        return Shape.Other;
    }

    static bool Fits(Shape shape, Field meaning) => meaning switch
    {
        Field.Name => shape == Shape.Words,
        Field.ArticleId => shape == Shape.Code,
        Field.Unit => shape == Shape.Unit,
        Field.Vat => shape == Shape.Rate,
        _ => false,
    };

    void Decide()
    {
        foreach (var c in columns)
        {
            if (c.Decided) continue;
            var (hit, meaning) = Heading(c.HeadText);
            if (!hit) continue;
            c.Meaning = meaning;
            c.Decided = true;
        }

        Unheader();

        var amounts = new List<Column>();
        var counts = new List<Column>();
        var codes = new List<Column>();
        var names = new List<Column>();
        var positions = new List<Column>();
        foreach (var c in columns.Where(c => !c.Decided))
            switch (ShapeOf(Texts(c)))
            {
                case Shape.Rate: Fix(c, Field.Vat); break;
                case Shape.Position: positions.Add(c); break;
                case Shape.Unit: Fix(c, Field.Unit); break;
                case Shape.Amount: amounts.Add(c); break;
                case Shape.Count: counts.Add(c); break;
                case Shape.Code: codes.Add(c); break;
                case Shape.Words: names.Add(c); break;
            }
        if (!columns.Any(c => c.Meaning == Field.Name) && names.Count > 0)
            Fix(names.MaxBy(c => c.Width)!, Field.Name);
        var name = columns.FirstOrDefault(c => c.Meaning == Field.Name);
        if (!columns.Any(c => c.Meaning == Field.ArticleId) && name is not null)
            foreach (var c in codes.Where(c => c.X1 <= name.X0).Take(1)) Fix(c, Field.ArticleId);

        Arithmetic(counts, positions, amounts);
        foreach (var c in positions.Where(c => !c.Decided)) Fix(c, null);
    }

    // A header is a claim the body can contradict: "Artikel" over numeric codes is the
    // article id, and of two columns claiming one meaning only the one whose body fits keeps it.
    void Unheader()
    {
        foreach (var c in columns.Where(c => c.Meaning == Field.Name && ShapeOf(Texts(c)) == Shape.Code))
            c.Meaning = Field.ArticleId;
        foreach (var meaning in new[] { Field.Name, Field.ArticleId, Field.Unit, Field.Vat })
        {
            var claims = columns.Where(c => c.Meaning == meaning).ToList();
            if (claims.Count < 2) continue;
            var fit = claims.Where(c => Fits(ShapeOf(Texts(c)), meaning)).ToList();
            var keep = fit.Count > 0 ? (meaning == Field.Name ? fit.MaxBy(c => c.Width) : fit[0]) : claims[0];
            foreach (var c in claims.Where(c => c != keep)) c.Meaning = null;
        }
    }

    static List<string> Texts(Column c) => c.Body.Select(x => x.Text.Trim()).Where(t => t != "").ToList();

    static void Fix(Column c, Field? meaning)
    {
        c.Meaning = meaning;
        c.Decided = true;
    }

    static bool Mostly(List<string> texts, Func<string, bool> test) =>
        texts.Count(test) >= 0.8 * texts.Count;

    static bool Sequential(List<string> texts)
    {
        if (texts.Count < 2 || !texts.All(Integer.IsMatch)) return false;
        var v = texts.Select(int.Parse).ToList();
        return v.Zip(v.Skip(1)).All(p => p.Second == p.First + 1);
    }

    static bool Alphabetic(List<string> texts)
    {
        var all = string.Concat(texts);
        var letters = all.Count(char.IsLetter);
        return letters > 0 && letters >= 0.5 * all.Count(char.IsLetterOrDigit);
    }

    // quantity × unit price = line net decides among the unnamed numeric columns: the triple
    // that holds on most rows wins. A column counting 1, 2, 3 is the position unless it is
    // the quantity that adds up. With no row adding up, the amounts read as price then net.
    void Arithmetic(List<Column> counts, List<Column> positions, List<Column> amounts)
    {
        var q = Candidates(Field.Quantity, [.. counts, .. positions, .. amounts]);
        var p = Candidates(Field.UnitPrice, amounts);
        var n = Candidates(Field.LineNet, amounts);
        var best = (Hits: 0, Q: (Column?)null, P: (Column?)null, N: (Column?)null);
        foreach (var cq in q)
            foreach (var cp in p.Where(c => c != cq))
                foreach (var cn in n.Where(c => c != cq && c != cp))
                {
                    var hits = Hits(cq, cp, cn);
                    if (hits > best.Hits) best = (hits, cq, cp, cn);
                }
        if (best.Hits > 0)
        {
            Claim(Field.Quantity, best.Q!);
            Claim(Field.UnitPrice, best.P!);
            Claim(Field.LineNet, best.N!);
            Rates(counts, amounts);
            return;
        }
        Rates(counts, amounts);
        var free = amounts.Where(c => !c.Decided).ToList();
        if (!columns.Any(c => c.Meaning == Field.LineNet) && free.Count > 0) Fix(free[^1], Field.LineNet);
        free = amounts.Where(c => !c.Decided).ToList();
        if (!columns.Any(c => c.Meaning == Field.UnitPrice) && free.Count > 0) Fix(free[^1], Field.UnitPrice);
        if (!columns.Any(c => c.Meaning == Field.Quantity))
            foreach (var c in counts.Where(c => !c.Decided).Take(1)) Fix(c, Field.Quantity);
    }

    // A VAT column without its percent sign: "19,00" looks like an amount, "19,0" and "19" like a
    // quantity. What the price, the net and the quantity still need is left to them, and a column
    // under a heading of its own, "Rabatt" or "Bestellt", is what that says.
    void Rates(List<Column> counts, List<Column> amounts)
    {
        if (columns.Any(c => c.Meaning == Field.Vat)) return;
        int Missing(Field meaning) => columns.Any(c => c.Meaning == meaning) ? 0 : 1;
        var spare = amounts.Count(c => !c.Decided) - Missing(Field.UnitPrice) - Missing(Field.LineNet);
        if (spare < 0) return;
        var rates = counts.Where(c => !c.Decided).Skip(Missing(Field.Quantity)).Where(c => !c.Headed && AllRates(c, 700, 1900)).ToList();
        if (spare > 0) rates.AddRange(amounts.Where(c => !c.Decided && !c.Headed && AllRates(c, 500, 700, 1600, 1900)));
        if (rates is [var rate]) Fix(rate, Field.Vat);
    }

    // Nothing but zeros is a discount column rather than a rate.
    static bool AllRates(Column c, params long[] known)
    {
        var texts = Texts(c);
        if (!texts.All(Bare.IsMatch)) return false;
        var values = texts.Select(t => Parse.Number(t, Parse.ScaleBp)).ToList();
        return values.Any(v => v != 0) && values.All(v => v == 0 || known.Contains(v));
    }

    List<Column> Candidates(Field meaning, List<Column> open)
    {
        var named = columns.Where(c => c.Meaning == meaning).ToList();
        return named.Count == 1 ? named : [.. named, .. open.Where(c => !c.Decided)];
    }

    void Claim(Field meaning, Column winner)
    {
        foreach (var c in columns.Where(c => c.Meaning == meaning && c != winner)) Fix(c, null);
        Fix(winner, meaning);
    }

    int Hits(Column q, Column p, Column n)
    {
        var hits = 0;
        var rows = q.Body.Concat(p.Body).Concat(n.Body).Select(c => c.Words[0].Row).Distinct();
        foreach (var row in rows)
        {
            var quantity = Parse.Number(At(q, row), Parse.ScaleMilli);
            var price = Parse.Number(At(p, row), Parse.ScaleMicro);
            var net = Parse.Number(At(n, row), Parse.ScaleCents);
            if (quantity > 0 && price > 0 && net > 0 && InvoiceMath.LineNet(quantity, price, 1000) == net) hits++;
        }
        return hits;
    }

    static string At(Column c, int row) => c.Body.FirstOrDefault(x => x.Words[0].Row == row)?.Text ?? "";

    // Name text ends where a key opens: GTIN, article number or lot are not the name.
    static readonly Regex KeyWord = new(@"^(GTIN|EAN|[AÄ]rt(ikel)?[.\-]*(Nr|nummer|kennung)|Charge|Lot|MHD)\b", RegexOptions.IgnoreCase);
    static readonly char[] Bullets = ['•', '·', '-', '–', '*', '.', ','];

    static string NameText(Cell cell)
    {
        var words = new List<string>();
        foreach (var w in cell.Words)
        {
            if (KeyWord.IsMatch(w.Word.Text)) break;
            words.Add(w.Word.Text);
        }
        while (words.Count > 0 && words[^1].Trim(Bullets) == "") words.RemoveAt(words.Count - 1);
        while (words.Count > 0 && words[0].Trim(Bullets) == "") words.RemoveAt(0);
        return string.Join(" ", words);
    }

    // A smudge beside a number reads as an unsure word of letters ("90002 FIug"): it is no part of
    // the article number, which would stand for another article with it.
    const float Unsure = 0.7f;

    static bool Smudge(OcrWord w) => w.Confidence is > 0 and < Unsure && !w.Text.Any(char.IsAsciiDigit);

    static string ArticleText(Cell cell, List<Cell> row)
    {
        var numbered = row.Any(c => c.Column == cell.Column && c.Text.Any(char.IsAsciiDigit));
        return string.Join(" ", cell.Words.Select(w => w.Word).Where(w => !numbered || !Smudge(w)).Select(w => w.Text));
    }

    // One item per line-item row; a wrap row extends the name and fills a cell the item lacks.
    void Build(List<(Role Role, List<Cell> Cells)> rows)
    {
        Dictionary<Field, OcrWord>? current = null;
        var cut = new List<(Dictionary<Field, OcrWord> Item, OcrWord Letters)>();
        foreach (var (role, cells) in rows)
        {
            if (role is Role.LineWrap or Role.Continuation)
            {
                if (current is null) continue;
                foreach (var cell in cells)
                {
                    var meaning = cell.Column?.Meaning;
                    if (meaning is null && cell.Column is not null && cell.Column.Decided) continue;
                    var field = meaning ?? Field.Name;
                    // A wrap row carrying a key is a note ("Schema der Artikelkennung: 0160"), in
                    // whichever column it lands: its number is no price the row lost.
                    if (cell.Words.Any(w => KeyWord.IsMatch(w.Word.Text))) continue;
                    var text = field == Field.Name ? NameText(cell) : cell.Text;
                    if (text == "") continue;
                    if (field == Field.Name && current.TryGetValue(field, out var name))
                        current[field] = new OcrWord { Text = name.Text + " " + text, Box = Rows.Union(name.Box, cell.Box) };
                    else current.TryAdd(field, new OcrWord { Text = text, Box = cell.Box });
                }
                continue;
            }
            current = null;
            if (role != Role.LineItem) continue;
            current = [];
            foreach (var cell in cells)
            {
                if (cell.Column?.Meaning is not { } field) continue;
                var text = field switch { Field.Name => NameText(cell), Field.ArticleId => ArticleText(cell, cells), _ => cell.Text };
                if (text == "") continue;
                // The article id set in the name column without a cell of its own.
                if (field == Field.Name && !current.ContainsKey(Field.Name) && !current.ContainsKey(Field.ArticleId)
                    && cells.Count(c => c.Column == cell.Column) > 1 && Code.IsMatch(text.TrimEnd(Bullets).Trim()))
                    field = Field.ArticleId;
                current[field] = current.TryGetValue(field, out var had)
                    ? new OcrWord { Text = Join(field, had.Text, text), Box = Rows.Union(had.Box, cell.Box) }
                    : new OcrWord { Text = text, Box = cell.Box };
            }
            if (Units(current) is { } letters) cut.Add((current, letters));
            Items.Add(current);
        }
        Complete(cut);
    }

    // A unit cut short is the one unit the other rows print that it opens: "17F" among "Fl",
    // however the scan spelled it there ("F1").
    void Complete(List<(Dictionary<Field, OcrWord> Item, OcrWord Letters)> cut)
    {
        foreach (var (item, letters) in cut)
        {
            var units = Items.Select(i => i.GetValueOrDefault(Field.Unit)?.Text)
                .OfType<string>()
                .Where(u => u.StartsWith(letters.Text, StringComparison.OrdinalIgnoreCase) && Parse.UnitCode(u) != "")
                .GroupBy(Parse.UnitCode).ToList();
            if (units.Count == 1) item[Field.Unit] = new OcrWord { Text = units[0].First(), Box = letters.Box, Confidence = letters.Confidence };
        }
    }

    static readonly Regex Continues = new(@"^[.,;:]\d");

    static readonly char[] Separators = ['.', ',', ';', ':', ' '];

    static bool Counted(Field f) => f is Field.Quantity or Field.UnitPrice or Field.LineNet or Field.Vat;

    // One printed number the scan broke into two cells: "4,670" kg comes back as "4." and
    // ",670", "6,150" kg as "6" and ",150". The piece that opens with a separator brings the
    // printed one with it, so it glues straight on and whatever the piece before it kept of
    // the same mark goes: the comma is read once, and 4,670 kg never becomes 4670.
    // A piece that arrives without a separator says nothing about where the comma stood and
    // stays a word of its own.
    public static string Join(Field field, string had, string text)
    {
        if (!Counted(field) || !Continues.IsMatch(text)) return had + " " + text;
        var left = had.TrimEnd(Separators);
        return left.Length > 0 && char.IsAsciiDigit(left[^1]) ? left + text : had + " " + text;
    }

    // "15 Stk" or "6Fl" as one cell, in whichever of the two columns it landed. Each part gets
    // its share of the box, so the unit column is where the units are printed. One or two
    // letters that are no unit are one cut short ("17F" for "17 Fl"): they leave the quantity,
    // which keeps its own box for the gap beside it, and come back for the rows to complete.
    // A longer word stays with the quantity. A unit whose number was not read is still the unit.
    static readonly Regex TrailingUnit = new(@"^\s*[-\d.,]+\s*([\p{L}#]\S*)\s*$");

    static OcrWord? Units(Dictionary<Field, OcrWord> cells)
    {
        var (have, lack) = cells.ContainsKey(Field.Unit) ? (Field.Unit, Field.Quantity) : (Field.Quantity, Field.Unit);
        if (cells.ContainsKey(lack) || !cells.TryGetValue(have, out var both)) return null;
        if (have == Field.Quantity && !both.Text.Any(char.IsAsciiDigit) && Model.Units.Lookup(Parse.UnitCode(both.Text)) is not null)
        {
            cells.Remove(Field.Quantity);
            cells[Field.Unit] = both;
            return null;
        }
        var m = TrailingUnit.Match(both.Text);
        if (!m.Success) return null;
        var unit = m.Groups[1];
        var number = both.Text[..unit.Index].TrimEnd();
        var quantity = new OcrWord { Text = number.Trim(), Box = Slice(both, 0, number.Length), Confidence = both.Confidence };
        var letters = new OcrWord { Text = unit.Value, Box = Slice(both, unit.Index, both.Text.Length), Confidence = both.Confidence };
        if (Model.Units.Lookup(Parse.UnitCode(unit.Value)) is null)
        {
            if (have != Field.Quantity || unit.Length > 2) return null;
            cells[Field.Quantity] = quantity;
            return letters;
        }
        cells[Field.Unit] = letters;
        cells[Field.Quantity] = quantity;
        return null;
    }

    static Box Slice(OcrWord word, int from, int to)
    {
        var b = word.Box;
        var length = Math.Max(word.Text.Length, 1);
        var x0 = b.X + b.W * from / length;
        return b with { X = x0, W = b.X + b.W * to / length - x0 };
    }

    public string DescribeRows(List<TaggedWord> page)
    {
        var rows = ByRow(page).Where(r => r[0].Role is Role.ColumnHeader or Role.LineItem or Role.LineWrap or Role.Continuation);
        return string.Join("\n", rows.Select(r => $"  r{r[0].Row,-3} [{r[0].Role}] " + string.Join(" ", Cells(r).Select(c =>
            $"|{c.Text}:{(Best(c) is { } col ? columns.IndexOf(col) + ":" + (col.Meaning?.ToString() ?? "-") : "?")}"))));
    }

    public string Describe() => string.Join("\n", columns.Select(c =>
        $"  {c.X0,5}-{c.X1,-5} col={c.Col,-2} {c.Meaning?.ToString() ?? (c.Decided ? "-" : "?"),-13} head='{c.HeadText}' body={c.Body.Count()} e.g. {string.Join(" | ", c.Body.Take(2).Select(x => x.Text))}"));
}
