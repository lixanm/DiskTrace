using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;

namespace DiskTrace;

public partial class App : Application
{
    Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool removing = e.Args.Contains("--uninstall-options");
        using var id = WindowsIdentity.GetCurrent();
        _instance = new Mutex(true, @"Local\DiskTrace." + id.User?.Value, out bool first);
        if (!first)
        {
            MessageBox.Show(removing ? "盘迹仍在运行。本次将保留历史，可在应用设置中清空。" : "盘迹已在运行。请切换到已打开的窗口。", "盘迹 DiskTrace", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        DispatcherUnhandledException += HandleError;
        if (removing)
        {
            ReviewHistory();
            Shutdown();
            return;
        }
        Ui.ApplyTheme(HistoryStore.StartupDarkMode());
        var shell = new MainWindow();
        MainWindow = shell;
        shell.Show();
    }

    private static void ReviewHistory()
    {
        if (!Directory.Exists(HistoryStore.DefaultPath)) return;
        try
        {
            var store = new HistoryStore();
            var state = store.List();
            if (state.Records.Count == 0 && state.Damaged == 0 && state.LeftOver == 0 && state.Bytes == 0) return;
            var records = string.Join("\n", state.Records.GroupBy(x => x.Info.Volume.Key).Select(g =>
                $"{g.First().Info.Volume.Title}   {g.Count()} 份   {g.MinBy(x => x.Info.End)!.Info.Stamp} 至 {g.MaxBy(x => x.Info.End)!.Info.Stamp}"));
            string prompt = $"同时清空本机的扫描历史、标记与设置吗？\n\n{records}\n\n只会移除盘迹保存的扫描记录，原文件不会受影响。\n选择“否”将保留历史，重新安装后仍可查看。";
            if (MessageBox.Show(prompt, "盘迹 · 卸载选项", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var deletion = store.Delete([], true);
            if (deletion.Failed > 0) MessageBox.Show($"仍有 {deletion.Failed} 项未能清除，卸载后仍会保留。", "盘迹");
        }
        catch { MessageBox.Show("无法完整处理历史。本机可能仍保留扫描记录。", "盘迹"); }
    }

    private static void HandleError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (e.Exception is OutOfMemoryException) return;
        e.Handled = true;
        MessageBox.Show("这次操作未完成。请重试，或重新打开盘迹。\n错误类型  " + e.Exception.GetType().Name,
            "盘迹 DiskTrace", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
