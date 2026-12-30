using System.Diagnostics;

namespace Dokumenti.Web.Ocr;

/// <summary>Пушта надворешна алатка (tesseract, pdftoppm, convert) без shell, со аргументи како листа.</summary>
public static class Proces
{
    public static async Task<string> Pusti(string programa, IEnumerable<string> argumenti, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(programa)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in argumenti) psi.ArgumentList.Add(a);
        psi.Environment["OMP_THREAD_LIMIT"] = "1"; // tesseract е побрз и постабилен со една нишка по процес

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Не може да се стартува {programa}");
        var izlez = p.StandardOutput.ReadToEndAsync(ct);
        var greshka = p.StandardError.ReadToEndAsync(ct);
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* веќе завршил */ }
            throw;
        }
        var stdout = await izlez;
        var stderr = await greshka;
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"{programa}: {Skrati(stderr.Trim(), 500)}");
        return stdout;
    }

    static string Skrati(string s, int n) => s.Length <= n ? s : s[..n];
}
