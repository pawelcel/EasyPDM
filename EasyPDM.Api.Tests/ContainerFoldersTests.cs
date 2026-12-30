namespace EasyPDM.Api.Tests;

public class ContainerFoldersTests
{
    private static readonly string[] Mounts =
    [
        "600 500 0:50 / / rw,relatime - overlay overlay rw",
        "601 600 0:51 / /proc rw - proc proc rw",
        "602 600 8:1 /var/lib/docker/volumes/pdm-data/_data /data rw - ext4 /dev/sda1 rw",
        "603 600 8:2 /srv /mnt/my\\040disk rw - ext4 /dev/sdb1 rw",
    ];

    [Theory]
    [InlineData("/data", false)]
    [InlineData("/data/storage2", false)]
    [InlineData("/mnt/my disk/files", false)]
    [InlineData("/database", true)]
    [InlineData("/mnt/other", true)]
    [InlineData("/app/storage", true)]
    public void Only_a_mounted_folder_outlives_the_container(string path, bool lost)
    {
        if (OperatingSystem.IsWindows())
            return; // The paths of a Linux container are not absolute there.
        Assert.Equal(lost, ContainerFolders.IsLostOnUpdate(path, Mounts));
    }
}
