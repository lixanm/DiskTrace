using System.Windows.Shapes;
using System.Windows.Media.Animation;

namespace DiskTrace;

internal sealed class Timeline : Canvas
{
    readonly List<ScanInfo> _points;
    ScanInfo? _current, _start;
    readonly Action<ScanInfo> _select;
    readonly Action<ScanInfo, ScanInfo> _compare;
    readonly List<Point> _positions = [];
    readonly Border _indicator = Box(null, Blue, 5, 6, Clear);
    readonly Border _guide = Box(null, Accent, 0, 1, Clear);
    Point? _press;

    internal Timeline(List<ScanInfo> points, ScanInfo? start, ScanInfo? current,
        Action<ScanInfo> select, Action<ScanInfo, ScanInfo> compare)
    {
        _points = points; _current = current; _start = start; _select = select; _compare = compare;
        Height = 136;
        Background = C(Clear);
        SizeChanged += (_, _) => Draw();
        this.As("空闲空间时间轴，拖动选择记录，左右键逐次回看", "Timeline");
        Cursor = Cursors.Hand;
        MouseLeftButtonDown += (_, e) =>
        {
            _press = e.GetPosition(this);
            CaptureMouse();
            Track(_press.Value.X);
        };
        MouseMove += (_, e) => { if (_press != null) Track(e.GetPosition(this).X); };
        MouseLeftButtonUp += (_, e) =>
        {
            if (_press is not { } down) return;
            var up = e.GetPosition(this);
            _press = null;
            ReleaseMouseCapture();
            _indicator.Visibility = _guide.Visibility = Visibility.Collapsed;
            int index = Nearest(up.X);
            if (Math.Abs(down.X - up.X) < 4 && Math.Abs(_positions[index].X - up.X) > 13)
            {
                for (int i = 1; i < _points.Count; i++)
                {
                    if (_positions[i - 1].X < up.X && _positions[i].X > up.X)
                    { _compare(_points[i - 1], _points[i]); return; }
                }
            }
            _select(_points[index]);
        };
        LostMouseCapture += (_, _) => { _press = null; _indicator.Visibility = _guide.Visibility = Visibility.Collapsed; };
    }

    internal void Select(ScanInfo? start, ScanInfo current, bool animate)
    {
        if (_start == start && _current == current) return;
        int from = _points.IndexOf(_current!);
        int to = _points.IndexOf(current);
        _start = start;
        _current = current;
        Draw(animate && SystemParameters.ClientAreaAnimation && from >= 0 && Math.Abs(from - to) == 1 ? from : -1);
    }

    int Nearest(double x) => Enumerable.Range(0, _points.Count).MinBy(k => Math.Abs(x - _positions[k].X));
    void Track(double x)
    {
        int index = Nearest(x);
        var s = _points[index];
        _indicator.Child = T(s.Stamp + "   ·   " + Size(s.Volume.Space.Free), 12, White, true);
        _indicator.Visibility = _guide.Visibility = Visibility.Visible;
        SetLeft(_guide, _positions[index].X);
        SetLeft(_indicator, Math.Clamp(_positions[index].X - 100, 0, Math.Max(0, ActualWidth - 218)));
    }

    void Put(FrameworkElement e, double x, double y)
    {
        SetLeft(e, x); SetTop(e, y);
        Children.Add(e);
    }

