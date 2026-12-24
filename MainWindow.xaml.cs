using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

    // Ocultar automaticamente: _pos vai de 0 (escondida) a 1 (visível).
    readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly DispatcherTimer _slideTimer = new() { Interval = TimeSpan.FromMilliseconds(15) };
    double _pos = 1, _target = 1;
    int _busy;            // > 0 enquanto há menu, diálogo ou arrasto: a barra não esconde
    int _edgeTicks;
    int _offset;          // distância (px) da borda quando abre ao lado do menu Iniciar
    const double EdgeDeadZone = 0.25;   // fração superior da borda que ignora o mouse
    int _fsTick;         // reavalia a tela cheia a cada 5 ticks (~200 ms)
    bool _fullscreen;
    DateTime _lastInside = DateTime.UtcNow;

    // Visão de ícones grandes: mostra o conteúdo de uma pasta por vez (null = raiz).
    Node? _current;
    string? _currentPath;
    bool IconMode => _s.View == "Icons";

    public MainWindow()
    {
        InitializeComponent();
        _debounce.Tick += (_, _) => { _debounce.Stop(); Reload(); };
        _hoverTimer.Tick += HoverTick;
        _slideTimer.Tick += SlideTick;
        Reload();
        ApplyView();
        StartWatcher();
        Loaded += async (_, _) => await UpdateOnStartup();
    }

    // ---------- Atualização ----------

    bool _updating;

    async Task UpdateOnStartup()
    {
        if (!Updater.CanSelfUpdate) return;
        await Updater.CleanUp();
        await Task.Delay(TimeSpan.FromSeconds(5));   // dá tempo de a rede subir no logon
        await CheckForUpdates(manual: false);
    }

    /// <summary>Procura versão nova. Na verificação automática só fala se houver o que instalar.</summary>
    async Task CheckForUpdates(bool manual)
    {
        const string Title = "Atualização";
        if (_updating) return;
        _updating = true;
        try
        {
            var release = await Updater.Check();
            if (release == null)
            {
                if (manual) Msg($"Você já está na versão mais recente ({Updater.Current}).", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            // Não interrompe jogo nem vídeo: pergunta quando a tela cheia acabar.
            while (!manual && Fullscreen.IsActive()) await Task.Delay(TimeSpan.FromMinutes(1));
            if (Msg($"A versão {release.Version} está disponível (a sua é a {Updater.Current}).\n\nAtualizar agora? A barra reinicia sozinha.",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            await Updater.Install(release);
            Updater.Restart();
            Close();
        }
        catch (Exception ex)
        {
            // Sem internet no início não é motivo para aviso.
            if (manual || ex is not System.Net.Http.HttpRequestException)
                Msg(ex.Message, "Não foi possível atualizar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _updating = false; }
    }

    // ---------- AppBar ----------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW); // fora do Alt+Tab
        _bar = new AppBarHelper(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        ApplyMode();
    }

    protected override void OnClosed(EventArgs e)
    {
        _hoverTimer.Stop();
        _slideTimer.Stop();
        _bar?.Remove();
        _watcher?.Dispose();
        base.OnClosed(e);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_bar != null && !_s.AutoHide && (uint)msg == _bar.CallbackMessage
            && wParam.ToInt32() == AppBarHelper.ABN_POSCHANGED)
        {
            Dock();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // Largura que cabe exatamente um ícone grande (tile de 94 + margens e barra de rolagem).
    const int SingleColumnWidth = 122;

    bool Narrow => IconMode && _s.SingleColumn;

    int WidthPx() => (int)Math.Round((Narrow ? SingleColumnWidth : _s.Width) * VisualTreeHelper.GetDpi(this).DpiScaleX);

    void Dock() => _bar?.Dock(_s.Edge == "Left", WidthPx());

    /// <summary>Aplica o modo atual: fixa (reserva a faixa da tela) ou oculta automaticamente.</summary>
    void ApplyMode()
    {
        if (_bar == null) return;
        if (_s.AutoHide)
        {
            _bar.Remove();                 // libera a faixa reservada
            _pos = _target = 1;            // começa visível; esconde sozinha ao tirar o mouse
            _offset = 0;
            _lastInside = DateTime.UtcNow;
            PlaceFloating();
            _hoverTimer.Start();
        }
        else
        {
            _hoverTimer.Stop();
            _slideTimer.Stop();
            Dock();
        }
    }

    void PlaceFloating()
    {
        var (top, bottom) = AppBarHelper.WorkAreaVertical();
        int w = WidthPx();
        // Escondida fica sempre fora da tela; visível, fica a _offset pixels da borda.
        int x = _s.Edge == "Left"
            ? (int)Math.Round((_offset + w) * _pos - w)
            : (int)Math.Round(AppBarHelper.ScreenWidth - (_offset + w) * _pos);
        _bar?.Place(x, top, w, bottom - top);
    }

    void SetTarget(double target)
    {
        _target = target;
        _slideTimer.Start();
    }

    void SlideTick(object? sender, EventArgs e)
    {
        _pos += (_target - _pos) * 0.35;
        if (Math.Abs(_target - _pos) < 0.01)
        {
            _pos = _target;
            _slideTimer.Stop();
        }
        PlaceFloating();
    }

    void HoverTick(object? sender, EventArgs e)
    {
        var (cx, cy) = AppBarHelper.Cursor();
        var (top, bottom) = AppBarHelper.WorkAreaVertical();
        int w = WidthPx(), sw = AppBarHelper.ScreenWidth;
        bool left = _s.Edge == "Left";

        if (_s.OpenWithStart && StartMenu.TryGetBounds(out int startLeft, out int startRight))
        {
            ShowBesideStart(startLeft, startRight, w, sw);
            return;
        }

        // Programa em tela cheia no primeiro plano: a barra não abre (e fecha se estiver aberta).
        if (_fsTick++ % 5 == 0) _fullscreen = Fullscreen.IsActive();
        if (_fullscreen)
        {
            _edgeTicks = 0;
            if (_target != 0) SetTarget(0);
            return;
        }

        bool inBand = cy >= top && cy < bottom;
        // Os 25% de cima da borda não disparam a barra: é onde ficam os botões de fechar/minimizar
        // das janelas maximizadas.
        bool belowDeadZone = cy >= top + (bottom - top) * EdgeDeadZone;
        bool edgeEnabled = !(_s.OpenWithStart && _s.NoEdgeTrigger);
        bool atEdge = edgeEnabled && inBand && belowDeadZone &&(left ? cx <= 0 : cx >= sw - 1);
        // Na borda, vale tudo até a largura da barra; ao lado do Iniciar, só a própria barra.
        int fromEdge = left ? cx : sw - 1 - cx;
        bool inside = inBand && fromEdge < _offset + w && (_offset == 0 || fromEdge >= _offset);

        if (_target == 0)
        {
            // Com o botão apertado (arrastando uma janela até a borda) exige mais tempo parado,
            // para não abrir a barra à toa; soltar um atalho nela continua funcionando.
            int needed = AppBarHelper.LeftButtonDown() ? 12 : 2;
            _edgeTicks = atEdge ? _edgeTicks + 1 : 0;
            if (_edgeTicks >= needed)
            {
                _edgeTicks = 0;
                _lastInside = DateTime.UtcNow;
                _offset = 0;
                SetTarget(1);
            }
        }
        else if (inside || _busy > 0)
        {
            _lastInside = DateTime.UtcNow;
        }
        else if ((DateTime.UtcNow - _lastInside).TotalMilliseconds > 500)
        {
            SetTarget(0);
        }
    }

    /// <summary>
    /// Mostra a barra junto com o menu Iniciar. O Iniciar sempre fica por cima, então, se os dois
    /// ocupariam o mesmo espaço, a barra abre encostada ao lado dele.
    /// </summary>
    void ShowBesideStart(int startLeft, int startRight, int w, int screenWidth)
    {
        bool left = _s.Edge == "Left";
        int barLeft = left ? 0 : screenWidth - w;
        int offset = 0;
        if (startRight > barLeft && startLeft < barLeft + w)
            offset = left ? startRight : screenWidth - startLeft;
        if (offset + w > screenWidth) return;   // não sobra espaço ao lado do Iniciar

        _edgeTicks = 0;
        _lastInside = DateTime.UtcNow;
        if (offset != _offset || _target != 1)
        {
            _offset = offset;
            SetTarget(1);
        }
    }

    void OpenMenu(ContextMenu menu)
    {
        menu.Opened += (_, _) => _busy++;
        menu.Closed += (_, _) => _busy--;
        menu.IsOpen = true;
    }

    MessageBoxResult Msg(string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
    {
        _busy++;
        try { return MessageBox.Show(this, text, caption, buttons, image); }
        finally { _busy--; }
    }

    T Modal<T>(Func<T> show)
    {
        _busy++;
        try { return show(); }
        finally { _busy--; }
    }

    // ---------- Árvore ----------

    void Reload()
    {
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectExpanded(_nodes, expanded);
        Directory.CreateDirectory(_s.RootFolder);
        _nodes = new ObservableCollection<Node>(Library.Load(_s.RootFolder, null, expanded));
        Tree.ItemsSource = _nodes;

        _current = _currentPath == null ? null : FindNode(_nodes, _currentPath);
        if (_current == null) _currentPath = null;   // a pasta aberta sumiu: volta à raiz
        if (IconMode) ShowCurrent();
    }

    static Node? FindNode(IEnumerable<Node> nodes, string path)
    {
        foreach (var n in nodes)
        {
            if (string.Equals(n.Path, path, StringComparison.OrdinalIgnoreCase)) return n;
            var hit = FindNode(n.Children, path);
            if (hit != null) return hit;
        }
        return null;
    }

    // ---------- Visões: lista (árvore) e ícones grandes ----------

    void ApplyView()
    {
        Tree.Visibility = IconMode ? Visibility.Collapsed : Visibility.Visible;
        IconList.Visibility = IconMode ? Visibility.Visible : Visibility.Collapsed;
        if (IconMode) ShowCurrent();
        else UpdateHeader();
    }

    void ShowCurrent()
    {
        IconList.ItemsSource = _current != null ? _current.Children : _nodes;
        UpdateHeader();
    }

    void UpdateHeader()
    {
        var name = IconMode ? _current?.Name ?? "Simple-Sidebar" : "Simple-Sidebar";
        TitleText.Text = NarrowTitle.Text = name;
        TitleText.Visibility = Narrow ? Visibility.Collapsed : Visibility.Visible;
        NarrowTitle.Visibility = Narrow && _current != null ? Visibility.Visible : Visibility.Collapsed;
        BackBtn.Visibility = IconMode && _current != null ? Visibility.Visible : Visibility.Collapsed;
    }

    void Navigate(Node? folder)
    {
        _current = folder;
        _currentPath = folder?.Path;
        ShowCurrent();
    }

    void BackBtn_Click(object sender, RoutedEventArgs e) => Navigate(_current?.Parent);

    void SetView(string view)
    {
        _s.View = view;
        _s.Save();
        _current = null;
        _currentPath = null;
        ApplyView();
        ApplyMode();   // a largura depende da visão
    }

    void ToggleSingleColumn()
    {
        _s.SingleColumn = !_s.SingleColumn;
        _s.Save();
        UpdateHeader();
        ApplyMode();
    }

    /// <summary>Pasta onde "nova pasta" cria: a aberta na visão de ícones, ou a raiz.</summary>
    string CurrentDir() => IconMode && _current != null ? _current.Path : _s.RootFolder;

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
        while (d != null && d is not TreeViewItem && d is not ListBoxItem)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        return (d as FrameworkElement)?.DataContext as Node;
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
        _busy++;
        try { DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(InternalFormat, node.Path), DragDropEffects.Move); }
        finally { _busy--; }
    }

    void Tree_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var node = NodeFrom(e.OriginalSource);
        var pressed = _downNode;
        _downNode = null;
        if (node == null || node != pressed) return;

        if (node.IsFolder)
        {
            if (IconMode) Navigate(node);
            else node.IsExpanded = !node.IsExpanded;
            return;
        }

        try { Process.Start(new ProcessStartInfo(node.Path) { UseShellExecute = true }); }
        catch (Exception ex) { Msg(ex.Message, "Não foi possível abrir", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ---------- Arrastar e soltar ----------

    static DragDropEffects EffectsFor(IDataObject d)
    {
        if (d.GetDataPresent(InternalFormat)) return DragDropEffects.Move;
        if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0)
            return f.All(Library.IsShortcut) ? DragDropEffects.Move : DragDropEffects.Link;
        return DragDropEffects.None;
    }

    /// <summary>
    /// Pasta de destino sob o cursor: a própria pasta, a pasta do atalho, ou, em área vazia,
    /// a pasta aberta na visão de ícones (null = raiz).
    /// </summary>
    Node? DropFolderNode(object? source)
    {
        var n = NodeFrom(source);
        if (n == null) return IconMode ? _current : null;
        return n.IsFolder ? n : n.Parent;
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
            Msg(ex.Message, "Erro ao soltar", MessageBoxButton.OK, MessageBoxImage.Warning);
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

        var folderPath = node == null ? CurrentDir() : node.IsFolder ? node.Path : Path.GetDirectoryName(node.Path)!;
        menu.Items.Add(Item(node?.IsFolder == true ? "Nova subpasta…" : "Nova pasta…", () => NewFolder(folderPath)));

        if (node != null)
        {
            menu.Items.Add(Item("Renomear…", () => RenameNode(node)));
            if (node.IsFolder)
            {
                menu.Items.Add(Item("Alterar ícone da pasta…", () => ChangeFolderIcon(node)));
                if (Library.HasFolderIcon(node.Path))
                    menu.Items.Add(Item("Restaurar ícone padrão", () => Run(() => Library.SetFolderIcon(node.Path, null))));
            }
            menu.Items.Add(Item("Excluir", () => DeleteNode(node)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(node.IsFolder ? "Abrir no Explorer" : "Mostrar no Explorer", () =>
                Process.Start("explorer.exe", node.IsFolder ? $"\"{node.Path}\"" : $"/select,\"{node.Path}\"")));
        }

        OpenMenu(menu);
        e.Handled = true;
    }

    void NewFolder(string parentDir)
    {
        var name = Modal(() => InputDialog.Ask(this, "Nova pasta", "Nome da pasta:"));
        if (name == null) return;
        Run(() => Library.CreateFolder(parentDir, name));
    }

    void RenameNode(Node node)
    {
        var name = Modal(() => InputDialog.Ask(this, "Renomear", "Novo nome:", node.Name));
        if (name == null || name == node.Name) return;
        Run(() => Library.Rename(node, name));
    }

    void ChangeFolderIcon(Node node)
    {
        var dlg = new OpenFileDialog
        {
            Title = $"Ícone da pasta \"{node.Name}\"",
            Filter = "Ícones e imagens|*.ico;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.exe;*.dll;*.lnk|Todos os arquivos|*.*",
        };
        if (Modal(() => dlg.ShowDialog(this)) != true) return;
        Run(() => Library.SetFolderIcon(node.Path, dlg.FileName));
    }

    void DeleteNode(Node node)
    {
        var what = node.IsFolder ? $"a pasta \"{node.Name}\" e tudo dentro dela" : $"o atalho \"{node.Name}\"";
        if (Msg($"Enviar {what} para a Lixeira?", "Excluir",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Run(() => Library.Delete(node));
    }

    void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Msg(ex.Message, "Erro", MessageBoxButton.OK, MessageBoxImage.Warning); }
        Reload();
    }

    // ---------- Barra superior e configurações ----------

    void NewFolderBtn_Click(object sender, RoutedEventArgs e) => NewFolder(CurrentDir());

    void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SettingsBtn, Placement = PlacementMode.Bottom };
        menu.Items.Add(Item("Escolher pasta de atalhos…", ChooseRoot));
        menu.Items.Add(Item("Abrir pasta no Explorer", () => Process.Start("explorer.exe", $"\"{_s.RootFolder}\"")));
        menu.Items.Add(new Separator());

        var view = new MenuItem { Header = "Visualização" };
        view.Items.Add(Item("Lista", () => SetView("List"), !IconMode));
        view.Items.Add(Item("Ícones grandes", () => SetView("Icons"), IconMode));
        view.Items.Add(new Separator());
        var column = Item("Coluna única (barra estreita)", ToggleSingleColumn, _s.SingleColumn);
        column.IsEnabled = IconMode;
        view.Items.Add(column);
        menu.Items.Add(view);

        menu.Items.Add(EdgeSwitch(menu));

        var width = new MenuItem { Header = "Largura", IsEnabled = !Narrow };
        foreach (var w in new[] { 220, 260, 320, 400 })
            width.Items.Add(Item($"{w} px", () => { _s.Width = w; _s.Save(); ApplyMode(); }, _s.Width == w));
        menu.Items.Add(width);

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Ocultar automaticamente", ToggleAutoHide, _s.AutoHide));
        var withStart = Item("Abrir junto com o menu Iniciar", ToggleOpenWithStart, _s.OpenWithStart);
        withStart.IsEnabled = _s.AutoHide;   // fixa, a barra já está sempre visível
        menu.Items.Add(withStart);
        var noEdge = Item("      Não abrir pelas laterais", ToggleNoEdgeTrigger, _s.NoEdgeTrigger);   // recuo de sub-opção
        noEdge.IsEnabled = _s.AutoHide && _s.OpenWithStart;   // sem o Iniciar, não sobraria como abrir
        menu.Items.Add(noEdge);
        menu.Items.Add(Item("Iniciar com o Windows", ToggleAutostart, IsAutostart()));
        menu.Items.Add(new Separator());
        var update = Item($"Procurar atualizações (versão {Updater.Current})", async () => await CheckForUpdates(manual: true));
        update.IsEnabled = Updater.CanSelfUpdate;
        menu.Items.Add(update);
        menu.Items.Add(Item("Sair", Close));
        OpenMenu(menu);
    }

    /// <summary>
    /// Item de menu com chave deslizante para o lado da barra: desligada = esquerda, ligada = direita.
    /// O menu fecha depois da animação e só então a barra muda de lado (o menu não a acompanharia).
    /// </summary>
    MenuItem EdgeSwitch(ContextMenu menu)
    {
        const double travel = 16;
        Color off = Color.FromRgb(0x9A, 0x9A, 0x9A), on = Color.FromRgb(0x26, 0x7D, 0xE0);
        bool right = _s.Edge == "Right";

        var text = new TextBlock { MinWidth = 125, VerticalAlignment = VerticalAlignment.Center };
        var track = new SolidColorBrush(right ? on : off);
        var shift = new TranslateTransform(right ? travel : 0, 0);
        var knob = new System.Windows.Shapes.Ellipse
        {
            Width = 14, Height = 14, Fill = Brushes.White, Margin = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = shift,
        };
        var toggle = new Border
        {
            Width = 34, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(10, 0, 0, 0),
            Background = track, Child = knob,
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(text);
        header.Children.Add(toggle);
        var item = new MenuItem { Header = header, StaysOpenOnClick = true };

        void ShowText()
        {
            text.Text = right ? "Aninhado à direita" : "Aninhado à esquerda";
            AutomationProperties.SetName(item, text.Text);
        }
        ShowText();

        var close = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        close.Tick += (_, _) => { close.Stop(); menu.IsOpen = false; };
        item.Click += (_, _) =>
        {
            right = !right;
            ShowText();
            var duration = TimeSpan.FromMilliseconds(150);
            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(right ? travel : 0, duration));
            track.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(right ? on : off, duration));
            close.Stop();
            close.Start();
        };
        menu.Closed += (_, _) =>
        {
            close.Stop();
            var edge = right ? "Right" : "Left";
            if (edge != _s.Edge) SetEdge(edge);
        };
        return item;
    }

    void ToggleAutoHide()
    {
        _s.AutoHide = !_s.AutoHide;
        _s.Save();
        ApplyMode();
    }

    void ToggleOpenWithStart()
    {
        _s.OpenWithStart = !_s.OpenWithStart;
        if (!_s.OpenWithStart) _s.NoEdgeTrigger = false;
        _s.Save();
    }

    void ToggleNoEdgeTrigger()
    {
        _s.NoEdgeTrigger = !_s.NoEdgeTrigger;
        _s.Save();
    }

    void ChooseRoot()
    {
        var dlg = new OpenFolderDialog { Title = "Pasta que guarda os atalhos", InitialDirectory = _s.RootFolder };
        if (Modal(() => dlg.ShowDialog(this)) != true) return;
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
        ApplyMode();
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
