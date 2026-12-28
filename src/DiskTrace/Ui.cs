using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using Stack = System.Windows.Controls.StackPanel;

namespace DiskTrace;

internal static partial class Ui
{
    internal const string CardColor = "White", White = "#FFFFFF", Ink = "#192641", Muted = "#596B84", Faint = "#72849C",
        Accent = "#2853CE", Blue = "#315DE0", Pale = "#ECF2FF", Soft = "#F5F8FC", BackgroundColor = "#F3F6FB",
        Line = "#DFE6F1", Teal = "#00766B", Mint = "#E6F8F4", Amber = "#98500D", Sand = "#FFF5E4",
        Red = "#BB343D", Clear = "#00000000";
    static readonly Dictionary<string, SolidColorBrush> Palette = new();
    internal static SolidColorBrush C(string value)
    {
        if (!Palette.TryGetValue(value, out var brush))
        {
            brush = new(ResolveColor(value));
            if (!DarkPalette.ContainsKey(value)) brush.Freeze();
            Palette.Add(value, brush);
        }
        return brush;
    }

    internal static T At<T>(this T element, double left = 0, double top = 0, double right = 0, double bottom = 0)
        where T : FrameworkElement
    {
        element.Margin = new Thickness(left, top, right, bottom);
        return element;
    }
    internal static T As<T>(this T element, string accessibleName, string? id = null) where T : FrameworkElement
    {
        AutomationProperties.SetName(element, accessibleName);
        if (id != null) AutomationProperties.SetAutomationId(element, id);
        return element;
    }

