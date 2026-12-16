using System.Windows;
using System.Windows.Controls;

namespace SimpleSidebar;

internal static class InputDialog
{
    public static string? Ask(Window owner, string title, string label, string initial = "")
    {
        var tb = new TextBox { Text = initial, MinWidth = 280, Margin = new Thickness(0, 6, 0, 14) };
        var ok = new Button { Content = "OK", IsDefault = true, Width = 76, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancelar", IsCancel = true, Width = 76 };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(tb);
        panel.Children.Add(buttons);

        var w = new Window
        {
            Title = title, Owner = owner, Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };

        if (w.ShowDialog() != true) return null;
        var text = tb.Text.Trim();
        return text.Length == 0 ? null : text;
    }
}
