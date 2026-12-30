using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dokumenti.Web.Izvlekuvanje;

public sealed record RezultatIzvlekuvanje(Polinja Polinja, string Status, string Zabeleshka, string RelativnaPateka);

/// <summary>Правила за вадење полиња од OCR текст. Пренесени од izvlekuvanje.js (n8n верзијата),
/// со истите регуларни изрази. Чиста функција без I/O, за лесно тестирање.</summary>
public static partial class Izvlekuvac
{
    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const RegexOptions IM = I | RegexOptions.Multiline;
    const string Data = @"([0-9]{1,2}[./][0-9]{1,2}[./][0-9]{4})";
    const string Iznos = @"([0-9][0-9.\s]*,[0-9]{2}|[0-9][0-9,]*\.[0-9]{2})";

    /// <summary>Редоследот е важен: првиот што одговара во заглавието победува.</summary>
    public static readonly (string Kluc, Regex Re)[] TipoviPravila =
    [
        ("faktura", new(@"фактура|invoice", I)), ("ispratnica", new(@"испратница|отпремница", I)),
        ("dogovor", new(@"договор", I)), ("ponuda", new(@"понуда", I)), ("reshenie", new(@"решение", I)),
        ("baranje", new(@"барање|молба", I)), ("potvrda", new(@"потврда|уверение", I)),
    ];

    /// <summary>Полиња без кои документот оди на проверка.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Zadolzhitelni = new Dictionary<string, string[]>
    {
        ["faktura"] = ["broj", "datum", "iznos_vkupno", "izdavac"],
        ["dogovor"] = ["broj", "datum"],
        ["ispratnica"] = ["broj", "datum"],
    };
    static readonly string[] ZadolzhitelniDrugi = ["datum"];

