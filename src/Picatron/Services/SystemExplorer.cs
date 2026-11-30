using System.Diagnostics;

namespace Picatron.Services;

public static class SystemExplorer
{
    /// <summary>Abre el explorador de archivos del sistema; si se pasa un archivo, lo selecciona cuando es posible.</summary>
    public static void Reveal(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var args = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
                Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open");
                if (File.Exists(path)) psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add(path);
                Process.Start(psi);
            }
            else
            {
                var dir = File.Exists(path) ? Path.GetDirectoryName(path)! : path;
                var psi = new ProcessStartInfo("xdg-open");
                psi.ArgumentList.Add(dir);
                Process.Start(psi);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"No se pudo abrir el explorador: {ex.Message}");
        }
    }
}
