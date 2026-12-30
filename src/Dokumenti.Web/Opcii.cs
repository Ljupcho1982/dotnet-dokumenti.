namespace Dokumenti.Web;

/// <summary>Поставки. Се читаат од appsettings.json или од променливи на околина
/// (на пр. Dokumenti__PragTochnost=75, Dokumenti__Ollama__Url=http://ollama:11434).</summary>
public sealed class Opcii
{
    /// <summary>Корен на работните папки: inbox, arhiva, pregled, indeks, baza.</summary>
    public string KorenPodatoci { get; set; } = "data";
    public string OcrJazici { get; set; } = "mkd+eng";
    /// <summary>Втор премин само со кирилица. Празно = исклучено.</summary>
    public string OcrJaziciAlt { get; set; } = "mkd";
    public int Dpi { get; set; } = 300;
    /// <summary>Под оваа OCR точност (%) документот оди на проверка.</summary>
    public double PragTochnost { get; set; } = 70;
    public bool SkenerPapkaVklucena { get; set; } = true;
    public int InboxPollSekundi { get; set; } = 5;
    public int MaxMegabajti { get; set; } = 64;
    /// <summary>Ако е поставена, веб-страницата и API бараат лозинка (корисник: било кој).</summary>
    public string? Lozinka { get; set; }
    public OllamaOpcii Ollama { get; set; } = new();

    public string Inbox => Path.Combine(KorenPodatoci, "inbox");
    public string Arhiva => Path.Combine(KorenPodatoci, "arhiva");
    public string Pregled => Path.Combine(KorenPodatoci, "pregled");
    public string Indeks => Path.Combine(KorenPodatoci, "indeks");
    public string BazaPateka => Path.Combine(KorenPodatoci, "baza", "dokumenti.db");
}

public sealed class OllamaOpcii
{
    /// <summary>На пр. http://ollama:11434. Празно = без локален модел.</summary>
    public string? Url { get; set; }
    public string Model { get; set; } = "qwen2.5:3b";
    public int TimeoutSekundi { get; set; } = 120;
}