    public static RezultatIzvlekuvanje Izvlechi(string tekst, string tekstAlt, double tochnost, string imeFajl,
        Polinja? model, double prag, DateTime sega)
    {
        var text = (tekst ?? "").Replace("\r", "");
        var T = Prazni().Replace(text + "\n\n" + (tekstAlt ?? ""), " ");
        var low = T.ToLowerInvariant();
        var lines = Prazni().Replace(text, " ").Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

        string Posle(string shema, RegexOptions op = RegexOptions.None)
        {
            var m = Regex.Match(T, shema, op | RegexOptions.CultureInvariant);
            return m.Success ? KrajChisti().Replace(m.Groups[1].Value.Trim(), "") : "";
        }

        // --- тип на документ ---
        var glava = string.Join(' ', lines.Take(6)).ToLowerInvariant();
        var tip = TipoviPravila.FirstOrDefault(t => t.Re.IsMatch(glava)).Kluc
                  ?? TipoviPravila.FirstOrDefault(t => t.Re.IsMatch(low)).Kluc
                  ?? "drugo";
        if (tip == "drugo" && model is { Tip: { Length: > 0 } mt } && Tipovi.Iminja.ContainsKey(mt.ToLowerInvariant()) )
            tip = mt.ToLowerInvariant();

        // --- полиња по правила ---
        var edb = Regex.Matches(T, @"(?:[MМ][KК])\s?([0-9]{13})").Select(m => "MK" + m.Groups[1].Value).Distinct().ToList();
        var f = new Polinja
        {
            Tip = tip,
            Broj = Posle(@"(?:бр|6p|br)\.?\s*[:]?\s*([A-ZА-Шa-zа-ш]{0,4}[-]?[0-9][A-Za-z0-9_\-/]*)"),
            Datum = IsoDatum(Posle(@"(?:датум на фактура|датум на поднесување|датум|склучен на ден|date)\s*:?\s*" + Data, I))
                    is { Length: > 0 } d ? d : IsoDatum(Regex.Match(T, Data).Groups[1].Value),
            RokPlakjanje = IsoDatum(Posle(@"рок на плаќање\s*:?\s*" + Data, I)),
            Izdavac = Prvo(Posle(@"(?:издавач|испраќач|продавач|добавувач)\s*:\s*([^\n]+)", I),
                           Posle(@"^\s*1\.\s*([^,\n]+(?:ДОО|ДООЕЛ|АД|ТП)[^,\n]*)", RegexOptions.Multiline),
                           Posle(@"^До\s*:\s*[^,\n]*,\s*([^\n]+)", RegexOptions.Multiline)),
            EdbIzdavac = edb.ElementAtOrDefault(0) ?? "",
            Embs = Posle(@"ЕМБС\s*:?\s*([0-9]{7})"),
            Partner = Prvo(Posle(@"(?:купувач|примач)\s*:\s*([^\n]+)", I), Posle(@"^\s*2\.\s*([^(\n]+)", RegexOptions.Multiline)),
            EdbPartner = edb.ElementAtOrDefault(1) ?? "",
            IznosVkupno = Broj(Prvo(Posle(@"(?:вкупно за плаќање|вкупно|за плаќање|total)\s*:?\s*" + Iznos, I),
                                    Posle(@"износ од\s*" + Iznos, I))),
            Ddv = Broj(Posle(@"^\s*ддв[^\n:]{0,8}:\s*" + Iznos, IM)),
            Valuta = Regex.IsMatch(T, "€|eur|евра", I) ? "EUR" : Regex.IsMatch(T, "ден|mkd", I) ? "MKD" : "",
            Lice = Posle(@"(?:име и презиме)\s*:\s*([^\n]+)", I),
            Naslov = Skrati(lines.FirstOrDefault() ?? "", 80),
        };

        // локалниот модел ги пополнува само празните полиња (правилата имаат предност)
        if (model is not null) Popolni(f, model);

        // --- проверка на квалитет ---
        var fali = (Zadolzhitelni.GetValueOrDefault(tip) ?? ZadolzhitelniDrugi).Where(k => Prazno(f, k)).ToList();
        var zab = new List<string>();
        if (tochnost < prag) zab.Add($"ниска OCR точност ({tochnost.ToString(CultureInfo.InvariantCulture)}%)");
        if (text.Trim().Length < 40) zab.Add("речиси нема текст");
        if (fali.Count > 0) zab.Add("недостасува: " + string.Join(", ", fali));
        var status = zab.Count > 0 ? Statusi.ZaProverka : Statusi.Arhivirano;

        var pateka = status == Statusi.Arhivirano
            ? PatekaArhiva(f, sega)
            : $"pregled/{sega.ToUniversalTime():yyyyMMdd'T'HHmmss}_{Prvo(Slug(imeFajl, 40), "dokument")}";
        return new RezultatIzvlekuvanje(f, status, string.Join("; ", zab), pateka);
    }

    /// <summary>arhiva/&lt;година&gt;/&lt;тип&gt;/&lt;датум&gt;_&lt;тип&gt;_&lt;број&gt;_&lt;издавач&gt; (без наставка).</summary>
    public static string PatekaArhiva(Polinja f, DateTime sega)
    {
        var tip = Tipovi.Iminja.ContainsKey(f.Tip) ? f.Tip : Prvo(Slug(f.Tip, 20), "drugo");
        var godina = Regex.IsMatch(f.Datum, "^[0-9]{4}-") ? f.Datum[..4] : sega.Year.ToString(CultureInfo.InvariantCulture);
        var delovi = new[] { Prvo(Slug(f.Datum, 10), "bez-datum"), tip, Slug(f.Broj, 20), Slug(Prvo(f.Izdavac, f.Lice, f.Partner), 30) }
            .Where(s => s.Length > 0);
        return $"arhiva/{godina}/{tip}/{string.Join('_', delovi)}";
    }

    public static bool Prazno(Polinja f, string kluc) => kluc switch
    {
        "broj" => f.Broj == "", "datum" => f.Datum == "", "iznos_vkupno" => f.IznosVkupno is null,
        "izdavac" => f.Izdavac == "", "rok_plakjanje" => f.RokPlakjanje == "", "partner" => f.Partner == "",
        "ddv" => f.Ddv is null, "lice" => f.Lice == "", _ => false,
    };

