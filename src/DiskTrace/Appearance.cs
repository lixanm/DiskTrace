using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DiskTrace;

internal static partial class Ui
{
    // Only backgrounds switch from white to charcoal. Text on saturated
    // chart cells and primary buttons stays white in both themes.
    internal const string Toast = "#1D2E49";
    internal static bool IsDark { get; private set; }
    static readonly Dictionary<string, string> DarkPalette = new()
    {
        [BackgroundColor] = "#101722", [CardColor] = "#192334", [Soft] = "#202D40",
        [Ink] = "#F1F5FC", [Muted] = "#BAC8DE", [Faint] = "#9BACCA", [Line] = "#35455C",
        [Accent] = "#96B8FF", [Blue] = "#3864D6", [Pale] = "#253C62",
        [Teal] = "#60DCCD", [Mint] = "#163C3B", [Amber] = "#FFBF73", [Sand] = "#3F3022",
        [Red] = "#FF9B9F", ["#FFF0F0"] = "#472B35", [Toast] = "#344969",
        ["#EAF0F7"] = "#324259", ["#E9EFFC"] = "#2C3B54", ["#E8EDF6"] = "#32445E",
        ["#303161EF"] = "#508CB0FF", ["#112C51"] = "#E3EDFF",
        ["#112859C8"] = "#1A8AB3FF", ["#24365291"] = "#319BB4FC",
        ["#577DCE"] = "#4668B7", ["#269288"] = "#167971", ["#8567BF"] = "#7754AF",
        ["#4D8AAD"] = "#337294", ["#B47030"] = "#995D28", ["#6B8E9F"] = "#507082",
        ["#B36C82"] = "#A2526D", ["#608D57"] = "#497641", ["#667F99"] = "#506B89",
        ["#427DAF"] = "#35719F", ["#8463B0"] = "#7956AA", ["#377E65"] = "#32745D",
        // Folder hues are preserved. File cells use darker tints of the
        // parent hue and lighter text, including the aggregated file tile.
        ["#E4EEFF"] = "#213A60", ["#163C83"] = "#C0D9FF", ["#B6CEF5"] = "#456FA5",
        ["#DCF5F0"] = "#123D3E", ["#075E53"] = "#95EFE2", ["#A4DCD4"] = "#347B75",
        ["#F0E9FC"] = "#38295B", ["#563297"] = "#E0C8FF", ["#CFBDF0"] = "#7359A2",
        ["#DFEFF9"] = "#17364B", ["#194F73"] = "#B0E4FF", ["#B2D3EA"] = "#436E8C",
        ["#FFF0D9"] = "#4D321C", ["#794016"] = "#FFD7A0", ["#F0CF9D"] = "#89613F",
        ["#E5EFF6"] = "#263F4B", ["#244E64"] = "#BDE8FC", ["#BFD6E4"] = "#577781",
        ["#FBE7EF"] = "#482B3E", ["#812B4A"] = "#FFD0E1", ["#EBBBD0"] = "#8A5267",
        ["#E7F3DF"] = "#243E2C", ["#385D2E"] = "#C1F1AD", ["#C4DEB9"] = "#558661",
        ["#EDF2F8"] = "#2A394D", ["#43556F"] = "#CFDDF2", ["#CCD8EA"] = "#526880"
    };

    static Color ResolveColor(string value) =>
        (Color)ColorConverter.ConvertFromString(IsDark ? DarkPalette.GetValueOrDefault(value, value) : value);

    // Shared live brushes keep existing window chrome, popup menus, scan
    // progress and cached visuals in sync with the programmatic controls.
    internal static void ApplyTheme(bool dark)
    {
        var resources = Application.Current.Resources;
        if (IsDark == dark && resources.Contains("CardBrush")) return;
        if (IsDark != dark)
        {
            IsDark = dark;
            foreach (var (key, brush) in Palette.ToArray())
            {
                if (!DarkPalette.ContainsKey(key)) continue;
                if (brush.IsFrozen) Palette[key] = new(ResolveColor(key));
                else brush.Color = ResolveColor(key);
            }
        }
        // WPF may freeze application resources. Give XAML independent
        // snapshots and replace them through DynamicResource on each switch.
        void Publish(string name, string key) => resources[name] = C(key).GetAsFrozen();
        Publish("CardBrush", CardColor);
        Publish("WindowBrush", BackgroundColor);
        Publish("SoftBrush", Soft);
        Publish("InkBrush", Ink);
        Publish("MutedBrush", Muted);
        Publish("LineBrush", Line);
        Publish("AccentBrush", Accent);
        Publish("PrimaryBrush", Blue);
        Publish("SelectedBrush", Pale);
        Publish("HoverBrush", "#112859C8");
        Publish("PressedBrush", "#24365291");
        Publish("ToastBrush", Toast);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, uint size);

    internal static void ThemeTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;
        const uint immersiveDarkMode = 20;
        int useDark = IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, immersiveDarkMode, ref useDark, sizeof(int));
    }
}

public partial class MainWindow
{
    internal static readonly string VersionLabel = "v" + typeof(App).Assembly.GetName().Version!.ToString(3);
    bool _savingTheme, _closeAfterTheme;

    FrameworkElement AppearancePanel()
    {
        Button Option(bool dark, string name, string id)
        {
            bool selected = dark == IsDark;
            string color = selected ? Accent : Muted;
            var label = H(Icon(dark ? "moon" : "sun", 18, color).At(right: 8), T(name, 14, color, true),
                selected ? Icon("check", 15, color).At(10) : new Border { Width = 25 });
            var option = Click(label, () => Run(() => ChangeTheme(dark)), name,
                selected ? Pale : CardColor, 13, 9).As(name + (selected ? "，已选中" : ""), id);
            option.BorderBrush = C(selected ? Accent : Line);
            option.BorderThickness = new Thickness(1);
            option.IsEnabled = !_editing;
            return option;
        }
        var label = V(T("外观", 17, Ink, true),
            Note(_savingTheme ? "正在保存外观设置…" : "立即切换，下次打开时沿用。").At(top: 5));
        var options = H(Option(false, "浅色", "ThemeLight"), Option(true, "深色", "ThemeDark").At(10));
        return Box(Ends(label, options), CardColor, 17).As("外观", "Appearance");
    }

    async Task ChangeTheme(bool dark)
    {
        if (dark == _prefs.DarkMode || _editing) return;
        _editing = _savingTheme = true;
        try
        {
            ApplyTheme(dark);
            ThemeTitleBar(this);
            Render();
            await SavePreferences(copy => copy.DarkMode = dark);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ScanException)
        {
            Message("无法保存外观设置，请检查本机历史目录的可用空间与权限。", true);
        }
        finally
        {
            _savingTheme = _editing = false;
            ApplyTheme(_prefs.DarkMode);
            ThemeTitleBar(this);
            if (!_closing) Render();
            if (_closeAfterTheme) { _closeAfterTheme = false; Close(); }
        }
    }
}
