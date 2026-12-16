using System.Runtime.InteropServices;

namespace SimpleSidebar;

/// <summary>
/// Registra a janela como AppBar do Windows: o sistema reserva a faixa da tela,
/// então os ícones da área de trabalho e as janelas maximizadas ficam fora dela.
/// </summary>
internal sealed class AppBarHelper
{
    const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
    const uint ABE_LEFT = 0, ABE_RIGHT = 2;
    const int SM_CXSCREEN = 0;
    const uint SPI_GETWORKAREA = 0x30;
    const uint SWP_NOACTIVATE = 0x10;
    static readonly IntPtr HWND_NOTOPMOST = new(-2);

    public const int ABN_POSCHANGED = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, ref RECT rect, uint winIni);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    readonly IntPtr _hwnd;
    bool _registered;

    public uint CallbackMessage { get; } = RegisterWindowMessage("Simple-Sidebar.AppBar");

    public AppBarHelper(IntPtr hwnd) => _hwnd = hwnd;

    APPBARDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<APPBARDATA>(),
        hWnd = _hwnd,
        uCallbackMessage = CallbackMessage,
    };

    public void Dock(bool left, int widthPx)
    {
        var data = NewData();
        if (!_registered)
        {
            SHAppBarMessage(ABM_NEW, ref data);
            _registered = true;
        }

        // Horizontal: tela inteira. Vertical: área útil (respeita a barra de tarefas).
        var work = new RECT();
        SystemParametersInfo(SPI_GETWORKAREA, 0, ref work, 0);

        data.uEdge = left ? ABE_LEFT : ABE_RIGHT;
        data.rc = new RECT { Left = 0, Top = work.Top, Right = GetSystemMetrics(SM_CXSCREEN), Bottom = work.Bottom };
        SHAppBarMessage(ABM_QUERYPOS, ref data);

        if (left) data.rc.Right = data.rc.Left + widthPx;
        else data.rc.Left = data.rc.Right - widthPx;
        SHAppBarMessage(ABM_SETPOS, ref data);

        // NOTOPMOST: janelas comuns podem ficar por cima da barra.
        SetWindowPos(_hwnd, HWND_NOTOPMOST, data.rc.Left, data.rc.Top,
            data.rc.Right - data.rc.Left, data.rc.Bottom - data.rc.Top, SWP_NOACTIVATE);
    }

    // ---------- Modo ocultar automaticamente (janela flutuante, sem reservar espaço) ----------

    static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    public static int ScreenWidth => GetSystemMetrics(SM_CXSCREEN);

    public static (int Top, int Bottom) WorkAreaVertical()
    {
        var work = new RECT();
        SystemParametersInfo(SPI_GETWORKAREA, 0, ref work, 0);
        return (work.Top, work.Bottom);
    }

    public static (int X, int Y) Cursor()
    {
        GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    public static bool LeftButtonDown() => (GetAsyncKeyState(0x01) & 0x8000) != 0;

    public void Place(int x, int y, int width, int height) =>
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE);

    public void Remove()
    {
        if (!_registered) return;
        var data = NewData();
        SHAppBarMessage(ABM_REMOVE, ref data);
        _registered = false;
    }
}
