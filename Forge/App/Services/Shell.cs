using System.Diagnostics;

namespace DrakesForge.App.Services;

/// <summary>Opens folders and files in the desktop's own file manager / default app (Explorer on Windows, xdg-open on Linux).</summary>
public static class Shell
{
    /// <summary>Opens <paramref name="folder"/> in the file manager.</summary>
    public static void OpenFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
            Start("explorer.exe", folder);
        else if (OperatingSystem.IsMacOS())
            Start("open", folder);
        else
            Start("xdg-open", folder);
    }

    /// <summary>Opens the folder holding <paramref name="file"/> with the file selected, where the file manager supports it.</summary>
    public static void RevealFile(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            Start("explorer.exe", $"/select,\"{file}\"");
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Start("open", "-R", file);
            return;
        }

        // freedesktop FileManager1 (Nautilus, Dolphin, Nemo, Thunar…) selects the file; fall back to opening its folder.
        try
        {
            var uri = new Uri(Path.GetFullPath(file)).AbsoluteUri;
            using var p = Process.Start(new ProcessStartInfo("gdbus",
                ["call", "--session", "--dest", "org.freedesktop.FileManager1", "--object-path", "/org/freedesktop/FileManager1",
                 "--method", "org.freedesktop.FileManager1.ShowItems", $"['{uri}']", ""])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (p != null && p.WaitForExit(3000) && p.ExitCode == 0)
                return;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // no gdbus: fall through
        }

        OpenFolder(Path.GetDirectoryName(file) ?? file);
    }

    /// <summary>Opens a file with its default app (a .csproj in Visual Studio / Rider, wherever the desktop associates it).</summary>
    public static void OpenFile(string file)
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        else
            Start(OperatingSystem.IsMacOS() ? "open" : "xdg-open", file);
    }

    private static void Start(string exe, params string[] args)
    {
        try
        {
            // Windows' explorer /select needs its argument verbatim; everything else gets proper per-argument quoting.
            var psi = OperatingSystem.IsWindows()
                ? new ProcessStartInfo(exe, string.Join(' ', args))
                : new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // no file manager / opener on this machine: nothing to open
        }
    }
}
