using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Umsatzschaetzung.Model;

namespace Umsatzschaetzung.Casefile;

public sealed class CaseInvalidException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class CaseNotFoundException(string message) : Exception(message);

public sealed class CaseExistsException(string message, List<string> labels) : Exception(message)
{
    public List<string> Labels { get; } = labels;
}

public sealed record Attachment(string InvoiceId, string FileName, byte[] Data, List<OcrPage>? Reading, List<byte[]>? Images = null);

// Ein Fall ist eine Datei: <Bezeichnung>.db trägt den Fall, jeden Beleg und das, was der Scan
// gelesen hat, damit ein gespeicherter Beleg zeigen kann, woher seine Werte stammen. Weil der
// Name der Datei aus der Bezeichnung folgt, gibt es jede Bezeichnung nur einmal; gefunden wird
// ein Fall über die ID in der Datei.
public sealed partial class CaseStore(string dir)
{
    readonly Dictionary<string, string> files = new(StringComparer.Ordinal);
    readonly Lock gate = new();

    // Wo das Modell einen Schlüssel garantiert -- Validate lässt keinen doppelten Steuersatz
    // und kein doppeltes Produkt durch -- steht er als Primärschlüssel. Wo es das nicht tut,
    // trägt ord die Reihenfolge der Liste, auf die sich die Auswahl der Ertragsregel verlässt.
    static readonly string[] Migrations = [
        """
        CREATE TABLE fall(
            id TEXT PRIMARY KEY, label TEXT NOT NULL,
            period_from TEXT NOT NULL, period_to TEXT NOT NULL,
            name TEXT NOT NULL, tax_number TEXT NOT NULL, pab_number TEXT NOT NULL, kennzahl TEXT NOT NULL,
            created_at TEXT NOT NULL, updated_at TEXT NOT NULL,
            -- Stand der Regeln, gegen den die offenen Positionen zuletzt geprüft wurden: der Zähler
            -- gilt nur in der Regel-Datenbank, die mapped_store nennt.
            mapped_store TEXT, mapped_at INTEGER NOT NULL DEFAULT 0,
            template_id TEXT,
            -- Die Programmversion, die den Fall zuletzt geschrieben hat.
            app_version TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE declared(vat INTEGER PRIMARY KEY, ord INTEGER NOT NULL, net INTEGER NOT NULL) WITHOUT ROWID;
        CREATE TABLE inventory(ord INTEGER PRIMARY KEY, product_id TEXT NOT NULL, opening INTEGER NOT NULL, closing INTEGER NOT NULL, unit TEXT NOT NULL);
        -- recipe_basis ist die Prüfsumme der Katalogrezeptur, von der case_recipe kopiert wurde.
        CREATE TABLE case_product(product_id TEXT PRIMARY KEY, ord INTEGER NOT NULL, gross_price INTEGER NOT NULL, vat INTEGER NOT NULL,
            recipe_basis INTEGER) WITHOUT ROWID;
        -- Ohne yield_rule_id wird nichts abgezogen.
        CREATE TABLE yield_choice(ord INTEGER PRIMARY KEY, product_id TEXT, category_id TEXT, yield_rule_id TEXT);
        CREATE TABLE pinned(ord INTEGER PRIMARY KEY, product_id TEXT NOT NULL, portions INTEGER NOT NULL, reason TEXT NOT NULL);
        CREATE TABLE invoice(
            id TEXT PRIMARY KEY, ord INTEGER NOT NULL,
            source TEXT NOT NULL, file_name TEXT NOT NULL, supplier_name TEXT NOT NULL, number TEXT NOT NULL,
            date TEXT, currency TEXT NOT NULL, net_total INTEGER NOT NULL, gross_total INTEGER NOT NULL,
            stated_net INTEGER, stated_gross INTEGER, verified_at TEXT, verified_auto INTEGER) WITHOUT ROWID;
        CREATE TABLE invoice_line(
            invoice_id TEXT NOT NULL, ord INTEGER NOT NULL, no INTEGER NOT NULL, name TEXT NOT NULL,
            seller_article_id TEXT, gtin TEXT, quantity INTEGER NOT NULL, unit_code TEXT NOT NULL,
            unit_price INTEGER NOT NULL, price_base_qty INTEGER NOT NULL, line_net INTEGER NOT NULL,
            vat INTEGER NOT NULL, mapping_id TEXT,
            PRIMARY KEY(invoice_id, ord)) WITHOUT ROWID;
        CREATE TABLE document(invoice_id TEXT PRIMARY KEY, name TEXT NOT NULL, data BLOB NOT NULL) WITHOUT ROWID;

        -- Was der Scan aus dem Beleg geholt hat.
        -- scale, skew, turn und settle sagen, wie die Seite vor dem Lesen aufgerichtet wurde:
        -- ein neu gerendertes Bild wird ebenso gedreht, damit es wieder unter den Kästen liegt.
        CREATE TABLE reading_page(invoice_id TEXT NOT NULL, ord INTEGER NOT NULL,
            width INTEGER NOT NULL, height INTEGER NOT NULL,
            scale REAL NOT NULL DEFAULT 1, skew REAL NOT NULL DEFAULT 0,
            turn INTEGER NOT NULL DEFAULT 0, settle REAL NOT NULL DEFAULT 0,
            PRIMARY KEY(invoice_id, ord)) WITHOUT ROWID;
        CREATE TABLE reading_word(invoice_id TEXT NOT NULL, page INTEGER NOT NULL, ord INTEGER NOT NULL,
            text TEXT NOT NULL, x INTEGER NOT NULL, y INTEGER NOT NULL, w INTEGER NOT NULL, h INTEGER NOT NULL,
            confidence REAL NOT NULL, PRIMARY KEY(invoice_id, page, ord)) WITHOUT ROWID;
        CREATE TABLE reading_header(invoice_id TEXT NOT NULL, page INTEGER NOT NULL, field TEXT NOT NULL,
            text TEXT NOT NULL, x INTEGER NOT NULL, y INTEGER NOT NULL, w INTEGER NOT NULL, h INTEGER NOT NULL,
            confidence REAL NOT NULL, PRIMARY KEY(invoice_id, page, field)) WITHOUT ROWID;
        CREATE TABLE reading_line(invoice_id TEXT NOT NULL, page INTEGER NOT NULL, ord INTEGER NOT NULL,
            no INTEGER NOT NULL, name TEXT NOT NULL, seller_article_id TEXT, gtin TEXT, quantity INTEGER NOT NULL,
            unit_code TEXT NOT NULL, unit_price INTEGER NOT NULL, price_base_qty INTEGER NOT NULL,
            line_net INTEGER NOT NULL, vat INTEGER NOT NULL,
            PRIMARY KEY(invoice_id, page, ord)) WITHOUT ROWID;
        CREATE TABLE reading_cell(invoice_id TEXT NOT NULL, page INTEGER NOT NULL, line INTEGER NOT NULL,
            field TEXT NOT NULL, text TEXT NOT NULL, x INTEGER NOT NULL, y INTEGER NOT NULL, w INTEGER NOT NULL,
            h INTEGER NOT NULL, confidence REAL NOT NULL,
            PRIMARY KEY(invoice_id, page, line, field)) WITHOUT ROWID;
        -- Ein Hinweis hängt an der Seite oder an einer ihrer Zeilen; woran, sagt die Tabelle.
        CREATE TABLE reading_page_flag(invoice_id TEXT NOT NULL, page INTEGER NOT NULL, ord INTEGER NOT NULL,
            code TEXT NOT NULL, message TEXT NOT NULL, line_no INTEGER NOT NULL, field TEXT,
            PRIMARY KEY(invoice_id, page, ord)) WITHOUT ROWID;
        CREATE TABLE reading_line_flag(invoice_id TEXT NOT NULL, page INTEGER NOT NULL, line INTEGER NOT NULL,
            ord INTEGER NOT NULL, code TEXT NOT NULL, message TEXT NOT NULL, line_no INTEGER NOT NULL, field TEXT,
            PRIMARY KEY(invoice_id, page, line, ord)) WITHOUT ROWID;
        -- Jede Seite, wie die Lesung sie sah, beim Einlesen klein als JPEG abgelegt: Anzeige und
        -- Ausschnitte kommen ohne den Beleg aus. Die Zeilen sind groß, darum mit Rowid.
        CREATE TABLE reading_image(invoice_id TEXT NOT NULL, page INTEGER NOT NULL, data BLOB NOT NULL,
            PRIMARY KEY(invoice_id, page));

        -- Rezeptur nur dieser Prüfung. Ein Produkt ohne Zeilen rechnet mit der des Katalogs.
        CREATE TABLE case_recipe(product_id TEXT NOT NULL, ord INTEGER NOT NULL, part_id TEXT NOT NULL,
            amount INTEGER NOT NULL, unit TEXT NOT NULL, PRIMARY KEY(product_id, ord)) WITHOUT ROWID;
        -- Ob eine Ware Umsatz bringt, entscheidet der Betrieb je Produkt.
        CREATE TABLE no_revenue(product_id TEXT PRIMARY KEY) WITHOUT ROWID;
        -- Was das Programm selbst zugeordnet hat. Was eine Person bestätigt, steht in den Regeln.
        CREATE TABLE case_mapping(id TEXT PRIMARY KEY, supplier_name TEXT, supplier_article_id TEXT, gtin TEXT,
            name TEXT, observed TEXT, unit_code TEXT, product_id TEXT NOT NULL, factor INTEGER) WITHOUT ROWID;
        """,
    ];

