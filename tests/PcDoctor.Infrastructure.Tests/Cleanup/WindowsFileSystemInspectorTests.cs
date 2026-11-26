using PcDoctor.Core.Cleanup;
using PcDoctor.Infrastructure.Cleanup;
using static PcDoctor.Infrastructure.Tests.Cleanup.TestFileSystem;

namespace PcDoctor.Infrastructure.Tests.Cleanup;

public sealed class WindowsFileSystemInspectorTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly WindowsFileSystemInspector _inspector = new();

    public void Dispose()
    {
        RemoveJunction(Path.Combine(_temp.Path, "root", "link"));
        _temp.Dispose();
    }

    [Fact]
    public void Probe_ReturnsStableIdentity()
    {
        var file = CreateOldFile(Path.Combine(_temp.Path, "a.tmp"), 123);

        var first = _inspector.Probe(file, checkDeletable: false);
        var second = _inspector.Probe(file, checkDeletable: true);

        Assert.Equal(ProbeStatus.Ok, first.Status);
        Assert.Equal(first.Identity, second.Identity);
        Assert.Equal(123, first.Identity!.Value.Size);
        Assert.Equal(1u, first.Identity.Value.LinkCount);
        Assert.NotEqual(0ul, first.Identity.Value.FileIndex);
    }

    [Fact]
    public void ReplacedFile_WithSameNameSizeAndTimes_HasDifferentIdentity()
    {
        var file = CreateOldFile(Path.Combine(_temp.Path, "a.tmp"), 64);
        var original = _inspector.Probe(file, checkDeletable: false).Identity!.Value;

        File.Delete(file);
        CreateOldFile(file, 64);
        File.SetCreationTimeUtc(file, original.CreationTimeUtc);
        File.SetLastWriteTimeUtc(file, original.LastWriteTimeUtc);
        var replaced = _inspector.Probe(file, checkDeletable: false).Identity!.Value;

        Assert.Equal(original.Size, replaced.Size);
        Assert.Equal(original.LastWriteTimeUtcTicks, replaced.LastWriteTimeUtcTicks);
        Assert.NotEqual(original, replaced); // отличается идентификатор файла NTFS
    }

    [Fact]
    public void FileOpenWithoutDeleteSharing_IsInUse()
    {
        var file = CreateOldFile(Path.Combine(_temp.Path, "locked.tmp"));
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.Equal(ProbeStatus.InUse, _inspector.Probe(file, checkDeletable: true).Status);
        Assert.Equal(ProbeStatus.Ok, _inspector.Probe(file, checkDeletable: false).Status);
    }

    [Fact]
    public void MissingFile_IsNotFound()
    {
        Assert.Equal(ProbeStatus.NotFound, _inspector.Probe(Path.Combine(_temp.Path, "nope.tmp"), checkDeletable: true).Status);
    }

    [Fact]
    public void Junction_IsReportedAsReparsePoint_AndDetectedOnPath()
    {
        var root = Path.Combine(_temp.Path, "root");
        var outside = Path.Combine(_temp.Path, "outside");
        CreateOldFile(Path.Combine(outside, "precious.txt"));
        Directory.CreateDirectory(root);
        var link = Path.Combine(root, "link");
        CreateJunction(link, outside);

        Assert.Equal(ProbeStatus.ReparsePoint, _inspector.Probe(link, checkDeletable: false).Status);
        Assert.True(_inspector.PathContainsReparsePoint(root, Path.Combine(link, "precious.txt")));
    }

    [Fact]
    public void NormalNestedPath_HasNoReparsePoint()
    {
        var root = Path.Combine(_temp.Path, "root");
        var file = CreateOldFile(Path.Combine(root, "a", "b", "c.tmp"));

        Assert.False(_inspector.PathContainsReparsePoint(root, file));
    }

    [Fact]
    public void PathOutsideRoot_IsTreatedAsUnsafe()
    {
        var root = Path.Combine(_temp.Path, "Temp");
        var sibling = CreateOldFile(Path.Combine(_temp.Path, "Temp2", "a.tmp"));
        Directory.CreateDirectory(root);

        Assert.True(_inspector.PathContainsReparsePoint(root, sibling));
    }

    [Fact]
    public void HardLinkedFile_ReportsLinkCount()
    {
        var file = CreateOldFile(Path.Combine(_temp.Path, "a.tmp"));
        CreateHardLink(Path.Combine(_temp.Path, "b.tmp"), file);

        Assert.Equal(2u, _inspector.Probe(file, checkDeletable: false).Identity!.Value.LinkCount);
    }
}
