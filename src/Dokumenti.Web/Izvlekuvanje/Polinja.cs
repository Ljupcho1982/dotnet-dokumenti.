using System.Text.Json.Serialization;

namespace Dokumenti.Web.Izvlekuvanje;

/// <summary>Полињата што се вадат од документот. Имињата на JSON се исти како во n8n верзијата.</summary>
public sealed class Polinja
{
    [JsonPropertyName("tip")] public string Tip { get; set; } = "drugo";
    [JsonPropertyName("broj")] public string Broj { get; set; } = "";
    [JsonPropertyName("datum")] public string Datum { get; set; } = "";
    [JsonPropertyName("rok_plakjanje")] public string RokPlakjanje { get; set; } = "";
    [JsonPropertyName("izdavac")] public string Izdavac { get; set; } = "";
    [JsonPropertyName("edb_izdavac")] public string EdbIzdavac { get; set; } = "";
    [JsonPropertyName("embs")] public string Embs { get; set; } = "";
    [JsonPropertyName("partner")] public string Partner { get; set; } = "";
    [JsonPropertyName("edb_partner")] public string EdbPartner { get; set; } = "";
    [JsonPropertyName("iznos_vkupno")] public decimal? IznosVkupno { get; set; }
    [JsonPropertyName("ddv")] public decimal? Ddv { get; set; }
    [JsonPropertyName("valuta")] public string Valuta { get; set; } = "";
    [JsonPropertyName("lice")] public string Lice { get; set; } = "";
    [JsonPropertyName("naslov")] public string Naslov { get; set; } = "";
    [JsonPropertyName("opis")] public string Opis { get; set; } = "";

    public Polinja Kopija() => (Polinja)MemberwiseClone();
}

public static class Tipovi
{
    /// <summary>Клуч (во патеката) -> име за прикажување. Нов тип се додава и во Izvlekuvac.TipoviPravila.</summary>
    public static readonly IReadOnlyDictionary<string, string> Iminja = new Dictionary<string, string>
    {
        ["faktura"] = "фактура", ["ispratnica"] = "испратница", ["dogovor"] = "договор", ["ponuda"] = "понуда",
        ["reshenie"] = "решение", ["baranje"] = "барање", ["potvrda"] = "потврда", ["drugo"] = "друго",
    };

    public static string Ime(string kluc) => Iminja.TryGetValue(kluc, out var i) ? i : kluc;
}

public static class Statusi
{
    public const string Arhivirano = "arhivirano";
    public const string ZaProverka = "za_proverka";
    public const string Duplikat = "duplikat";
    public const string Greshka = "greshka";

    public static string Ime(string s) => s switch
    {
        Arhivirano => "архивирано", ZaProverka => "за проверка", Duplikat => "дупликат", Greshka => "грешка", _ => s,
    };
}
