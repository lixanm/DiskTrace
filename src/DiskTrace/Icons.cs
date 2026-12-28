using System.Windows.Media.Imaging;
using ShapePath = System.Windows.Shapes.Path;

namespace DiskTrace;

internal static partial class Ui
{
    // Geometry is expressed in the same 24-unit grid for all navigation and action icons.
    static readonly Dictionary<string, string> Glyphs = new()
    {
        ["trend"] = "M3,17 L9,11 13,15 21,6 M15,6 H21 V12",
        ["map"] = "M6,3 H18 Q21,3 21,6 V18 Q21,21 18,21 H6 Q3,21 3,18 V6 Q3,3 6,3 Z M13,3 V21 M13,11 H21",
        ["history"] = "M3,12 A9,9 0 1 0 5,6.34 L3,9 M3,4 V9 H8 M12,7 V12 L15,14",
        ["drive"] = "M4,12 H20 Q22,12 22,14 V18 Q22,20 20,20 H4 Q2,20 2,18 V14 Q2,12 4,12 Z M2.3,13 L5.4,5 Q6,4 7.5,4 H16.5 Q18,4 18.5,5 L21.7,13 M6,16 H6.2 M10,16 H10.2 M15,16 H18",
        ["scan"] = "M4,8 V5 Q4,3 6,3 H9 M15,3 H18 Q20,3 20,5 V8 M20,16 V19 Q20,21 18,21 H15 M9,21 H6 Q4,21 4,19 V16 M2,12 H22",
        ["refresh"] = "M20,10 A8,8 0 0 0 5,8 L3,10 M3,5 V10 H8 M4,14 A8,8 0 0 0 19,16 L21,14 M21,19 V14 H16",
        ["settings"] = "M9.8,3.7 L10.4,2 H13.6 L14.2,3.7 L16.3,4.6 L18,3.9 L20.2,6.1 L19.4,8 L20.3,10 L22,10.4 V13.6 L20.3,14 L19.4,16 L20.2,17.9 L18,20.1 L16.3,19.4 L14.2,20.3 L13.6,22 H10.4 L9.8,20.3 L7.7,19.4 L6,20.1 L3.8,17.9 L4.6,16 L3.7,14 L2,13.6 V10.4 L3.7,10 L4.6,8 L3.8,6.1 L6,3.9 L7.7,4.6 Z M15.5,12 A3.5,3.5 0 1 1 8.5,12 A3.5,3.5 0 1 1 15.5,12",
        ["down"] = "M6,9 L12,15 18,9", ["right"] = "M9,6 L15,12 9,18", ["left"] = "M15,6 L9,12 15,18",
        ["arrow"] = "M3,12 H21 M15,6 L21,12 15,18", ["up"] = "M12,21 V3 M6,9 L12,3 18,9",
        ["back"] = "M21,12 H3 M9,6 L3,12 9,18", ["close"] = "M6,6 L18,18 M18,6 L6,18",
        ["check"] = "M4,12 L9,17 20,6", ["plus"] = "M5,19 L19,5 M6,5 H19 V18",
        ["minus"] = "M5,5 L19,19 M6,19 H19 V6",
        ["clock"] = "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M12,7 V12 L15,14",
        ["calendar"] = "M5,5 H19 Q21,5 21,7 V19 Q21,21 19,21 H5 Q3,21 3,19 V7 Q3,5 5,5 M7,3 V7 M17,3 V7 M3,10 H21",
        ["info"] = "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M12,11 V16 M12,7.8 V7.85",
        ["doc"] = "M14,2 H6 Q4,2 4,4 V20 Q4,22 6,22 H18 Q20,22 20,20 V8 Z M14,2 V8 H20 M8,13 H15 M8,17 H13",
        ["copy"] = "M10,8 H19 Q21,8 21,10 V19 Q21,21 19,21 H10 Q8,21 8,19 V10 Q8,8 10,8 M15,5 Q15,3 13,3 H5 Q3,3 3,5 V13 Q3,15 5,15",
        ["search"] = "M17,10 A7,7 0 1 1 3,10 A7,7 0 1 1 17,10 M15,15 L21,21",
        ["shield"] = "M12,2 Q16,5 20,5 V11 Q20,18 12,22 Q4,18 4,11 V5 Q8,5 12,2 Z M8,12 L11,15 16,9",
        ["play"] = "M6,4 L20,12 6,20 Z", ["pause"] = "M8,4 V20 M16,4 V20",
        ["skip"] = "M5,5 L16,12 5,19 Z M19,5 V19", ["prev"] = "M19,5 L8,12 19,19 Z M5,5 V19",
        ["list"] = "M8,6 H21 M8,12 H21 M8,18 H21 M3,6 H3.4 M3,12 H3.4 M3,18 H3.4",
        ["locate"] = "M20,10 A8,8 0 1 0 4,10 Q4,15 12,22 Q20,15 20,10 Z M15,10 A3,3 0 1 1 9,10 A3,3 0 1 1 15,10",
        ["explore"] = "M13,4 H20 V11 M20,4 L10,14 M10,5 H6 Q4,5 4,7 V18 Q4,20 6,20 H17 Q19,20 19,18 V14",
        ["sun"] = "M17,12 A5,5 0 1 1 7,12 A5,5 0 1 1 17,12 M12,1 V3.5 M12,20.5 V23 M1,12 H3.5 M20.5,12 H23 M4,4 L5.8,5.8 M18.2,18.2 L20,20 M4,20 L5.8,18.2 M18.2,5.8 L20,4",
        ["moon"] = "M20.5,14.5 A9,9 0 1 1 9.5,3.5 A8,8 0 0 0 20.5,14.5 Z",
        ["trash"] = "M3,6 H21 M6,6 L7,21 H17 L18,6 M9,6 V3 H15 V6 M10,10 V17 M14,10 V17",
        ["sort"] = "M5,5 H19 M5,12 H15 M5,19 H10",
        ["expand"] = "M3,9 V3 H9 M15,3 H21 V9 M21,15 V21 H15 M9,21 H3 V15",
        ["contract"] = "M9,3 V9 H3 M21,9 H15 V3 M15,21 V15 H21 M3,15 H9 V21",
        ["more"] = "M4,12 H20 M12,4 V20",
        ["less"] = "M4,12 H20",
        ["layers"] = "M2,7 L12,2 L22,7 L12,12 Z M2,12 L12,17 L22,12 M2,17 L12,22 L22,17",
        ["link"] = "M9,15 L15,9 M7,11 L5,13 A4.2,4.2 0 1 0 11,19 L13,17 M11,7 L13,5 A4.2,4.2 0 1 1 19,11 L17,13",
        ["filter"] = "M3,4 H21 L14,12 V19 L10,21 V12 Z"
    };

    internal static FrameworkElement Icon(string name, double size = 18, string color = Muted)
    {
        var box = new Canvas { Width = 24, Height = 24 };
        box.Children.Add(new ShapePath
        {
            Data = Geometry.Parse(Glyphs[name]), Stroke = C(color), StrokeThickness = 1.85,
            StrokeLineJoin = PenLineJoin.Round, StrokeEndLineCap = PenLineCap.Round, StrokeStartLineCap = PenLineCap.Round
        });
        return new Viewbox { Width = size, Height = size, Child = box, VerticalAlignment = VerticalAlignment.Center };
    }

    // Reuse the desktop icon at high resolution for the header and startup screen.
    static readonly Lazy<BitmapFrame> Brand = new(() =>
    {
        var uri = new Uri("pack://application:,,,/DiskTrace;component/DiskTrace.ico");
        var icon = new IconBitmapDecoder(uri, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return icon.Frames.MaxBy(frame => frame.PixelWidth)!;
    });

    internal static Image Logo(double size)
    {
        var logo = new Image { Source = Brand.Value, Width = size, Height = size };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        return logo;
    }

}
