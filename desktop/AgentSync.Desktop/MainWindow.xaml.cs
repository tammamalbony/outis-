using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgentSync.Desktop;

public partial class MainWindow : Window
{
    private static readonly Brush Ink = ColorBrush("#E8E8E8");
    private static readonly Brush Muted = ColorBrush("#C6C6C6");
    private static readonly Brush Line = ColorBrush("#404040");
    private static readonly Brush Accent = ColorBrush("#4791FF");
    private readonly Dictionary<string, Button> navigation = [];
    private string current = "Dashboard";
    private string serverEndpoint = "http://127.0.0.1:8765";
    private bool openingChat;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyDarkCaption();
        InitializeLiveStatus();
        AddNavigation(("Dashboard", "\uE80F"), ("Chat search", "\uE721"), ("Chat queue", "\uE8FD"), ("ChatGPT test", "\uE9D9"),
            ("Server", "\uE968"), ("Settings", "\uE713"));
        RunButtons.Children.Add(Action("New Chat", OpenNewChat));
        Show("Dashboard");
    }

    private void AddNavigation(params (string Name, string Icon)[] entries)
    {
        foreach (var (name, glyph) in entries)
        {
            var button = Action(name, () => Show(name));
            button.Content = name == "Server"
                ? new Image { Source = new System.Windows.Media.Imaging.BitmapImage(
                    new Uri("pack://application:,,,/Assets/agentsync-logo.png")), Width = 24, Height = 24 }
                : Glyph(glyph, 19);
            button.ToolTip = name;
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.BorderThickness = new Thickness(0);
            button.Padding = new Thickness(0);
            button.Height = 38;
            button.Margin = new Thickness(0, 0, 0, 3);
            navigation.Add(name, button);
            Navigation.Children.Add(button);
        }
    }

    private static TextBlock Glyph(string value, double size) => new()
    {
        Text = value, FontFamily = new FontFamily("Segoe MDL2 Assets"),
        FontSize = size, VerticalAlignment = VerticalAlignment.Center
    };

    private void Show(string name, bool scrollToTop = true)
    {
        current = name;
        dashboardSignals.Clear();
        Page.Children.Clear();
        foreach (var (label, button) in navigation)
        {
            button.Background = label == name ? ColorBrush("#242424") : Brushes.Transparent;
            if (button.Content is TextBlock icon) icon.Foreground = label == name ? Accent : Muted;
        }
        Page.Children.Add(Text(name, 22, Ink, true));
        switch (name)
        {
            case "Dashboard": Dashboard(); break;
            case "ChatGPT test": ShowChatGptTest(); break;
            case "Chat queue": ShowChatQueue(); break;
            case "Chat search": NavigationPage(); break;
            case "Server": ServerPage(); break;
            case "Settings": Settings(); break;
        }
        if (scrollToTop) PageScroll.ScrollToTop();
    }

    private void Dashboard()
    {
        var metrics = new System.Windows.Controls.Primitives.UniformGrid
        {
            Columns = 2, Margin = new Thickness(0, 16, -10, 5)
        };
        metrics.Children.Add(LiveMetric("ChatGPT Desktop", "Window"));
        metrics.Children.Add(LiveMetric("Local server", "Local server"));
        metrics.Children.Add(LiveMetric("Chrome extension", "Extension"));
        metrics.Children.Add(LiveMetric("Optional MCP connection", "MCP"));
        Page.Children.Add(metrics);
    }

    private Border Metric(string label, string value, Brush color, int size, string? signal = null)
    {
        var number = Text(value, size, color, true);
        number.Margin = new Thickness(0, 3, 0, 0);
        if (signal is not null) dashboardSignals[signal] = number;
        var card = Card(Stack(Text(label, 17, Muted), number), 10);
        card.BorderThickness = new Thickness(0);
        card.MinHeight = 73;
        card.Margin = new Thickness(0, 0, 10, 10);
        return card;
    }
    private void NavigationPage()
    {
        var query = Input("", "Chat title or keyword");
        var search = Action("Search ChatGPT", async () =>
        {
            var criteria = query.Text.Trim();
            if (criteria.Length == 0)
            {
                Feedback.Text = "Enter or paste a chat title or keyword.";
                query.Focus();
                return;
            }
            if (openingChat) return;
            openingChat = true;
            Feedback.Text = "Opening ChatGPT Desktop Search…";
            try { Feedback.Text = await Task.Run(() => DesktopChat.Search(criteria)); }
            catch (System.ComponentModel.Win32Exception) { Feedback.Text = "Unable to inspect ChatGPT Desktop."; }
            finally { openingChat = false; }
        }, true);
        query.MaxLength = 500;
        query.KeyDown += (_, args) =>
        {
            if (args.Key != System.Windows.Input.Key.Enter) return;
            args.Handled = true;
            search.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Section("Find an existing chat", Stack(Text("Enter or paste a chat title or keyword.", 14, Muted), query), search);
    }

    private void Settings()
    {
        var endpoint = Input(serverEndpoint, "Local server address");
        Section("Local server address", endpoint, Action("Apply", () =>
        {
            if (!Uri.TryCreate(endpoint.Text.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Host != "127.0.0.1" && uri.Host != "localhost") || uri.Scheme != "http" || uri.UserInfo.Length > 0)
            {
                Feedback.Text = "Enter a local HTTP address without credentials.";
                endpoint.Focus();
                return;
            }
            serverEndpoint = endpoint.Text.Trim();
            Feedback.Text = "Local server address updated.";
            RefreshLiveStatus();
        }, true));
    }

    private async void OpenNewChat()
    {
        if (openingChat) return;
        openingChat = true;
        Feedback.Text = "Looking for New Chat in ChatGPT Desktop…";
        try
        {
            Feedback.Text = await Task.Run(DesktopChat.OpenNewChat);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Feedback.Text = "Unable to inspect ChatGPT Desktop.";
        }
        finally
        {
            openingChat = false;
        }
    }

    private void Copy(string value, string message)
    {
        try { Clipboard.SetText(value); Feedback.Text = message; }
        catch (System.Runtime.InteropServices.ExternalException) { Feedback.Text = "Clipboard unavailable. Try again."; }
    }

    private void Section(string title, UIElement content, params Button[] actions)
    {
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var action in actions)
        {
            action.Margin = new Thickness(6, 0, 0, 0);
            buttons.Children.Add(action);
        }
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        var caption = Text(title, 17, Ink, true);
        caption.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(caption);
        var card = Card(Stack(header, content), 15);
        card.Margin = new Thickness(0, 15, 0, 0);
        Page.Children.Add(card);
    }

    private static StackPanel Table(string[] columns, IEnumerable<string[]> rows)
    {
        var table = new StackPanel();
        AddRow(columns, true);
        foreach (var row in rows) AddRow(row, false);
        return table;

        void AddRow(string[] cells, bool header)
        {
            var grid = new Grid();
            for (var i = 0; i < columns.Length; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                var cell = Text(cells[i], header ? 11 : 13, header ? Muted : Ink, header || i == 0);
                cell.Margin = new Thickness(8, 5, 5, 5);
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }
            table.Children.Add(new Border { Child = grid, Background = header ? ColorBrush("#292929") : ColorBrush("#111111"),
                BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1) });
        }
    }

    private static StackPanel Stack(params UIElement[] elements)
    {
        var stack = new StackPanel();
        foreach (var element in elements) stack.Children.Add(element);
        return stack;
    }

    private static Border Card(UIElement content, double padding) => new()
    {
        Background = ColorBrush("#111111"), BorderBrush = Line, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(11), Padding = new Thickness(padding), Child = content
    };

    private static Button Action(string label, Action handler, bool primary = false)
    {
        var button = new Button { Content = label, MinHeight = 29 };
        if (primary)
        {
            button.Background = Ink;
            button.Foreground = ColorBrush("#111111");
            button.BorderBrush = Ink;
        }
        button.Click += (_, _) => handler();
        return button;
    }

    private static TextBlock Text(string value, double size, Brush color, bool bold = false) => new()
    {
        Text = value, FontSize = size, Foreground = color,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap
    };

    private static TextBox Input(string value, string label, bool multiline = false)
    {
        var input = new TextBox { Text = value, Padding = new Thickness(7), BorderBrush = Line,
            MinHeight = multiline ? 120 : 34, AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled };
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        return input;
    }

    private void ApplyDarkCaption()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var darkMode = 1;
        var background = 0x212121;
        var foreground = 0xE8E8E8;
        DwmSetWindowAttribute(handle, 20, ref darkMode, sizeof(int));
        DwmSetWindowAttribute(handle, 35, ref background, sizeof(int));
        DwmSetWindowAttribute(handle, 36, ref foreground, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private static Brush ColorBrush(string color)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return brush;
    }
}
