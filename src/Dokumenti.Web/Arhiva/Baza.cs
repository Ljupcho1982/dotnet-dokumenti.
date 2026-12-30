using System.Globalization;
using Dokumenti.Web.Izvlekuvanje;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace Dokumenti.Web.Arhiva;

/// <summary>Еден ред во индексот. Pateka е релативна на коренот на податоците, без наставка (.pdf/.txt).</summary>
public sealed class DokumentRed
{
    public long Id { get; set; }
    public DateTime Obraboteno { get; set; }
    public string Status { get; set; } = "";
    public Polinja Polinja { get; set; } = new();
    public int Strani { get; set; }
    public double Tochnost { get; set; }
    public string? Pateka { get; set; }
    public string OriginalnoIme { get; set; } = "";
    public string Izvor { get; set; } = "";
    public bool LokalenModel { get; set; }
    public string Sha256 { get; set; } = "";
    public string Zabeleshka { get; set; } = "";
    public long? DuplikatOd { get; set; }
    public string Tekst { get; set; } = "";
}

/// <summary>SQLite база со индексот и целиот текст (FTS5 за пребарување). Excel и CSV се прават од неа.</summary>
public sealed class Baza
{
    readonly string konekcija;

    public Baza(IOptions<Opcii> opcii)
    {
        var pateka = Path.GetFullPath(opcii.Value.BazaPateka);
        Directory.CreateDirectory(Path.GetDirectoryName(pateka)!);
        konekcija = new SqliteConnectionStringBuilder { DataSource = pateka, Pooling = true }.ToString();
        Inicijaliziraj();
    }

    SqliteConnection Otvori()
    {
        var c = new SqliteConnection(konekcija);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        cmd.ExecuteNonQuery();
        return c;
    }

