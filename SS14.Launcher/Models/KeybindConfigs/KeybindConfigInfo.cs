using System.IO;
using Microsoft.Toolkit.Mvvm.ComponentModel;

namespace SS14.Launcher.Models.KeybindConfigs;

public sealed class KeybindConfigInfo : ObservableObject
{
    private bool _selected;

    public KeybindConfigInfo(string filePath, bool selected)
    {
        FilePath = Path.GetFullPath(filePath);
        FileName = Path.GetFileName(FilePath);
        Name = Path.GetFileNameWithoutExtension(FilePath);
        _selected = selected;
    }

    public string FilePath { get; }
    public string FileName { get; }
    public string Name { get; }

    public bool Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }
}
