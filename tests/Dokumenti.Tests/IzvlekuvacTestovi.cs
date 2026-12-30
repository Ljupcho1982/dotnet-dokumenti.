using Dokumenti.Web.Arhiva;
using Dokumenti.Web.Izvlekuvanje;
using Dokumenti.Web.Ocr;

namespace Dokumenti.Tests;

/// <summary>Правилата врз OCR текстот од измислените примероци (истиот текст што го даде n8n верзијата).
/// Очекуваните вредности се од индексот на n8n верзијата, за да се потврди дека пренесувањето е верно.</summary>
public class IzvlekuvacTestovi
{
    static readonly DateTime Sega = new(2026, 12, 29, 21, 0, 0, DateTimeKind.Local);
    static string Primer(string ime) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Primeri", ime + ".txt"));
    static RezultatIzvlekuvanje Izv(string tekst, string alt = "", double tochnost = 95, string ime = "x.png", Polinja? model = null) =>
        Izvlekuvac.Izvlechi(tekst, alt, tochnost, ime, model, 70, Sega);

    [Fact]
    public void Faktura_site_polinja()
    {
        var r = Izv(Primer("faktura"), alt: "ДДВ 18%: 3.955,50");
        var f = r.Polinja;
        Assert.Equal("faktura", f.Tip);
        Assert.Equal("0457/2026", f.Broj);
        Assert.Equal("2026-12-14", f.Datum);
        Assert.Equal("2027-01-13", f.RokPlakjanje);
        Assert.Equal("Тест Трејд ДООЕЛ Кавадарци", f.Izdavac);
        Assert.Equal("MK4012345678901", f.EdbIzdavac);
        Assert.Equal("7654321", f.Embs);
        Assert.Equal("Пример Маркет ДОО Скопје", f.Partner);
        Assert.Equal("MK4030000000002", f.EdbPartner);
        Assert.Equal(25930.50m, f.IznosVkupno);
        Assert.Equal(3955.50m, f.Ddv);
        Assert.Equal("MKD", f.Valuta);
        Assert.Equal(Statusi.Arhivirano, r.Status);
        Assert.Equal("arhiva/2026/faktura/2026-12-14_faktura_0457-2026_test-trejd-dooel-kavadarci", r.RelativnaPateka);
    }

    [Fact]
    public void Ispratnica()
    {
        var r = Izv(Primer("ispratnica"));
        Assert.Equal("ispratnica", r.Polinja.Tip);
        Assert.Equal("ИС-1182", r.Polinja.Broj);
        Assert.Equal("2026-12-03", r.Polinja.Datum);
        Assert.Equal("Агро Пример ДООЕЛ Неготино", r.Polinja.Izdavac);
        Assert.Equal("Винарија Тестово ДОО Кавадарци", r.Polinja.Partner);
        Assert.Equal("arhiva/2026/ispratnica/2026-12-03_ispratnica_is-1182_agro-primer-dooel-negotino", r.RelativnaPateka);
    }

    [Fact]
    public void Dogovor()
    {
        var r = Izv(Primer("dogovor"));
        Assert.Equal("dogovor", r.Polinja.Tip);
        Assert.Equal("12-345/2026", r.Polinja.Broj);
        Assert.Equal("2026-12-01", r.Polinja.Datum);
        Assert.Equal("Пример Софтвер ДОО Скопје", r.Polinja.Izdavac);
        Assert.Equal("Марко Примеровски од Битола", r.Polinja.Partner);
        Assert.Equal(60000m, r.Polinja.IznosVkupno);
        Assert.Equal(Statusi.Arhivirano, r.Status);
    }

    [Fact]
    public void Baranje()
    {
        var r = Izv(Primer("baranje"));
        Assert.Equal("baranje", r.Polinja.Tip);
        Assert.Equal("2026-12-10", r.Polinja.Datum);
        Assert.Equal("Тест Трејд ДООЕЛ Кавадарци", r.Polinja.Izdavac);
        Assert.Equal("Елена Тестовска", r.Polinja.Lice);
    }

    [Fact]
    public void Losh_sken_odi_na_proverka()
    {
        var r = Izv("", tochnost: 0, ime: "losh_sken.jpg");
        Assert.Equal(Statusi.ZaProverka, r.Status);
        Assert.Contains("ниска OCR точност (0%)", r.Zabeleshka);
        Assert.Contains("речиси нема текст", r.Zabeleshka);
        Assert.StartsWith("pregled/20261229T", r.RelativnaPateka);
        Assert.EndsWith("_losh-sken-jpg", r.RelativnaPateka);
    }

