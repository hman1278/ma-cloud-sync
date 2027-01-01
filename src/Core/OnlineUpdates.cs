using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MACloudSync.Core;

/// <param name="Url">Where to download it, or null when the project only says that the version exists.</param>
public record OnlineVersion(Version Version, string? Url, string Sha256);

/// <summary>Looks for new versions in a public GitHub project: a published release, or else the version number in its code.</summary>
public partial class OnlineUpdates(HttpClient http)
{
    [GeneratedRegex(@"^(?:https?://github\.com/)?([A-Za-z0-9-]+/[A-Za-z0-9._-]+?)(?:\.git)?/?$")]
    private static partial Regex Project();

    /// <summary>Turns "owner/name" or a pasted github.com link into "owner/name", or null.</summary>
    public static string? ParseProject(string text) => Project().Match(text.Trim()) is { Success: true } m ? m.Groups[1].Value : null;

    public static HttpClient NewClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("MACloudSync");
        return c;
    }

    public async Task<OnlineVersion?> Latest(string project)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            if (await InFiles(project, timeout.Token) is { } own) return own;
            using var r = await http.GetAsync($"https://api.github.com/repos/{project}/releases/latest", timeout.Token);
            if (r.StatusCode == HttpStatusCode.NotFound) return await InCode(project, timeout.Token);
            if (!r.IsSuccessStatusCode) throw new IOException($"GitHub answered with error {(int)r.StatusCode}. Try again later.");
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(timeout.Token));
            if (!Version.TryParse(doc.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v'), out var v)) return null;
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
                if (a.GetProperty("name").GetString()!.EndsWith(UpdateFile.Extension) && a.TryGetProperty("digest", out var d) && d.GetString() is { } digest && digest.StartsWith("sha256:"))
                    return new(new(v.Major, v.Minor, Math.Max(0, v.Build)), a.GetProperty("browser_download_url").GetString()!, digest[7..].ToLowerInvariant());
            return null;
        }
        catch (HttpRequestException e) { throw new IOException("Cannot reach GitHub. " + e.Message); }
        catch (OperationCanceledException) { throw new IOException("GitHub did not answer in time."); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new IOException("GitHub sent an unexpected answer."); }
    }

    /// <summary>The project keeps its newest update file in its "update" folder, and latest.txt says "version sha256". Null when it has none.</summary>
    async Task<OnlineVersion?> InFiles(string project, CancellationToken ct)
    {
        var folder = $"https://raw.githubusercontent.com/{project}/HEAD/update/";
        using var r = await http.GetAsync(folder + "latest.txt", ct);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        if (!r.IsSuccessStatusCode) throw new IOException($"GitHub answered with error {(int)r.StatusCode}. Try again later.");
        var m = LatestLine().Match(await r.Content.ReadAsStringAsync(ct));
        return m.Success ? new(Version.Parse(m.Groups[1].Value), $"{folder}MACloudSync-{m.Groups[1].Value}{UpdateFile.Extension}", m.Groups[2].Value)
            : throw new IOException("GitHub sent an unexpected answer.");
    }

    [GeneratedRegex(@"^(\d{1,5}\.\d{1,5}\.\d{1,5}) ([0-9a-f]{64})\s*$")]
    private static partial Regex LatestLine();

    async Task<OnlineVersion> InCode(string project, CancellationToken ct)
    {
        using var r = await http.GetAsync($"https://raw.githubusercontent.com/{project}/HEAD/src/App/App.csproj", ct);
        if (r.StatusCode == HttpStatusCode.NotFound) throw new IOException($"{project} was not found, or it is not public.");
        if (!r.IsSuccessStatusCode) throw new IOException($"GitHub answered with error {(int)r.StatusCode}. Try again later.");
        var m = CodeVersion().Match(await r.Content.ReadAsStringAsync(ct));
        return m.Success ? new(Version.Parse(m.Groups[1].Value), null, "") : throw new IOException($"{project} does not say which version it is.");
    }

    [GeneratedRegex(@"<Version>(\d{1,5}\.\d{1,5}\.\d{1,5})</Version>")]
    private static partial Regex CodeVersion();

    /// <summary>Downloads a version and checks that it is exactly the published file.</summary>
    public async Task<string> Download(OnlineVersion v, Action<int> percent)
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("macloudsync").FullName, "MACloudSync" + UpdateFile.Extension);
        try
        {
            using var r = await http.GetAsync(v.Url, HttpCompletionOption.ResponseHeadersRead);
            r.EnsureSuccessStatusCode();
            await using (var from = await r.Content.ReadAsStreamAsync())
            await using (var to = File.Create(file))
            {
                var buf = new byte[1 << 17];
                long done = 0, total = r.Content.Headers.ContentLength ?? 0;
                int n, last = -1;
                while ((n = await from.ReadAsync(buf)) > 0)
                {
                    await to.WriteAsync(buf.AsMemory(0, n));
                    done += n;
                    if (total > 0 && (int)(done * 100 / total) is var p && p != last) percent(last = p);
                }
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { throw new IOException("The download stopped. " + e.Message); }
        if (Library.HashFile(file) != v.Sha256) { File.Delete(file); throw new IOException("The download was damaged, so it was not installed. Try again."); }
        return file;
    }
}
