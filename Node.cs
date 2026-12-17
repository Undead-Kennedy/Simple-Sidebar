using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media;

namespace SimpleSidebar;

public sealed class Node : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsFolder { get; set; }
    public ImageSource? Icon { get; set; }

    // Ícone grande só é carregado se a visão de ícones grandes for aberta.
    ImageSource? _bigIcon;
    public ImageSource? BigIcon => _bigIcon ??= IsFolder
        ? IconLoader.CustomFolder(Path, 256) ?? IconLoader.BigFolder
        : IconLoader.GetBig(Path);

    public Node? Parent { get; set; }
    public ObservableCollection<Node> Children { get; } = new();

    bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (_isExpanded != value) { _isExpanded = value; Raise(nameof(IsExpanded)); } }
    }

    bool _isDropTarget;
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set { if (_isDropTarget != value) { _isDropTarget = value; Raise(nameof(IsDropTarget)); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}