    void Inicijaliziraj()
    {
        using var c = Otvori();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS dokumenti (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              obraboteno TEXT NOT NULL, status TEXT NOT NULL, tip TEXT NOT NULL,
              broj TEXT, datum TEXT, rok_plakjanje TEXT, izdavac TEXT, edb_izdavac TEXT, embs TEXT,
              partner TEXT, edb_partner TEXT, iznos_vkupno TEXT, ddv TEXT, valuta TEXT, lice TEXT,
              naslov TEXT, opis TEXT, strani INTEGER, tochnost REAL, pateka TEXT,
              originalno_ime TEXT, izvor TEXT, lokalen_model INTEGER, sha256 TEXT NOT NULL,
              zabeleshka TEXT, duplikat_od INTEGER, tekst TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_sha ON dokumenti(sha256);
            CREATE INDEX IF NOT EXISTS ix_status ON dokumenti(status);
            CREATE VIRTUAL TABLE IF NOT EXISTS dokumenti_fts USING fts5(
              tekst, izdavac, partner, broj, content='dokumenti', content_rowid='id');
            CREATE TRIGGER IF NOT EXISTS dok_ai AFTER INSERT ON dokumenti BEGIN
              INSERT INTO dokumenti_fts(rowid, tekst, izdavac, partner, broj) VALUES (new.id, new.tekst, new.izdavac, new.partner, new.broj);
            END;
            CREATE TRIGGER IF NOT EXISTS dok_ad AFTER DELETE ON dokumenti BEGIN
              INSERT INTO dokumenti_fts(dokumenti_fts, rowid, tekst, izdavac, partner, broj) VALUES ('delete', old.id, old.tekst, old.izdavac, old.partner, old.broj);
            END;
            CREATE TRIGGER IF NOT EXISTS dok_au AFTER UPDATE ON dokumenti BEGIN
              INSERT INTO dokumenti_fts(dokumenti_fts, rowid, tekst, izdavac, partner, broj) VALUES ('delete', old.id, old.tekst, old.izdavac, old.partner, old.broj);
              INSERT INTO dokumenti_fts(rowid, tekst, izdavac, partner, broj) VALUES (new.id, new.tekst, new.izdavac, new.partner, new.broj);
            END;
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Првиот документ (не дупликат) со ист SHA-256, ако постои.</summary>
    public long? NajdiOriginal(string sha256)
    {
        using var c = Otvori();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id FROM dokumenti WHERE sha256=$s AND status NOT IN ('duplikat','greshka') ORDER BY id LIMIT 1";
        cmd.Parameters.AddWithValue("$s", sha256);
        return cmd.ExecuteScalar() is long id ? id : null;
    }

    public long Vnesi(DokumentRed r)
    {
        using var c = Otvori();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"INSERT INTO dokumenti ({string.Join(',', Koloni)}) VALUES ({string.Join(',', Koloni.Select(k => "$" + k))}); SELECT last_insert_rowid();";
        Parametri(cmd, r);
        r.Id = (long)cmd.ExecuteScalar()!;
        return r.Id;
    }

    public void Azuriraj(DokumentRed r)
    {
        using var c = Otvori();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"UPDATE dokumenti SET {string.Join(',', Koloni.Select(k => $"{k}=${k}"))} WHERE id=$id";
        Parametri(cmd, r);
        cmd.Parameters.AddWithValue("$id", r.Id);
        cmd.ExecuteNonQuery();
    }

    public DokumentRed? Zemi(long id)
    {
        using var c = Otvori();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM dokumenti WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        using var rd = cmd.ExecuteReader();
        return rd.Read() ? Procitaj(rd) : null;
    }

    public (List<DokumentRed> Redovi, int Vkupno) Prebaraj(string? q, string? status, string? tip, int limit, int offset)
    {
        var uslovi = new List<string>();
        using var c = Otvori();
        using var cmd = c.CreateCommand();
        var fts = FtsUpit(q);
        if (fts is not null)
        {
            uslovi.Add("d.id IN (SELECT rowid FROM dokumenti_fts WHERE dokumenti_fts MATCH $q)");
            cmd.Parameters.AddWithValue("$q", fts);
        }
        if (!string.IsNullOrWhiteSpace(status)) { uslovi.Add("d.status=$status"); cmd.Parameters.AddWithValue("$status", status); }
        if (!string.IsNullOrWhiteSpace(tip)) { uslovi.Add("d.tip=$tip"); cmd.Parameters.AddWithValue("$tip", tip); }
        var where = uslovi.Count > 0 ? "WHERE " + string.Join(" AND ", uslovi) : "";

        cmd.CommandText = $"SELECT COUNT(*) FROM dokumenti d {where}";
        var vkupno = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);

        cmd.CommandText = $"SELECT * FROM dokumenti d {where} ORDER BY d.id DESC LIMIT $lim OFFSET $off";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 500));
        cmd.Parameters.AddWithValue("$off", Math.Max(0, offset));
        var lista = new List<DokumentRed>();
        using var rd = cmd.ExecuteReader();
        while (rd.Read()) lista.Add(Procitaj(rd));
        return (lista, vkupno);
    }

    public List<DokumentRed> Site()
    {
        using var c = Otvori();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM dokumenti ORDER BY id";
        var lista = new List<DokumentRed>();
        using var rd = cmd.ExecuteReader();
        while (rd.Read()) lista.Add(Procitaj(rd));
        return lista;
    }

    public Dictionary<string, int> BrojPoStatus()
    {
        using var c = Otvori();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT status, COUNT(*) FROM dokumenti GROUP BY status";
        var d = new Dictionary<string, int>();
        using var rd = cmd.ExecuteReader();
        while (rd.Read()) d[rd.GetString(0)] = rd.GetInt32(1);
        return d;
    }

    /// <summary>Секој збор од корисникот станува „збор“* (префикс), во наводници, за FTS5 да не ги толкува
    /// знаците како оператори. Празно -> null (без филтер).</summary>
    public static string? FtsUpit(string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return null;
        var zborovi = q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(z => new string(z.Where(ch => char.IsLetterOrDigit(ch)).ToArray()))
            .Where(z => z.Length > 0).Take(10).ToList();
        return zborovi.Count == 0 ? null : string.Join(' ', zborovi.Select(z => $"\"{z}\"*"));
    }

    static readonly string[] Koloni =
    [
        "obraboteno", "status", "tip", "broj", "datum", "rok_plakjanje", "izdavac", "edb_izdavac", "embs", "partner",
        "edb_partner", "iznos_vkupno", "ddv", "valuta", "lice", "naslov", "opis", "strani", "tochnost", "pateka",
        "originalno_ime", "izvor", "lokalen_model", "sha256", "zabeleshka", "duplikat_od", "tekst",
    ];

    static void Parametri(SqliteCommand cmd, DokumentRed r)
    {
        var f = r.Polinja;
        object N(object? v) => v ?? DBNull.Value;
        string? Dec(decimal? d) => d?.ToString(CultureInfo.InvariantCulture);
        var vrednosti = new object?[]
        {
            r.Obraboteno.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), r.Status, f.Tip, f.Broj, f.Datum,
            f.RokPlakjanje, f.Izdavac, f.EdbIzdavac, f.Embs, f.Partner, f.EdbPartner, Dec(f.IznosVkupno), Dec(f.Ddv),
            f.Valuta, f.Lice, f.Naslov, f.Opis, r.Strani, r.Tochnost, r.Pateka, r.OriginalnoIme, r.Izvor,
            r.LokalenModel ? 1 : 0, r.Sha256, r.Zabeleshka, r.DuplikatOd, r.Tekst,
        };
        for (int i = 0; i < Koloni.Length; i++) cmd.Parameters.AddWithValue("$" + Koloni[i], N(vrednosti[i]));
    }

    static DokumentRed Procitaj(SqliteDataReader rd)
    {
        string S(string k) => rd[k] is string s ? s : "";
        decimal? D(string k) => rd[k] is string s && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
        return new DokumentRed
        {
            Id = (long)rd["id"],
            Obraboteno = DateTime.ParseExact(S("obraboteno"), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Status = S("status"),
            Polinja = new Polinja
            {
                Tip = S("tip"), Broj = S("broj"), Datum = S("datum"), RokPlakjanje = S("rok_plakjanje"), Izdavac = S("izdavac"),
                EdbIzdavac = S("edb_izdavac"), Embs = S("embs"), Partner = S("partner"), EdbPartner = S("edb_partner"),
                IznosVkupno = D("iznos_vkupno"), Ddv = D("ddv"), Valuta = S("valuta"), Lice = S("lice"),
                Naslov = S("naslov"), Opis = S("opis"),
            },
            Strani = rd["strani"] is long st ? (int)st : 0,
            Tochnost = rd["tochnost"] is double t ? t : 0,
            Pateka = rd["pateka"] as string,
            OriginalnoIme = S("originalno_ime"), Izvor = S("izvor"),
            LokalenModel = rd["lokalen_model"] is long lm && lm == 1,
            Sha256 = S("sha256"), Zabeleshka = S("zabeleshka"),
            DuplikatOd = rd["duplikat_od"] as long?,
            Tekst = S("tekst"),
        };
    }
}