    static readonly string[] ReadingTables =
        ["reading_image", "reading_line_flag", "reading_page_flag", "reading_cell", "reading_line", "reading_header", "reading_word", "reading_page"];

    static readonly string[] CaseTables =
        ["fall", "declared", "inventory", "case_product", "case_recipe", "yield_choice", "pinned", "no_revenue", "case_mapping", "invoice", "invoice_line"];

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")]
    private static partial Regex IdPattern();

    public static bool ValidId(string id) => IdPattern().IsMatch(id) && !id.Contains("..");

    static readonly SearchValues<char> Reserved = SearchValues.Create("<>:\"/\\|?*");

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();

    // Was Windows, macOS und Linux gleichermaßen als Dateiname nehmen.
    public static string FileName(string label)
    {
        var b = new StringBuilder();
        foreach (var c in label.Normalize(NormalizationForm.FormC).Trim())
            b.Append(c < ' ' || Reserved.Contains(c) ? '_' : c);
        var name = b.ToString().TrimStart('.');
        if (name.Length > 120) name = name[..(char.IsHighSurrogate(name[119]) ? 119 : 120)];
        name = name.TrimEnd('.', ' ');
        if (name == "" || DeviceName().IsMatch(name)) name = "_" + name;
        return name + ".db";
    }

    string PathFor(string label) => Path.Combine(dir, FileName(label));

    string? Locate(string id)
    {
        if (!ValidId(id)) throw new CaseInvalidException($"ungültige Fall-ID \"{id}\"");
        lock (gate)
        {
            if (files.TryGetValue(id, out var known) && File.Exists(known)) return known;
            files.Clear();
            foreach (var path in Files().Order(StringComparer.Ordinal))
            {
                try
                {
                    using var db = Reader(path);
                    if (Scalar(db, "SELECT id FROM fall") is string found) files.TryAdd(found, path);
                }
                catch (Exception e) when (e is CaseInvalidException or SqliteException) { }
            }
            return files.GetValueOrDefault(id);
        }
    }

    string Found(string id) => Locate(id) ?? throw new CaseNotFoundException($"Fall \"{id}\": Fall nicht gefunden");

    IEnumerable<string> Files() =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.db").Where(f => !Path.GetFileName(f).StartsWith('.')) : [];

    // Auf macOS und Windows sind "Prüfung.db" und "prüfung.db" eine Datei, unter Linux nicht:
    // gleich gelten sie überall.
    string? Holder(string path) => Files().FirstOrDefault(f => Same(f, path));

    static bool Same(string? a, string? b) =>
        a is not null && b is not null
        && string.Equals(Path.GetFileName(a).Normalize(NormalizationForm.FormC), Path.GetFileName(b).Normalize(NormalizationForm.FormC),
            StringComparison.OrdinalIgnoreCase);

    static string LabelOf(string path)
    {
        try
        {
            using var db = Reader(path);
            return Scalar(db, "SELECT label FROM fall") as string ?? Path.GetFileName(path);
        }
        catch (Exception e) when (e is CaseInvalidException or SqliteException)
        {
            return Path.GetFileName(path);
        }
    }

    void Remove(string path)
    {
        File.Delete(path);
        File.Delete(path + "-journal");
        foreach (var id in files.Where(f => f.Value == path).Select(f => f.Key).ToList()) files.Remove(id);
    }

    static string InvoiceKey(string caseId, string invoiceId) =>
        ValidId(invoiceId) ? invoiceId : throw new CaseInvalidException($"ungültige ID \"{caseId}\"/\"{invoiceId}\"");

    // A file that is no case hides none of the others; it is named instead, and so is a copy
    // of a case that is already listed.
    public (List<Case> Cases, List<string> Unreadable) List() => Guarded<(List<Case>, List<string>)>(() =>
    {
        var cases = new List<Case>();
        var unreadable = new List<string>();
        foreach (var path in Files().Order(StringComparer.Ordinal))
        {
            try
            {
                using var db = Reader(path);
                var c = Read(db);
                if (cases.Exists(k => k.Id == c.Id))
                {
                    unreadable.Add(Path.GetFileName(path));
                    continue;
                }
                cases.Add(c);
                lock (gate) files[c.Id] = path;
            }
            catch (CaseInvalidException)
            {
                unreadable.Add(Path.GetFileName(path));
            }
        }
        unreadable.Sort(StringComparer.Ordinal);
        return (cases
            .OrderByDescending(s => s.UpdatedAt)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList(), unreadable);
    });

    public Case Load(string id) => Guarded(() =>
    {
        var path = Found(id);
        Case c;
        try
        {
            using var db = Reader(path);
            c = Read(db);
        }
        catch (CaseInvalidException e)
        {
            throw new CaseInvalidException($"Fall \"{id}\": {e.Message}", e);
        }
        if (c.Id != id) throw new CaseInvalidException($"Fall \"{id}\": Datei enthält Fall \"{c.Id}\"");
        return c;
    });