    [Fact]
    public void Faktura_bez_iznos_odi_na_proverka()
    {
        var r = Izv("ФАКТУРА бр. 12/2026\nИздавач: Фирма ДОО Скопје\nДатум: 01.12.2026\nнешто текст за да има доволно знаци тука");
        Assert.Equal(Statusi.ZaProverka, r.Status);
        Assert.Contains("недостасува: iznos_vkupno", r.Zabeleshka);
    }

    [Fact]
    public void Modelot_popolnuva_samo_prazni_polinja()
    {
        var model = new Polinja { Broj = "ДРУГ-1", Lice = "Ана", IznosVkupno = 5m, Opis = "Кратко", Datum = "2026-01-02" };
        var r = Izv(Primer("ispratnica"), model: model);
        Assert.Equal("ИС-1182", r.Polinja.Broj);    // правилата имаат предност
        Assert.Equal("2026-12-03", r.Polinja.Datum);
        Assert.Equal("Ана", r.Polinja.Lice);        // празно -> од моделот
        Assert.Equal(5m, r.Polinja.IznosVkupno);
        Assert.Equal("Кратко", r.Polinja.Opis);
    }

    [Fact]
    public void Model_ne_moze_da_izmisli_tip()
    {
        var r = Izv("Некој текст без тип на документ, доволно долг за проверката 01.02.2026", model: new Polinja { Tip = "../../etc" });
        Assert.Equal("drugo", r.Polinja.Tip);
    }

    [Theory]
    [InlineData("25.930,50", 25930.50)]
    [InlineData("25,930.50", 25930.50)]
    [InlineData("60.000,00", 60000.00)]
    [InlineData("1 234,5", 1234.5)]
    [InlineData("12.50", 12.50)]
    public void Broj_mk_i_en(string vlez, double ochekuvano) => Assert.Equal((decimal)ochekuvano, Izvlekuvac.Broj(vlez));

    [Theory]
    [InlineData("14.12.2026", "2026-12-14")]
    [InlineData("1/2/2026", "2026-02-01")]
    [InlineData("нема", "")]
    public void IsoDatum(string vlez, string ochekuvano) => Assert.Equal(ochekuvano, Izvlekuvac.IsoDatum(vlez));

    [Fact]
    public void Slug_latinica() => Assert.Equal("dzhezve-gjevgjelija-kjoshe", Izvlekuvac.Slug("Џезве  Ѓевѓелија, Ќоше!", 40));

    [Fact]
    public void Pateka_ne_izleguva_od_arhivata()
    {
        var f = new Polinja { Tip = "faktura", Broj = "../../../etc/passwd", Izdavac = "..\\..\\win", Datum = "../../x" };
        var p = Izvlekuvac.PatekaArhiva(f, Sega);
        Assert.DoesNotContain("..", p);
        Assert.Matches("^arhiva/2026/faktura/[a-z0-9_-]+$", p);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("вин", "\"вин\"*")]
    [InlineData("\"OR* NEAR(", "\"OR\"* \"NEAR\"*")]
    [InlineData("ИС-1182", "\"ИС1182\"*")]
    public void Fts_upit_bez_operatori(string? q, string? ochekuvano) => Assert.Equal(ochekuvano, Baza.FtsUpit(q));

    [Fact]
    public void Doverba_po_strana()
    {
        var tsv = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
                  "5\t1\t1\t1\t1\t1\t0\t0\t1\t1\t90\tа\n5\t1\t1\t1\t1\t2\t0\t0\t1\t1\t80\tб\n" +
                  "4\t1\t1\t1\t1\t0\t0\t0\t1\t1\t-1\t\n5\t2\t1\t1\t1\t1\t0\t0\t1\t1\t60\tв\n";
        Assert.Equal(72.5, OcrServis.Doverba(tsv)); // (85 + 60) / 2
        Assert.Equal(0, OcrServis.Doverba("level\n"));
    }

    [Fact]
    public void Spoi_strani() => Assert.Equal("а\n\f\nб", OcrServis.Spoi("а\n\fб\n\f"));

    [Fact]
    public void Model_json_tolerantno()
    {
        var p = LokalenModel.Protolkuvaj("""{"tip_dokument":"Faktura","broj":"7","iznos_vkupno":"1.200,00","ddv":216,"kratok_opis":"x"}""")!;
        Assert.Equal("faktura", p.Tip);
        Assert.Equal(1200m, p.IznosVkupno);
        Assert.Equal(216m, p.Ddv);
        Assert.Null(LokalenModel.Protolkuvaj("не е json"));
        Assert.Null(LokalenModel.Protolkuvaj("[1,2]"));
    }
}
