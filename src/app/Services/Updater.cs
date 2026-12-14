using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Redline.Services;

// Name is the tag without the "v", as the release shows it.
public sealed record UpdateInfo(Version Version, string Name, string Notes, string PageUrl, string? SetupUrl,
    string? SumsUrl, string SetupName);

// Updates from GitHub Releases. Only published releases count: the
// "latest release" endpoint skips drafts and pre-releases, and the
// development builds from Actions are not releases at all, so they are
// never offered. A build of the version itself (0.1.0-abc1234) compares as
// 0.1.0.
//
// Installing: download the setup and SHA256SUMS.txt from the release,
// check the hash, run the setup silently with /UPDATE=1 (which makes it
// start the service and the app again) and quit. A release missing either
// file only gets a link to its page.
public static class Updater
{
    private const string LatestUrl = "https://api.github.com/repos/menorziin/Redline/releases/latest";
    private const string ReleasesPrefix = "https://github.com/menorziin/Redline/releases/";

    // Before Http: static fields start in the order they're written, and
    // the client's User-Agent needs this.
    public static Version Current { get; } = ReadCurrent();

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        // GitHub's API refuses requests without a User-Agent.
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Redline/{Current}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    private static Version ReadCurrent()
    {
        string v = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        v = v.Split('+', '-')[0];
        return Version.TryParse(v, out var parsed) ? parsed : new Version(0, 0, 0);
    }

    // Null when this is the newest release.
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancel = default)
    {
        using var response = await Http.GetAsync(LatestUrl, cancel);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
        var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            return null;
        string name = (root.GetProperty("tag_name").GetString() ?? "").TrimStart('v');
        if (!Version.TryParse(name, out var latest) || Normalize(latest) <= Normalize(Current))
            return null;

        string setupName = $"Redline-{name}-setup.exe";
        string? setupUrl = null, sumsUrl = null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            string file = asset.GetProperty("name").GetString() ?? "";
            string url = asset.GetProperty("browser_download_url").GetString() ?? "";
            // Downloads only from this repository's releases.
            if (!url.StartsWith(ReleasesPrefix, StringComparison.Ordinal))
                continue;
            if (file == setupName)
                setupUrl = url;
            else if (file == "SHA256SUMS.txt")
                sumsUrl = url;
        }
        string page = root.GetProperty("html_url").GetString() ?? ReleasesPrefix + "latest";
        string notes = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
        return new UpdateInfo(latest, name, notes, page, setupUrl, sumsUrl, setupName);
    }

    // 0.2 and 0.2.0 are the same version; Version says 0.2 < 0.2.0.
    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    // Release notes are Markdown; the app shows them as plain text, so the
    // marks that would show up as symbols are taken out.
    // Release notes can mark their parts by language with HTML comments,
    // which GitHub doesn't show: a line "<!-- en -->", "<!-- pt-BR -->" or
    // "<!-- all -->" starts a part. Only the parts in the app's language
    // (by its first two letters) and the shared ones are kept; notes with
    // no marks are shown whole.
    public static string NotesFor(string markdown, string language)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        if (!lines.Any(IsLanguageMark))
            return markdown;
        string want = language.Split('-')[0];
        var kept = new List<string>();
        bool keep = true, found = false;
        foreach (string line in lines)
        {
            if (IsLanguageMark(line))
            {
                string tag = line.Trim()[4..^3].Trim();
                bool mine = tag.Split('-')[0].Equals(want, StringComparison.OrdinalIgnoreCase);
                found |= mine;
                keep = tag == "all" || mine;
                continue;
            }
            if (keep)
                kept.Add(line);
        }
        // A language the notes don't have: show them all rather than half.
        return found ? string.Join('\n', kept) : markdown;
    }

    // "<!-- en -->", "<!-- pt-BR -->" or "<!-- all -->"; other comments are
    // left alone.
    private static bool IsLanguageMark(string line)
    {
        string s = line.Trim();
        return s.StartsWith("<!--") && s.EndsWith("-->") && s.Length > 7 &&
               System.Text.RegularExpressions.Regex.IsMatch(s[4..^3].Trim(), "^(all|[a-z]{2}(-[A-Z]{2})?)$");
    }

    public static string PlainNotes(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            string s = line.TrimEnd();
            if (s.TrimStart().StartsWith("<!--") && s.EndsWith("-->"))
                return ""; // comments, the language marks among them
            if (s.StartsWith('#'))
                s = s.TrimStart('#').TrimStart();
            else if (s.StartsWith("- "))
                s = "• " + s[2..];
            return s.Replace("**", "").Replace("`", "").Replace("*", "");
        });
        // Taking out the other language can leave blank lines in a row.
        return System.Text.RegularExpressions.Regex.Replace(string.Join('\n', lines), "\n{3,}", "\n\n").Trim();
    }

    // Downloads, checks and starts the setup. The caller quits the app
    // right after, so the setup can replace its files.
    public static async Task DownloadAndRunAsync(UpdateInfo info, IProgress<double> progress, CancellationToken cancel = default)
    {
        if (info.SetupUrl is null || info.SumsUrl is null)
            throw new InvalidOperationException("The release has no installer or checksum file.");

        string sums = await Http.GetStringAsync(info.SumsUrl, cancel);
        string expected = sums.Split('\n')
            .Select(line => line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1].Trim().TrimStart('*') == info.SetupName)
            .Select(parts => parts[0].ToLowerInvariant())
            .FirstOrDefault() ?? throw new InvalidOperationException("The checksum file does not list the installer.");

        string dir = Path.Combine(Path.GetTempPath(), "Redline-update");
        Directory.CreateDirectory(dir);
        // Setups left by earlier updates.
        foreach (string old in Directory.EnumerateFiles(dir, "Redline-*-setup.exe"))
        {
            try { File.Delete(old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        string path = Path.Combine(dir, info.SetupName);

        using (var response = await Http.GetAsync(info.SetupUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var file = File.Create(path);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), cancel);
                done += read;
                if (total > 0)
                    progress.Report((double)done / total.Value);
            }
        }

        string actual;
        await using (var check = File.OpenRead(path))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(check, cancel)).ToLowerInvariant();
        if (actual != expected)
        {
            File.Delete(path);
            Log.Warn($"update: checksum mismatch for {info.SetupName}");
            throw new InvalidDataException("The downloaded installer does not match the published checksum.");
        }

        Log.Info($"update: starting {info.SetupName}");
        // /UPDATE=1: the setup starts the service and the app again when done.
        Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /UPDATE=1")
        {
            UseShellExecute = true,
        });
    }

    // The newest release found this session, if newer than this build.
    public static UpdateInfo? Pending { get; private set; }

    // Whether a check finished this session.
    public static bool Checked { get; private set; }

    // Checks and remembers the result. The day starts counting only when
    // nothing new was found, so a pending update keeps showing at every
    // launch until it's installed.
    public static async Task<UpdateInfo?> CheckNowAsync(CancellationToken cancel = default)
    {
        Pending = await CheckAsync(cancel);
        Checked = true;
        if (Pending is { } p)
        {
            Log.Info($"update: {p.Name} available (running {Current})");
        }
        else
        {
            AppSettings.Current.LastUpdateCheck = DateTime.UtcNow;
            AppSettings.Save();
        }
        return Pending;
    }

    // Whether the automatic check is due: at most once a day.
    public static bool AutoCheckDue =>
        AppSettings.Current.UpdateCheck &&
        (AppSettings.Current.LastUpdateCheck is not { } last || DateTime.UtcNow - last > TimeSpan.FromDays(1));
}