    public void Save(Case c, Attachment? add = null) => Guarded(() =>
    {
        Defaults(c);
        Validate(c);
        var key = add is null ? "" : InvoiceKey(c.Id, add.InvoiceId);
        var name = add is { Data.Length: > 0 } ? DocumentName(add.FileName) : "";
        var target = PathFor(c.Label);
        lock (gate)
        {
            var current = Locate(c.Id);
            if (Holder(target) is { } holder && !Same(holder, current))
                throw new CaseExistsException($"Prüfung „{c.Label}“ gibt es schon", [LabelOf(holder)]);
            Directory.CreateDirectory(dir);
            using (var db = Open(current ?? target, SqliteOpenMode.ReadWriteCreate))
            {
                using var tx = db.BeginTransaction(deferred: false);
                foreach (var t in CaseTables) Exec(db, tx, "DELETE FROM " + t);
                Write(db, tx, c);
                if (add is not null) PutAttachment(db, tx, key, name, add);
                tx.Commit();
            }
            if (current is not null && current != target) File.Move(current, target);
            files[c.Id] = target;
        }
        return 0;
    });

    // Ein neuer Beleg kommt ans Ende, ein ersetzter behält seinen Platz.
    public string? SaveInvoice(string caseId, Invoice inv, Dictionary<string, ArticleMapping> mappings, Attachment add, DateTimeOffset at) => Guarded(() =>
    {
        lock (gate)
        {
            using var db = Attached(caseId);
            inv.Lines ??= [];
            Validate(inv);
            var key = InvoiceKey(caseId, add.InvoiceId);
            var name = add is { Data.Length: > 0 } ? DocumentName(add.FileName) : "";
            using var tx = db.BeginTransaction(deferred: false);
            long ord;
            using (var cmd = Command(db, tx, "SELECT coalesce((SELECT ord FROM invoice WHERE id = @id), (SELECT max(ord) + 1 FROM invoice), 0)",
                ("@id", inv.Id)))
                ord = (long)cmd.ExecuteScalar()!;
            Exec(db, tx, "DELETE FROM invoice_line WHERE invoice_id = @id", ("@id", inv.Id));
            WriteInvoice(db, tx, inv, ord);
            foreach (var (id, m) in mappings) WriteMapping(db, tx, id, m);
            PutAttachment(db, tx, key, name, add);
            string? store;
            using (var cmd = Command(db, tx, "UPDATE fall SET updated_at = @updated, app_version = @app, "
                + "mapped_store = CASE WHEN @unmapped THEN NULL ELSE mapped_store END RETURNING mapped_store",
                ("@updated", Stamp(at)), ("@app", Schema.App), ("@unmapped", inv.Lines.Exists(l => string.IsNullOrEmpty(l.MappingId)))))
                store = cmd.ExecuteScalar() as string;
            tx.Commit();
            return store;
        }
    });

    static void PutAttachment(SqliteConnection db, SqliteTransaction tx, string key, string name, Attachment add)
    {
        if (add.Data.Length > 0) PutDocument(db, tx, key, name, add.Data);
        if (add.Reading is not { Count: > 0 } pages) return;
        DropReading(db, tx, key);
        WriteReading(db, tx, key, pages);
        for (var p = 0; p < (add.Images?.Count ?? 0); p++)
            Exec(db, tx, "INSERT INTO reading_image(invoice_id, page, data) VALUES(@id, @page, @data)",
                ("@id", key), ("@page", p), ("@data", add.Images![p]));
    }

    public void Delete(string id) => Guarded(() =>
    {
        lock (gate) Remove(Found(id));
        return 0;
    });

    // Der Fall wandert als eine Datei: die Kopie ist in sich abgeschlossen und trägt die Belege mit,
    // gelöschte nicht.
    public byte[] Export(string id) => Guarded(() =>
    {
        var path = Found(id);
        var temp = Temp();
        try
        {
            using (var db = Reader(path)) Exec(db, null, "VACUUM INTO @path", ("@path", temp));
            using (var copy = Connect(temp, SqliteOpenMode.ReadWrite))
                if (DropDeleted(copy) > 0) Exec(copy, null, "VACUUM");
            return File.ReadAllBytes(temp);
        }
        finally
        {
            File.Delete(temp);
        }
    });

