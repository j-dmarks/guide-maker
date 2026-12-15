using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GuideMaker.Updates;

/// <summary>A published version of Guide Maker: GitHub's "latest release".</summary>
public sealed record ReleaseInfo(
    Version Version, string Tag, string Title, string Notes, string PageUrl, DateTimeOffset? Published,
    string? DownloadUrl, long Size, string? Sha256);

/// <summary>Checking for or installing an update failed. The message is written to be shown to the user.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Checks GitHub for a newer Guide Maker and puts it in place of the running exe.
/// <para>
/// Windows won't let a running exe be overwritten, but it can be renamed. So the update is downloaded next to
/// the exe, the running GuideMaker.exe is renamed to GuideMaker.exe.1.old, and the download takes its name.
/// The new version is used from the next start; the old file is deleted at a later start, once nobody is
/// running it any more. On a shared drive, people who have the old version open carry on unaffected.
/// </para>
/// <para>
/// That relies on the exe unpacking itself and running from the unpacked copy (IncludeAllContentForSelfExtract
/// in GuideMaker.csproj). Versions before 1.1.1 read their code from the exe as they went, so they crash the
/// first time they need more of it after the exe has been renamed: just after installing, in the copy doing it.
/// </para>
/// </summary>
public static class UpdateService
{
    public const string Repository = "j-dmarks/guide-maker";
    public const string AssetName = "GuideMaker.exe";
    public const string ProductName = "Guide Maker";
    public static string RepositoryPage => $"https://github.com/{Repository}";
    public static string ReleasesPage => $"https://github.com/{Repository}/releases";

    /// <summary>GitHub's API. Tests point this at a local server.</summary>
    public static string ApiBase { get; set; } = "https://api.github.com";

    /// <summary>This copy's version, from &lt;Version&gt; in GuideMaker.csproj. Tests change it.</summary>
    public static Version CurrentVersion { get; set; } =
        Normalize(typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>
    /// The exe that "Update now" replaces: the running exe when it's a published single file, otherwise null
    /// (a development build in bin\Debug is several files and isn't replaced). Tests set it.
    /// </summary>
    public static string? InstallTarget { get; set; } = DefaultInstallTarget();

    private static readonly HttpClient Http = CreateClient();

    public static string Format(Version v) => v.ToString();

    /// <summary>"v1.2.0", "1.2" or "1.2.0.0" as a version; anything after a '-' or '+' (as in 1.2.0-beta) is ignored.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string t = text.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) t = t[..cut];
        return Version.TryParse(t, out var v) ? Normalize(v) : null;
    }

