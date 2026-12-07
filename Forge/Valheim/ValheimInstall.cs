using System.Xml.Linq;

namespace DrakesForge.Valheim;

/// <summary>Locates a Valheim install and its SoftRef asset store.</summary>
public sealed class ValheimInstall
{
    private ValheimInstall(string root, string softRef)
    {
        Root = root;
        SoftRefRoot = softRef;
    }

    public string Root { get; }
    public string SoftRefRoot { get; }
    public string BundlesDirectory => Path.Combine(SoftRefRoot, "Bundles");
    public string ManagedDirectory => Path.Combine(Root, "valheim_Data", "Managed");

    public static ValheimInstall? TryOpen(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return null;
        var softRef = Path.Combine(root, "valheim_Data", "StreamingAssets", "SoftRef");
        return Directory.Exists(Path.Combine(softRef, "Bundles")) ? new ValheimInstall(root, softRef) : null;
    }

    /// <summary>Common Steam locations, then any environment.props above <paramref name="startDirectory"/>.</summary>
    public static ValheimInstall? Find(string? startDirectory = null)
    {
        foreach (var candidate in Candidates(startDirectory))
            if (TryOpen(candidate) is { } install)
                return install;
        return null;
    }

    private static IEnumerable<string> Candidates(string? startDirectory)
    {
        for (var dir = new DirectoryInfo(startDirectory ?? AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var props = Path.Combine(dir.FullName, "environment.props");
            if (!File.Exists(props))
                continue;
            string? path = null;
            try
            {
                path = XDocument.Load(props).Descendants("ValheimGamePath").FirstOrDefault()?.Value.Trim();
            }
            catch (Exception)
            {
                // unreadable props: keep looking
            }

            if (!string.IsNullOrEmpty(path))
                yield return path;
        }

        foreach (var path in OperatingSystem.IsWindows() ? WindowsSteamCandidates() : LinuxSteamCandidates())
            yield return path;
    }

    private static IEnumerable<string> WindowsSteamCandidates()
    {
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        yield return Path.Combine(programFilesX86, "Steam", "steamapps", "common", "Valheim");
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            yield return Path.Combine(drive.Name, "SteamLibrary", "steamapps", "common", "Valheim");
            yield return Path.Combine(drive.Name, "Steam", "steamapps", "common", "Valheim");
        }
    }

    /// <summary>Steam roots on Linux: native installs (all the names distros use), Flatpak and Snap.</summary>
    public static IEnumerable<string> LinuxSteamRoots()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var xdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(home, ".local", "share");
        yield return Path.Combine(home, ".steam", "steam");
        yield return Path.Combine(home, ".steam", "root");
        yield return Path.Combine(xdgData, "Steam");
        yield return Path.Combine(home, ".steam", "debian-installation");
        yield return Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");
        yield return Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam");
    }

    /// <summary>
    /// Each Steam root's own steamapps, then every library listed in its libraryfolders.vdf (games on other drives).
    /// Symlinked roots (~/.steam/steam → ~/.local/share/Steam) are visited once.
    /// </summary>
    private static IEnumerable<string> LinuxSteamCandidates()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var libraries = new List<string>();
        foreach (var root in LinuxSteamRoots())
        {
            var real = Resolve(root);
            if (real == null || !seen.Add(real))
                continue;
            libraries.Add(real);
            libraries.AddRange(LibraryFolders(Path.Combine(real, "steamapps", "libraryfolders.vdf")));
        }

        var yielded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var library in libraries)
            if (yielded.Add(Resolve(library) ?? library))
                yield return Path.Combine(library, "steamapps", "common", "Valheim");
    }

    /// <summary>Where a new C# project's environment.props points before the user has a Valheim folder.</summary>
    public static string DefaultSteamPath() => OperatingSystem.IsWindows()
        ? @"C:\Program Files (x86)\Steam\steamapps\common\Valheim"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "Steam", "steamapps", "common", "Valheim");

    private static string? Resolve(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
                return null;
            var info = new DirectoryInfo(dir);
            return (info.ResolveLinkTarget(true)?.FullName ?? info.FullName).TrimEnd('/');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The "path" values of Steam's libraryfolders.vdf (a KeyValues text file).</summary>
    private static IEnumerable<string> LibraryFolders(string vdf)
    {
        string text;
        try
        {
            if (!File.Exists(vdf))
                yield break;
            text = File.ReadAllText(vdf);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\""))
            yield return m.Groups[1].Value.Replace("\\\\", "\\");
    }
}
