using System.Globalization;

namespace DiskTrace;

// Keep captions as live WPF text. Measure the same font that is rendered so
// Chinese names, digit strings, and mixed-width Latin names can use all the tile.
internal static class TileCaption
{
    static readonly Size Natural = new(double.PositiveInfinity, double.PositiveInfinity);
    static readonly FontFamily Face = (FontFamily)Application.Current.FindResource("BaseFont");

    static TextBlock Label(string value, string color, double size)
    {
        var t = T(value, size, color, true);
        t.FontFamily = Face;
        t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        TextOptions.SetTextFormattingMode(t, TextFormattingMode.Display);
        Resize(t, size);
        return t;
    }

    static void Resize(TextBlock t, double size)
    {
        t.FontSize = size;
        t.LineHeight = Math.Ceiling(size * 1.32);
        t.Measure(Natural);
    }

    static void Fit(TextBlock t, double width, double minimum)
    {
        if (t.DesiredSize.Width <= width || t.FontSize <= minimum) return;
        double size = Math.Floor(t.FontSize * width / t.DesiredSize.Width * 2) / 2;
        Resize(t, Math.Max(minimum, size));
    }

    static double NameLines(TextBlock t, double width, int limit)
    {
        if (t.DesiredSize.Width <= width) return t.LineHeight;
        // Dates share the same prefix. Keep the day together on the second
        // line, or keep the distinguishing suffix in a single short row.
        string name = t.Text;
        if (name.Length == 10 && DateOnly.TryParseExact(name, "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            if (limit >= 2)
            {
                t.Text = name.Insert(5, "\n");
                t.Measure(Natural);
                if (t.DesiredSize.Width <= width) return t.DesiredSize.Height;
            }
            foreach (int length in new[] { 5, 2 })
            {
                t.Text = "…" + name[^length..];
                t.Measure(Natural);
                if (t.DesiredSize.Width <= width) return t.LineHeight;
            }
            t.Text = name;
        }
        if (limit <= 1) return t.LineHeight;
        t.TextWrapping = TextWrapping.Wrap;
        t.MaxHeight = limit * t.LineHeight;
        t.Measure(new Size(width, double.PositiveInfinity));
        return Math.Min(t.MaxHeight, t.DesiredSize.Height);
    }

    // Regular cells preserve all displayed decimals. Allow the unit to sit
    // below the number before shortening precision on very small cells.
    static void FitAmount(TextBlock t, double width, double height)
    {
        Fit(t, width, 10.5);
        if (t.DesiredSize.Width <= width) return;
        int split = t.Text.LastIndexOf(' ');
        if (split <= 0) return;
        string whole = t.Text, number = whole[..split], unit = whole[(split + 1)..];
        if (height >= 2 * t.LineHeight)
        {
            t.Text = number + "\n" + unit;
            t.Measure(Natural);
            if (t.DesiredSize.Width <= width) return;
        }
        if (decimal.TryParse(number, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal n))
        {
            foreach (var format in new[] { "0.#", "0" })
            {
                t.Text = n.ToString(format, CultureInfo.InvariantCulture) + " " + unit;
                t.Measure(Natural);
                if (t.DesiredSize.Width <= width) return;
            }
        }
        t.Text = whole;
        t.Measure(Natural);
    }

    internal static (FrameworkElement Text, double Padding, double Header) Layout(
        string title, string amount, string color, double w, double h, bool primary, bool canExpand)
    {
        double pad = w >= 190 ? 10 : w >= 114 ? 6 : w >= 68 ? 4 : w >= 53 ? 2 : 1;
        double width = Math.Max(1, w - pad * 2 - 4);
        if (canExpand)
        {
            double font = w >= 180 ? primary ? 18 : 16 : w >= 116 ? 15 : 13.5;
            var name = Label(title, color, font);
            var value = Label(amount, color, primary ? 16 : 14);
            Fit(value, width, 11);
            bool inline = name.DesiredSize.Width + value.DesiredSize.Width + 9 <= width;
            FrameworkElement head;
            double height;
            if (inline)
            {
                head = Ends(name, value.At(left: 6));
                height = Math.Max(name.LineHeight, value.LineHeight) + 10;
            }
            else
            {
                Fit(name, width, font >= 16 ? 14 : 12);
                double nameHeight = NameLines(name, width, h >= 125 ? 2 : 1);
                FitAmount(value, width, h - nameHeight - 52);
                height = nameHeight + value.DesiredSize.Height + 10;
                head = V(name, value.At(top: 1));
            }
            if (h >= height + 36 && value.DesiredSize.Width <= width)
            {
                var caption = new Border { Height = height, VerticalAlignment = VerticalAlignment.Top,
                    Child = head.Align(HorizontalAlignment.Stretch) };
                return (caption, pad, height);
            }
        }

        bool turn = w < 44 && h > Math.Max(40, w * 1.7);
        if (turn) { pad = 0; width = h - 6; }
        double tall = turn ? w - 2 : h - 3;
        if (width < 10 || tall < 12) return (new Border(), 0, 0);
        bool twoLines = tall >= 24;
        double desired = width >= 310 && tall >= 160 ? 26 :
            width >= 205 && tall >= 100 ? 21 : width >= 125 && tall >= 64 ? 17 :
            width >= 76 && tall >= 43 ? 14.5 : width >= 45 && tall >= 35 ? 12.5 : 11;
        double labelSize = Math.Min(desired, Math.Max(10.5, Math.Floor(tall / (twoLines ? 2.85 : 1.35))));
        double amountSize = Math.Max(10.5, labelSize * .88);
        var leaf = Label(title, color, labelSize);
        var size = Label(amount, color, amountSize);
        if (twoLines && tall < 29)
        {
            leaf.LineHeight = size.LineHeight = Math.Floor(tall / 2);
            leaf.Measure(Natural);
            size.Measure(Natural);
        }
        else if (!twoLines && tall < 15)
        {
            leaf.LineHeight = size.LineHeight = 12;
            leaf.Measure(Natural);
            size.Measure(Natural);
        }
        double gap = tall >= 76 ? 4 : tall >= 40 ? 2 : 0;
        Fit(leaf, width, Math.Max(10.5, labelSize * .8));
        FitAmount(size, width, tall - leaf.LineHeight - gap);
        FrameworkElement captionBody;
        if (twoLines && size.DesiredSize.Width <= width && size.DesiredSize.Height + leaf.LineHeight + gap <= tall)
        {
            int lines = Math.Clamp((int)((tall - size.DesiredSize.Height - gap) / leaf.LineHeight), 1, 3);
            NameLines(leaf, width, lines);
            leaf.TextAlignment = size.TextAlignment = TextAlignment.Center;
            captionBody = V(leaf, size.At(top: gap));
        }
        else if (width >= size.DesiredSize.Width + 22 && size.DesiredSize.Height <= tall + 1)
        {
            NameLines(leaf, width - size.DesiredSize.Width - 4, 1);
            captionBody = Ends(leaf, size.At(left: 4));
        }
        else
        {
            leaf.TextAlignment = TextAlignment.Center;
            captionBody = leaf;
        }
        if (turn) captionBody.LayoutTransform = new RotateTransform(-90);
        return (captionBody, pad, 0);
    }
}
