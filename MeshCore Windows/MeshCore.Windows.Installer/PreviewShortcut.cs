using System.Runtime.InteropServices;

namespace MeshCore.Windows.Installer;

/// <summary>Creates MeshCore Command shortcuts without replacing existing files.</summary>
internal static class PreviewShortcut
{
    internal const string Name = "MeshCore Command Native Preview.lnk";
    internal const string Arguments = "--native-candidate";

    internal static string EnsureInstalled(string directory, string launcher, bool allowRedirectedDirectory = false)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new IOException("Windows did not provide a shortcut folder.");
        directory = Path.GetFullPath(directory);
        ValidateDirectory(directory, allowRedirectedDirectory);
        string executable = Path.GetFullPath(launcher);
        string? availableName = null;
        foreach (string name in new[] { "MeshCore Command.lnk", "MeshCore Command (Windows).lnk" })
        {
            string path = Path.Combine(directory, name);
            if (!File.Exists(path) && !Directory.Exists(path)) availableName ??= name;
            else if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 && PointsTo(path, executable))
                return path;
        }
        if (availableName is null) throw new IOException("Both MeshCore Command shortcut names are already in use.");
        return Create(directory, executable, availableName, allowRedirectedDirectory);
    }

    private static void ValidateDirectory(string directory, bool allowRedirectedDirectory)
    {
        if (!Directory.Exists(directory) || (!allowRedirectedDirectory && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
            throw new IOException("The shortcut folder is unavailable.");
    }

    private static bool PointsTo(string path, string executable)
    {
        object? shell = null, shortcut = null;
        try
        {
            shell = CreateShell();
            shortcut = ((dynamic)shell).CreateShortcut(path);
            return string.Equals((string)((dynamic)shortcut).TargetPath, executable, StringComparison.OrdinalIgnoreCase) &&
                (string)((dynamic)shortcut).Arguments == Arguments;
        }
        catch (COMException) { return false; }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    private static object CreateShell() =>
        Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("Windows shortcut service is unavailable."))
        ?? throw new IOException("Windows shortcut service is unavailable.");

    internal static string Create(string programsDirectory, string launcher, string name = Name, bool allowRedirectedDirectory = false)
    {
        string directory = Path.GetFullPath(programsDirectory);
        string executable = Path.GetFullPath(launcher);
        ValidateDirectory(directory, allowRedirectedDirectory);
        if (!File.Exists(executable) || (File.GetAttributes(executable) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The MeshCore Command launcher is unavailable or is a link.");
        string target = Path.Combine(directory, name);
        if (File.Exists(target)) throw new IOException("A shortcut with this name already exists. It was not changed.");
        string temporary = Path.Combine(directory, ".mcc-shortcut-" + Guid.NewGuid().ToString("N") + ".lnk");
        object? shell = null, shortcut = null;
        try
        {
            shell = CreateShell();
            shortcut = ((dynamic)shell).CreateShortcut(temporary);
            ((dynamic)shortcut).TargetPath = executable;
            ((dynamic)shortcut).Arguments = Arguments;
            ((dynamic)shortcut).WorkingDirectory = Path.GetDirectoryName(executable)!;
            ((dynamic)shortcut).Description = "Open MeshCore Command";
            ((dynamic)shortcut).Save();
            File.Move(temporary, target, overwrite: false);
            return target;
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