    static void Popolni(Polinja f, Polinja m)
    {
        if (f.Broj == "") f.Broj = m.Broj.Trim();
        if (f.Datum == "") f.Datum = Prvo(IsoDatum(m.Datum), ProveriIso(m.Datum));
        if (f.RokPlakjanje == "") f.RokPlakjanje = Prvo(IsoDatum(m.RokPlakjanje), ProveriIso(m.RokPlakjanje));
        if (f.Izdavac == "") f.Izdavac = m.Izdavac.Trim();
        if (f.EdbIzdavac == "") f.EdbIzdavac = m.EdbIzdavac.Trim();
        if (f.Embs == "") f.Embs = m.Embs.Trim();
        if (f.Partner == "") f.Partner = m.Partner.Trim();
        if (f.EdbPartner == "") f.EdbPartner = m.EdbPartner.Trim();
        f.IznosVkupno ??= m.IznosVkupno;
        f.Ddv ??= m.Ddv;
        if (f.Valuta == "") f.Valuta = m.Valuta.Trim().ToUpperInvariant();
        if (f.Lice == "") f.Lice = m.Lice.Trim();
        if (m.Opis.Length > 0) f.Opis = Skrati(m.Opis.Trim(), 200);
    }

    /// <summary>„14.12.2026“ или „1/2/2026“ -> „2026-12-14“.</summary>
    public static string IsoDatum(string? d)
    {
        if (string.IsNullOrEmpty(d)) return "";
        var m = Regex.Match(d, @"([0-9]{1,2})[./]([0-9]{1,2})[./]([0-9]{4})");
        return m.Success ? $"{m.Groups[3].Value}-{m.Groups[2].Value.PadLeft(2, '0')}-{m.Groups[1].Value.PadLeft(2, '0')}" : "";
    }

    static string ProveriIso(string? d) =>
        d is not null && Regex.IsMatch(d.Trim(), @"^[0-9]{4}-[0-9]{2}-[0-9]{2}$") ? d.Trim() : "";

    /// <summary>Македонски формат „25.930,50“ -> 25930.50; англиски „25,930.50“ исто.</summary>
    public static decimal? Broj(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = Regex.Replace(s, @"\s", "");
        s = Regex.IsMatch(s, @",[0-9]{1,2}$") ? s.Replace(".", "").Replace(',', '.') : s.Replace(",", "");
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    static readonly Dictionary<char, string> Lat = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['ѓ'] = "gj", ['е'] = "e", ['ж'] = "zh", ['з'] = "z",
        ['ѕ'] = "dz", ['и'] = "i", ['ј'] = "j", ['к'] = "k", ['л'] = "l", ['љ'] = "lj", ['м'] = "m", ['н'] = "n", ['њ'] = "nj",
        ['о'] = "o", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['ќ'] = "kj", ['у'] = "u", ['ф'] = "f", ['х'] = "h",
        ['ц'] = "c", ['ч'] = "ch", ['џ'] = "dzh", ['ш'] = "sh",
    };

    /// <summary>Латиница, мали букви, само a-z0-9 и цртичка. Безбедно за име на фајл.</summary>
    public static string Slug(string? s, int n)
    {
        var sb = new StringBuilder();
        foreach (var c in (s ?? "").ToLowerInvariant()) sb.Append(Lat.TryGetValue(c, out var l) ? l : c.ToString());
        var r = Regex.Replace(sb.ToString(), "[^a-z0-9]+", "-").Trim('-');
        return Skrati(r, n).TrimEnd('-');
    }

    static string Prvo(params string[] v) => v.FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? "";
    static string Skrati(string s, int n) => s.Length <= n ? s : s[..n];

    [GeneratedRegex(@"[ \t]+")] private static partial Regex Prazni();
    [GeneratedRegex(@"[\s.,;:]+$")] private static partial Regex KrajChisti();
}
