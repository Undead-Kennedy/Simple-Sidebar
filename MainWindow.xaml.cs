using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SimpleSidebar;

public partial class MainWindow : Window
{
    const string InternalFormat = "SimpleSidebar.Path";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValue = "Simple-Sidebar";

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x80;
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    readonly Settings _s = Settings.Load();
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    FileSystemWatcher? _watcher;
    AppBarHelper? _bar;
    ObservableCollection<Node> _nodes = new();

    Point _downPos;
    Node? _downNode;
    Node? _hot;

    public MainWindow()
    {
        InitializeComponent();
        _debounce.Tick += (_, _) => { _debounce.Stop(); Reload(); };
        Reload();
        StartWatcher();
    }

    // ---------- AppBar ----------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW); // fora do Alt+Tab
        _bar = new AppBarHelper(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        Dock();
    }

    protected override void OnClosed(EventArgs e)
    {
        _bar?.Remove();
        _watcher?.Dispose();
        base.OnClosed(e);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_bar != null && (uint)msg == _bar.CallbackMessage && wParam.ToInt32() == AppBarHelper.ABN_POSCHANGED)
        {
            Dock();
            handled = true;
        }
        return IntPtr.Zero;
    }

    void Dock()
    {
        int px = (int)Math.Round(_s.Width * VisualTreeHelper.GetDpi(this).DpiScaleX);
        _bar?.Dock(_s.Edge == "Left", px);
    }

    // ---------- Árvore ----------

    void Reload()
    {
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectExpanded(_nodes, expanded);
        Directory.CreateDirectory(_s.RootFolder);
        _nodes = new ObservableCollection<Node>(Library.Load(_s.RootFolder, null, expanded));
        Tree.ItemsSource = _nodes;
    }

    static void CollectExpanded(IEnumerable<Node> nodes, HashSet<string> into)
    {
        foreach (var n in nodes)
        {
            if (n.IsFolder && n.IsExpanded) into.Add(n.Path);
            CollectExpanded(n.Children, into);
        }
    }

    void StartWatcher()
    {
        _watcher?.Dispose();
        Directory.CreateDirectory(_s.RootFolder);
        _watcher = new FileSystemWatcher(_s.RootFolder)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
        };
        _watcher.Created += OnFsChange;
        _watcher.Deleted += OnFsChange;
        _watcher.Renamed += OnFsChange;
        _watcher.EnableRaisingEvents = true;
    }

    void OnFsChange(object? sender, FileSystemEventArgs e) =>
        Dispatcher.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });

    static Node? NodeFrom(object? source)
    {
        var d = source as DependencyObject;
        while (d != null && d is not TreeViewItem)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        return (d as TreeViewItem)?.DataContext as Node;
    }

    // ---------- Clique e início do arrastar ----------

    void Tree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _downPos = e.GetPosition(null);
        _downNode = NodeFrom(e.OriginalSource);
    }

    void Tree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _downNode == null) return;
        var diff = e.GetPosition(null) - _downPos;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var node = _downNode;
        _downNode = null;
        DragDrop.DoDragDrop(Tree, new DataObject(InternalFormat, node.Path), DragDropEffects.Move);
    }

    void Tree_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var node = NodeFrom(e.OriginalSource);
        var pressed = _downNode;
        _downNode = null;
        if (node == null || node != pressed) return;

        if (node.IsFolder)
        {
            node.IsExpanded = !node.IsExpanded;
            return;
        }

        try { Process.Start(new ProcessStartInfo(node.Path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Não foi possível abrir", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ---------- Arrastar e soltar ----------

    static DragDropEffects EffectsFor(IDataObject d)
    {
        if (d.GetDataPresent(InternalFormat)) return DragDropEffects.Move;
        if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0)
            return f.All(Library.IsShortcut) ? DragDropEffects.Move : DragDropEffects.Link;
        return DragDropEffects.None;
    }

    /// <summary>Pasta de destino sob o cursor: a própria pasta, a pasta do atalho, ou null = raiz.</summary>
    static Node? DropFolderNode(object? source)
    {
        var n = NodeFrom(source);
        return n == null ? null : n.IsFolder ? n : n.Parent;
    }

    void SetHot(Node? n)
    {
        if (_hot == n) return;
        if (_hot != null) _hot.IsDropTarget = false;
        _hot = n;
        if (_hot != null) _hot.IsDropTarget = true;
    }

    void Win_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = EffectsFor(e.Data);
        SetHot(e.Effects == DragDropEffects.None ? null : DropFolderNode(e.OriginalSource));
        e.Handled = true;
    }

    void Win_DragLeave(object sender, DragEventArgs e) => SetHot(null);

    void Win_Drop(object sender, DragEventArgs e)
    {
        var folder = DropFolderNode(e.OriginalSource);
        var dest = folder?.Path ?? _s.RootFolder;
        SetHot(null);

        bool changed = false;
        try
        {
            if (e.Data.GetDataPresent(InternalFormat))
            {
                changed = Library.MoveInto((string)e.Data.GetData(InternalFormat)!, dest);
            }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var f in files)
                {
                    if (Library.IsShortcut(f)) changed |= Library.MoveInto(f, dest);
                    else { Library.ShortcutInto(f, dest); changed = true; }
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Erro ao soltar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        if (folder != null) folder.IsExpanded = true;
        if (!changed) e.Effects = DragDropEffects.None;
        e.Handled = true;
        Reload();
    }

    // ---------- Menu de contexto ----------

    static MenuItem Item(string header, Action action, bool check = false)
    {
        var mi = new MenuItem { Header = header, IsChecked = check };
        mi.Click += (_, _) => action();
        return mi;
    }

    void Tree_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var node = NodeFrom(e.OriginalSource);
        var menu = new ContextMenu();

        var folderPath = node == null ? _s.RootFolder : node.IsFolder ? node.Path : Path.GetDirectoryName(node.Path)!;
        menu.Items.Add(Item(node?.IsFolder == true ? "Nova subpasta…" : "Nova pasta…", () => NewFolder(folderPath)));

        if (node != null)
        {
            menu.Items.Add(Item("Renomear…", () => RenameNode(node)));
            menu.Items.Add(Item("Excluir", () => DeleteNode(node)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(node.IsFolder ? "Abrir no Explorer" : "Mostrar no Explorer", () =>
                Process.Start("explorer.exe", node.IsFolder ? $"\"{node.Path}\"" : $"/select,\"{node.Path}\"")));
        }

        menu.IsOpen = true;
        e.Handled = true;
    }

    void NewFolder(string parentDir)
    {
        var name = InputDialog.Ask(this, "Nova pasta", "Nome da pasta:");
        if (name == null) return;
        Run(() => Library.CreateFolder(parentDir, name));
    }

    void RenameNode(Node node)
    {
        var name = InputDialog.Ask(this, "Renomear", "Novo nome:", node.Name);
        if (name == null || name == node.Name) return;
        Run(() => Library.Rename(node, name));
    }

    void DeleteNode(Node node)
    {
        var what = node.IsFolder ? $"a pasta \"{node.Name}\" e tudo dentro dela" : $"o atalho \"{node.Name}\"";
        if (MessageBox.Show(this, $"Enviar {what} para a Lixeira?", "Excluir",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Run(() => Library.Delete(node));
    }

    void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Erro", MessageBoxButton.OK, MessageBoxImage.Warning); }
        Reload();
    }

    // ---------- Barra superior e configurações ----------

    void NewFolderBtn_Click(object sender, RoutedEventArgs e) => NewFolder(_s.RootFolder);

    void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SettingsBtn, Placement = PlacementMode.Bottom };
        menu.Items.Add(Item("Escolher pasta de atalhos…", ChooseRoot));
        menu.Items.Add(Item("Abrir pasta no Explorer", () => Process.Start("explorer.exe", $"\"{_s.RootFolder}\"")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Lado esquerdo", () => SetEdge("Left"), _s.Edge == "Left"));
        menu.Items.Add(Item("Lado direito", () => SetEdge("Right"), _s.Edge == "Right"));

        var width = new MenuItem { Header = "Largura" };
        foreach (var w in new[] { 220, 260, 320, 400 })
            width.Items.Add(Item($"{w} px", () => { _s.Width = w; _s.Save(); Dock(); }, _s.Width == w));
        menu.Items.Add(width);

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Iniciar com o Windows", ToggleAutostart, IsAutostart()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Sair", Close));
        menu.IsOpen = true;
    }

    void ChooseRoot()
    {
        var dlg = new OpenFolderDialog { Title = "Pasta que guarda os atalhos", InitialDirectory = _s.RootFolder };
        if (dlg.ShowDialog(this) != true) return;
        _s.RootFolder = dlg.FolderName;
        _s.Save();
        _nodes.Clear();
        Reload();
        StartWatcher();
    }

    void SetEdge(string edge)
    {
        _s.Edge = edge;
        _s.Save();
        Dock();
    }

    static bool IsAutostart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) != null;
    }

    static void ToggleAutostart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key == null) return;
        if (key.GetValue(RunValue) != null) key.DeleteValue(RunValue);
        else key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
    }
}
