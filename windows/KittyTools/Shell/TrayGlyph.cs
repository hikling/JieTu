// 单色的托盘图标（JieTu 亮银取景框同源极简四角取景 + 中心核矢量标，22 × 22 网格）：
// 托盘图标（MenuBitmaps.TrayIcon）和设置缩略图共用；按任务栏深浅自动取白或黑（Ink）。
using System.Runtime.InteropServices;
using KittyTools.Ui;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KittyTools;

internal static partial class TrayGlyph
{
    /// <summary>路径数据的坐标是几格（22 × 22）。</summary>
    public const double Grid = 22;

    public const string Data =
        "F1 M3.9,2.5 L8.5,2.5 L8.5,4.9 L4.9,4.9 L4.9,8.5 L2.5,8.5 L2.5,3.9 C2.5,3.1 3.1,2.5 3.9,2.5 Z " +
        "M13.5,2.5 L18.1,2.5 C18.9,2.5 19.5,3.1 19.5,3.9 L19.5,8.5 L17.1,8.5 L17.1,4.9 L13.5,4.9 Z " +
        "M19.5,13.5 L19.5,18.1 C19.5,18.9 18.9,19.5 18.1,19.5 L13.5,19.5 L13.5,17.1 L17.1,17.1 L17.1,13.5 Z " +
        "M8.5,19.5 L3.9,19.5 C3.1,19.5 2.5,18.9 2.5,18.1 L2.5,13.5 L4.9,13.5 L4.9,17.1 L8.5,17.1 Z " +
        "M9.7,8.4 L12.3,8.4 C13.0,8.4 13.6,9.0 13.6,9.7 L13.6,12.3 C13.6,13.0 13.0,13.6 12.3,13.6 L9.7,13.6 C9.0,13.6 8.4,13.0 8.4,12.3 L8.4,9.7 C8.4,9.0 9.0,8.4 9.7,8.4 Z";

    private const int ColorWindowText = 8;

    /// <summary>
    /// 剪影此刻用什么颜色：任务栏是浅的用黑、深的用白。看的是系统的「Windows 模式」（SystemUsesLightTheme），和应用的深浅是两回事
    /// （浅色应用 + 深色任务栏是 Windows 10 的默认）；没有这一项的老系统任务栏一直是深的。高对比度用系统的窗口文字色。
    /// </summary>
    public static Windows.UI.Color Ink
    {
        get
        {
            if (Theme.IsHighContrast)
            {
                // COLORREF 是 0x00BBGGRR
                var text = GetSysColor(ColorWindowText);
                return Windows.UI.Color.FromArgb(255, (byte)text, (byte)(text >> 8), (byte)(text >> 16));
            }

            var light = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", null) is int value && value != 0;
            return light ? Windows.UI.Color.FromArgb(255, 26, 26, 26) : Windows.UI.Color.FromArgb(255, 255, 255, 255);
        }
    }

    /// <summary>设置里画在缩略图上的（宽 width，高按格子是正方形）。</summary>
    public static Viewbox Element(double width, Windows.UI.Color ink) => new()
    {
        Width = width,
        Height = width,
        Child = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = KindTile.Geometry(Data),
            Fill = new SolidColorBrush(ink),
            Width = Grid,
            Height = Grid,
            Stretch = Stretch.None,
        },
    };

    [LibraryImport("user32.dll")]
    private static partial uint GetSysColor(int index);
}
