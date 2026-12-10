using System.Text;
using Picatron.Services;

namespace Picatron.Tests;

public static class RecycleBinTests
{
    private static string WriteInfo(string dir, int version, string original, DateTime deleted, long size)
    {
        var path = Path.Combine(dir, "$IABC123.jpg");
        using var w = new BinaryWriter(File.Create(path));
        w.Write((long)version);
        w.Write(size);
        w.Write(deleted.ToFileTime());
        if (version == 2)
        {
            w.Write(original.Length + 1);
            w.Write(Encoding.Unicode.GetBytes(original + "\0"));
        }
        else
        {
            var fixedPath = new byte[520];
            Encoding.Unicode.GetBytes(original).CopyTo(fixedPath, 0);
            w.Write(fixedPath);
        }
        return path;
    }

    [Test]
    public static void ReadsBothRecordVersions()
    {
        var dir = Directory.CreateTempSubdirectory("picatron-bin-").FullName;
        try
        {
            var when = new DateTime(2026, 12, 1, 10, 30, 0, DateTimeKind.Local);
            foreach (int version in new[] { 1, 2 })
            {
                var info = WriteInfo(dir, version, @"C:\Users\Ana\Pictures\Viaje\playa.jpg", when, 12345);
                var file = RecycleBin.Read(info, Path.Combine(dir, "$RABC123.jpg"));
                Assert.True(file is not null, $"v{version} is read");
                Assert.Equal(@"C:\Users\Ana\Pictures\Viaje\playa.jpg", file!.OriginalPath, $"v{version} original path");
                Assert.Equal("playa.jpg", file.OriginalName, $"v{version} name");
                Assert.Equal(@"C:\Users\Ana\Pictures\Viaje", file.OriginalFolder, $"v{version} folder");
                Assert.True(file.DeletedAt == when && file.Size == 12345, $"v{version} date and size");
            }
            File.WriteAllBytes(Path.Combine(dir, "$Ibad.jpg"), [9, 9, 9]);
            Assert.True(RecycleBin.Read(Path.Combine(dir, "$Ibad.jpg"), "x") is null, "a damaged record is skipped");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public static void RestoreAndDeleteUseTheRecord()
    {
        var dir = Directory.CreateTempSubdirectory("picatron-bin-").FullName;
        try
        {
            var original = Path.Combine(dir, "back", "foto.jpg");
            var data = Path.Combine(dir, "$RABC123.jpg");
            File.WriteAllBytes(data, [1, 2, 3]);
            var info = WriteInfo(dir, 2, original, DateTime.Now, 3);
            var restored = RecycleBin.Restore(RecycleBin.Read(info, data)!);
            Assert.True(restored == original && File.Exists(original) && !File.Exists(data) && !File.Exists(info), "restored to its folder (created)");

            // Name taken now → « (2)»
            File.WriteAllBytes(data, [4]);
            info = WriteInfo(dir, 2, original, DateTime.Now, 1);
            restored = RecycleBin.Restore(RecycleBin.Read(info, data)!);
            Assert.Equal(Path.Combine(dir, "back", "foto (2).jpg"), restored, "a taken name gets a counter");

            File.WriteAllBytes(data, [5]);
            info = WriteInfo(dir, 2, original, DateTime.Now, 1);
            Assert.True(RecycleBin.Delete(RecycleBin.Read(info, data)!) && !File.Exists(data) && !File.Exists(info), "deleted for good");
        }
        finally { Directory.Delete(dir, true); }
    }
}
