using System.Diagnostics;

namespace Picatron.Services;

public static class SystemExplorer
{
    /// <summary>Opens the system file explorer; if a file is given, selects it when possible.</summary>
    public static void Reveal(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var args = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
                // Full path: never an explorer.exe someone may have left in the current folder.
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, args) { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("/usr/bin/open");
                if (File.Exists(path)) psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add(path);
                Process.Start(psi);
            }
            else
            {
                var dir = File.Exists(path) ? Path.GetDirectoryName(path)! : path;
                var psi = new ProcessStartInfo("/usr/bin/xdg-open");
                psi.ArgumentList.Add(dir);
                Process.Start(psi);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(L.F($"Couldn't open the file explorer: {ex.Message}"));
        }
    }
}
