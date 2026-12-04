namespace Picatron.Services;

/// <summary>Una imagen tal como se guarda en el índice en disco.</summary>
public record CachedImage(string Path, long Size, long ModifiedTicks, int Width, int Height, ulong Hash);

/// <summary>
/// Índice de imágenes en %LOCALAPPDATA%\Picatron\index.bin: permite mostrar la galería al instante al
/// arrancar y comprobar después, en segundo plano, solo lo que cambió. Formato binario por velocidad.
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
            list.Clear(); // índice dañado: se reconstruye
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
        catch { /* sin índice, el próximo arranque simplemente indexa de nuevo */ }
    }

    public static void Delete()
    {
        try { File.Delete(FilePath); }
        catch (IOException) { /* en uso o ya borrado: se reescribe al guardar el índice nuevo */ }
        catch (UnauthorizedAccessException) { /* sin permiso: igual que arriba */ }
    }
}
