using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Dokumenti.Tests;

/// <summary>Цел тек низ вистинскиот сервер: прикачување -> OCR -> архива -> индекс -> рачна проверка.
/// Бара tesseract (со mkd), pdftoppm и ImageMagick на машината; ако ги нема, тестот се прескокнува.</summary>
public class CelTekTestovi : IDisposable
{
    readonly string podatoci = Directory.CreateTempSubdirectory("dok-test-").FullName;
    readonly WebApplicationFactory<Program> fabrika;

    public CelTekTestovi()
    {
        fabrika = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Dokumenti:KorenPodatoci", podatoci);
            b.UseSetting("Dokumenti:SkenerPapkaVklucena", "true");
            b.UseSetting("Dokumenti:InboxPollSekundi", "1");
        });
    }

    static bool ImaAlatki() =>
        new[] { "tesseract", "pdftoppm", "convert" }.All(a =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => File.Exists(Path.Combine(d, a))));

    static string Primer(string ime) => Path.Combine(AppContext.BaseDirectory, "samples", ime);

    async Task<JsonElement> Prikaci(HttpClient c, string ime)
    {
        using var forma = new MultipartFormDataContent();
        var sodrzina = new ByteArrayContent(await File.ReadAllBytesAsync(Primer(ime)));
        sodrzina.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        forma.Add(sodrzina, "file", ime);
        var odg = await c.PostAsync("/api/dokumenti", forma);
        Assert.Equal(HttpStatusCode.OK, odg.StatusCode);
        var niza = await odg.Content.ReadFromJsonAsync<JsonElement>();
        return niza[0];
    }

    [Fact]
    public async Task Primeroci_arhiva_indeks_i_proverka()
    {
        if (!ImaAlatki()) return;
        var c = fabrika.CreateClient();

        var faktura = await Prikaci(c, "faktura_0457.png");
        Assert.True(faktura.GetProperty("ok").GetBoolean());
        var d = faktura.GetProperty("dokument");
        Assert.Equal("arhivirano", d.GetProperty("status").GetString());
        Assert.Equal("0457/2026", d.GetProperty("broj").GetString());
        Assert.Equal(25930.50m, d.GetProperty("iznos").GetDecimal());

        var dogovor = (await Prikaci(c, "dogovor_12-345.pdf")).GetProperty("dokument");
        Assert.Equal(2, dogovor.GetProperty("strani").GetInt32());
        Assert.Equal("dogovor", dogovor.GetProperty("tip").GetString());

        var losh = (await Prikaci(c, "losh_sken.jpg")).GetProperty("dokument");
        Assert.Equal("za_proverka", losh.GetProperty("status").GetString());

        var dup = (await Prikaci(c, "faktura_0457.png")).GetProperty("dokument");
        Assert.Equal("duplikat", dup.GetProperty("status").GetString());
        Assert.Equal(d.GetProperty("id").GetInt64(), dup.GetProperty("duplikatOd").GetInt64());

        // неподдржан формат -> јасна грешка, без ред во индексот
        using (var forma = new MultipartFormDataContent { { new StringContent("здраво"), "file", "beleshka.docx" } })
        {
            var greshka = (await (await c.PostAsync("/api/dokumenti", forma)).Content.ReadFromJsonAsync<JsonElement>())[0];
            Assert.False(greshka.GetProperty("ok").GetBoolean());
            Assert.Contains("Неподдржан", greshka.GetProperty("greshka").GetString());
        }

        // пребарлив PDF е зачуван во архивата
        var pdf = Path.Combine(podatoci, "arhiva", "2026", "faktura", "2026-12-14_faktura_0457-2026_test-trejd-dooel-kavadarci.pdf");
        Assert.True(File.Exists(pdf));
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(pdf), 0, 4));

        // пребарување низ целиот текст (кирилица)
        var najdeni = await c.GetFromJsonAsync<JsonElement>("/api/dokumenti?q=" + Uri.EscapeDataString("хартија"));
        Assert.Equal(1, najdeni.GetProperty("vkupno").GetInt32());

        // рачна проверка: лошиот скен се пополнува и оди во архивата
        var id = losh.GetProperty("id").GetInt64();
        var izmena = new
        {
            polinja = new { tip = "faktura", broj = "0457/2026", datum = "2026-12-14", izdavac = "Тест Трејд ДООЕЛ Кавадарци", iznos_vkupno = 25930.50m, valuta = "MKD" },
            odobri = true,
        };
        var odg = await c.PutAsJsonAsync($"/api/dokumenti/{id}", izmena);
        Assert.Equal(HttpStatusCode.OK, odg.StatusCode);
        var odobren = await odg.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("arhivirano", odobren.GetProperty("status").GetString());
        Assert.EndsWith("test-trejd-dooel-kavadarci-2.pdf", odobren.GetProperty("arhiva").GetString()); // името било зафатено
        Assert.Empty(Directory.GetFiles(Path.Combine(podatoci, "pregled")));

        // лош датум се одбива
        var lose = await c.PutAsJsonAsync($"/api/dokumenti/{id}", new { polinja = new { tip = "faktura", datum = "14.12.2026" }, odobri = false });
        Assert.Equal(HttpStatusCode.BadRequest, lose.StatusCode);

        // Excel индексот се отвора и ги има сите редови
        var xlsx = await c.GetByteArrayAsync("/api/indeks.xlsx");
        using var wb = new XLWorkbook(new MemoryStream(xlsx));
        var ws = wb.Worksheet(1);
        Assert.Equal("ид", ws.Cell(1, 1).GetString());
        Assert.Equal(5, ws.LastRowUsed()!.RowNumber()); // наслов + 4 документи
        Assert.True(File.Exists(Path.Combine(podatoci, "indeks", "indeks.xlsx")));
        var csv = await File.ReadAllTextAsync(Path.Combine(podatoci, "indeks", "indeks.csv"));
        Assert.Contains("\"25930,50\"", csv);

        // скенер-папка
        File.Copy(Primer("ispratnica_1182.jpg"), Path.Combine(podatoci, "inbox", "ispratnica_1182.jpg"));
        var obraboten = Path.Combine(podatoci, "inbox", "_obraboteni", "ispratnica_1182.jpg");
        for (int i = 0; i < 120 && !File.Exists(obraboten); i++) await Task.Delay(500);
        Assert.True(File.Exists(obraboten));
        var lista = await c.GetFromJsonAsync<JsonElement>("/api/dokumenti?tip=ispratnica");
        Assert.Equal("skener-papka", (await c.GetFromJsonAsync<JsonElement>($"/api/dokumenti/{lista.GetProperty("redovi")[0].GetProperty("id").GetInt64()}")).GetProperty("izvor").GetString());
    }

    [Fact]
    public async Task Lozinka_shtiti_se_osven_zdravje()
    {
        using var f = fabrika.WithWebHostBuilder(b => b.UseSetting("Dokumenti:Lozinka", "tajna123"));
        var c = f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/dokumenti")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/")).StatusCode);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String("x:tajna123"u8.ToArray()));
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/dokumenti")).StatusCode);
    }

    public void Dispose()
    {
        fabrika.Dispose();
        try { Directory.Delete(podatoci, true); } catch { }
    }
}
