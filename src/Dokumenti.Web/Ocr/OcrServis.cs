using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Dokumenti.Web.Ocr;

public sealed record OcrRezultat(
    string Tekst,          // главен премин (mkd+eng), страниците одделени со \f
    string TekstAlt,       // втор премин само со кирилица (може празно)
    double Tochnost,       // просечна доверба на Tesseract по страница, 0–100
    int Strani,
    string Sha256,
    byte[] PrebarlivPdf);  // сликата + невидлив текст

public interface IOcrServis
{
    Task<OcrRezultat> Procitaj(byte[] podatoci, string imeFajl, CancellationToken ct);
}

/// <summary>OCR со Tesseract (CLI). PDF -> страници со pdftoppm; секоја страница се чисти со ImageMagick.</summary>
public sealed class OcrServis(IOptions<Opcii> opcii, ILogger<OcrServis> log) : IOcrServis
{
    public static readonly HashSet<string> Dozvoleni =
        [".pdf", ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".bmp", ".webp"];
    const int MaxStrani = 300;

    readonly Opcii o = opcii.Value;

    public async Task<OcrRezultat> Procitaj(byte[] podatoci, string imeFajl, CancellationToken ct)
    {
        var ext = Path.GetExtension(imeFajl).ToLowerInvariant();
        if (!Dozvoleni.Contains(ext))
            throw new GreshkaKorisnik($"Неподдржан формат: {(ext == "" ? "без наставка" : ext)}");
        if (podatoci.Length == 0) throw new GreshkaKorisnik("Празен фајл");

        var rabotna = Directory.CreateTempSubdirectory("ocr-");
        try
        {
            var vlez = Path.Combine(rabotna.FullName, "vlez" + ext);
            await File.WriteAllBytesAsync(vlez, podatoci, ct);

            var strani = await Strani(vlez, ext, rabotna.FullName, ct);
            if (strani.Count == 0) throw new GreshkaKorisnik("Нема страници за читање");
            if (strani.Count > MaxStrani) throw new GreshkaKorisnik($"Повеќе од {MaxStrani} страници");

            var lista = Path.Combine(rabotna.FullName, "strani.txt");
            await File.WriteAllLinesAsync(lista, strani, ct);

            // еден премин: текст + пребарлив PDF + TSV со довербата по збор
            var izlez = Path.Combine(rabotna.FullName, "izlez");
            await Proces.Pusti("tesseract", [lista, izlez, "-l", o.OcrJazici, "--psm", "3", "txt", "pdf", "tsv"], ct);
            var tekst = await File.ReadAllTextAsync(izlez + ".txt", ct);
            var pdf = await File.ReadAllBytesAsync(izlez + ".pdf", ct);
            var tochnost = Doverba(await File.ReadAllTextAsync(izlez + ".tsv", ct));

            var alt = "";
            if (!string.IsNullOrWhiteSpace(o.OcrJaziciAlt))
            {
                var izlezAlt = Path.Combine(rabotna.FullName, "alt");
                await Proces.Pusti("tesseract", [lista, izlezAlt, "-l", o.OcrJaziciAlt, "--psm", "3", "txt"], ct);
                alt = await File.ReadAllTextAsync(izlezAlt + ".txt", ct);
            }

            return new OcrRezultat(Spoi(tekst), Spoi(alt), tochnost, strani.Count,
                Convert.ToHexString(SHA256.HashData(podatoci)).ToLowerInvariant(), pdf);
        }
        finally
        {
            try { rabotna.Delete(recursive: true); }
            catch (Exception e) { log.LogWarning(e, "Не се избриша привремената папка {Papka}", rabotna.FullName); }
        }
    }

    async Task<List<string>> Strani(string vlez, string ext, string papka, CancellationToken ct)
    {
        var surovi = new List<string>();
        if (ext == ".pdf")
        {
            await Proces.Pusti("pdftoppm", ["-r", o.Dpi.ToString(CultureInfo.InvariantCulture), "-png", vlez, Path.Combine(papka, "p")], ct);
            surovi.AddRange(Directory.GetFiles(papka, "p-*.png").Order(StringComparer.Ordinal));
        }
        else surovi.Add(vlez); // TIFF со повеќе страници convert ги дели сам

        var cisti = new List<string>();
        for (int i = 0; i < surovi.Count; i++)
        {
            // сиво, исправено според EXIF, зголемено ако е мало, median против прашина
            var shema = Path.Combine(papka, $"c{i:D4}-%03d.jpg");
            await Proces.Pusti("convert", [surovi[i], "-auto-orient", "-colorspace", "Gray",
                "-resize", "1600x<", "-statistic", "Median", "3x3",
                "-units", "PixelsPerInch", "-density", "300", "-quality", "75", "+adjoin", shema], ct);
            cisti.AddRange(Directory.GetFiles(papka, $"c{i:D4}-*.jpg").Order(StringComparer.Ordinal));
        }
        return cisti;
    }

    /// <summary>Просечна доверба по страница (само зборови со текст), па просек на страниците.</summary>
    public static double Doverba(string tsv)
    {
        var poStrana = new SortedDictionary<int, (double suma, int broj)>();
        foreach (var red in tsv.Split('\n').Skip(1))
        {
            var k = red.TrimEnd('\r').Split('\t');
            if (k.Length < 12 || string.IsNullOrWhiteSpace(k[11])) continue;
            if (!double.TryParse(k[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var c) || c < 0) continue;
            int.TryParse(k[1], out var strana);
            var t = poStrana.GetValueOrDefault(strana);
            poStrana[strana] = (t.suma + c, t.broj + 1);
        }
        if (poStrana.Count == 0) return 0;
        return Math.Round(poStrana.Values.Average(v => v.suma / v.broj), 1);
    }

    /// <summary>Tesseract завршува секоја страница со \f. Ги чистиме празните на крајот.</summary>
    public static string Spoi(string tekst)
    {
        var delovi = tekst.Replace("\r", "").Split('\f').Select(s => s.Trim()).ToList();
        while (delovi.Count > 1 && delovi[^1].Length == 0) delovi.RemoveAt(delovi.Count - 1);
        return string.Join("\n\f\n", delovi);
    }
}

/// <summary>Грешка што корисникот може да ја поправи (формат, празен фајл...). Се враќа како 4xx.</summary>
public sealed class GreshkaKorisnik(string poraka) : Exception(poraka);
