namespace YATE.Core.Emulation.Files;

public static class VirtualFolderDiskImageBuilder
{
    public static byte[] Build(string folderPath, VirtualDiskImageFormat format)
    {
        return format == VirtualDiskImageFormat.Cpm
            ? BuildCpm(folderPath)
            : BuildFat12(folderPath);
    }

    public static FloppyDiskGeometry GetDefaultGeometry(VirtualDiskImageFormat format)
    {
        return new FloppyDiskGeometry(80, 9, 2, 512);
    }

    private static byte[] BuildCpm(string folderPath)
    {
        byte[] image = PortableCpmDiskFormat.Cpm720K.CreateEmptyImage();
        PortableCpmDiskFileSystem fileSystem = PortableCpmDiskFileSystem.Read(image, PortableCpmDiskFormat.Cpm720K);
        AddFolderFiles(image, fileSystem, folderPath);
        return image;
    }

    private static byte[] BuildFat12(string folderPath)
    {
        byte[] image = PortableFat12DiskFormat.Fat720K.CreateEmptyImage();
        PortableFat12DiskFileSystem fileSystem = PortableFat12DiskFileSystem.Read(image);
        AddFolderFiles(image, fileSystem, folderPath);
        return image;
    }

    private static void AddFolderFiles(byte[] image, IDiskImageFileSystem fileSystem, string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return;
        }

        foreach (string fileName in Directory.EnumerateFiles(folderPath, "*", SearchOption.TopDirectoryOnly).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                fileSystem.AddFile(image, fileName, File.ReadAllBytes(fileName), out _);
            }
            catch
            {
            }
        }
    }

}
