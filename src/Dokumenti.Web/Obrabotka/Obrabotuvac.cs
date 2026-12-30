using System.Security.Cryptography;
using System.Threading.Channels;
using Dokumenti.Web.Arhiva;
using Dokumenti.Web.Izvlekuvanje;
using Dokumenti.Web.Ocr;
using Microsoft.Extensions.Options;

namespace Dokumenti.Web.Obrabotka;

/// <summary>Редица за обработка. OCR е тежок, па документите одат еден по еден (или колку што е Paralelno),
/// без разлика дали дошле од формуларот, API или скенер-папката.</summary>
public sealed class Obrabotuvac(
    IOcrServis ocr, ILokalenModel model, Baza baza, IndeksIzvoz indeks,
    IOptions<Opcii> opcii, ILogger<Obrabotuvac> log, TimeProvider vreme) : BackgroundService
{
    sealed record Rabota(byte[] Podatoci, string Ime, string Izvor, TaskCompletionSource<DokumentRed> Gotovo);

    readonly Channel<Rabota> redica = Channel.CreateBounded<Rabota>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.Wait });
    readonly SemaphoreSlim fajlovi = new(1, 1); // запишување и преместување во архивата
    readonly Opcii o = opcii.Value;

    public int VoRedica => redica.Reader.Count;

    /// <summary>Го става документот во редица и чека резултат.</summary>
    public async Task<DokumentRed> Obraboti(byte[] podatoci, string ime, string izvor, CancellationToken ct)
    {
        var r = new Rabota(podatoci, Path.GetFileName(ime), izvor, new(TaskCreationOptions.RunContinuationsAsynchronously));
        await redica.Writer.WriteAsync(r, ct);
        return await r.Gotovo.Task.WaitAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await foreach (var r in redica.Reader.ReadAllAsync(stop))
        {
            try { r.Gotovo.SetResult(await ObrabotiSega(r, stop)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { r.Gotovo.TrySetCanceled(); }
            catch (Exception e)
            {
                if (e is not GreshkaKorisnik) log.LogError(e, "Грешка при обработка на {Ime}", r.Ime);
                r.Gotovo.SetException(e);
            }
        }
    }

    async Task<DokumentRed> ObrabotiSega(Rabota r, CancellationToken ct)
    {
        var sega = vreme.GetLocalNow().DateTime;
        var sha = Convert.ToHexString(SHA256.HashData(r.Podatoci)).ToLowerInvariant();

        // ист фајл веќе е обработен -> само ред „дупликат“, без нова копија
        if (baza.NajdiOriginal(sha) is long original)
        {
            var dup = new DokumentRed
            {
                Obraboteno = sega, Status = Statusi.Duplikat, OriginalnoIme = r.Ime, Izvor = r.Izvor, Sha256 = sha,
                DuplikatOd = original, Zabeleshka = $"ист фајл како документ #{original}",
                Polinja = baza.Zemi(original)?.Polinja.Kopija() ?? new Polinja(),
            };
            baza.Vnesi(dup);
            await indeks.Osvezi();
            log.LogInformation("{Ime}: дупликат на #{Id}", r.Ime, original);
            return dup;
        }

        var o1 = await ocr.Procitaj(r.Podatoci, r.Ime, ct);
        var odModel = await model.Izvlechi(o1.Tekst, ct);
        var iz = Izvlekuvac.Izvlechi(o1.Tekst, o1.TekstAlt, o1.Tochnost, r.Ime, odModel, o.PragTochnost, sega);

        await fajlovi.WaitAsync(ct);
        try
        {
            var pateka = SlobodnaPateka(iz.RelativnaPateka);
            var polna = Polna(pateka);
            Directory.CreateDirectory(Path.GetDirectoryName(polna)!);
            await File.WriteAllBytesAsync(polna + ".pdf", o1.PrebarlivPdf, ct);
            await File.WriteAllTextAsync(polna + ".txt", o1.Tekst, ct);

            var red = new DokumentRed
            {
                Obraboteno = sega, Status = iz.Status, Polinja = iz.Polinja, Strani = o1.Strani, Tochnost = o1.Tochnost,
                Pateka = pateka, OriginalnoIme = r.Ime, Izvor = r.Izvor, LokalenModel = odModel is not null,
                Sha256 = sha, Zabeleshka = iz.Zabeleshka, Tekst = o1.Tekst,
            };
            baza.Vnesi(red);
            log.LogInformation("{Ime} -> #{Id} {Status} {Pateka}", r.Ime, red.Id, red.Status, pateka);
            await indeks.Osvezi();
            return red;
        }
        finally { fajlovi.Release(); }
    }

    /// <summary>Рачна измена на полињата. Со odobri=true документот од „за проверка“ оди во архивата.
    /// Архивиран документ се преименува ако се сменат полињата што влегуваат во името.</summary>
    public async Task<DokumentRed> Izmeni(long id, Polinja novi, bool odobri, CancellationToken ct)
    {
        await fajlovi.WaitAsync(ct);
        try
        {
            var red = baza.Zemi(id) ?? throw new KeyNotFoundException();
            if (red.Status is Statusi.Duplikat or Statusi.Greshka)
                throw new GreshkaKorisnik("Дупликат не се менува. Измени го оригиналот.");
            red.Polinja = Validiraj(novi, red.Polinja);

            if (odobri || red.Status == Statusi.Arhivirano)
            {
                var cel = Izvlekuvac.PatekaArhiva(red.Polinja, red.Obraboteno);
                if (red.Pateka is not null && cel != red.Pateka)
                {
                    var nova = SlobodnaPateka(cel);
                    Directory.CreateDirectory(Path.GetDirectoryName(Polna(nova))!);
                    foreach (var ext in new[] { ".pdf", ".txt" })
                        if (File.Exists(Polna(red.Pateka) + ext)) File.Move(Polna(red.Pateka) + ext, Polna(nova) + ext);
                    red.Pateka = nova;
                }
                if (odobri && red.Status == Statusi.ZaProverka)
                {
                    red.Status = Statusi.Arhivirano;
                    red.Zabeleshka = string.IsNullOrEmpty(red.Zabeleshka) ? "рачно проверено" : $"рачно проверено ({red.Zabeleshka})";
                }
            }
            baza.Azuriraj(red);
            await indeks.Osvezi();
            return red;
        }
        finally { fajlovi.Release(); }
    }

    static Polinja Validiraj(Polinja n, Polinja staro)
    {
        static string T(string? s, int max = 200)
        {
            var t = (s ?? "").Trim();
            return t.Length > max ? t[..max] : t;
        }
        string D(string? s, string pole)
        {
            var t = T(s, 10);
            if (t == "") return "";
            if (!DateTime.TryParseExact(t, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _))
                throw new GreshkaKorisnik($"Неважечки датум во „{pole}“: користи ГГГГ-ММ-ДД");
            return t;
        }
        var tip = T(n.Tip, 20).ToLowerInvariant();
        if (!Tipovi.Iminja.ContainsKey(tip)) throw new GreshkaKorisnik($"Непознат тип: {tip}");
        return new Polinja
        {
            Tip = tip, Broj = T(n.Broj, 60), Datum = D(n.Datum, "датум"), RokPlakjanje = D(n.RokPlakjanje, "рок на плаќање"),
            Izdavac = T(n.Izdavac), EdbIzdavac = T(n.EdbIzdavac, 20), Embs = T(n.Embs, 20), Partner = T(n.Partner),
            EdbPartner = T(n.EdbPartner, 20), IznosVkupno = n.IznosVkupno, Ddv = n.Ddv, Valuta = T(n.Valuta, 5).ToUpperInvariant(),
            Lice = T(n.Lice), Naslov = staro.Naslov, Opis = T(n.Opis, 500),
        };
    }

    public string Polna(string relativna)
    {
        var koren = Path.GetFullPath(o.KorenPodatoci);
        var polna = Path.GetFullPath(Path.Combine(koren, relativna));
        if (!polna.StartsWith(koren + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Патеката излегува надвор од папката со податоци");
        return polna;
    }

    /// <summary>Ако името е зафатено, додава -2, -3...</summary>
    string SlobodnaPateka(string osnova)
    {
        var p = osnova;
        for (int i = 2; File.Exists(Polna(p) + ".pdf") || File.Exists(Polna(p) + ".txt"); i++) p = $"{osnova}-{i}";
        return p;
    }
}
