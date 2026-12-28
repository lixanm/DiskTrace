using DiskTrace;
using DiskTrace.Core;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    static string? copiedPath;
    static ExplorerTarget? explorerTarget;
    static void CaptureExplorer(ExplorerTarget target) => explorerTarget = target;
    static bool clipboardBusy;
    static void CaptureClipboard(string text)
    {
        if (clipboardBusy) throw new ExternalException("Busy");
        copiedPath = text;
    }

    static ContextMenu OpenMenu(Button button)
    {
        // WPF creates these routed arguments internally. Exercise the same
        // opening event without driving a physical mouse or opening a popup.
        var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
            BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { button, true }, null)!;
        button.RaiseEvent(args);
        var menu = button.ContextMenu!;
        Expect(!args.Handled && menu is { Items.Count: > 0 }, "right click creates a populated context menu");
        return menu;
    }

    static void MenuCopy(Button tile, string path, string id = "CopyFolderPath")
    {
        copiedPath = null;
        var menu = OpenMenu(tile);
        Expect(copiedPath == null, "opening a menu has no clipboard side effect");
        var action = menu.Items.OfType<MenuItem>().Single(i => AutomationProperties.GetAutomationId(i) == id);
        Expect(AutomationProperties.GetName(action).Contains("绝对路径") && action.IsEnabled, "accessible copy command");
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Expect(copiedPath == path, $"copy exact absolute path, expected [{path}] actual [{copiedPath}]");
    }

    static void MenuExplore(Button tile, ExplorerTarget? expected)
    {
        explorerTarget = null;
        string? prior = copiedPath;
        var menu = OpenMenu(tile);
        var command = menu.Items.OfType<MenuItem>().Single(i => AutomationProperties.GetAutomationId(i) == "OpenExplorer");
        Expect(command.IsEnabled == (expected != null) &&
            AutomationProperties.GetName(command) == "在资源管理器中打开", "exact explorer label and availability");
        Expect(explorerTarget == null && copiedPath == prior, "no activation on opening");
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Expect(explorerTarget == expected && copiedPath == prior, "only dispatch the exact clicked identity to Explorer");
    }

    static void CheckFolderMenus()
    {
        var map = Id<NestedMap>("Treemap");
        var parent = Id<Button>("Tile:创作素材");
        var child = Id<Button>(@"Tile:创作素材\视频");
        var leaf = Id<Button>(@"Tile:创作素材\视频\外景");
        foreach (var tile in new[] { parent, child, leaf })
        {
            // Resolve the point in the canvas, including any overlapping
            // ancestors and child labels, before routing the menu event.
            var point = tile.TranslatePoint(new Point(tile.ActualWidth * .5, Math.Min(12, tile.ActualHeight * .5)), map);
            // Without a presentation source IsVisible is false for the entire
            // tree. Use visual hit testing and honor local input/visibility.
            DependencyObject? hit = null;
            VisualTreeHelper.HitTest(map, node =>
                node is UIElement element && (!element.IsHitTestVisible || element.Visibility != Visibility.Visible)
                    ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                result => { hit = result.VisualHit; return HitTestResultBehavior.Stop; },
                new PointHitTestParameters(point));
            while (hit != null && hit is not Button) hit = VisualTreeHelper.GetParent(hit);
            Expect(ReferenceEquals(hit, tile), $"hit at {point}, expected {AutomationProperties.GetAutomationId(tile)}, " +
                $"actual {(hit == null ? "none" : AutomationProperties.GetAutomationId(hit))}");
        }
        MenuCopy(child, @"D:\创作素材\视频");
        MenuCopy(parent, @"D:\创作素材");
        MenuCopy(leaf, @"D:\创作素材\视频\外景");
        MenuExplore(child, null);
        Expect(child.ContextMenu == parent.ContextMenu, "one lightweight context menu per map");
        var clicked = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
            { RoutedEvent = Control.PreviewMouseDoubleClickEvent };
        child.RaiseEvent(clicked);
        Expect(!clicked.Handled && !shell.Working, "right double click never triggers folder navigation");
        Expect(ReferenceEquals(map, Id<NestedMap>("Treemap")), "copy keeps the current canvas");
        clipboardBusy = true;
        try
        {
            copiedPath = null;
            var entry = OpenMenu(child).Items.OfType<MenuItem>().First();
            entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Expect(copiedPath == null, "clipboard busy handled gracefully");
        }
        finally { clipboardBusy = false; }
        MenuCopy(child, @"D:\创作素材\视频");
        Console.WriteLine("Map context menu PASS nested folders, parent retargeting, busy clipboard and retry");
        if (map.ActualWidth > 850) DrawMenuPreview(map, child);
    }

    static void DrawMenuPreview(NestedMap map, Button tile, string filename = "path-menu")
    {
        var menu = OpenMenu(tile);
        menu.Measure(new Size(450, 300));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        var visual = new DrawingVisual();
        var area = new Rect(map.RenderSize);
        var origin = tile.TranslatePoint(new Point(45, 27), map);
        var location = new Rect(origin, menu.RenderSize);
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Ui.C(Ui.CardColor), null, area);
            drawing.DrawRectangle(new VisualBrush(map), null, area);
            drawing.DrawRectangle(new VisualBrush(menu), null, location);
        }
        var bitmap = new RenderTargetBitmap((int)area.Width, (int)area.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Output, filename + ".png"));
        png.Save(file);
        Console.WriteLine($"render native context menu {location.Width}x{location.Height}");
    }

    static void CheckLongPaths()
    {
        var s = new Snapshot(new ScanInfo { Volume = DemoData.Volume with { Root = @"Z:\", GuidPath = "test:menus" } });
        string name = "文档夹_2026 " + new string('子', 135);
        int a = s.AddFolder(0, name);
        int b = s.AddFolder(a, "a_b " + new string('X', 155));
        s.Folders[a].Key = new(101);
        s.Folders[b].Key = new(102);
        s.Folders[a].Created = s.Folders[b].Created = 123;
        s.Add(b, "my file_01.txt", new FileRow { Key = new(11), Created = 1, Size = 1_000_000, Logical = 1_000_000, Links = 1 });
        s.Seal(default);
        var view = SpaceView.Build(s, 0, new BrowserQuery().Run(s));
        var map = new NestedMap(s, view, Node.Folder(a), 3, true, false, _ => { }, _ => { }, _ => { }, new TileMenu(CaptureClipboard, CaptureExplorer));
        map.Measure(new Size(286, 235));
        map.Arrange(new Rect(0, 0, 286, 235));
        map.UpdateLayout();
        var tiles = map.Children.OfType<Button>().ToList();
        Expect(tiles.Count == 3, "long names can still be targeted");
        string full = @"Z:\" + s.FolderPath(b);
        MenuCopy(tiles[1], full);
        MenuCopy(tiles[2], full);
        MenuCopy(tiles[2], full + @"\my file_01.txt", "CopyFilePath");
        MenuExplore(tiles[0], ExplorerTarget.From(s, Node.Folder(a)));
        MenuExplore(tiles[1], ExplorerTarget.From(s, Node.Folder(b)));
        MenuExplore(tiles[2], ExplorerTarget.From(s, Node.File(0)));
        Expect(explorerTarget?.File == full + @"\my file_01.txt" && explorerTarget.Folder == full,
            "long path and filename preserved for Explorer");
        Expect(full.Length > 260, "long path confirmed");
        Console.WriteLine("Map context menu PASS long, clipped Unicode, non-system drive, original underscores, file and parent folder");
    }
}
