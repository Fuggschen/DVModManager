using System.IO.Compression;
using System.Runtime.Versioning;

namespace DVModManager.Helpers;

/// <summary>
/// Extracts zip archives without trusting the archive's attribute field as a Unix mode.
/// .NET's <c>ExtractToFile</c> applies <c>ExternalAttributes &gt;&gt; 16</c> as the file mode on
/// Unix whenever it is non-zero, also for zips made on Windows, where those bits hold DOS
/// attributes. FILE_ATTRIBUTE_PINNED (0x80000) then becomes mode 0o010 and the owner can no
/// longer read the file (#62).
/// </summary>
public static class ZipExtraction
{
    private const int UnixFileTypeMask = 0xF000;
    private const int UnixRegularFile = 0x8000;
    private const int UnixPermissionBits = 0x1FF; // 0o777, drops setuid, setgid and sticky

    /// <summary>
    /// Extracts a zip entry-by-entry, normalizing Windows-style <c>\</c> separators
    /// in entry paths (which are not separators on Unix) and validating that every
    /// destination stays inside <paramref name="destinationDir"/> (zip-slip) (H4).
    /// </summary>
    public static void ExtractToDirectory(string zipPath, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        var rootFull = Path.GetFullPath(destinationDir);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
            rootFull += Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        using var archive = ZipFile.OpenRead(zipPath);

        foreach (var entry in archive.Entries)
        {
            // Normalize entry path: '\' → '/' then to the platform separator
            var relative = entry.FullName.Replace('\\', '/');
            while (relative.StartsWith('/')) relative = relative.TrimStart('/');

            var destination = Path.GetFullPath(Path.Combine(rootFull, relative));
            if (!destination.StartsWith(rootFull, comparison))
                throw new InvalidOperationException($"Zip entry '{entry.FullName}' escapes extraction directory.");

            if (string.IsNullOrEmpty(entry.Name)) // directory entry
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            ExtractEntry(entry, destination);
        }
    }

    /// <summary>
    /// Writes one entry to <paramref name="destinationPath"/>, overwriting an existing file.
    /// On Unix the entry's mode is used only when <see cref="UnixModeFor"/> accepts it.
    /// </summary>
    public static void ExtractEntry(ZipArchiveEntry entry, string destinationPath)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        var mode = UnixModeFor(entry.ExternalAttributes);
        if (mode != null && !OperatingSystem.IsWindows())
            options.UnixCreateMode = mode;

        using (var source = entry.Open())
        using (var target = new FileStream(destinationPath, options))
            source.CopyTo(target);

        // UnixCreateMode only applies to a new file, so an overwritten one gets its mode here.
        if (mode is { } m && !OperatingSystem.IsWindows())
            File.SetUnixFileMode(destinationPath, m);

        try { File.SetLastWriteTime(destinationPath, entry.LastWriteTime.DateTime); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { }
    }

    /// <summary>
    /// Returns the Unix mode to give an extracted file, or null for the platform default.
    /// The upper 16 bits count as a Unix mode only when their file type is "regular file";
    /// Windows attribute bits never reach 0x8000 after the shift. Owner read and write are
    /// always added so a file the manager extracted can be read and replaced again.
    /// </summary>
    internal static UnixFileMode? UnixModeFor(int externalAttributes)
    {
        var unix = (int)((uint)externalAttributes >> 16);
        if ((unix & UnixFileTypeMask) != UnixRegularFile) return null;
        return (UnixFileMode)(unix & UnixPermissionBits) | UnixFileMode.UserRead | UnixFileMode.UserWrite;
    }

    /// <summary>
    /// Gives the owner back read and write access (and search access on directories) below
    /// <paramref name="root"/>, for mods extracted before #62 was fixed. Only adds bits.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    public static void RestoreOwnerAccess(string root)
    {
        const UnixFileMode dirAccess = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode fileAccess = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            try
            {
                AddMissing(dir, dirAccess);
                foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    // A symlink's target is not part of the mod; leave it alone.
                    if (item.LinkTarget != null) continue;
                    if (item is DirectoryInfo) pending.Push(item.FullName);
                    else AddMissing(item.FullName, fileAccess);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static void AddMissing(string path, UnixFileMode required)
    {
        try
        {
            var current = File.GetUnixFileMode(path);
            if ((current & required) != required)
                File.SetUnixFileMode(path, current | required);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
