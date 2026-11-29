using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoPLauncher.Addons;

// One add-on the launcher can install: a GitHub repository whose branch holds
// one or more add-on folders (each with a <Folder>\<Folder>.toc), which go to
// <game>\Interface\AddOns\<Folder>. The first folder is the main one: its
// .toc gives the version.
public sealed record AddonEntry(string Name, string Description, string Repository, string Branch, IReadOnlyList<string> Folders)
{
    public string PageUrl => $"https://github.com/{Repository}";
}

// What is in the game folder (Installed, null when it isn't there) and what
// the repository has now (Latest, null when that couldn't be read).
public sealed record AddonStatus(AddonEntry Addon, string? Installed, string? Latest)
{
    public bool IsInstalled => Installed is not null;
    public bool UpdateAvailable => Installed is not null && Latest is not null && Installed != Latest;
}

// Optional add-ons, installed and updated from their GitHub repositories.
//
// Which add-ons there are is a list in this launcher's own repository
// (addons.json on main), so one can be added without a new launcher; the
// list built in here is used when that file can't be read.
//
// An add-on's version is the "## Version:" line of its main .toc: the one in
// the game folder against the one on the branch. To publish an update, the
// add-on's author changes that line and pushes. Installing downloads the
// branch as a zip from GitHub and writes the add-on's folders; the files
// written are listed in a small file in each folder, so the next update
// removes the ones the add-on no longer has and nothing else. Saved settings
// live in the game's WTF folder and are not touched. No GitHub API is used
// (it limits anonymous calls), only raw files and the branch's zip.
public static class AddonManager
{
    public const string CatalogueUrl = "https://raw.githubusercontent.com/Willzman/MoP-5.4.8-Launcher/main/addons.json";
    public const string MarkerName = ".moplauncher-files";

