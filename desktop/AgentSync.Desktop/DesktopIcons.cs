using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private static readonly Brush DashboardAccent = ColorBrush("#A9CBFF");

    private static TextBlock DashboardIcon(string glyph, Brush color, double size = 15)
    {
        var icon = Glyph(glyph, size);
        icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        icon.Foreground = color;
        icon.Margin = new Thickness(0, 0, 8, 0);
        return icon;
    }
}
