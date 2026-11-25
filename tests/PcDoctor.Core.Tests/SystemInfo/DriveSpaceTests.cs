using PcDoctor.Core.SystemInfo;

namespace PcDoctor.Core.Tests.SystemInfo;

public class DriveSpaceTests
{
    [Fact]
    public void UsedPercent_IsCalculatedFromFreeSpace()
    {
        var drive = new DriveSpace(@"C:\", TotalBytes: 1000, FreeBytes: 250);

        Assert.Equal(750, drive.UsedBytes);
        Assert.Equal(75, drive.UsedPercent, precision: 3);
    }

    [Fact]
    public void UsedPercent_IsZeroForEmptyDrive()
    {
        Assert.Equal(0, new DriveSpace("X:\\", 0, 0).UsedPercent);
    }
}
