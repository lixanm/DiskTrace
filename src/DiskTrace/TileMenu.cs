using System.Runtime.InteropServices;

namespace DiskTrace;

// One native context menu per canvas. A dense map should not allocate a popup,
// menu items and icons for every tile. Capture the clicked path on opening.
internal sealed class TileMenu(Action<string> copy, Action<ExplorerTarget> explore, Action? opening = null)
{
    internal sealed record Target(ExplorerTarget Location, bool Group, string ActionName, Action Action);
    readonly ContextMenu _menu = new() { Padding = new Thickness(3) };

    internal void Attach(Button tile, Func<Target?> resolve)
    {
        tile.ContextMenu = _menu;
        tile.ContextMenuOpening += (_, e) =>
        {
            var target = resolve();
            if (target == null) { e.Handled = true; return; }
            opening?.Invoke();
            Populate(target);
        };
    }

    void Populate(Target target)
    {
        _menu.Items.Clear();
        void CopyItem(string label, string path, string id)
        {
            var preview = T(path, 12, Muted);
            preview.MaxWidth = 390;
            var item = new MenuItem
            {
                Header = V(T(label, 14, Ink, true), preview.At(top: 3)).At(2, 3, 6, 3),
                Icon = Icon("copy", 16, Accent)
            }.As(label, id).Tip(path);
            item.Click += (_, _) => copy(path);
            _menu.Items.Add(item);
        }

        var location = target.Location;
        string label = location.Directory && !target.Group ? "复制文件夹绝对路径" : "复制所在文件夹绝对路径";
        CopyItem(label, location.Folder, "CopyFolderPath");
        if (location.File is { } file) CopyItem("复制文件绝对路径", file, "CopyFilePath");
        _menu.Items.Add(new Separator());
        const string openName = "在资源管理器中打开";
        var open = new MenuItem
        {
            Header = openName, Icon = Icon("explore", 17, Accent), IsEnabled = location.Unavailable == null
        }.As(openName, "OpenExplorer").Tip(location.Unavailable ??
            (location.Directory ? "打开 " + location.Folder : "打开所在文件夹并选中 " + location.File));
        open.Click += (_, _) => { if (open.IsEnabled) explore(location); };
        _menu.Items.Add(open);
        var visit = new MenuItem { Header = target.ActionName, Icon = Icon("right", 15, Muted) }
            .As(target.ActionName, "OpenMapItem");
        visit.Click += (_, _) => target.Action();
        _menu.Items.Add(visit);
    }
}

public partial class MainWindow
{
    readonly Action<string> _writeClipboard;
    readonly Border _copyNotice = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(10, 0, 10, 22), IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    readonly DispatcherTimer _copyTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    void CopyTilePath(string path)
    {
        string text;
        bool success;
        try
        {
            _writeClipboard(path);
            text = "已复制绝对路径";
            success = true;
        }
        catch (ExternalException)
        {
            text = "剪贴板暂不可用，请重试";
            success = false;
        }
        _copyTimer.Stop();
        _copyNotice.Child = Box(H(Icon(success ? "check" : "info", 16, White).At(right: 7),
            T(text, 13, White, true)), success ? Toast : "#934500", 11, 8, Clear);
        _copyNotice.Visibility = Visibility.Visible;
        _copyTimer.Start();
    }
}