    internal static T Tip<T>(this T element, string tip) where T : FrameworkElement
    {
        element.ToolTip = new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, MaxWidth = 540 };
        ToolTipService.SetShowOnDisabled(element, true);
        ToolTipService.SetInitialShowDelay(element, 400);
        ToolTipService.SetShowDuration(element, 25000);
        return element;
    }

    internal static T Align<T>(this T element, HorizontalAlignment horizontal = HorizontalAlignment.Left,
        VerticalAlignment vertical = VerticalAlignment.Center) where T : FrameworkElement
    {
        element.HorizontalAlignment = horizontal;
        element.VerticalAlignment = vertical;
        return element;
    }

    internal static TextBlock T(string text, double size = 14, string color = Ink, bool bold = false, bool wrap = false)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = size, Foreground = C(color),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    internal static TextBlock Note(string text, string color = Muted, double size = 13) => T(text, size, color, false, true);
    internal static TextBlock Amount(long? number, double size = 15, string? color = null, bool signed = false) =>
        T(Format.Size(number, signed), size, color ?? (signed ? Sign(number) : Ink), true).Tip(Bytes(number));
    internal static string Sign(long? n) => n == null ? Amber : n > 0 ? Accent : n < 0 ? Teal : Muted;

    internal static Stack V(params UIElement?[] children)
    {
        var stack = new Stack();
        foreach (var c in children) if (c != null) stack.Children.Add(c);
        return stack;
    }
    internal static Stack H(params UIElement?[] children)
    {
        var s = V(children);
        s.Orientation = Orientation.Horizontal;
        s.VerticalAlignment = VerticalAlignment.Center;
        return s;
    }

    internal static WrapPanel Flow(params UIElement?[] children)
    {
        var wrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children) if (child != null) wrap.Children.Add(child);
        return wrap;
    }

    // Positive width = physical DIP, zero = auto, negative = proportional.
    internal static Grid GridOf(params (double width, UIElement? child)[] cells)
    {
        var grid = new Grid();
        foreach (var (w, child) in cells)
        {
            int i = grid.ColumnDefinitions.Count;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w switch
            {
                0 => GridLength.Auto, < 0 => new GridLength(-w, GridUnitType.Star), _ => new GridLength(w)
            } });
            if (child != null)
            {
                Grid.SetColumn(child, i);
                grid.Children.Add(child);
            }
        }
        return grid;
    }
    internal static Grid Ends(UIElement left, UIElement right) => GridOf((-1, left), (0, right));
    internal static Grid Lead(UIElement left, UIElement body) => GridOf((0, left), (-1, body));
    internal static Border Box(UIElement? content, string fill = CardColor, double pad = 18, double radius = 13, string stroke = Line)
        => new()
        {
            Child = content, Background = C(fill), BorderThickness = new Thickness(stroke == Clear ? 0 : 1),
            Padding = new Thickness(pad), BorderBrush = C(stroke), CornerRadius = new CornerRadius(radius)
        };
    internal static Border Divider(bool vertical = false) => new()
    {
        Background = C(Line), Height = vertical ? double.NaN : 1, Width = vertical ? 1 : double.NaN
    };
    internal static Border Badge(string label, string color = Accent, string background = Pale)
    {
        var b = Box(T(label, 12, color, true), background, 0, 6, Clear);
        b.Padding = new Thickness(8, 4, 8, 4);
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }
    internal static Border Symbol(string icon, string color = Accent, string bg = Pale, double size = 36)
    {
        var b = Box(Icon(icon, size * .56, color), bg, 0, size * .28, Clear);
        b.Width = b.Height = size;
        return b.Align();
    }

    internal static Button Click(UIElement child, Action action, string name, string fill = Clear,
        double px = 0, double py = 0, bool full = false)
    {
        var button = new Button
        {
            Content = child, Background = C(fill), Padding = new Thickness(px, py, px, py),
            HorizontalContentAlignment = full ? HorizontalAlignment.Stretch : HorizontalAlignment.Center
        }.As(name);
        button.Click += (_, _) => action();
        return button;
    }

    internal static Button Btn(string title, Action action, string? icon = null, string style = "outline", bool small = false)
    {
        string color = style switch { "primary" => White, "muted" => Muted, "danger" => Red, _ => Accent };
        string bg = style switch { "primary" => Blue, "soft" => Pale, "outline" => CardColor, "danger" => "#FFF0F0", _ => Clear };
        var label = T(title, small ? 12.5 : 14, color, true);
        var b = Click(icon == null ? label : H(Icon(icon, small ? 15 : 17, color).At(right: 7), label), action, title, bg,
            small ? 9 : 14, small ? 6 : 9);
        if (style == "outline") { b.BorderBrush = C(Line); b.BorderThickness = new Thickness(1); }
        return b;
    }

    internal static Button Tool(string icon, string label, Action action, string color = Muted, double size = 18)
        => Click(Icon(icon, size, color), action, label, Clear, 7, 7).Tip(label);

    internal static Button Choice(string label, bool selected, Action click) =>
        Click(T(label, 13, selected ? Accent : Muted, selected), click, label, selected ? Pale : Clear, 11, 7);

    internal static Button Picker(string label, string icon, Action<MenuItemCollection> populate, bool compact = false)
    {
        var text = T(label, compact ? 13 : 14, Ink, true);
        text.MaxWidth = compact ? 200 : 250;
        Button b = null!;
        b = Click(H(Icon(icon, 16, Muted).At(right: 8), text, Icon("down", 15, Muted).At(10)), () =>
        {
            var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = b, VerticalOffset = 4 };
            populate(new MenuItemCollection(menu));
            menu.IsOpen = true;
        }, label, CardColor, compact ? 10 : 13, compact ? 7 : 9);
        b.BorderBrush = C(Line);
        b.BorderThickness = new Thickness(1);
        return b;
    }

    internal sealed class MenuItemCollection(ContextMenu menu)
    {
        internal void Add(string label, Action action, bool check = false, string? reason = null)
        {
            var item = new MenuItem { Header = label.Replace("_", "__"), IsChecked = check, IsEnabled = reason == null };
            if (reason != null) item.Tip(reason);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        internal void Separate() => menu.Items.Add(new Separator());
    }

    internal static Border Hint(string text, bool warning = false, FrameworkElement? action = null)
    {
        string color = warning ? Amber : Accent;
        var line = GridOf((0, Icon("info", 17, color).At(right: 9)), (-1, Note(text, warning ? Amber : Ink)), (0, action));
        var b = Box(line, warning ? Sand : Pale, 0, 9, Clear);
        b.Padding = new Thickness(14, action == null ? 11 : 6, 14, action == null ? 11 : 6);
        return b;
    }

    internal static Grid PairLine(string label, string text, string color = Ink, double size = 14) =>
        GridOf((128, T(label, 13, Muted)), (-1, T(text, size, color, true, true).Align(HorizontalAlignment.Right))).At(top: 6, bottom: 6);

    internal static Grid Meter(double fraction, string color, double height = 8, bool fromRight = false, string track = "#EAF0F7")
    {
        var meter = new Grid { Height = height, VerticalAlignment = VerticalAlignment.Center };
        meter.Children.Add(Box(null, track, 0, height / 2, Clear));
        if (fraction > 0)
        {
            var progress = Box(null, color, 0, height / 2, Clear);
            fraction = Math.Clamp(fraction, 0, 1);
            meter.Children.Add(fromRight ? GridOf((-(1 - fraction), null), (-fraction, progress))
                : GridOf((-fraction, progress), (-(1 - fraction), null)));
        }
        return meter;
    }

    internal static FrameworkElement Pager(int count, int page, int pageSize, Action<int> go)
    {
        int pages = Math.Max(1, (count + pageSize - 1) / pageSize);
        var prev = Tool("left", "上一页", () => go(page - 1));
        var next = Tool("right", "下一页", () => go(page + 1));
        prev.IsEnabled = page > 0; next.IsEnabled = page + 1 < pages;
        return H(prev, T($"{page + 1} / {pages}", 12, Muted).At(4, 0, 4), next);
    }

    internal static TextBlock PathText(string path) => T(path, 12.5, Muted, false, true).Tip(path);

    internal static void ArrowNavigation(StackPanel list)
    {
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (System.Windows.Input.Key.Up or System.Windows.Input.Key.Down)) return;
            var items = list.Children.OfType<Button>().ToList();
            int k = items.FindIndex(x => x.IsKeyboardFocusWithin);
            if (k < 0) return;
            k += e.Key == System.Windows.Input.Key.Up ? -1 : 1;
            if (k >= 0 && k < items.Count)
            {
                items[k].Focus();
                items[k].BringIntoView();
            }
            e.Handled = true;
        };
    }
}
