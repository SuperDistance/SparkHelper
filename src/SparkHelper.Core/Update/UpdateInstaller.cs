using System.IO.Compression;

namespace SparkHelper.Core.Update;

/// <summary>
/// Puts a downloaded release in place of the running one. Windows lets a running executable be renamed but not
/// overwritten, so each file that is in use is moved aside as "name.old" and the new file takes its name. The old
/// files are removed the next time the app starts.
/// </summary>
public static class UpdateInstaller
{
    public const string OldSuffix = ".old";
    static readonly string[] RequiredFiles = ["SparkHelper.exe", "spark.exe"];

    /// <summary>Downloads and unpacked releases live here, outside the app folder and the roaming profile.</summary>
    public static string WorkFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SparkHelper-Updates");

    /// <summary>True when the app can update itself in <paramref name="appFolder"/>: the folder accepts new files.</summary>
    public static bool CanWrite(string appFolder)
    {
        try
        {
            string probe = Path.Combine(appFolder, $".update-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Unpacks a release ZIP into an empty <paramref name="stagingFolder"/> and checks that it is a SparkHelper release.</summary>
    public static void Unpack(string zipFile, string stagingFolder)
    {
        if (Directory.Exists(stagingFolder)) Directory.Delete(stagingFolder, recursive: true);
        Directory.CreateDirectory(stagingFolder);
        // ExtractToDirectory refuses entries that would land outside the folder.
        ZipFile.ExtractToDirectory(zipFile, stagingFolder);
        foreach (string name in RequiredFiles)
            if (!File.Exists(Path.Combine(stagingFolder, name)))
                throw new InvalidDataException($"The release archive has no {name}.");
    }

    /// <summary>
    /// Copies every file of <paramref name="stagingFolder"/> over <paramref name="appFolder"/>. If a file cannot be
    /// placed, the files already replaced are put back and the error is thrown: the install is all or nothing.
    /// Returns the files that were moved aside ("name.old"), for <see cref="CleanUp"/> to remove later.
    /// </summary>
    public static IReadOnlyList<string> Apply(string stagingFolder, string appFolder)
    {
        var replaced = new List<(string Target, string? Backup)>();
        try
        {
            foreach (string source in Directory.EnumerateFiles(stagingFolder, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(appFolder, Path.GetRelativePath(stagingFolder, source));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = target + OldSuffix;
                    File.Delete(backup);
                    File.Move(target, backup);
                }
                replaced.Add((target, backup));
                File.Copy(source, target, overwrite: false);
            }
            return replaced.Where(r => r.Backup is not null).Select(r => r.Backup!).ToList();
        }
        catch
        {
            for (int i = replaced.Count - 1; i >= 0; i--)
            {
                var (target, backup) = replaced[i];
                try
                {
                    File.Delete(target);
                    if (backup is not null) File.Move(backup, target);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    /// <summary>The list of moved-aside files an update left for the next start, kept in the work folder.</summary>
    public static string ManifestPath(string? workFolder = null) => Path.Combine(workFolder ?? WorkFolder, "replaced.txt");

    /// <summary>Records the files <see cref="Apply"/> moved aside, so the next start removes exactly those.</summary>
    public static void WriteManifest(IEnumerable<string> backups, string? workFolder = null)
    {
        Directory.CreateDirectory(workFolder ?? WorkFolder);
        File.WriteAllLines(ManifestPath(workFolder), backups);
    }

    /// <summary>
    /// Removes what an earlier update left: the moved-aside files listed in the manifest (only "*.old" files inside
    /// <paramref name="appFolder"/>) and the download folder. Does nothing when no update ran. Never throws.
    /// </summary>
    public static void CleanUp(string appFolder, string? workFolder = null)
    {
        workFolder ??= WorkFolder;
        try
        {
            if (!Directory.Exists(workFolder)) return;
            string manifest = ManifestPath(workFolder);
            if (File.Exists(manifest))
            {
                string root = Path.GetFullPath(appFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                foreach (string line in File.ReadAllLines(manifest))
                {
                    if (line.Length == 0 || !line.EndsWith(OldSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                    string file = Path.GetFullPath(line);
                    if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            Directory.Delete(workFolder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