    void Draw(int previous = -1)
    {
        Children.Clear();
        _positions.Clear();
        if (ActualWidth < 150 || _points.Count == 0) return;
        var min = _points.Min(x => x.Volume.Space.Free) ?? 0;
        var max = _points.Max(x => x.Volume.Space.Free) ?? 1;
        double span = (_points[^1].End - _points[0].End).TotalSeconds;
        double width = ActualWidth - 102;
        foreach (double y in new[] { 28d, 65, 102 })
            Put(new Border { Background = C("#E8EDF6"), Width = ActualWidth, Height = 1 }, 0, y);
        for (int i = 0; i < _points.Count; i++)
        {
            var item = _points[i];
            double x = 51 + width * (span <= 0 ? .5 : (item.End - _points[0].End).TotalSeconds / span);
            double y = item.Volume.Space.Free is not { } free ? 65 : max == min ? 65 : 91 - 58d * (free - min) / (max - min);
            _positions.Add(new Point(x, y));
            if (i < 1) continue;
            var prev = _points[i - 1];
            if (prev.FreeDecreaseTo(item) == null) continue;
            var p = _positions[i - 1];
            bool hole = (item.End - prev.End).TotalHours > 36;
            var line = new System.Windows.Shapes.Line
            {
                X1 = p.X, X2 = x, Y1 = p.Y, Y2 = y, StrokeThickness = 2.7, Stroke = C(Blue),
                StrokeDashArray = hole ? new DoubleCollection([3, 3]) : null, IsHitTestVisible = false
            };
            Children.Add(line);
            if (x - p.X > 165)
            {
                var d = prev.FreeDecreaseTo(item);
                var change = T(hole ? "这段时间没有记录" : "空闲 " + Delta(-d), 12, hole ? Faint : Sign(d));
                var label = Box(change, CardColor, 5, 5, Clear);
                label.IsHitTestVisible = false;
                label.Measure(new System.Windows.Size(170, 35));
                Put(label, (p.X + x - label.DesiredSize.Width) / 2, (p.Y + y) / 2 - 13);
            }
        }

        var chosen = new List<int>();
        foreach (var i in Enumerable.Range(0, _points.Count).OrderByDescending(k => _points[k] == _current).ThenByDescending(k => _points[k] == _start))
            if (chosen.All(j => Math.Abs(_positions[i].X - _positions[j].X) > 92)) chosen.Add(i);
        foreach (var i in Enumerable.Range(0, _points.Count).OrderBy(k => _points[k] == _current))
        {
            var p = _positions[i];
            var scan = _points[i];
            bool current = scan == _current;
            string color = current ? Accent : scan == _start ? Teal : Muted;
            double radius = current ? 7 : 5;
            if (current)
            {
                var halo = new Ellipse { Fill = C("#303161EF"), Width = 27, Height = 27, IsHitTestVisible = false };
                Put(halo, p.X - 13.5, p.Y - 13.5);
                if (previous >= 0)
                {
                    var shift = new TranslateTransform();
                    halo.RenderTransform = shift;
                    var v = _positions[previous] - p;
                    DoubleAnimation Move(double from) => new(from, 0, SpaceMap.Transition)
                    {
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                        FillBehavior = FillBehavior.Stop
                    };
                    shift.BeginAnimation(TranslateTransform.XProperty, Move(v.X));
                    shift.BeginAnimation(TranslateTransform.YProperty, Move(v.Y));
                }
            }
            var dot = new Ellipse { Width = 2 * radius, Height = 2 * radius, Fill = C(current ? Blue : CardColor),
                Stroke = C(scan == _start && !current ? Teal : Blue), StrokeThickness = 2.8 }.Tip(scan.Stamp + "  ·  空闲 " + Size(scan.Volume.Space.Free));
            Put(dot, p.X - radius, p.Y - radius);
            if (!chosen.Contains(i)) continue;
            var value = T(Size(scan.Volume.Space.Free), 13, color, true);
            value.TextAlignment = TextAlignment.Center; value.Width = 98;
            var date = T(scan.ShortStamp, 12, color, current);
            date.TextAlignment = TextAlignment.Center; date.Width = 100;
            Put(value, p.X - 49, p.Y - 29);
            Put(date, p.X - 50, 111);
        }
        _guide.Height = 102; _guide.Width = 1;
        _guide.Visibility = _indicator.Visibility = Visibility.Collapsed;
        Put(_guide, 0, 0); Put(_indicator, 0, 2);
    }
}
