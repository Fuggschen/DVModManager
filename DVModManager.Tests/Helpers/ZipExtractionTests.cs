using System.IO.Compression;
using DVModManager.Helpers;
using Xunit;

namespace DVModManager.Tests.Helpers;

public class ZipExtractionTests : IDisposable
{
    private const int WindowsPinnedArchive = 0x80000 | 0x20; // FILE_ATTRIBUTE_PINNED | ARCHIVE
    private static readonly int UnixExecutable = Octal("100755") << 16;

    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "ZipExtraction_" + Guid.NewGuid().ToString("N"));

    public ZipExtractionTests() => Directory.CreateDirectory(_workDir);

    public void Dispose() => TestData.DeleteDirectory(_workDir);

    private static int Octal(string value) => Convert.ToInt32(value, 8);

    private string CreateZip(params (string Name, string Content, int Attributes)[] entries)
    {
        var path = Path.Combine(_workDir, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content, attributes) in entries)
        {
            var entry = archive.CreateEntry(name);
            entry.ExternalAttributes = attributes;
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
        return path;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x20)]                // ARCHIVE
    [InlineData(0x80000 | 0x20)]      // PINNED | ARCHIVE, the attribute from #62
    [InlineData(0x100000 | 0x20)]     // UNPINNED | ARCHIVE
    [InlineData(0x400000 | 0x80000)]  // RECALL_ON_DATA_ACCESS | PINNED
    public void UnixModeFor_WindowsAttributes_ReturnsNull(int attributes)
    {
        Assert.Null(ZipExtraction.UnixModeFor(attributes));
    }

    [Theory]
    [InlineData("100755", "755")]
    [InlineData("100644", "644")]
    [InlineData("100010", "610")] // owner read and write are always added
    [InlineData("104755", "755")] // setuid is dropped
    [InlineData("40755", null)]   // directory
    [InlineData("120777", null)]  // symlink
    public void UnixModeFor_UnixModes_AcceptsOnlyRegularFiles(string modeOctal, string? expectedOctal)
    {
        var expected = expectedOctal == null ? (UnixFileMode?)null : (UnixFileMode)Octal(expectedOctal);
        Assert.Equal(expected, ZipExtraction.UnixModeFor(Octal(modeOctal) << 16));
    }

    [Fact]
    public void ExtractToDirectory_WindowsAndUnixAttributes_FilesAreReadable()
    {
        var zip = CreateZip(
            ("Mod/pinned.dll", "pinned", WindowsPinnedArchive),
            ("Mod/run.sh", "script", UnixExecutable),
            ("Mod/plain.txt", "plain", 0));
        var dest = Path.Combine(_workDir, "out");

        ZipExtraction.ExtractToDirectory(zip, dest);

        Assert.Equal("pinned", File.ReadAllText(Path.Combine(dest, "Mod", "pinned.dll")));
        Assert.Equal("script", File.ReadAllText(Path.Combine(dest, "Mod", "run.sh")));
        Assert.Equal("plain", File.ReadAllText(Path.Combine(dest, "Mod", "plain.txt")));

        if (OperatingSystem.IsWindows()) return;

        var ownerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.True(File.GetUnixFileMode(Path.Combine(dest, "Mod", "pinned.dll")).HasFlag(ownerReadWrite));
        Assert.True(File.GetUnixFileMode(Path.Combine(dest, "Mod", "plain.txt")).HasFlag(ownerReadWrite));
        Assert.Equal((UnixFileMode)Octal("755"), File.GetUnixFileMode(Path.Combine(dest, "Mod", "run.sh")));
    }

    [Fact]
    public void ExtractEntry_OverwritesFileAndAppliesUnixMode()
    {
        var zip = CreateZip(("run.sh", "new", UnixExecutable));
        var dest = Path.Combine(_workDir, "run.sh");
        File.WriteAllText(dest, "old content that is longer");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(dest, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        using (var archive = ZipFile.OpenRead(zip))
            ZipExtraction.ExtractEntry(archive.Entries[0], dest);

        Assert.Equal("new", File.ReadAllText(dest));
        if (!OperatingSystem.IsWindows())
            Assert.Equal((UnixFileMode)Octal("755"), File.GetUnixFileMode(dest));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("Mod/../../evil.txt")]
    public void ExtractToDirectory_EntryEscapingDestination_Throws(string entryName)
    {
        var zip = CreateZip((entryName, "evil", 0));
        var dest = Path.Combine(_workDir, "out");

        Assert.Throws<InvalidOperationException>(() => ZipExtraction.ExtractToDirectory(zip, dest));
        Assert.False(File.Exists(Path.Combine(_workDir, "evil.txt")));
    }

    [Fact]
    public void ExtractToDirectory_BackslashSeparators_CreateFolders()
    {
        var zip = CreateZip(("Mod\\Info.json", "{}", WindowsPinnedArchive));
        var dest = Path.Combine(_workDir, "out");

        ZipExtraction.ExtractToDirectory(zip, dest);

        Assert.Equal("{}", File.ReadAllText(Path.Combine(dest, "Mod", "Info.json")));
    }

    [Fact]
    public void RestoreOwnerAccess_AddsOwnerReadWriteToBrokenFiles()
    {
        if (OperatingSystem.IsWindows()) return;

        var mod = Path.Combine(_workDir, "Mods", "Broken");
        var nested = Path.Combine(mod, "Sub");
        Directory.CreateDirectory(nested);
        var info = Path.Combine(mod, "Info.json");
        var dll = Path.Combine(nested, "Broken.dll");
        File.WriteAllText(info, "{}");
        File.WriteAllText(dll, "dll");
        File.SetUnixFileMode(info, UnixFileMode.GroupExecute);
        File.SetUnixFileMode(dll, UnixFileMode.GroupExecute | UnixFileMode.OtherRead);
        File.SetUnixFileMode(nested, UnixFileMode.GroupExecute);

        ZipExtraction.RestoreOwnerAccess(mod);

        var ownerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(ownerReadWrite | UnixFileMode.GroupExecute, File.GetUnixFileMode(info));
        Assert.Equal(ownerReadWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead, File.GetUnixFileMode(dll));
        Assert.True(File.GetUnixFileMode(nested).HasFlag(ownerReadWrite | UnixFileMode.UserExecute));
        Assert.Equal("dll", File.ReadAllText(dll));
    }
}
