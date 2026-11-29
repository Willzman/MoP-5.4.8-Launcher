// Checks the add-on installer against GitHub.
//
//   dotnet run --project tests/AddonSmoke
//
// Reads the add-on list, installs its first add-on into a pretend game folder
// under %TEMP%, and checks: the files are there, the installed version is the
// repository's, an older version shows as an update, updating removes a file
// the add-on no longer has and keeps a file the player added, and a bad list
// or a zip with a path outside the folder is refused.

using System.IO.Compression;
using MoPLauncher.Addons;

var failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}: {what}");
    if (!ok) failures++;
}

var game = Path.Combine(Path.GetTempPath(), "AddonSmoke-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(game);
try
{
    var bundled = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "addons.json");
    if (File.Exists(bundled))
        Check(AddonManager.ParseCatalogue(File.ReadAllText(bundled)).Count > 0, "the repository's addons.json parses");

    var catalogue = await AddonManager.GetCatalogueAsync();
    Check(catalogue.Count > 0, $"the list has {catalogue.Count} add-on(s): {string.Join(", ", catalogue.Select(a => a.Name))}");
    var addon = catalogue[0];
    var folder = Path.Combine(AddonManager.AddOnsFolder(game), addon.Folders[0]);
    var toc = Path.Combine(folder, addon.Folders[0] + ".toc");

    var before = (await AddonManager.GetStatusAsync(game, catalogue))[0];
    Check(!before.IsInstalled && before.Latest is not null && !before.UpdateAvailable,
        $"not installed yet; the repository has version {before.Latest}");

    var written = await AddonManager.InstallAsync(game, addon);
    var after = (await AddonManager.GetStatusAsync(game, catalogue))[0];
    Check(written > 1 && File.Exists(toc), $"installed {written} files, with {Path.GetFileName(toc)}");
    Check(after.IsInstalled && after.Installed == after.Latest && !after.UpdateAvailable,
        $"installed version {after.Installed} is the repository's");
    Check(File.Exists(Path.Combine(folder, AddonManager.MarkerName)), "the list of installed files is written");

    // An older install: another version, a file the add-on has dropped since
    // (on the list), and a file the player put there (not on the list).
    File.WriteAllText(toc, File.ReadAllText(toc).Replace(after.Installed!, "0.0.1"));
    File.WriteAllText(Path.Combine(folder, "Dropped.lua"), "-- old");
    File.AppendAllLines(Path.Combine(folder, AddonManager.MarkerName), ["Dropped.lua"]);
    File.WriteAllText(Path.Combine(folder, "Mine.txt"), "player's own");
    var old = (await AddonManager.GetStatusAsync(game, catalogue))[0];
    Check(old.UpdateAvailable && old.Installed == "0.0.1", "an older version shows as an update");

    await AddonManager.InstallAsync(game, addon);
    var updated = (await AddonManager.GetStatusAsync(game, catalogue))[0];
    Check(!updated.UpdateAvailable && updated.Installed == updated.Latest, "updating brings it to the repository's version");
    Check(!File.Exists(Path.Combine(folder, "Dropped.lua")), "a file the add-on no longer has is removed");
    Check(File.Exists(Path.Combine(folder, "Mine.txt")), "a file the player added is kept");
    Check(AddonManager.InstalledFolders(game, addon).SequenceEqual([folder]), "its folder is found for removing");

    // Lists and zips that must be refused.
    var bad = AddonManager.ParseCatalogue("""
        { "addons": [
          { "name": "A", "repository": "owner/repo", "folders": ["../../Data"] },
          { "name": "B", "repository": "https://evil.example/x" },
          { "name": "C", "repository": "owner/repo", "branch": "../main" },
          { "name": "Good", "repository": "owner/repo" } ] }
        """);
    Check(bad.Count == 1 && bad[0].Name == "Good" && bad[0].Folders[0] == "Good" && bad[0].Branch == "main",
        "entries with a bad folder, repository or branch are left out");

    using var zip = new MemoryStream();
    using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
    {
        archive.CreateEntry("repo-main/Evil/Evil.toc");
        archive.CreateEntry("repo-main/Evil/../../../outside.txt");
    }
    zip.Position = 0;
    var refused = false;
    try { AddonManager.Extract(game, new AddonEntry("Evil", "", "owner/repo", "main", ["Evil"]), zip); }
    catch (InvalidDataException) { refused = true; }
    Check(refused && !File.Exists(Path.Combine(game, "outside.txt")) && !Directory.Exists(Path.Combine(AddonManager.AddOnsFolder(game), "Evil")),
        "a zip with a path outside the add-on's folder is refused and writes nothing");

    using var empty = new MemoryStream();
    using (var archive = new ZipArchive(empty, ZipArchiveMode.Create, leaveOpen: true))
        archive.CreateEntry("repo-main/README.md");
    empty.Position = 0;
    refused = false;
    try { AddonManager.Extract(game, new AddonEntry("Nope", "", "owner/repo", "main", ["Nope"]), empty); }
    catch (InvalidDataException) { refused = true; }
    Check(refused, "a branch without the add-on's .toc is refused");

    Check(AddonManager.TocVersion("## Title: X\r\n## Version: 2.5\r\n") == "2.5"
          && AddonManager.TocVersion("## Title: X\n").StartsWith("build "), "versions are read from a .toc");
}
finally
{
    Directory.Delete(game, recursive: true);
}

Console.WriteLine(failures == 0 ? "ok" : $"{failures} failed");
return failures == 0 ? 0 : 1;
