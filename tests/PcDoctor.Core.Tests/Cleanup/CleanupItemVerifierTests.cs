using PcDoctor.Core.Cleanup;
using static PcDoctor.Core.Tests.Cleanup.CleanupTestData;

namespace PcDoctor.Core.Tests.Cleanup;

public class CleanupItemVerifierTests
{
    private readonly FakeFileSystem _fs = new();
    private readonly CleanupItemVerifier _verifier;

    public CleanupItemVerifierTests()
    {
        _verifier = new CleanupItemVerifier(Policy, _fs);
    }

    [Fact]
    public void UnchangedFile_IsVerified()
    {
        var item = Item("a.tmp");
        _fs.Add(item);

        Assert.Null(_verifier.Verify(item));
    }

    [Fact]
    public void ReplacedFile_WithSameSizeAndTimes_IsRejected()
    {
        // Подмена: другой файл с тем же именем, размером и датами, но другим идентификатором NTFS.
        var item = Item("a.tmp");
        _fs.Files[item.Path] = new FileProbe(ProbeStatus.Ok, item.Identity with { FileIndex = item.Identity.FileIndex + 1 });

        Assert.Equal(SkipReason.Changed, _verifier.Verify(item));
    }

    [Theory]
    [InlineData(nameof(FileIdentity.VolumeSerialNumber))]
    [InlineData(nameof(FileIdentity.Size))]
    [InlineData(nameof(FileIdentity.CreationTimeUtcTicks))]
    [InlineData(nameof(FileIdentity.LastWriteTimeUtcTicks))]
    public void AnyIdentityChange_IsRejected(string field)
    {
        var item = Item("a.tmp");
        var id = item.Identity;
        var changed = field switch
        {
            nameof(FileIdentity.VolumeSerialNumber) => id with { VolumeSerialNumber = id.VolumeSerialNumber + 1 },
            nameof(FileIdentity.Size) => id with { Size = id.Size + 1 },
            nameof(FileIdentity.CreationTimeUtcTicks) => id with { CreationTimeUtcTicks = id.CreationTimeUtcTicks + 1 },
            _ => id with { LastWriteTimeUtcTicks = id.LastWriteTimeUtcTicks + 1 },
        };
        _fs.Files[item.Path] = new FileProbe(ProbeStatus.Ok, changed);

        Assert.Equal(SkipReason.Changed, _verifier.Verify(item));
    }

    [Theory]
    [InlineData(ProbeStatus.NotFound, SkipReason.Missing)]
    [InlineData(ProbeStatus.InUse, SkipReason.InUse)]
    [InlineData(ProbeStatus.AccessDenied, SkipReason.AccessDenied)]
    [InlineData(ProbeStatus.ReparsePoint, SkipReason.Link)]
    [InlineData(ProbeStatus.NotAFile, SkipReason.Changed)]
    public void FileState_MapsToSkipReason(ProbeStatus status, SkipReason expected)
    {
        var item = Item("a.tmp");
        _fs.Files[item.Path] = new FileProbe(status);

        Assert.Equal(expected, _verifier.Verify(item));
    }

    [Fact]
    public void FileWithHardLinks_IsRejected()
    {
        var item = Item("a.tmp");
        _fs.Files[item.Path] = new FileProbe(ProbeStatus.Ok, item.Identity with { LinkCount = 2 });

        Assert.Equal(SkipReason.MultipleLinks, _verifier.Verify(item));
    }

    [Fact]
    public void FolderTurnedIntoJunction_IsRejected_BeforeTouchingTheFile()
    {
        var item = Item(@"sub\a.tmp");
        _fs.Add(item);
        _fs.ReparseDirectories.Add(Root + @"\sub");

        Assert.Equal(SkipReason.Link, _verifier.Verify(item));
        Assert.Equal(0, _fs.ProbeCalls);
    }

    [Fact]
    public void UnsafePath_IsRejected_WithoutFileSystemAccess()
    {
        var item = new CleanupItem(@"C:\Users\Test\Documents\a.txt", Root, Identity());

        Assert.Equal(SkipReason.Unsafe, _verifier.Verify(item));
        Assert.Equal(0, _fs.ProbeCalls);
    }
}
