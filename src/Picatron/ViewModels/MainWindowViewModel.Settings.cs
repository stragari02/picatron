using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

// Settings: what to index, what to skip and how to render.
public partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SettingsOnlyFolders))]
    private bool _settingsAllDrives = true;

    public bool SettingsOnlyFolders
    {
        get => !SettingsAllDrives;
        set => SettingsAllDrives = !value;
    }

    [ObservableProperty] private ObservableCollection<string> _settingsFolders = new();
    [ObservableProperty] private string _settingsExcluded = string.Empty;
    [ObservableProperty] private int _settingsRenderIndex; // 0 = CPU, 1 = GPU
    [ObservableProperty] private bool _settingsIncludeVideos;

    // ── Themes ──

    public IReadOnlyList<Palette> Themes => Theme.All;

    /// <summary>Chosen theme: applied instantly to every window and saved.</summary>
    public Palette SelectedTheme
    {
        get => Theme.Current;
        set
        {
            if (value is null || value == Theme.Current) return;
            Theme.Apply(value);
            Settings.ThemeId = value.Id;
            Settings.Save();
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private void OpenSettings()
    {
        SettingsAllDrives = Settings.IndexedFolders.Count == 0;
        SettingsFolders = new ObservableCollection<string>(Settings.IndexedFolders);
        SettingsExcluded = string.Join(Environment.NewLine, Settings.ExcludedFolders);
        SettingsRenderIndex = Settings.UseGpu ? 1 : 0;
        SettingsIncludeVideos = Settings.IncludeVideos;
        DialogError = null;
        Dialog = DialogKind.Settings;
    }

    [RelayCommand]
    private async Task AddIndexedFolder()
    {
        if (PickFolder is null) return;
        if (await PickFolder("Folder to index") is { } folder && !SettingsFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            SettingsFolders.Add(folder);
            SettingsAllDrives = false;
        }
    }

    [RelayCommand]
    private void RemoveIndexedFolder(string folder) => SettingsFolders.Remove(folder);

    [RelayCommand]
    private void ResetExcluded() =>
        SettingsExcluded = string.Join(Environment.NewLine, ImageScanner.DefaultSkippedFolders.Order());

    [RelayCommand]
    private async Task SaveSettings()
    {
        if (!SettingsAllDrives && SettingsFolders.Count == 0)
        {
            DialogError = "Add at least one folder or choose «All drives».";
            return;
        }
        var folders = SettingsAllDrives ? new List<string>() : SettingsFolders.ToList();
        var excluded = SettingsExcluded.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool scopeChanged = !folders.SequenceEqual(Settings.IndexedFolders, StringComparer.OrdinalIgnoreCase)
                            || !excluded.Order().SequenceEqual(Settings.ExcludedFolders.Order(), StringComparer.OrdinalIgnoreCase)
                            || SettingsIncludeVideos != Settings.IncludeVideos;
        Settings.IncludeVideos = SettingsIncludeVideos;
        bool gpuChanged = (SettingsRenderIndex == 1) != Settings.UseGpu;

        Settings.IndexedFolders = folders;
        Settings.ExcludedFolders = excluded;
        Settings.UseGpu = SettingsRenderIndex == 1;
        Settings.Save();
        Dialog = DialogKind.None;

        if (scopeChanged) await LoadAsync();
        if (gpuChanged) Status = "The rendering mode will change the next time you open Picatron.";
    }

    [RelayCommand]
    private async Task ClearIndex()
    {
        Dialog = DialogKind.None;
        IndexCache.Delete();
        Status = "Index cleared: indexing again…";
        await LoadAsync();
    }
}
