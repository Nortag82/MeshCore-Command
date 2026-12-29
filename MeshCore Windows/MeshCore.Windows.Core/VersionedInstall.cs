using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace MeshCore.Windows.Core;

/// <summary>Activates a verified staged package without overwriting an existing version.</summary>
public static class VersionedInstall
{
    private sealed record CurrentVersion(int Format, string Version, string Executable);

    public static async Task ActivateAsync(string installRoot, string stagedDirectory, string version, string executable,
        CancellationToken cancellationToken = default, bool reuseVerifiedVersion = false)
    {
        string root = Root(installRoot);
        ValidateVersion(version);
        if (!Regex.IsMatch(executable, "^[A-Za-z0-9][A-Za-z0-9 ._-]{0,100}\\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) || executable.EndsWith(' '))
            throw new InvalidDataException("Invalid application executable name.");
        string staging = Path.Combine(root, "staging");
        string staged = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagedDirectory));
        if (!string.Equals(Path.GetDirectoryName(staged), staging, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(staged).StartsWith("mcc-stage-", StringComparison.Ordinal))
            throw new InvalidDataException("The package must be staged inside the installation directory.");
        EnsureDirectory(root); EnsureDirectory(staging); EnsureDirectory(staged);
        using var installLock = AcquireLock(root);
        string sourceExecutable = Path.Combine(staged, executable);
        if (!File.Exists(sourceExecutable) || (File.GetAttributes(sourceExecutable) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("The staged application executable is missing or is a link.");
        string versions = Path.Combine(root, "versions"); Directory.CreateDirectory(versions); EnsureDirectory(versions);
        string destination = Path.Combine(versions, version);
        string pointer = Path.Combine(root, "current.json");
        byte[]? oldPointer = null;
        string? current = null;
        if (File.Exists(pointer))
        {
            current = ResolvePointer(root, "current.json");
            oldPointer = await File.ReadAllBytesAsync(pointer, cancellationToken);
        }
        bool reuse = Directory.Exists(destination);
        if (reuse || File.Exists(destination))
        {
            if (!reuse || !reuseVerifiedVersion || current is null ||
                !Version.TryParse(Path.GetFileName(Path.GetDirectoryName(current)), out var currentVersion) ||
                Version.Parse(version) <= currentVersion)
                throw new IOException("This version is already installed.");
            await VerifyFilesMatchAsync(staged, destination, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        // A crash here leaves an unused version; it never changes the current pointer.
        if (!reuse) Directory.Move(staged, destination);
        try
        {
            if (oldPointer is not null) await WritePointerAsync(root, "previous.json", oldPointer, cancellationToken);
            await WritePointerAsync(root, "current.json", JsonSerializer.SerializeToUtf8Bytes(new CurrentVersion(1, version, executable)), cancellationToken);
        }
        catch (Exception error)
        {
            if (reuse) throw;
            // This destination was freshly created by the move above; restore the verified
            // staging directory so a failed activation can be retried without deleting data.
            try { Directory.Move(destination, staged); }
            catch (Exception rollback) { throw new AggregateException("Activation failed and the staged version could not be returned.", error, rollback); }
            throw;
        }
    }

    public static async Task RollbackAsync(string installRoot, CancellationToken cancellationToken = default)
    {
        string root = Root(installRoot); EnsureDirectory(root);
        using var installLock = AcquireLock(root);
        _ = ResolvePointer(root, "current.json");
        _ = ResolvePointer(root, "previous.json");
        byte[] current = await File.ReadAllBytesAsync(Path.Combine(root, "current.json"), cancellationToken);
        byte[] previous = await File.ReadAllBytesAsync(Path.Combine(root, "previous.json"), cancellationToken);
        await WritePointerAsync(root, "current.json", previous, cancellationToken);
        // If this second write fails the application still points at the restored version.
        await WritePointerAsync(root, "previous.json", current, cancellationToken);
    }

    /// <summary>Restores a failed update only if no other update changed either pointer.</summary>
    public static async Task<bool> RollbackIfUnchangedAsync(string installRoot, string expectedCurrent, string expectedPrevious, CancellationToken cancellationToken = default)
    {
        string root = Root(installRoot); EnsureDirectory(root);
        using var installLock = AcquireLock(root);
        if (!string.Equals(ResolvePointer(root, "current.json"), Path.GetFullPath(expectedCurrent), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(ResolvePointer(root, "previous.json"), Path.GetFullPath(expectedPrevious), StringComparison.OrdinalIgnoreCase)) return false;
        byte[] current = await File.ReadAllBytesAsync(Path.Combine(root, "current.json"), cancellationToken);
        byte[] previous = await File.ReadAllBytesAsync(Path.Combine(root, "previous.json"), cancellationToken);
        await WritePointerAsync(root, "current.json", previous, cancellationToken);
        await WritePointerAsync(root, "previous.json", current, cancellationToken);
        return true;
    }

    private static async Task WritePointerAsync(string root, string name, byte[] contents, CancellationToken cancellationToken)
    {
        string pointer = Path.Combine(root, name);
        if (File.Exists(pointer) && (File.GetAttributes(pointer) & FileAttributes.ReparsePoint) != 0) throw new IOException("Installed version information cannot be a link.");
        string temporary = Path.Combine(root, ".current-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { await file.WriteAsync(contents, cancellationToken); file.Flush(true); }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, pointer, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static string ResolveCurrent(string installRoot) => ResolvePointer(Root(installRoot), "current.json");

    /// <summary>Checks a previously activated version against a newly verified package before a retry.</summary>
    public static async Task VerifyResumeAsync(string installRoot, string stagedDirectory, string version, string executable, CancellationToken cancellationToken = default)
    {
        string root = Root(installRoot), staging = Path.Combine(root, "staging");
        ValidateVersion(version);
        string staged = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagedDirectory));
        if (!string.Equals(Path.GetDirectoryName(staged), staging, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(staged).StartsWith("mcc-stage-", StringComparison.Ordinal))
            throw new InvalidDataException("Invalid staged package for retry.");
        EnsureDirectory(root); EnsureDirectory(staging); EnsureDirectory(staged);
        using var installLock = AcquireLock(root);
        string current = ResolvePointer(root, "current.json");
        string installed = Path.Combine(root, "versions", version);
        string expected = Path.Combine(installed, executable);
        if (!string.Equals(current, expected, StringComparison.OrdinalIgnoreCase)) throw new IOException("The selected native version changed; automatic retry stopped.");
        await VerifyFilesMatchAsync(staged, installed, cancellationToken);
    }

    private static async Task VerifyFilesMatchAsync(string staged, string installed, CancellationToken cancellationToken)
    {
        static Dictionary<string, string> Files(string baseDirectory)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<string>(); pending.Push(baseDirectory);
            while (pending.TryPop(out string? directory))
            {
                EnsureDirectory(directory);
                foreach (string item in Directory.EnumerateFileSystemEntries(directory))
                {
                    FileAttributes attributes = File.GetAttributes(item);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Installed package contains a link; automatic retry stopped.");
                    if ((attributes & FileAttributes.Directory) != 0) pending.Push(item);
                    else if (!result.TryAdd(Path.GetRelativePath(baseDirectory, item), item)) throw new InvalidDataException("Package contains duplicate paths.");
                }
            }
            return result;
        }
        var source = Files(staged); var destination = Files(installed);
        if (source.Count != destination.Count || source.Keys.Any(key => !destination.ContainsKey(key))) throw new IOException("The installed package differs from the verified package; automatic retry stopped.");
        foreach (var pair in source)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var first = File.OpenRead(pair.Value);
            await using var second = File.OpenRead(destination[pair.Key]);
            byte[] firstHash = await SHA256.HashDataAsync(first, cancellationToken);
            byte[] secondHash = await SHA256.HashDataAsync(second, cancellationToken);
            if (!CryptographicOperations.FixedTimeEquals(firstHash, secondHash))
                throw new IOException("The installed package differs from the verified package; automatic retry stopped.");
        }
    }

    public static bool CanRecoverPrevious(string installRoot)
    {
        try { _ = ResolvePointer(Root(installRoot), "previous.json"); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException) { return false; }
    }

    public static async Task RecoverPreviousAsync(string installRoot, CancellationToken cancellationToken = default)
    {
        string root = Root(installRoot); EnsureDirectory(root);
        using var installLock = AcquireLock(root);
        _ = ResolvePointer(root, "previous.json");
        byte[] previous = await File.ReadAllBytesAsync(Path.Combine(root, "previous.json"), cancellationToken);
        await WritePointerAsync(root, "current.json", previous, cancellationToken);
    }

    private static string ResolvePointer(string root, string name)
    {
        EnsureDirectory(root);
        string pointer = Path.Combine(root, name);
        if (!File.Exists(pointer) || (File.GetAttributes(pointer) & FileAttributes.ReparsePoint) != 0 || new FileInfo(pointer).Length > 4096) throw new InvalidDataException("Installed version information is missing or invalid.");
        var current = JsonSerializer.Deserialize<CurrentVersion>(File.ReadAllText(pointer)) ?? throw new InvalidDataException("Installed version information is invalid.");
        if (current.Format != 1) throw new InvalidDataException("Unsupported installed version information.");
        ValidateVersion(current.Version);
        if (current.Executable is null || !Regex.IsMatch(current.Executable, "^[A-Za-z0-9][A-Za-z0-9 ._-]{0,100}\\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) throw new InvalidDataException("Invalid application executable name.");
        string versions = Path.Combine(root, "versions"), directory = Path.Combine(versions, current.Version);
        EnsureDirectory(versions); EnsureDirectory(directory);
        string path = Path.Combine(directory, current.Executable);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Installed application is missing or is a link.");
        return path;
    }

    private static string Root(string path)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (root.Equals(Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("A filesystem root cannot be used as the installation directory.");
        return root;
    }
    private static void ValidateVersion(string value)
    {
        if (value is null || !Regex.IsMatch(value, "^(0|[1-9][0-9]{0,5})\\.(0|[1-9][0-9]{0,5})\\.(0|[1-9][0-9]{0,5})$", RegexOptions.CultureInvariant)) throw new InvalidDataException("Invalid version identifier.");
    }
    private static void EnsureDirectory(string path)
    {
        if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Installation directory is missing or is a link.");
    }
    private static FileStream AcquireLock(string root)
    {
        string lockPath = Path.Combine(root, ".install.lock");
        if (File.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0) throw new IOException("Install lock cannot be a link.");
        return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
}
