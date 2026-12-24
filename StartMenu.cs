using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace SimpleSidebar;

/// <summary>Detecta se o menu Iniciar está aberto e que faixa horizontal da tela ele ocupa (em pixels).</summary>
internal static class StartMenu
{
    const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    const uint GA_ROOT = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [ComImport, Guid("2246EA2D-CAEA-4444-A3C4-6DE827E44313"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAppVisibility
    {
        [PreserveSig] int GetAppVisibilityOnMonitor(IntPtr monitor, out int mode);
        [PreserveSig] int IsLauncherVisible([MarshalAs(UnmanagedType.Bool)] out bool visible);
    }

    [ComImport, Guid("7E5FE3D9-985F-4908-91F9-EE19F9FD1514")]
    class AppVisibility { }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out RECT rect, int size);

    // Processos que desenham o Iniciar (a busca faz parte dele no Windows 11).
    static readonly string[] Hosts = { "StartMenuExperienceHost", "SearchHost", "SearchApp" };

    static IAppVisibility? _visibility;

    // Os painéis são medidos em segundo plano (a consulta a outro processo é lenta) e refeitos a cada segundo.
    static Task<(int Left, int Right)>? _measure;
    static (int Left, int Right)? _bounds;
    static DateTime _measuredAt;

    public static bool TryGetBounds(out int left, out int right)
    {
        left = right = 0;
        try
        {
            _visibility ??= (IAppVisibility)new AppVisibility();
            if (_visibility.IsLauncherVisible(out var visible) != 0 || !visible)
            {
                _measure = null;
                _bounds = null;
                return false;
            }

            if (_measure is { IsCompleted: true })
            {
                if (_measure.IsCompletedSuccessfully) _bounds = _measure.Result;
                _measure = null;
                _measuredAt = DateTime.UtcNow;
            }

            if (_measure == null && (DateTime.UtcNow - _measuredAt).TotalSeconds >= (_bounds == null ? 0 : 1))
            {
                var h = GetForegroundWindow();
                if (IsHost(h) && DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var r, Marshal.SizeOf<RECT>()) == 0)
                    _measure = Task.Run(() => Measure(r));
            }

            if (_bounds is not var (l, rr)) return false;   // ainda medindo
            left = l;
            right = rr;
            return true;
        }
        catch
        {
            _visibility = null;   // o Explorer reiniciou: recria na próxima vez
            return false;
        }
    }

    static bool IsHost(IntPtr hWnd)
    {
        GetWindowThreadProcessId(hWnd, out var pid);
        using var process = Process.GetProcessById((int)pid);
        return Hosts.Contains(process.ProcessName);
    }

    /// <summary>
    /// A janela em primeiro plano não cobre painéis extras (como o do celular), que ficam numa janela do
    /// tamanho da tela. Soma à faixa dela a dos elementos visíveis dessa janela.
    /// </summary>
    static (int, int) Measure(RECT window)
    {
        int left = window.Left, right = window.Right;
        try
        {
            var center = new POINT { X = (window.Left + window.Right) / 2, Y = (window.Top + window.Bottom) / 2 };
            var h = GetAncestor(WindowFromPoint(center), GA_ROOT);
            if (IsHost(h))
            {
                var walker = TreeWalker.ControlViewWalker;
                for (var c = walker.GetFirstChild(AutomationElement.FromHandle(h)); c != null; c = walker.GetNextSibling(c))
                {
                    var b = c.Current.BoundingRectangle;
                    if (b.IsEmpty) continue;
                    left = Math.Min(left, (int)b.Left);
                    right = Math.Max(right, (int)b.Right);
                }
            }
        }
        catch { /* sem acessibilidade: fica com a janela em primeiro plano */ }
        return (left, right);
    }
}
