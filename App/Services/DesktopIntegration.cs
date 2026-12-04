using System.Diagnostics;
using System.Text;

namespace Navifox.App.Services;

public static class DesktopIntegration
{
    public static void OpenFolder(string path, bool selectFile = false)
    {
        var full = Path.GetFullPath(path);
        var start = new ProcessStartInfo { UseShellExecute = true };
        if (OperatingSystem.IsWindows())
        {
            start.FileName = "explorer.exe";
            start.ArgumentList.Add(selectFile ? "/select," + full : full);
        }
        else
        {
            start.FileName = OperatingSystem.IsLinux() ? "/usr/bin/xdg-open" : "/usr/bin/open";
            start.ArgumentList.Add(selectFile ? Path.GetDirectoryName(full)! : full);
        }
        Process.Start(start);
    }

    public static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    public static string CreateTableShortcut(string title, string argument)
    {
        var exe = Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath
            ?? throw new InvalidOperationException("Eseguibile di Navifox non disponibile.");
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(desktop)) desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop");
        Directory.CreateDirectory(desktop);
        var safeTitle = string.Concat(title.Select(c => char.IsControl(c) || c is '/' or '\\' || Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (OperatingSystem.IsWindows())
        {
            var stable = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(exe)!)!, "Navifox.exe");
            if (Path.GetFileName(Path.GetDirectoryName(exe)) == "current" && File.Exists(stable)) exe = stable;
            var file = Path.Combine(desktop, safeTitle + ".lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Collegamenti non supportati su questo sistema.");
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(file);
            link.TargetPath = exe;
            link.Arguments = "--open " + QuoteWindowsArgument(argument);
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            link.IconLocation = exe + ",0";
            link.Description = title;
            link.Save();
            return file;
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Collegamenti non supportati su questo sistema.");
        var shortcut = Path.Combine(desktop, safeTitle + ".desktop");
        File.WriteAllText(shortcut, LinuxDesktopEntry(title, exe, argument, Path.Combine(AppContext.BaseDirectory, "navifox.png")), new UTF8Encoding(false));
        File.SetUnixFileMode(shortcut, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return shortcut;
    }

    public static string LinuxDesktopEntry(string title, string executable, string argument, string icon) => $"""
        [Desktop Entry]
        Type=Application
        Name={DesktopValue(title)}
        Exec={DesktopArgument(executable)} --open {DesktopArgument(argument)}
        Icon={DesktopValue(icon)}
        Terminal=false
        Categories=Development;Database;
        """ + "\n";

    private static string DesktopValue(string value) => value.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");
    private static string DesktopArgument(string value)
    {
        var quoted = "\"" + value.Replace("%", "%%").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$").Replace("`", "\\`") + "\"";
        return DesktopValue(quoted);
    }

    private static string QuoteWindowsArgument(string value)
    {
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }
}
