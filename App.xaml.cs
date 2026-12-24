using System.Windows;

namespace SimpleSidebar;

public partial class App : Application
{
    static Mutex? _mutex;

    /// <summary>Libera a trava de instância única antes de reiniciar numa atualização.</summary>
    public static void ReleaseInstance()
    {
        _mutex?.Dispose();
        _mutex = null;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, "Simple-Sidebar-single-instance", out bool created);
        if (!created)
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        new MainWindow().Show();
    }
}
