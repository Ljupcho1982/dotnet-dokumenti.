using System.Security.Cryptography;
using System.Text;
using Dokumenti.Web;
using Dokumenti.Web.Arhiva;
using Dokumenti.Web.Izvlekuvanje;
using Dokumenti.Web.Obrabotka;
using Dokumenti.Web.Ocr;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<Opcii>(builder.Configuration.GetSection("Dokumenti"));
var opcii = builder.Configuration.GetSection("Dokumenti").Get<Opcii>() ?? new Opcii();
var maxBajti = (long)opcii.MaxMegabajti * 1024 * 1024;

builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = maxBajti * 4); // повеќе фајлови одеднаш
builder.Services.Configure<FormOptions>(f => { f.MultipartBodyLengthLimit = maxBajti * 4; });
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IOcrServis, OcrServis>();
builder.Services.AddHttpClient<ILokalenModel, LokalenModel>();
builder.Services.AddSingleton<Baza>();
builder.Services.AddSingleton<IndeksIzvoz>();
builder.Services.AddSingleton<Obrabotuvac>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Obrabotuvac>());
builder.Services.AddHostedService<SkenerPapka>();

var app = builder.Build();

// ---- безбедност: заглавја + лозинка по избор ----
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    var lozinka = app.Services.GetRequiredService<IOptions<Opcii>>().Value.Lozinka;
    if (!string.IsNullOrEmpty(lozinka) && ctx.Request.Path != "/api/zdravje" && !ImaLozinka(ctx, lozinka))
    {
        ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"Dokumenti\", charset=\"UTF-8\"";
        ctx.Response.StatusCode = 401;
        return;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");

api.MapGet("/zdravje", async (IOptions<Opcii> o, ILokalenModel model, Obrabotuvac obr) =>
{
    string jazici;
    try { jazici = (await Proces.Pusti("tesseract", ["--list-langs"])).Replace("\r", ""); }
    catch (Exception e) { return Results.Json(new { ok = false, greshka = e.Message }, statusCode: 503); }
    var dostapni = jazici.Split('\n').Skip(1).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
    var bara = o.Value.OcrJazici.Split('+');
    return Results.Ok(new
    {
        ok = bara.All(dostapni.Contains),
        ocrJazici = o.Value.OcrJazici,
        dostapniJazici = dostapni,
        lokalenModel = model.Vklucen,
        skenerPapka = o.Value.SkenerPapkaVklucena,
        voRedica = obr.VoRedica,
    });
});

api.MapGet("/statistika", (Baza baza) => Results.Ok(baza.BrojPoStatus()));

api.MapGet("/tipovi", () => Results.Ok(Tipovi.Iminja.Select(t => new { kluc = t.Key, ime = t.Value })));

// прием: формулар во прелистувач или API (curl -F "file=@faktura.pdf" http://localhost:8080/api/dokumenti)
api.MapPost("/dokumenti", async (HttpRequest req, Obrabotuvac obr, CancellationToken ct) =>
{
    if (!req.HasFormContentType) return Results.BadRequest(new { greshka = "Очекувам multipart/form-data со поле „file“" });
    var forma = await req.ReadFormAsync(ct);
    if (forma.Files.Count == 0) return Results.BadRequest(new { greshka = "Нема прикачен фајл" });
    var izvor = forma["izvor"].FirstOrDefault() is { Length: > 0 and <= 40 } iz ? iz : "formular";
    var rezultati = new List<object>();
    foreach (var f in forma.Files)
    {
        if (f.Length > maxBajti) { rezultati.Add(new { ime = f.FileName, ok = false, greshka = $"Поголем од {opcii.MaxMegabajti} MB" }); continue; }
        using var ms = new MemoryStream();
        await f.CopyToAsync(ms, ct);
        try
        {
            var red = await obr.Obraboti(ms.ToArray(), f.FileName, izvor, ct);
            rezultati.Add(new { ime = f.FileName, ok = true, dokument = Prikaz.Kratko(red) });
        }
        catch (GreshkaKorisnik e) { rezultati.Add(new { ime = f.FileName, ok = false, greshka = e.Message }); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            rezultati.Add(new { ime = f.FileName, ok = false, greshka = "Обработката не успеа. Детали има во логот на серверот." });
        }
    }
    return Results.Ok(rezultati);
});

api.MapGet("/dokumenti", (Baza baza, string? q, string? status, string? tip, int? limit, int? offset) =>
{
    var (redovi, vkupno) = baza.Prebaraj(q, status, tip, limit ?? 50, offset ?? 0);
    return Results.Ok(new { vkupno, redovi = redovi.Select(Prikaz.Kratko) });
});

api.MapGet("/dokumenti/{id:long}", (long id, Baza baza) =>
    baza.Zemi(id) is { } r ? Results.Ok(Prikaz.Celo(r)) : Results.NotFound());

api.MapPut("/dokumenti/{id:long}", async (long id, Izmena izm, Obrabotuvac obr, CancellationToken ct) =>
{
    try { return Results.Ok(Prikaz.Celo(await obr.Izmeni(id, izm.Polinja, izm.Odobri, ct))); }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (GreshkaKorisnik e) { return Results.BadRequest(new { greshka = e.Message }); }
});

api.MapGet("/dokumenti/{id:long}/{vid:regex(^(pdf|txt)$)}", (long id, string vid, bool? prezemi, Baza baza, Obrabotuvac obr) =>
{
    if (baza.Zemi(id) is not { Pateka: { } p } r) return Results.NotFound();
    var fajl = obr.Polna(p) + "." + vid;
    if (!File.Exists(fajl)) return Results.NotFound();
    var tip = vid == "pdf" ? "application/pdf" : "text/plain; charset=utf-8";
    return Results.File(fajl, tip, prezemi == true ? Path.GetFileName(fajl) : null);
});

api.MapGet("/indeks.xlsx", (IndeksIzvoz i) =>
    Results.File(i.Xlsx(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"indeks_{DateTime.Now:yyyy-MM-dd}.xlsx"));
api.MapGet("/indeks.csv", (IndeksIzvoz i) =>
    Results.File(i.Csv(), "text/csv; charset=utf-8", $"indeks_{DateTime.Now:yyyy-MM-dd}.csv"));

app.Run();

static bool ImaLozinka(HttpContext ctx, string lozinka)
{
    var h = ctx.Request.Headers.Authorization.ToString();
    if (!h.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
    try
    {
        var dekodirano = Encoding.UTF8.GetString(Convert.FromBase64String(h[6..].Trim()));
        var dadena = dekodirano[(dekodirano.IndexOf(':') + 1)..];
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(dadena)), SHA256.HashData(Encoding.UTF8.GetBytes(lozinka)));
    }
    catch (FormatException) { return false; }
}

public sealed record Izmena(Polinja Polinja, bool Odobri);

static class Prikaz
{
    public static object Kratko(DokumentRed r) => new
    {
        r.Id, obraboteno = r.Obraboteno.ToString("yyyy-MM-dd HH:mm"), r.Status, statusIme = Statusi.Ime(r.Status),
        tip = r.Polinja.Tip, tipIme = Tipovi.Ime(r.Polinja.Tip), r.Polinja.Broj, r.Polinja.Datum, r.Polinja.Izdavac,
        r.Polinja.Partner, iznos = r.Polinja.IznosVkupno, r.Polinja.Valuta, r.Tochnost, r.Strani, r.Zabeleshka,
        r.OriginalnoIme, imaPdf = r.Pateka is not null, r.DuplikatOd,
    };

    public static object Celo(DokumentRed r) => new
    {
        r.Id, obraboteno = r.Obraboteno.ToString("yyyy-MM-dd HH:mm:ss"), r.Status, statusIme = Statusi.Ime(r.Status),
        tipIme = Tipovi.Ime(r.Polinja.Tip), r.Polinja, r.Tochnost, r.Strani, r.Zabeleshka, r.OriginalnoIme, r.Izvor,
        r.LokalenModel, r.Sha256, r.DuplikatOd, arhiva = r.Pateka is null ? null : r.Pateka + ".pdf", imaPdf = r.Pateka is not null,
        r.Tekst,
    };
}

public partial class Program;