    public static IReadOnlyList<AddonEntry> BuiltIn { get; } =
    [
        new("SkyPlates",
            "Modern nameplates: class and threat colours, cast bars, your debuffs, quest icons, boss skulls, smooth stacking and distance fading.",
            "Willzman/5.4.8-Skyplates", "main", ["SkyPlates"]),
    ];

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MoPLauncher", "1.0"));
        return client;
    }

    // ---- The list -----------------------------------------------------------

    // The add-ons on offer: the list in the launcher's repository, or the
    // built-in one when it can't be read or holds nothing usable.
    public static async Task<IReadOnlyList<AddonEntry>> GetCatalogueAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var json = await Http.GetStringAsync(CatalogueUrl, cancellationToken);
            var list = ParseCatalogue(json);
            return list.Count > 0 ? list : BuiltIn;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return BuiltIn;
        }
    }

    // { "addons": [ { "name", "description", "repository": "owner/name",
    //   "branch": "main", "folders": ["Folder"] } ] }. branch defaults to
    // main and folders to the name. Entries that don't make sense (a
    // repository that isn't owner/name, a folder that isn't a plain folder
    // name) are left out.
    public static IReadOnlyList<AddonEntry> ParseCatalogue(string json)
    {
        var list = new List<AddonEntry>();
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("addons", out var addons) || addons.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in addons.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var name = Text(item, "name");
            var repository = Text(item, "repository");
            var branch = Text(item, "branch") is { Length: > 0 } b ? b : "main";
            var folders = item.TryGetProperty("folders", out var f) && f.ValueKind == JsonValueKind.Array
                ? f.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.Trim()).ToList()
                : [];
            if (folders.Count == 0 && name.Length > 0)
                folders.Add(name);

            if (name.Length == 0 || !IsRepository(repository) || !IsBranch(branch)
                || folders.Count == 0 || !folders.All(IsFolderName)
                || list.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                continue;

            list.Add(new AddonEntry(name, Text(item, "description"), repository, branch, folders));
        }

        return list;
    }

    private static string Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : string.Empty;

    private static bool IsRepository(string text) => Regex.IsMatch(text, @"^[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9_.-]+$") && !text.Contains("..");

    private static bool IsBranch(string text) => Regex.IsMatch(text, @"^[A-Za-z0-9_.\-/]+$") && !text.Contains("..") && !text.StartsWith('/');

    // A single folder name the game accepts for an add-on: no path parts.
    public static bool IsFolderName(string text) =>
        Regex.IsMatch(text, @"^[A-Za-z0-9_!\-][A-Za-z0-9_!\-. ]*$") && !text.EndsWith('.') && !text.EndsWith(' ');

    // ---- Versions -----------------------------------------------------------

    // What is installed and what the repositories have, for every add-on.
    public static async Task<IReadOnlyList<AddonStatus>> GetStatusAsync(string clientLocation, IReadOnlyList<AddonEntry> addons,
        CancellationToken cancellationToken = default)
    {
        var latest = await Task.WhenAll(addons.Select(a => LatestVersionAsync(a, cancellationToken)));
        return addons.Select((a, i) => new AddonStatus(a, InstalledVersion(clientLocation, a), latest[i])).ToList();
    }

    // The version in the game folder; null when the add-on isn't there.
    public static string? InstalledVersion(string clientLocation, AddonEntry addon)
    {
        if (string.IsNullOrWhiteSpace(clientLocation))
            return null;

        var toc = Path.Combine(AddOnsFolder(clientLocation), addon.Folders[0], addon.Folders[0] + ".toc");
        try
        {
            return File.Exists(toc) ? TocVersion(File.ReadAllText(toc)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The version on the repository's branch; null when it can't be read.
    public static async Task<string?> LatestVersionAsync(AddonEntry addon, CancellationToken cancellationToken = default)
    {
        var folder = Uri.EscapeDataString(addon.Folders[0]);
        var url = $"https://raw.githubusercontent.com/{addon.Repository}/{addon.Branch}/{folder}/{folder}.toc";
        try
        {
            return TocVersion(await Http.GetStringAsync(url, cancellationToken));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    // The "## Version:" of a .toc. One without that line still needs telling
    // apart from a changed one, so it gets a short fingerprint of its text.
    public static string TocVersion(string toc)
    {
        foreach (var raw in toc.Split('\n'))
        {
            var match = Regex.Match(raw.Trim(), @"^##\s*Version\s*:\s*(.+)$", RegexOptions.IgnoreCase);
            if (match.Success && match.Groups[1].Value.Trim() is { Length: > 0 } version)
                return version;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(toc.Replace("\r", string.Empty)));
        return "build " + Convert.ToHexString(hash, 0, 3).ToLowerInvariant();
    }

    // ---- Installing ---------------------------------------------------------

    // Downloads the add-on's branch and writes its folders into the game's
    // AddOns folder, replacing what an earlier install wrote. progress goes
    // from 0 to 1 over the download. Returns how many files were written.
    public static async Task<int> InstallAsync(string clientLocation, AddonEntry addon, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var url = $"https://codeload.github.com/{addon.Repository}/zip/refs/heads/{addon.Branch}";
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        using var zip = new MemoryStream();
        var total = response.Content.Headers.ContentLength;
        await using (var body = await response.Content.ReadAsStreamAsync(cancellationToken))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, cancellationToken)) > 0)
            {
                zip.Write(buffer, 0, read);
                if (zip.Length > MaxDownload)
                    throw new InvalidDataException($"{addon.Name} is larger than an add-on should be; nothing was installed.");
                if (total is > 0)
                    progress?.Report(Math.Min(1.0, (double)zip.Length / total.Value));
            }
        }

        zip.Position = 0;
        return await Task.Run(() => Extract(clientLocation, addon, zip), cancellationToken);
    }

    private const long MaxDownload = 256L * 1024 * 1024;

    // Writes the add-on's folders from a zip of its branch (GitHub's layout:
    // everything under one top folder). Nothing is written unless every
    // folder of the add-on is in the zip with its .toc.
    public static int Extract(string clientLocation, AddonEntry addon, Stream zipStream)
    {
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        var addOns = AddOnsFolder(clientLocation);

        // folder -> (path inside the folder, entry)
        var files = addon.Folders.ToDictionary(f => f, _ => new List<(string Relative, ZipArchiveEntry Entry)>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var parts = entry.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || entry.FullName.EndsWith('/') || !files.TryGetValue(parts[1], out var list))
                continue;
            if (parts.Skip(2).Any(p => p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException($"{addon.Name} holds a file with a bad path; nothing was installed.");
            list.Add((string.Join(Path.DirectorySeparatorChar, parts.Skip(2)), entry));
        }

        foreach (var (folder, list) in files)
        {
            if (!list.Any(f => f.Relative.Equals(folder + ".toc", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"{addon.Repository} ({addon.Branch}) has no {folder}\\{folder}.toc; nothing was installed.");
        }

        var written = 0;
        foreach (var (folder, list) in files)
        {
            var root = Path.GetFullPath(Path.Combine(addOns, folder)) + Path.DirectorySeparatorChar;
            var before = ReadMarker(root);
            var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (relative, entry) in list)
            {
                var target = Path.GetFullPath(Path.Combine(root, relative));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"{addon.Name} holds a file outside its folder.");

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var source = entry.Open())
                using (var destination = File.Create(target))
                    source.CopyTo(destination);
                now.Add(relative);
                written++;
            }

            // Files the last install wrote that the add-on no longer has.
            foreach (var stale in before.Where(p => !now.Contains(p)))
            {
                var target = Path.GetFullPath(Path.Combine(root, stale));
                if (target.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                    File.Delete(target);
            }

            File.WriteAllLines(Path.Combine(root, MarkerName),
                new[] { $"# Files the MoP 5.4.8 Launcher installed here, from {addon.PageUrl}." }
                    .Concat(now.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)));
        }

        return written;
    }

    // The add-on's folders that exist in the game folder, for removing them.
    public static IReadOnlyList<string> InstalledFolders(string clientLocation, AddonEntry addon) =>
        addon.Folders.Select(f => Path.Combine(AddOnsFolder(clientLocation), f)).Where(Directory.Exists).ToList();

    public static string AddOnsFolder(string clientLocation) => Path.Combine(clientLocation, "Interface", "AddOns");

    private static HashSet<string> ReadMarker(string folder)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(folder, MarkerName);
        if (File.Exists(path))
            foreach (var line in File.ReadAllLines(path))
                if (line.Trim() is { Length: > 0 } entry && !entry.StartsWith('#'))
                    set.Add(entry);
        return set;
    }
}