    public Case Import(byte[] data, bool overwrite) => Guarded(() =>
    {
        if (data.Length == 0) throw new CaseInvalidException("Falldatei ist leer");
        Directory.CreateDirectory(dir);
        var temp = Temp();
        try
        {
            File.WriteAllBytes(temp, data);
            Check(temp);
            Case c;
            using (var db = Reader(temp)) c = Read(db);
            var target = PathFor(c.Label);
            lock (gate)
            {
                List<string> clashes = [.. new[] { Locate(c.Id), Holder(target) }.OfType<string>().Distinct()];
                if (!overwrite && clashes.Count > 0)
                    throw new CaseExistsException($"Prüfung „{c.Label}“ ist bereits vorhanden", [.. clashes.Select(LabelOf)]);
                // Wo sich der alte Name nur in Groß- und Kleinschreibung unterscheidet, wäre er
                // nach dem Verschieben auf macOS und Windows schon die neue Datei.
                foreach (var f in clashes.Where(f => f != target && Same(f, target))) Remove(f);
                File.Move(temp, target, true);
                foreach (var f in clashes.Where(f => !Same(f, target))) Remove(f);
                files[c.Id] = target;
            }
            return c;
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    });

    public void SaveFile(string caseId, string invoiceId, string name, byte[] data) => Guarded(() =>
    {
        var key = InvoiceKey(caseId, invoiceId);
        name = DocumentName(name);
        using var db = Attached(caseId);
        PutDocument(db, null, key, name, data);
        return 0;
    });

    static string DocumentName(string name)
    {
        name = Path.GetFileName(name);
        if (name == "" || name.StartsWith('.')) throw new CaseInvalidException($"ungültiger Dateiname \"{name}\"");
        return name;
    }

    // Ein Beleg trägt ein Dokument, das alte geht; die Lesung daneben bleibt.
    static void PutDocument(SqliteConnection db, SqliteTransaction? tx, string key, string name, byte[] data) =>
        Exec(db, tx, "INSERT INTO document(invoice_id, name, data) VALUES(@id, @name, @data) "
            + "ON CONFLICT(invoice_id) DO UPDATE SET name = excluded.name, data = excluded.data",
            ("@id", key), ("@name", name), ("@data", data));

    // Ein gelöschter Beleg bleibt mit seiner Lesung liegen, bis das Programm das nächste Mal
    // startet: so lange lässt sich das Löschen zurücknehmen. Eine unlesbare Datei hält den Start nicht auf.
    public void Purge() => Guarded(() =>
    {
        foreach (var path in Files())
        {
            try
            {
                using var db = Open(path, SqliteOpenMode.ReadWrite);
                DropDeleted(db);
            }
            catch (Exception e) when (e is CaseInvalidException or SqliteException) { }
        }
        return 0;
    });

    static int DropDeleted(SqliteConnection db)
    {
        using var tx = db.BeginTransaction(deferred: false);
        var dropped = 0;
        foreach (var t in (string[])["document", .. ReadingTables])
        {
            using var cmd = Command(db, tx, $"DELETE FROM {t} WHERE invoice_id NOT IN (SELECT id FROM invoice)");
            dropped += cmd.ExecuteNonQuery();
        }
        using (var cmd = Command(db, tx, "DELETE FROM case_mapping WHERE id NOT IN (SELECT mapping_id FROM invoice_line WHERE mapping_id IS NOT NULL)"))
            dropped += cmd.ExecuteNonQuery();
        tx.Commit();
        return dropped;
    }

    // Writes what a long operation changed on a case it loaded, onto the case as it is by then: an
    // invoice stored meanwhile stays, a name or line changed meanwhile keeps that change, and the
    // case counts as mapped only if every line still open is one the matcher was asked about.
    // now takes the stamps the file ends up with.
    public void Amend(Case was, Case now, DateTimeOffset at) => Guarded(() =>
    {
        lock (gate)
        {
            using var db = Attached(now.Id);
            using var tx = db.BeginTransaction(deferred: false);
            var before = was.Invoices.ToDictionary(i => i.Id, StringComparer.Ordinal);
            var changed = false;
            foreach (var inv in now.Invoices)
            {
                if (!before.TryGetValue(inv.Id, out var old)) continue;
                if (inv.SupplierName != old.SupplierName)
                    changed |= Exec(db, tx, "UPDATE invoice SET supplier_name = @now WHERE id = @id AND supplier_name = @was",
                        ("@id", inv.Id), ("@now", inv.SupplierName), ("@was", old.SupplierName)) > 0;
                for (var j = 0; j < inv.Lines.Count; j++)
                {
                    var l = inv.Lines[j];
                    if (l.MappingId == old.Lines[j].MappingId
                        || Exec(db, tx, $"UPDATE invoice_line SET mapping_id = @mapping WHERE invoice_id = @id AND ord = @ord "
                            + $"AND mapping_id IS @was AND ({LineColumns}) IS ({LineValues}) "
                            + "AND EXISTS (SELECT 1 FROM invoice WHERE id = @id AND supplier_name = @supplier AND date IS @date)",
                            LineArgs(l, ("@id", inv.Id), ("@ord", j), ("@was", old.Lines[j].MappingId),
                                ("@supplier", inv.SupplierName), ("@date", inv.Date is { } d ? Day(d) : null))) == 0) continue;
                    changed = true;
                    if (l.MappingId is { } id && !was.Mappings.ContainsKey(id) && now.Mappings.TryGetValue(id, out var m)) WriteMapping(db, tx, id, m);
                }
            }
            using (var cmd = Command(db, tx, "UPDATE fall SET "
                + "mapped_store = CASE WHEN @stamp THEN @store ELSE mapped_store END, "
                + "mapped_at = CASE WHEN @stamp THEN @mapped ELSE mapped_at END, "
                + "app_version = CASE WHEN @changed THEN @app ELSE app_version END, "
                + "updated_at = CASE WHEN @changed THEN @updated ELSE updated_at END "
                + "RETURNING mapped_store, mapped_at, updated_at",
                ("@stamp", now.MappedStore is null || OnlyAsked(db, tx, now)), ("@store", now.MappedStore), ("@mapped", now.MappedAt),
                ("@changed", changed), ("@app", Schema.App), ("@updated", Stamp(at))))
            using (var r = cmd.ExecuteReader())
            {
                r.Read();
                (now.MappedStore, now.MappedAt, now.UpdatedAt) = (Str(r, 0), r.GetInt64(1), When(r, 2));
            }
            tx.Commit();
        }
        return 0;
    });

    static bool OnlyAsked(SqliteConnection db, SqliteTransaction tx, Case now)
    {
        var asked = now.Invoices
            .SelectMany(i => i.Lines.Select((l, j) => (i, l, j)))
            .Where(x => string.IsNullOrEmpty(x.l.MappingId))
            .Select(x => (x.i.Id, (long)x.j, x.i.SupplierName, x.i.Date is { } d ? Day(d) : null, x.l.Name, x.l.SellerArticleId, x.l.Gtin, x.l.UnitCode))
            .ToHashSet();
        using var cmd = Command(db, tx, "SELECT l.invoice_id, l.ord, i.supplier_name, i.date, l.name, l.seller_article_id, l.gtin, l.unit_code "
            + "FROM invoice_line l JOIN invoice i ON i.id = l.invoice_id WHERE coalesce(l.mapping_id, '') = ''");
        using var r = cmd.ExecuteReader();
        while (r.Read())
            if (!asked.Contains((r.GetString(0), r.GetInt64(1), r.GetString(2), Str(r, 3), r.GetString(4), Str(r, 5), Str(r, 6), r.GetString(7))))
                return false;
        return true;
    }

    public void SaveReading(string caseId, string invoiceId, List<OcrPage> pages) => Guarded(() =>
    {
        var key = InvoiceKey(caseId, invoiceId);
        using var db = Attached(caseId);
        using var tx = db.BeginTransaction(deferred: false);
        DropReading(db, tx, key);
        WriteReading(db, tx, key, pages);
        tx.Commit();
        return 0;
    });

    public List<OcrPage>? LoadReading(string caseId, string invoiceId) => Guarded(() =>
    {
        var key = InvoiceKey(caseId, invoiceId);
        if (Locate(caseId) is not { } path) return null;
        using var db = Reader(path);
        return ReadReading(db, key);
    });

    public List<byte[]> LoadImages(string caseId, string invoiceId, int? page = null) => Guarded(() =>
    {
        var key = InvoiceKey(caseId, invoiceId);
        List<byte[]> images = [];
        if (Locate(caseId) is not { } path) return images;
        using var db = Reader(path);
        ReadRows(db, "SELECT data FROM reading_image WHERE invoice_id = @id AND (@page IS NULL OR page = @page) ORDER BY page",
            r => images.Add((byte[])r.GetValue(0)), ("@id", key), ("@page", page));
        return images;
    });

    public (string Name, byte[] Data) LoadFile(string caseId, string invoiceId) => Guarded(() =>
    {
        var key = InvoiceKey(caseId, invoiceId);
        var path = Locate(caseId) ?? throw new CaseNotFoundException($"Beleg {invoiceId}: Fall nicht gefunden");
        using var db = Reader(path);
        using var cmd = Command(db, null, "SELECT name, data FROM document WHERE invoice_id = @id", ("@id", key));
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            throw new CaseNotFoundException($"Beleg {invoiceId}: Fall nicht gefunden");
        return (r.GetString(0), (byte[])r.GetValue(1));
    });

    static void Write(SqliteConnection db, SqliteTransaction tx, Case c)
    {
        Exec(db, tx, "INSERT INTO fall(id, label, period_from, period_to, name, tax_number, pab_number, kennzahl, created_at, updated_at, "
            + "mapped_store, mapped_at, template_id, app_version) "
            + "VALUES(@id, @label, @from, @to, @name, @tax, @pab, @kennzahl, @created, @updated, @store, @mapped, @template, @app)",
            ("@id", c.Id), ("@label", c.Label), ("@from", Day(c.PeriodFrom)), ("@to", Day(c.PeriodTo)),
            ("@name", c.Taxpayer.Name), ("@tax", c.Taxpayer.TaxNumber), ("@pab", c.Taxpayer.PabNumber),
            ("@kennzahl", c.Taxpayer.Gewerbe), ("@created", Stamp(c.CreatedAt)), ("@updated", Stamp(c.UpdatedAt)),
            ("@store", c.MappedStore), ("@mapped", c.MappedAt), ("@template", c.TemplateId), ("@app", Schema.App));

        for (var i = 0; i < c.Declared.Count; i++)
            Exec(db, tx, "INSERT INTO declared(vat, ord, net) VALUES(@vat, @ord, @net)",
                ("@vat", c.Declared[i].Vat), ("@ord", i), ("@net", c.Declared[i].Net));

        for (var i = 0; i < c.Inventory.Count; i++)
        {
            var e = c.Inventory[i];
            Exec(db, tx, "INSERT INTO inventory(ord, product_id, opening, closing, unit) VALUES(@ord, @product, @opening, @closing, @unit)",
                ("@ord", i), ("@product", e.ProductId), ("@opening", e.Opening), ("@closing", e.Closing), ("@unit", e.Unit));
        }

        for (var i = 0; i < c.Products.Count; i++)
        {
            var p = c.Products[i];
            Exec(db, tx, "INSERT INTO case_product(product_id, ord, gross_price, vat, recipe_basis) VALUES(@id, @ord, @price, @vat, @basis)",
                ("@id", p.ProductId), ("@ord", i), ("@price", p.GrossPrice), ("@vat", p.Vat), ("@basis", p.Recipe is null ? null : p.RecipeBasis));
            if (p.Recipe is not { } recipe) continue;
            for (var j = 0; j < recipe.Count; j++)
                Exec(db, tx, "INSERT INTO case_recipe(product_id, ord, part_id, amount, unit) VALUES(@id, @ord, @part, @amount, @unit)",
                    ("@id", p.ProductId), ("@ord", j), ("@part", recipe[j].PartId), ("@amount", recipe[j].Amount), ("@unit", recipe[j].Unit));
        }

        for (var i = 0; i < c.Yields.Count; i++)
        {
            var y = c.Yields[i];
            Exec(db, tx, "INSERT INTO yield_choice(ord, product_id, category_id, yield_rule_id) VALUES(@ord, @product, @cat, @rule)",
                ("@ord", i), ("@product", y.ProductId), ("@cat", y.CategoryId), ("@rule", y.YieldRuleId));
        }

        for (var i = 0; i < c.Pinned.Count; i++)
        {
            var p = c.Pinned[i];
            Exec(db, tx, "INSERT INTO pinned(ord, product_id, portions, reason) VALUES(@ord, @id, @portions, @reason)",
                ("@ord", i), ("@id", p.ProductId), ("@portions", p.Portions), ("@reason", p.Reason));
        }

        foreach (var id in c.NoRevenue)
            Exec(db, tx, "INSERT OR IGNORE INTO no_revenue(product_id) VALUES(@id)", ("@id", id));

        foreach (var (id, m) in c.Mappings) WriteMapping(db, tx, id, m);

        for (var i = 0; i < c.Invoices.Count; i++) WriteInvoice(db, tx, c.Invoices[i], i);
    }

    static void WriteMapping(SqliteConnection db, SqliteTransaction tx, string id, ArticleMapping m) =>
        Exec(db, tx, "INSERT OR REPLACE INTO case_mapping(id, supplier_name, supplier_article_id, gtin, name, observed, unit_code, product_id, factor) "
            + "VALUES(@id, @supplier, @article, @gtin, @name, @observed, @unit, @product, @factor)",
            ("@id", id), ("@supplier", m.SupplierName), ("@article", m.SupplierArticleId), ("@gtin", m.Gtin), ("@name", m.Name),
            ("@observed", m.Observed), ("@unit", m.UnitCode), ("@product", m.ProductId), ("@factor", m.Factor));

    static void WriteInvoice(SqliteConnection db, SqliteTransaction tx, Invoice inv, long ord)
    {
        Exec(db, tx, "INSERT OR REPLACE INTO invoice(id, ord, source, file_name, supplier_name, number, date, currency, "
            + "net_total, gross_total, stated_net, stated_gross, verified_at, verified_auto) "
            + "VALUES(@id, @ord, @source, @file, @supplier, @number, @date, @currency, @net, @gross, @snet, @sgross, @vat, @vauto)",
            ("@id", inv.Id), ("@ord", ord), ("@source", Json.Name(inv.Source)), ("@file", inv.FileName),
            ("@supplier", inv.SupplierName), ("@number", inv.Number), ("@date", inv.Date is { } d ? Day(d) : null),
            ("@currency", inv.Currency), ("@net", inv.NetTotal), ("@gross", inv.GrossTotal),
            ("@snet", inv.StatedNet), ("@sgross", inv.StatedGross),
            ("@vat", inv.Verification is { } v ? Stamp(v.At) : null), ("@vauto", inv.Verification?.Auto));

        for (var j = 0; j < inv.Lines.Count; j++)
            Exec(db, tx, $"INSERT INTO invoice_line(invoice_id, ord, {LineColumns}, mapping_id) VALUES(@id, @ord, {LineValues}, @mapping)",
                LineArgs(inv.Lines[j], ("@id", inv.Id), ("@ord", j)));
    }

    static Case Read(SqliteConnection db)
    {
        try
        {
            var c = ReadCase(db);
            ReadRows(db, "SELECT vat, net FROM declared ORDER BY ord",
                r => c.Declared.Add(new DeclaredRevenue { Vat = r.GetInt64(0), Net = r.GetInt64(1) }));
            ReadRows(db, "SELECT product_id, opening, closing, unit FROM inventory ORDER BY ord",
                r => c.Inventory.Add(new InventoryEntry
                {
                    ProductId = r.GetString(0), Opening = r.GetInt64(1), Closing = r.GetInt64(2), Unit = r.GetString(3),
                }));
            var recipes = ReadRecipes(db);
            ReadRows(db, "SELECT product_id, gross_price, vat, recipe_basis FROM case_product ORDER BY ord",
                r => c.Products.Add(new CaseProduct
                {
                    ProductId = r.GetString(0), GrossPrice = r.GetInt64(1), Vat = r.GetInt64(2),
                    Recipe = recipes.GetValueOrDefault(r.GetString(0)) ?? (Num(r, 3) is null ? null : []), RecipeBasis = Num(r, 3) ?? 0,
                }));
            ReadRows(db, "SELECT product_id, category_id, yield_rule_id FROM yield_choice ORDER BY ord",
                r => c.Yields.Add(new YieldChoice
                {
                    ProductId = Str(r, 0), CategoryId = Str(r, 1), YieldRuleId = Str(r, 2),
                }));
            ReadRows(db, "SELECT product_id, portions, reason FROM pinned ORDER BY ord",
                r => c.Pinned.Add(new PinnedPortions
                {
                    ProductId = r.GetString(0), Portions = r.GetInt64(1), Reason = r.GetString(2),
                }));
            ReadRows(db, "SELECT product_id FROM no_revenue ORDER BY product_id", r => c.NoRevenue.Add(r.GetString(0)));
            ReadRows(db, "SELECT id, supplier_name, supplier_article_id, gtin, name, observed, unit_code, product_id, factor "
                + "FROM case_mapping ORDER BY id",
                r => c.Mappings[r.GetString(0)] = new ArticleMapping
                {
                    Id = r.GetString(0), SupplierName = Str(r, 1), SupplierArticleId = Str(r, 2), Gtin = Str(r, 3), Name = Str(r, 4),
                    Observed = Str(r, 5), UnitCode = Str(r, 6), ProductId = r.GetString(7), Factor = Num(r, 8),
                });

            var lines = ReadLines(db);
            ReadRows(db, "SELECT id, source, file_name, supplier_name, number, date, currency, net_total, gross_total, "
                + "stated_net, stated_gross, verified_at, verified_auto FROM invoice ORDER BY ord",
                r => c.Invoices.Add(new Invoice
                {
                    Id = r.GetString(0),
                    Source = Parse<Source>(r.GetString(1)),
                    FileName = r.GetString(2),
                    SupplierName = r.GetString(3),
                    Number = r.GetString(4),
                    Date = Date(r, 5),
                    Currency = r.GetString(6),
                    NetTotal = r.GetInt64(7),
                    GrossTotal = r.GetInt64(8),
                    StatedNet = Num(r, 9),
                    StatedGross = Num(r, 10),
                    Verification = r.IsDBNull(11) ? null : new Verification { At = When(r, 11), Auto = r.GetBoolean(12) },
                    Lines = lines.GetValueOrDefault(r.GetString(0), []),
                }));
            // Ohne Zeilen gibt es nichts abzuleiten, die gespeicherten Summen bleiben.
            foreach (var inv in c.Invoices.Where(i => i.Lines.Count > 0)) InvoiceMath.Normalize(inv);
            Defaults(c);
            Validate(c);
            return c;
        }
        catch (SqliteException e)
        {
            throw new CaseInvalidException("Falldatei ungültig: " + e.Message, e);
        }
    }

    static Case ReadCase(SqliteConnection db)
    {
        using var cmd = Command(db, null, "SELECT id, label, period_from, period_to, name, tax_number, pab_number, "
            + "kennzahl, created_at, updated_at, mapped_store, mapped_at, template_id FROM fall");
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new CaseInvalidException("Falldatei enthält keinen Fall");
        return new Case
        {
            Id = r.GetString(0),
            Label = r.GetString(1),
            PeriodFrom = Date(r, 2)!.Value,
            PeriodTo = Date(r, 3)!.Value,
            Taxpayer = new Taxpayer
            {
                Name = r.GetString(4), TaxNumber = r.GetString(5), PabNumber = r.GetString(6), Gewerbe = r.GetString(7),
            },
            CreatedAt = When(r, 8),
            UpdatedAt = When(r, 9),
            MappedStore = Str(r, 10),
            MappedAt = r.GetInt64(11),
            TemplateId = Str(r, 12),
        };
    }

    static Dictionary<string, List<InvoiceLine>> ReadLines(SqliteConnection db)
    {
        var lines = new Dictionary<string, List<InvoiceLine>>(StringComparer.Ordinal);
        ReadRows(db, $"SELECT invoice_id, {LineColumns}, mapping_id FROM invoice_line ORDER BY invoice_id, ord", r =>
        {
            if (!lines.TryGetValue(r.GetString(0), out var list)) lines[r.GetString(0)] = list = [];
            var line = ReadLine(r, 1);
            line.MappingId = Str(r, 11);
            list.Add(line);
        });
        return lines;
    }

    static Dictionary<string, List<PartLine>> ReadRecipes(SqliteConnection db)
    {
        var recipes = new Dictionary<string, List<PartLine>>(StringComparer.Ordinal);
        ReadRows(db, "SELECT product_id, part_id, amount, unit FROM case_recipe ORDER BY product_id, ord", r =>
        {
            if (!recipes.TryGetValue(r.GetString(0), out var list)) recipes[r.GetString(0)] = list = [];
            list.Add(new PartLine { PartId = r.GetString(1), Amount = r.GetInt64(2), Unit = r.GetString(3) });
        });
        return recipes;
    }

    static void DropReading(SqliteConnection db, SqliteTransaction tx, string key)
    {
        foreach (var t in ReadingTables) Exec(db, tx, $"DELETE FROM {t} WHERE invoice_id = @id", ("@id", key));
    }

    static void WriteReading(SqliteConnection db, SqliteTransaction tx, string key, List<OcrPage> pages)
    {
        for (var p = 0; p < pages.Count; p++)
        {
            var page = pages[p];
            var c = page.Correction;
            Exec(db, tx, "INSERT INTO reading_page(invoice_id, ord, width, height, scale, skew, turn, settle) "
                + "VALUES(@id, @ord, @width, @height, @scale, @skew, @turn, @settle)",
                ("@id", key), ("@ord", p), ("@width", page.Width), ("@height", page.Height),
                ("@scale", c.Scale), ("@skew", c.Skew), ("@turn", c.Turn), ("@settle", c.Settle));

            for (var i = 0; i < page.Words.Count; i++)
                Exec(db, tx, "INSERT INTO reading_word(invoice_id, page, ord, text, x, y, w, h, confidence) "
                    + "VALUES(@id, @page, @ord, @text, @x, @y, @w, @h, @confidence)",
                    WordArgs(key, page.Words[i], ("@page", p), ("@ord", i)));

            foreach (var (field, word) in page.Header)
                Exec(db, tx, "INSERT INTO reading_header(invoice_id, page, field, text, x, y, w, h, confidence) "
                    + "VALUES(@id, @page, @field, @text, @x, @y, @w, @h, @confidence)",
                    WordArgs(key, word, ("@page", p), ("@field", Json.Name(field))));

            for (var i = 0; i < page.Flags.Count; i++)
                Exec(db, tx, "INSERT INTO reading_page_flag(invoice_id, page, ord, code, message, line_no, field) "
                    + "VALUES(@id, @page, @ord, @code, @message, @no, @field)",
                    FlagArgs(key, page.Flags[i], ("@page", p), ("@ord", i)));

            for (var i = 0; i < page.Lines.Count; i++)
            {
                var line = page.Lines[i];
                Exec(db, tx, $"INSERT INTO reading_line(invoice_id, page, ord, {LineColumns}) "
                    + $"VALUES(@id, @page, @ord, {LineValues})",
                    LineArgs(line.Parsed, ("@id", key), ("@page", p), ("@ord", i)));

                foreach (var (field, word) in line.Cells)
                    Exec(db, tx, "INSERT INTO reading_cell(invoice_id, page, line, field, text, x, y, w, h, confidence) "
                        + "VALUES(@id, @page, @line, @field, @text, @x, @y, @w, @h, @confidence)",
                        WordArgs(key, word, ("@page", p), ("@line", i), ("@field", Json.Name(field))));

                for (var j = 0; j < line.Flags.Count; j++)
                    Exec(db, tx, "INSERT INTO reading_line_flag(invoice_id, page, line, ord, code, message, line_no, field) "
                        + "VALUES(@id, @page, @line, @ord, @code, @message, @no, @field)",
                        FlagArgs(key, line.Flags[j], ("@page", p), ("@line", i), ("@ord", j)));
            }
        }
    }

    static List<OcrPage>? ReadReading(SqliteConnection db, string key)
    {
        List<OcrPage> pages = [];
        ReadRows(db, "SELECT width, height, scale, skew, turn, settle FROM reading_page WHERE invoice_id = @id ORDER BY ord",
            r => pages.Add(new OcrPage
            {
                Width = r.GetInt32(0),
                Height = r.GetInt32(1),
                Correction = new Correction { Scale = r.GetDouble(2), Skew = r.GetDouble(3), Turn = r.GetInt32(4), Settle = r.GetDouble(5) },
            }), ("@id", key));
        if (pages.Count == 0) return null;

        ReadRows(db, "SELECT page, text, x, y, w, h, confidence FROM reading_word WHERE invoice_id = @id ORDER BY page, ord",
            r => pages[r.GetInt32(0)].Words.Add(ReadWord(r, 1)), ("@id", key));

        ReadRows(db, "SELECT page, field, text, x, y, w, h, confidence FROM reading_header WHERE invoice_id = @id",
            r => pages[r.GetInt32(0)].Header[Parse<Field>(r.GetString(1))] = ReadWord(r, 2), ("@id", key));

        ReadRows(db, "SELECT page, code, message, line_no, field FROM reading_page_flag WHERE invoice_id = @id ORDER BY page, ord",
            r => pages[r.GetInt32(0)].Flags.Add(ReadFlag(r, 1)), ("@id", key));

        ReadRows(db, $"SELECT page, {LineColumns} FROM reading_line WHERE invoice_id = @id ORDER BY page, ord",
            r => pages[r.GetInt32(0)].Lines.Add(new OcrLine { Parsed = ReadLine(r, 1) }), ("@id", key));

        ReadRows(db, "SELECT page, line, field, text, x, y, w, h, confidence FROM reading_cell WHERE invoice_id = @id",
            r => pages[r.GetInt32(0)].Lines[r.GetInt32(1)].Cells[Parse<Field>(r.GetString(2))] = ReadWord(r, 3), ("@id", key));

        ReadRows(db, "SELECT page, line, code, message, line_no, field FROM reading_line_flag WHERE invoice_id = @id ORDER BY page, line, ord",
            r => pages[r.GetInt32(0)].Lines[r.GetInt32(1)].Flags.Add(ReadFlag(r, 2)), ("@id", key));

        return pages;
    }

    // Eine Belegzeile steht zweimal: wie sie im Fall gespeichert ist und wie der Scan sie gelesen hat.
    // Zugeordnet wird nur die gespeicherte. Beträge stehen, wie der Beleg sie druckt; ob sie die
    // Umsatzsteuer enthalten, ergibt sich beim Laden, siehe InvoiceMath.Normalize.
    const string LineColumns = "no, name, seller_article_id, gtin, quantity, unit_code, unit_price, "
        + "price_base_qty, line_net, vat";

    const string LineValues = "@no, @name, @article, @gtin, @qty, @unit, @price, @base, @net, @vat";

    static (string Name, object? Value)[] LineArgs(InvoiceLine l, params (string Name, object? Value)[] own) =>
    [
        ("@no", l.No), ("@name", l.Name), ("@article", l.SellerArticleId), ("@gtin", l.Gtin),
        ("@qty", l.Quantity), ("@unit", l.UnitCode), ("@price", l.AsPrinted().UnitPrice), ("@base", l.PriceBaseQty),
        ("@net", l.AsPrinted().LineTotal), ("@vat", l.Vat), ("@mapping", l.MappingId),
        .. own,
    ];

    static InvoiceLine ReadLine(SqliteDataReader r, int i) => new()
    {
        No = r.GetInt64(i),
        Name = r.GetString(i + 1),
        SellerArticleId = Str(r, i + 2),
        Gtin = Str(r, i + 3),
        Quantity = r.GetInt64(i + 4),
        UnitCode = r.GetString(i + 5),
        UnitPrice = r.GetInt64(i + 6),
        PriceBaseQty = r.GetInt64(i + 7),
        LineNet = r.GetInt64(i + 8),
        Vat = r.GetInt64(i + 9),
    };

    static (string Name, object? Value)[] WordArgs(string key, OcrWord w, params (string Name, object? Value)[] own) =>
    [
        ("@id", key), ("@text", w.Text), ("@x", w.Box.X), ("@y", w.Box.Y), ("@w", w.Box.W), ("@h", w.Box.H),
        ("@confidence", w.Confidence),
        .. own,
    ];

    static OcrWord ReadWord(SqliteDataReader r, int i) => new()
    {
        Text = r.GetString(i),
        Box = new Box(r.GetInt32(i + 1), r.GetInt32(i + 2), r.GetInt32(i + 3), r.GetInt32(i + 4)),
        Confidence = r.GetFloat(i + 5),
    };

    static (string Name, object? Value)[] FlagArgs(string key, Flag f, params (string Name, object? Value)[] own) =>
    [
        ("@id", key), ("@code", f.Code), ("@message", f.Message), ("@no", f.LineNo),
        ("@field", f.Field is { } field ? Json.Name(field) : null),
        .. own,
    ];

    static Flag ReadFlag(SqliteDataReader r, int i) => new()
    {
        Code = r.GetString(i),
        Message = r.GetString(i + 1),
        LineNo = r.GetInt64(i + 2),
        Field = r.IsDBNull(i + 3) ? null : Parse<Field>(r.GetString(i + 3)),
    };

    static T Parse<T>(string name) where T : struct, Enum =>
        Json.Parse<T>(name) ?? throw new CaseInvalidException($"Falldatei ungültig: unbekannter Wert \"{name}\"");

    string Temp() => Path.Combine(dir, "." + Guid.NewGuid() + ".tmp");

    SqliteConnection Attached(string caseId) => Open(Found(caseId), SqliteOpenMode.ReadWrite);

    static SqliteConnection Reader(string path) => Open(path, SqliteOpenMode.ReadOnly);

    // Eine Falldatei ist ein Dokument und wird beim Öffnen nachgezogen. Die Fassung davor liegt
    // nur so lange daneben, bis die nachgezogene Datei heil ist und sich ganz lesen lässt; sonst
    // kommt sie zurück. Eine Sicherung, die liegen bliebe, hielte gelöschte Belege fest.
    static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var db = Connect(path, mode);
        int from;
        try
        {
            from = Schema.Version(db);
        }
        catch (SqliteException e)
        {
            db.Dispose();
            if (e.SqliteErrorCode is 11 or 26) throw new CaseInvalidException("Falldatei ungültig: " + e.Message, e);
            throw;
        }
        if (from == Migrations.Length) return db;
        db.Dispose();
        if (from == 0 && mode == SqliteOpenMode.ReadOnly) throw new CaseInvalidException("Falldatei enthält keinen Fall");
        var bak = from > 0 && from < Migrations.Length ? $"{path}.v{from}.bak" : null;
        if (bak is not null) File.Copy(path, bak, true);
        try
        {
            using var writer = Connect(path, SqliteOpenMode.ReadWriteCreate);
            Schema.Migrate(writer, Migrations);
            if (bak is not null)
            {
                if (Scalar(writer, "PRAGMA quick_check") as string != "ok") throw new CaseInvalidException("Falldatei ist nach dem Nachziehen beschädigt");
                Read(writer);
            }
        }
        catch (SchemaTooNewException e)
        {
            throw new CaseInvalidException("Die Falldatei " + e.Message, e);
        }
        catch when (bak is not null)
        {
            File.Move(bak, path, true);
            File.Delete(path + "-journal");
            throw;
        }
        if (bak is not null) File.Delete(bak);
        return Connect(path, mode);
    }

