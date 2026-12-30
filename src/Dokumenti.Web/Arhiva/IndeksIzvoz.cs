using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Dokumenti.Web.Izvlekuvanje;
using Microsoft.Extensions.Options;

namespace Dokumenti.Web.Arhiva;

/// <summary>Excel (.xlsx) и CSV индекс, направени од базата. Се освежуваат по секој документ.</summary>
public sealed class IndeksIzvoz(Baza baza, IOptions<Opcii> opcii, ILogger<IndeksIzvoz> log)
{
    readonly Opcii o = opcii.Value;
    readonly SemaphoreSlim zaklucok = new(1, 1);

    static readonly string[] Naslovi =
    [
        "ид", "обработено", "статус", "тип", "број", "датум", "рок_плаќање", "издавач", "ЕДБ_издавач", "ЕМБС",
        "партнер", "ЕДБ_партнер", "износ_вкупно", "ДДВ", "валута", "лице", "страни", "OCR_точност", "архива",
        "оригинално_име", "извор", "локален_модел", "sha256", "забелешка", "опис_модел",
    ];

    static object?[] Red(DokumentRed r)
    {
        var f = r.Polinja;
        return
        [
            r.Id, r.Obraboteno, Statusi.Ime(r.Status), Tipovi.Ime(f.Tip), f.Broj, Datum(f.Datum), Datum(f.RokPlakjanje),
            f.Izdavac, f.EdbIzdavac, f.Embs, f.Partner, f.EdbPartner, f.IznosVkupno, f.Ddv, f.Valuta, f.Lice,
            r.Strani, r.Tochnost, r.Pateka is null ? "" : r.Pateka + ".pdf", r.OriginalnoIme, r.Izvor,
            r.LokalenModel ? "да" : "не", r.Sha256, r.Zabeleshka, f.Opis,
        ];
    }

    static object Datum(string iso) =>
        DateTime.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : iso;

    public byte[] Xlsx()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Индекс");
        for (int k = 0; k < Naslovi.Length; k++) ws.Cell(1, k + 1).Value = Naslovi[k];
        var redovi = baza.Site();
        for (int i = 0; i < redovi.Count; i++)
        {
            var vrednosti = Red(redovi[i]);
            for (int k = 0; k < vrednosti.Length; k++)
            {
                var cell = ws.Cell(i + 2, k + 1);
                switch (vrednosti[k])
                {
                    case null: break;
                    case DateTime d: cell.Value = d; break;
                    case decimal m: cell.Value = m; break;
                    case long l: cell.Value = l; break;
                    case int n: cell.Value = n; break;
                    case double x: cell.Value = x; break;
                    default: cell.Value = vrednosti[k]!.ToString(); break;
                }
            }
            // врска до PDF-от, релативна од папката indeks/
            if (redovi[i].Pateka is { } p)
            {
                var c = ws.Cell(i + 2, Array.IndexOf(Naslovi, "архива") + 1);
                c.SetHyperlink(new XLHyperlink("../" + p + ".pdf"));
            }
        }
        var vkupnoRedovi = redovi.Count + 1;
        ws.Column(2).Style.DateFormat.Format = "dd.mm.yyyy hh:mm";
        ws.Column(6).Style.DateFormat.Format = "dd.mm.yyyy";
        ws.Column(7).Style.DateFormat.Format = "dd.mm.yyyy";
        ws.Column(13).Style.NumberFormat.Format = "#,##0.00";
        ws.Column(14).Style.NumberFormat.Format = "#,##0.00";
        var glava = ws.Range(1, 1, 1, Naslovi.Length);
        glava.Style.Font.Bold = true;
        glava.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF7");
        ws.Range(1, 1, vkupnoRedovi, Naslovi.Length).SetAutoFilter();
        ws.SheetView.FreezeRows(1);
        ws.Columns(1, Naslovi.Length).AdjustToContents(1, Math.Min(vkupnoRedovi, 200), 8, 60);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>CSV за Excel: UTF-8 со BOM, „;“ меѓу колоните, децимална запирка (како n8n верзијата).</summary>
    public byte[] Csv()
    {
        var mk = CultureInfo.GetCultureInfo("mk-MK");
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(';', Naslovi.Select(Navodnici)));
        foreach (var r in baza.Site())
            sb.AppendLine(string.Join(';', Red(r).Select(v => Navodnici(v switch
            {
                null => "",
                DateTime d when d.TimeOfDay == TimeSpan.Zero => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                decimal m => m.ToString("0.00", mk),
                double x => x.ToString("0.0", CultureInfo.InvariantCulture),
                _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
            }))));
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    static string Navodnici(string s)
    {
        // заштита од формули во Excel (CSV injection)
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0]) && !decimal.TryParse(s, NumberStyles.Number, CultureInfo.GetCultureInfo("mk-MK"), out _))
            s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>Ги запишува indeks.xlsx и indeks.csv во папката indeks/. Ако Excel го држи фајлот отворен,
    /// се прескокнува (следниот документ ќе го освежи).</summary>
    public async Task Osvezi()
    {
        await zaklucok.WaitAsync();
        try
        {
            Directory.CreateDirectory(o.Indeks);
            Zapishi(Path.Combine(o.Indeks, "indeks.xlsx"), Xlsx());
            Zapishi(Path.Combine(o.Indeks, "indeks.csv"), Csv());
        }
        finally { zaklucok.Release(); }
    }

    void Zapishi(string pateka, byte[] podatoci)
    {
        var privremen = pateka + ".tmp";
        try
        {
            File.WriteAllBytes(privremen, podatoci);
            File.Move(privremen, pateka, overwrite: true);
        }
        catch (IOException e)
        {
            log.LogWarning("Не можам да запишам {Fajl} (можеби е отворен во Excel): {Poraka}", Path.GetFileName(pateka), e.Message);
            try { File.Delete(privremen); } catch { /* ништо */ }
        }
    }
}
