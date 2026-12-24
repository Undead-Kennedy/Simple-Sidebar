using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace SimpleSidebar;

/// <summary>Atualização a partir das releases do GitHub: consulta, baixa, confere o hash e troca o executável.</summary>
internal static class Updater
{
    const string LatestUrl = "https://api.github.com/repos/Undead-Kennedy/Simple-Sidebar/releases/latest";
    const string AssetName = "Simple-Sidebar.exe";

    public sealed record Release(Version Version, string Url, string Sha256);

    public static Version Current
    {
        get
        {
            var v = typeof(Updater).Assembly.GetName().Version!;
            return new Version(v.Major, v.Minor, v.Build);
        }
    }

    /// <summary>Só o .exe único publicado pode ser trocado; na compilação de desenvolvimento há um .dll ao lado.</summary>
    public static bool CanSelfUpdate => !File.Exists(Path.Combine(AppContext.BaseDirectory, "Simple-Sidebar.dll"));

    static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Simple-Sidebar");   // a API do GitHub exige
        return http;
    }

    /// <summary>A release mais recente, se for mais nova que esta versão; senão, null.</summary>
    public static async Task<Release?> Check()
    {
        using var http = Client();
        using var response = await http.GetAsync(LatestUrl);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;   // nenhuma release ainda
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        if (!Version.TryParse(root.GetProperty("tag_name").GetString()!.TrimStart('v'), out var v)) return null;
        var version = new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        if (version <= Current) return null;

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName) continue;
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            if (digest == null || !digest.StartsWith("sha256:"))
                throw new InvalidDataException("A versão publicada não informa o hash do arquivo.");
            return new Release(version, asset.GetProperty("browser_download_url").GetString()!, digest[7..]);
        }
        return null;   // release ainda sem o executável
    }

    /// <summary>Baixa a versão e a coloca no lugar do executável atual, que fica como .old até o próximo início.</summary>
    public static async Task Install(Release release)
    {
        using var http = Client();
        var data = await http.GetByteArrayAsync(release.Url);
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O arquivo baixado não confere com o publicado.");

        var exe = Environment.ProcessPath!;
        await File.WriteAllBytesAsync(exe + ".new", data);
        File.Move(exe, exe + ".old", true);   // o Windows deixa renomear um .exe em uso, mas não sobrescrever
        try { File.Move(exe + ".new", exe); }
        catch
        {
            File.Move(exe + ".old", exe);
            throw;
        }
    }

    public static void Restart()
    {
        App.ReleaseInstance();   // senão a nova cópia acha que já há uma aberta
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });
    }

    /// <summary>Apaga a versão anterior; a cópia antiga pode levar um instante para terminar de fechar.</summary>
    public static async Task CleanUp()
    {
        var old = Environment.ProcessPath + ".old";
        for (int i = 0; i < 10 && File.Exists(old); i++)
        {
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(500); }
        }
    }
}