    static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 10,
        }.ToString());
        db.Open();
        Exec(db, null, "PRAGMA secure_delete = ON");
        return db;
    }

    // Vor dem Nachziehen, damit eine beschädigte Datei gar nicht erst migriert wird.
    static void Check(string path)
    {
        try
        {
            using var db = Connect(path, SqliteOpenMode.ReadOnly);
            if (Scalar(db, "PRAGMA quick_check") as string != "ok") throw new CaseInvalidException("Falldatei ist beschädigt");
        }
        catch (SqliteException e)
        {
            throw new CaseInvalidException("Falldatei ungültig: " + e.Message, e);
        }
    }

    static void Defaults(Case c)
    {
        c.Taxpayer ??= new Taxpayer();
        c.Declared ??= [];
        c.Inventory ??= [];
        c.Invoices ??= [];
        c.Products ??= [];
        c.Yields ??= [];
        c.Pinned ??= [];
        c.NoRevenue ??= [];
        foreach (var inv in c.Invoices) inv.Lines ??= [];
    }

    static void Validate(Case c)
    {
        if (!ValidId(c.Id ?? "")) throw new CaseInvalidException($"ungültige Fall-ID \"{c.Id}\"");
        if (string.IsNullOrWhiteSpace(c.Label)) throw new CaseInvalidException("Bezeichnung darf nicht leer sein");
        if (string.IsNullOrWhiteSpace(c.Taxpayer.Name)) throw new CaseInvalidException("Name des Steuerpflichtigen darf nicht leer sein");
        if (string.IsNullOrWhiteSpace(c.Taxpayer.TaxNumber)) throw new CaseInvalidException("Steuernummer darf nicht leer sein");
        if (string.IsNullOrWhiteSpace(c.Taxpayer.PabNumber)) throw new CaseInvalidException("PAB-Nr. darf nicht leer sein");
        if (c.PeriodFrom == default || c.PeriodTo == default)
            throw new CaseInvalidException("Zeitraum muss Daten der Form JJJJ-MM-TT enthalten");
        if (c.PeriodTo < c.PeriodFrom) throw new CaseInvalidException("Zeitraum: Ende liegt vor dem Beginn");
        var vats = new HashSet<long>();
        foreach (var d in c.Declared)
        {
            if (d.Vat is not (0 or 700 or 1900))
                throw new CaseInvalidException($"erklärter Umsatz: unbekannter Steuersatz {Format.Bp(d.Vat)}");
            if (!vats.Add(d.Vat))
                throw new CaseInvalidException($"erklärter Umsatz zu {Format.Bp(d.Vat)} mehrfach angegeben");
            if (d.Net < 0)
                throw new CaseInvalidException($"erklärter Umsatz zu {Format.Bp(d.Vat)} ist negativ");
        }
        foreach (var e in c.Inventory)
            if (Units.Lookup(e.Unit) is null)
                throw new CaseInvalidException($"Bestand \"{e.ProductId}\": unbekannte Einheit \"{e.Unit}\"");
        var products = new HashSet<string>();
        foreach (var p in c.Products)
        {
            if (string.IsNullOrEmpty(p.ProductId)) throw new CaseInvalidException("Produkt ohne ID");
            if (!products.Add(p.ProductId)) throw new CaseInvalidException($"Produkt \"{p.ProductId}\" mehrfach angegeben");
            if (p.GrossPrice < 0)
                throw new CaseInvalidException($"Produkt \"{p.ProductId}\": Bruttopreis darf nicht negativ sein");
            if (p.Vat is not (0 or 700 or 1900))
                throw new CaseInvalidException($"Produkt \"{p.ProductId}\": Umsatzsteuersatz muss 0, 7 oder 19 % sein");
            if (p.Recipe is null) continue;
            foreach (var l in p.Recipe)
            {
                if (string.IsNullOrEmpty(l.PartId))
                    throw new CaseInvalidException($"Produkt \"{p.ProductId}\": Rezeptur enthält eine Zeile ohne Bestandteil");
                if (l.PartId == p.ProductId)
                    throw new CaseInvalidException($"Produkt \"{p.ProductId}\": Rezeptur nennt das Produkt selbst; seinen Bestand rechnet die Kalkulation von allein ein");
                if (l.Amount <= 0)
                    throw new CaseInvalidException($"Produkt \"{p.ProductId}\": Menge von \"{l.PartId}\" muss größer als 0 sein");
                if (Units.Lookup(l.Unit) is null)
                    throw new CaseInvalidException($"Produkt \"{p.ProductId}\": \"{l.PartId}\" hat die unbekannte Einheit \"{l.Unit}\"");
            }
        }
        var invoices = new HashSet<string>(StringComparer.Ordinal);
        foreach (var inv in c.Invoices)
        {
            Validate(inv);
            if (!invoices.Add(inv.Id)) throw new CaseInvalidException($"Beleg \"{inv.Id}\" mehrfach angegeben");
        }
        foreach (var y in c.Yields)
        {
            if (string.IsNullOrEmpty(y.ProductId) == string.IsNullOrEmpty(y.CategoryId))
                throw new CaseInvalidException($"Ertragsregel-Wahl \"{y.YieldRuleId}\": entweder Produkt oder Kategorie angeben");
        }
        if (c.CreatedAt == default) throw new CaseInvalidException("Erstellungszeitpunkt fehlt");
        if (c.UpdatedAt == default) throw new CaseInvalidException("Änderungszeitpunkt fehlt");
    }

    static void Validate(Invoice inv)
    {
        if (string.IsNullOrEmpty(inv.Id)) throw new CaseInvalidException("Beleg ohne ID");
        if (!ValidId(inv.Id)) throw new CaseInvalidException($"ungültige Beleg-ID \"{inv.Id}\"");
    }

    static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    static string Stamp(DateTimeOffset d) => d.ToString("O", CultureInfo.InvariantCulture);

    static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    static long? Num(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);

    static DateOnly? Date(SqliteDataReader r, int i) =>
        r.IsDBNull(i) ? null : DateOnly.ParseExact(r.GetString(i), "yyyy-MM-dd", CultureInfo.InvariantCulture);

    static DateTimeOffset When(SqliteDataReader r, int i) =>
        DateTimeOffset.Parse(r.GetString(i), CultureInfo.InvariantCulture);

    static void ReadRows(SqliteConnection db, string sql, Action<SqliteDataReader> row,
        params (string Name, object? Value)[] args)
    {
        using var cmd = Command(db, null, sql, args);
        using var r = cmd.ExecuteReader();
        while (r.Read()) row(r);
    }

    static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    static int Exec(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(db, tx, sql, args);
        return cmd.ExecuteNonQuery();
    }

    static object? Scalar(SqliteConnection db, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(db, null, sql, args);
        return cmd.ExecuteScalar();
    }

    static T Guarded<T>(Func<T> body)
    {
        try
        {
            return body();
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            throw new StoreUnavailableException("Datenbank: " + e.Message, e);
        }
    }
}