    /// <summary>Three parts (1.2.0), or four when the fourth isn't zero.</summary>
    private static Version Normalize(Version v) =>
        v.Revision > 0 ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0), v.Revision)
                       : new Version(v.Major, v.Minor, Math.Max(v.Build, 0));

    public static bool IsNewer(ReleaseInfo release) => release.Version > CurrentVersion;

    // ---------------- Checking ----------------

    /// <summary>The latest release, or null if the repository has none (or can't be seen, e.g. it's private).</summary>
    public static async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase.TrimEnd('/')}/repos/{Repository}/releases/latest");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        try
        {
            using var response = await Http.SendAsync(request, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateException("GitHub is limiting how often it can be asked right now. Try again in an hour.");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub answered with an error ({(int)response.StatusCode} {response.ReasonPhrase}). Try again later.");
            return ParseRelease(await response.Content.ReadAsStringAsync(timeout.Token));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException("GitHub didn't answer in time. Check your internet connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("Couldn't reach GitHub. Check your internet connection and try again.", ex);
        }
        catch (JsonException ex)
        {
            throw new UpdateException("GitHub's answer couldn't be read. Try again later.", ex);
        }
    }

    /// <summary>Reads GitHub's JSON for a release.</summary>
    public static ReleaseInfo ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        string tag = Str(r, "tag_name") ?? "";
        var version = ParseVersion(tag)
            ?? throw new UpdateException($"The latest release on GitHub (\"{tag}\") isn't named with a version number such as v1.2.0.");

        string? url = null, sha = null;
        long size = 0;
        if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                if (!string.Equals(Str(a, "name"), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                url = Str(a, "browser_download_url");
                if (a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n)) size = n;
                // GitHub publishes a SHA-256 for each file it hosts: "sha256:3f2a...".
                if (Str(a, "digest") is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha = digest["sha256:".Length..];
                break;
            }
        }

        DateTimeOffset? published = DateTimeOffset.TryParse(Str(r, "published_at"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var p) ? p : null;
        string title = Str(r, "name") is { Length: > 0 } name ? name : $"{ProductName} {Format(version)}";
        return new ReleaseInfo(version, tag, title, Str(r, "body") ?? "", Str(r, "html_url") ?? ReleasesPage,
            published, url, size, sha);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Release notes (Markdown) as plain text: "- item" becomes "• item", and # / ** / ` / links are removed.</summary>
    public static string PlainNotes(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            string l = Regex.Replace(line, @"^\s{0,3}#{1,6}\s+", "");
            l = Regex.Replace(l, @"^(\s*)[-*+]\s+", "$1• ");
            l = Regex.Replace(l, @"\[([^\]]+)\]\([^)]+\)", "$1");
            l = Regex.Replace(l, @"(\*\*|__|`)", "");
            return l.TrimEnd();
        });
        return Regex.Replace(string.Join("\n", lines), @"\n{3,}", "\n\n").Trim();
    }

    // ---------------- Downloading ----------------

    /// <summary>
    /// Downloads the release into the folder of the exe it will replace (so the swap is a quick rename) and checks
    /// it: the size, GitHub's SHA-256 when it published one, and that the file says it's Guide Maker at that
    /// version. Returns the downloaded file. Throws <see cref="UpdateException"/>, or OperationCanceledException.
    /// </summary>
    public static async Task<string> DownloadAsync(ReleaseInfo release, string targetExe,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        if (release.DownloadUrl is null)
            throw new UpdateException($"The {release.Tag} release on GitHub doesn't include {AssetName}.");
        if (!Uri.TryCreate(release.DownloadUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback))
            throw new UpdateException("The download link isn't a secure (https) address, so it wasn't used.");

        string folder = Path.GetDirectoryName(targetExe)!;
        string temp = Path.Combine(folder, $"{Path.GetFileName(targetExe)}.{Format(release.Version)}.download");
        FileStream file;
        try
        {
            file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new UpdateException(
                $"Guide Maker can't update itself because you don't have permission to change files in {folder}. " +
                "Ask whoever looks after that folder to update it, or download the new version yourself.", ex);
        }

        try
        {
            string hash;
            long done = 0;
            await using (file)
            {
                using var headers = CancellationTokenSource.CreateLinkedTokenSource(ct);
                headers.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, headers.Token);
                if (!response.IsSuccessStatusCode)
                    throw new UpdateException($"The download failed ({(int)response.StatusCode} {response.ReasonPhrase}). Try again later.");
                long total = response.Content.Headers.ContentLength ?? release.Size;
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 16];
                long reported = 0;
                int read;
                while ((read = await ReadAsync(stream, buffer, ct)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    sha.AppendData(buffer, 0, read);
                    done += read;
                    if (done - reported >= Math.Max(total / 200, 1 << 16)) { progress?.Report((done, total)); reported = done; }
                }
                progress?.Report((done, total));
                hash = Convert.ToHexString(sha.GetHashAndReset());
            }

            if (release.Size > 0 && done != release.Size)
                throw new UpdateException("The download was incomplete. Try again.");
            if (release.Sha256 is { } expected && !expected.Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("The download didn't match the checksum GitHub published for it, so it wasn't used. Try again.");
            CheckIsGuideMaker(temp, release.Version);
            return temp;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryDelete(temp);
            throw new UpdateException("The download stopped responding. Check your internet connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            TryDelete(temp);
            throw new UpdateException("The download failed. Check your internet connection and try again.", ex);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>Reads the next block, giving up if nothing arrives for a minute.</summary>
    private static async Task<int> ReadAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(TimeSpan.FromSeconds(60));
        return await stream.ReadAsync(buffer, stall.Token);
    }

    /// <summary>The exe's own version information must say it's Guide Maker at the expected version.</summary>
    private static void CheckIsGuideMaker(string path, Version expected)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        if (info.ProductName != ProductName || ParseVersion(info.FileVersion) != expected)
            throw new UpdateException(
                $"The download doesn't look like {ProductName} {Format(expected)} " +
                $"(it says it's \"{info.ProductName}\" {info.FileVersion}), so it wasn't used.");
    }

    // ---------------- Installing ----------------

    /// <summary>Puts the downloaded exe in place of <paramref name="targetExe"/>. Returns where the old exe went.</summary>
    public static string Install(string downloaded, string targetExe)
    {
        string old = OldPath(targetExe);
        try
        {
            File.Move(targetExe, old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(downloaded);
            throw new UpdateException($"Couldn't replace {targetExe}. {ex.Message}", ex);
        }
        try
        {
            File.Move(downloaded, targetExe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Move(old, targetExe); } catch { /* both files are still there for someone to sort out */ }
            TryDelete(downloaded);
            throw new UpdateException($"Couldn't put the new version in place. {ex.Message}", ex);
        }
        return old;
    }

    /// <summary>GuideMaker.exe.1.old, or .2.old if that one is still in use, and so on.</summary>
    private static string OldPath(string exe)
    {
        for (int i = 1; ; i++)
        {
            string path = $"{exe}.{i}.old";
            if (File.Exists(path)) TryDelete(path);
            if (!File.Exists(path)) return path;
        }
    }

    /// <summary>
    /// Deletes exes left behind by earlier updates and unfinished downloads, next to <paramref name="exe"/>
    /// (default: this copy). Files someone is still using are skipped and tried again next time.
    /// </summary>
    public static void CleanUp(string? exe = null)
    {
        exe ??= InstallTarget;
        if (exe is null) return;
        string folder = Path.GetDirectoryName(exe)!, name = Path.GetFileName(exe);
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, name + ".*"))
                if (f.EndsWith(".old", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".download", StringComparison.OrdinalIgnoreCase))
                    TryDelete(f);
        }
        catch { /* folder not reachable right now */ }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* in use, or no permission */ }
    }

    /// <summary>
    /// Deletes the folders that earlier versions unpacked themselves into, beside this version's in
    /// %TEMP%\.net\GuideMaker (about 120 MB each). Skipped while another Guide Maker is running, since it might
    /// be an earlier version still using its folder; it's tried again at the next start.
    /// </summary>
    public static void RemoveOldUnpackedVersions()
    {
        if (InstallTarget is null || CodeFile().Length == 0) return; // a development build, or not unpacked
        try
        {
            var current = new DirectoryInfo(Path.GetDirectoryName(CodeFile())!);
            var appFolder = current.Parent;                         // ...\.net\GuideMaker
            if (appFolder?.Parent is not { Name: ".net" }) return;  // somewhere unexpected: leave it alone
            if (OtherCopiesRunning()) return;
            foreach (var dir in appFolder.EnumerateDirectories())
            {
                if (SameFolder(dir.FullName, current.FullName)) continue;
                // Only folders a Guide Maker exe unpacked into: every one has WPF's graphics DLL.
                if (!File.Exists(Path.Combine(dir.FullName, "wpfgfx_cor3.dll"))) continue;
                try { dir.Delete(recursive: true); } catch { /* in use: try again next time */ }
            }
        }
        catch { /* not reachable right now */ }
    }

    private static bool OtherCopiesRunning()
    {
        using var me = Process.GetCurrentProcess();
        var all = Process.GetProcessesByName(me.ProcessName);
        try { return all.Any(p => p.Id != me.Id); }
        finally { foreach (var p in all) p.Dispose(); }
    }

    private static string? DefaultInstallTarget()
    {
        // A published Guide Maker is one exe, which unpacks itself to %TEMP%\.net\GuideMaker\<id> and runs from
        // there, so its code isn't beside the exe (in versions before 1.1.1 the code had no file at all). A
        // development build's code is beside its exe in bin\Debug. Run as "dotnet GuideMaker.dll", there's no exe
        // of ours to replace.
        string? exe = Environment.ProcessPath;
        if (exe is null || Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)) return null;
        string code = CodeFile();
        bool published = code.Length == 0 || !SameFolder(Path.GetDirectoryName(code), Path.GetDirectoryName(exe));
        return published ? exe : null;
    }

    /// <summary>The file Guide Maker's code was loaded from: GuideMaker.dll, or "" when it was read from inside the exe.</summary>
#pragma warning disable IL3000 // Location is what's being tested here
    private static string CodeFile() => typeof(UpdateService).Assembly.Location;
#pragma warning restore IL3000

    private static bool SameFolder(string? a, string? b) =>
        a is not null && b is not null &&
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            // Office proxies that ask for the Windows login.
            DefaultProxyCredentials = CredentialCache.DefaultCredentials,
        };
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // each call has its own timeout
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GuideMaker", Format(CurrentVersion)));
        return http;
    }
}
