using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MusicDeck;

/// <summary>Shared look pieces: theme brushes and styles, cards, headings, quiet text, icons, small buttons.</summary>
internal static class Ui
{
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static Brush R(string key) => (Brush)Application.Current.Resources[key];

    public static Style S(string key) => (Style)Application.Current.Resources[key];

    public static void AutomationName(DependencyObject element, string name) => System.Windows.Automation.AutomationProperties.SetName(element, name);

    private static readonly Dictionary<string, SolidColorBrush> Brushes = [];
    private static bool _hexLight;

    /// <summary>A frozen brush for a dark-look "#RRGGBB", in the look on screen (kept: the pages ask for the same few colors over and over).</summary>
    public static SolidColorBrush Hex(string hex)
    {
        // a theme switch makes the kept brushes the other look's
        if (_hexLight != DeckUpdates.Theme.IsLight) { Brushes.Clear(); _hexLight = DeckUpdates.Theme.IsLight; }
        if (Brushes.TryGetValue(hex, out var b)) return b;
        b = new SolidColorBrush(DeckUpdates.Theme.Map((Color)ColorConverter.ConvertFromString(hex)));
        b.Freeze();
        return Brushes[hex] = b;
    }


    /// <summary>The rounded panel-colored box of cards and dialogs.</summary>
    public static Border CardBorder(UIElement child, Thickness padding) => new()
    {
        Background = R("Panel"),
        BorderBrush = R("Line"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = padding,
        Child = child
    };

    /// <summary>A card's or dialog's title.</summary>
    public static TextBlock Heading(string text, double size = 16) =>
        new() { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

    /// <summary>A page's big title.</summary>
    public static TextBlock PageTitle(string text) =>
        new() { Text = text, FontSize = 24, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Quieter, wrapping text: explanations, hints, notes.</summary>
    public static TextBlock Muted(string text, double size = 13, Thickness? margin = null) =>
        new() { Text = text, FontSize = size, Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0) };

    /// <summary>One icon from the icon font, centered on its line (quiet gray unless a brush is given).</summary>
    public static TextBlock Glyph(string glyph, double size, Brush? brush = null) =>
        new() { Text = glyph, FontFamily = Icons, FontSize = size, Foreground = brush ?? R("Muted"), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>An icon and a label side by side.</summary>
    public static StackPanel IconText(string glyph, string text, Brush? brush = null, double size = 13.5)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Glyph(glyph, size, brush ?? R("Text")));
        row.Children.Add(new TextBlock { Text = text, FontSize = size, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = brush ?? R("Text") });
        return row;
    }

    /// <summary>A small quiet button.</summary>
    public static Button SmallButton(string text, string name)
    {
        var b = new Button { Content = text, FontSize = 12, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), Background = System.Windows.Media.Brushes.Transparent, Foreground = R("Muted") };
        AutomationName(b, name);
        return b;
    }

    /// <summary>A square quiet button with one icon.</summary>
    public static Button IconButton(string glyph, string name, Action click, double size = 15, string? tip = null)
    {
        var b = new Button
        {
            Content = Glyph(glyph, size, R("Text")),
            Width = 34,
            Height = 32,
            Padding = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent,
            ToolTip = tip ?? name
        };
        AutomationName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A labelled on/off switch.</summary>
    public static CheckBox Switch(string label, bool on, Action<bool> changed)
    {
        var box = new CheckBox { Content = label, IsChecked = on, Style = S("Switch") };
        AutomationName(box, label);
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    /// <summary>A settings card: a title, what it's about, then its controls.</summary>
    public static Border Card(string title, string? text, UIElement child)
    {
        var panel = new StackPanel();
        panel.Children.Add(Heading(title));
        if (text is not null) panel.Children.Add(Muted(text, margin: new Thickness(0, 6, 0, 12)));
        else panel.Children.Add(new Border { Height = 10 });
        panel.Children.Add(child);
        var card = CardBorder(panel, new Thickness(20, 18, 20, 18));
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    /// <summary>A menu item (with a tick on the right when it's the current choice: the theme's menus draw none).</summary>
    public static MenuItem Item(string label, Action click, bool? current = null, string? glyph = null)
    {
        var header = new DockPanel { MinWidth = 180 };
        if (current is not null)
        {
            var check = Glyph(current == true ? "" : "", 12, R("AccentHover"));
            check.Margin = new Thickness(16, 0, 0, 0);
            DockPanel.SetDock(check, Dock.Right);
            header.Children.Add(check);
        }
        if (glyph is not null)
        {
            var icon = Glyph(glyph, 13);
            icon.Margin = new Thickness(0, 0, 10, 0);
            header.Children.Add(icon);
        }
        header.Children.Add(new TextBlock { Text = label });
        var item = new MenuItem { Header = header };
        AutomationName(item, label);
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>
    /// Every text box (editors, stickies, dialogs) gets a Cut / Copy / Paste / Select all menu drawn like the app's other
    /// menus, instead of Windows' light one. Set when a box loads, so boxes made later get it too.
    /// </summary>
    public static void DarkTextMenus() =>
        EventManager.RegisterClassHandler(typeof(TextBox), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not TextBox { ContextMenu: null } box) return;
            var menu = new ContextMenu();
            foreach (var command in new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste })
                menu.Items.Add(new MenuItem { Command = command, CommandTarget = box });
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Command = ApplicationCommands.SelectAll, Header = "Select all", CommandTarget = box });
            box.ContextMenu = menu;
        }));

    /// <summary>A text box with a grey hint while it's empty (the theme applies Padding twice: halve what you want).</summary>
    public static Grid HintBox(TextBox box, string hint, double hintLeft = 9)
    {
        var grid = new Grid();
        // the hint is a see-through copy of the same box (same style, padding and font): it sits exactly where typed text
        // and the text cursor go, which a label laid over the box never quite does
        var text = new TextBox
        {
            // padding and font come from the same style as the box's (copying them here would copy unstyled values)
            Text = hint, Foreground = R("Muted"), FontSize = box.FontSize,
            Background = System.Windows.Media.Brushes.Transparent, BorderBrush = System.Windows.Media.Brushes.Transparent, IsHitTestVisible = false, Focusable = false,
            IsTabStop = false, IsReadOnly = true
        };
        System.Windows.Automation.AutomationProperties.SetIsOffscreenBehavior(text, System.Windows.Automation.IsOffscreenBehavior.Offscreen);
        _ = hintLeft;
        grid.Children.Add(box);
        grid.Children.Add(text);
        void Update() => text.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Update();
        Update();
        AutomationName(box, hint);
        return grid;
    }
}

/// <summary>A command that runs an action (for keyboard shortcuts).</summary>
internal sealed class Command(Action run) : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}
