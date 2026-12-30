using Dokumenti.Web.Ocr;
using Microsoft.Extensions.Options;

namespace Dokumenti.Web.Obrabotka;

/// <summary>„Топла папка“: скенерот (или мрежна папка) снима во inbox/. Новите фајлови одат на обработка,
/// потоа се преместуваат во inbox/_obraboteni или inbox/_greshki.</summary>
public sealed class SkenerPapka(Obrabotuvac obrabotuvac, IOptions<Opcii> opcii, ILogger<SkenerPapka> log) : BackgroundService
{
    readonly Opcii o = opcii.Value;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!o.SkenerPapkaVklucena) { log.LogInformation("Скенер-папката е исклучена."); return; }
        var inbox = Path.GetFullPath(o.Inbox);
        var gotovi = Path.Combine(inbox, "_obraboteni");
        var greshki = Path.Combine(inbox, "_greshki");
        foreach (var d in new[] { inbox, gotovi, greshki }) Directory.CreateDirectory(d);
        log.LogInformation("Ја следам скенер-папката {Papka} на секои {S} с.", inbox, o.InboxPollSekundi);

        var golemini = new Dictionary<string, long>(); // фајлот мора да не расте два прегледа по ред
        while (!stop.IsCancellationRequested)
        {
            try
            {
                foreach (var fajl in Directory.EnumerateFiles(inbox).Order(StringComparer.Ordinal))
                {
                    var ime = Path.GetFileName(fajl);
                    if (ime.StartsWith('.') || ime.StartsWith('~') || !OcrServis.Dozvoleni.Contains(Path.GetExtension(ime).ToLowerInvariant()))
                        continue;
                    var golemina = new FileInfo(fajl).Length;
                    if (golemina == 0 || !golemini.TryGetValue(fajl, out var prethodna) || prethodna != golemina)
                    {
                        golemini[fajl] = golemina;
                        continue;
                    }
                    golemini.Remove(fajl);
                    await Obraboti(fajl, ime, gotovi, greshki, stop);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception e) { log.LogError(e, "Грешка во скенер-папката"); }

            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, o.InboxPollSekundi)), stop).ContinueWith(_ => { });
        }
    }

    async Task Obraboti(string fajl, string ime, string gotovi, string greshki, CancellationToken stop)
    {
        var uspeh = false;
        try
        {
            var podatoci = await File.ReadAllBytesAsync(fajl, stop);
            var red = await obrabotuvac.Obraboti(podatoci, ime, "skener-papka", stop);
            log.LogInformation("Скенер-папка: {Ime} -> #{Id} ({Status})", ime, red.Id, red.Status);
            uspeh = true;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; } // останува за следниот старт
        catch (Exception e) { log.LogWarning("Скенер-папка: {Ime} не се обработи: {Poraka}", ime, e.Message); }

        var cel = Path.Combine(uspeh ? gotovi : greshki, ime);
        if (File.Exists(cel)) cel = Path.Combine(Path.GetDirectoryName(cel)!, $"{Path.GetFileNameWithoutExtension(ime)}_{DateTime.Now:yyyyMMddHHmmss}{Path.GetExtension(ime)}");
        try { File.Move(fajl, cel); }
        catch (IOException e) { log.LogWarning("Не можам да го преместам {Ime}: {Poraka}", ime, e.Message); }
    }
}
