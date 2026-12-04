namespace Picatron.Services;

/// <summary>An image as stored in the on-disk index.</summary>
public record CachedImage(string Path, long Size, long ModifiedTicks, int Width, int Height, ulong Hash);

/// <summary>
/// Image index at %LOCALAPPDATA%\Picatron\index.bin: lets the gallery show instantly at
/// startup and then check, in the background, only what changed. Binary format for speed.
/// </summary>
public static class IndexCache
{
    private const int Version = 1;
    private static readonly string FilePath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Picatron", "index.bin");

    public static List<CachedImage> Load()
    {
        var list = new List<CachedImage>();
        try
        {
            if (!File.Exists(FilePath)) return list;
            using var reader = new BinaryReader(File.OpenRead(FilePath));
            if (reader.ReadInt32() != 0x58434950 /* "PICX" */ || reader.ReadInt32() != Version) return list;
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
                list.Add(new CachedImage(reader.ReadString(), reader.ReadInt64(), reader.ReadInt64(),
                    reader.ReadInt32(), reader.ReadInt32(), reader.ReadUInt64()));
        }
        catch
        {
            list.Clear(); // damaged index: it's rebuilt
        }
        return list;
    }

    public static void Save(IReadOnlyCollection<CachedImage> images)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            using (var writer = new BinaryWriter(File.Create(tmp)))
            {
                writer.Write(0x58434950);
                writer.Write(Version);
                writer.Write(images.Count);
                foreach (var i in images)
                {
                    writer.Write(i.Path);
                    writer.Write(i.Size);
                    writer.Write(i.ModifiedTicks);
                    writer.Write(i.Width);
                    writer.Write(i.Height);
                    writer.Write(i.Hash);
                }
            }
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* without an index, the next startup simply indexes again */ }
    }

    public static void Delete()
    {
        try { File.Delete(FilePath); }
        catch (IOException) { /* in use or already deleted: rewritten when the new index is saved */ }
        catch (UnauthorizedAccessException) { /* no permission: same as above */ }
    }
}
