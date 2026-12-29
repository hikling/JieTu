// 设置 › 关于 里 PLAN-v58 加的几块（照 mac AboutTab.swift）：链接第二排「查看日志」「导出诊断包…」（日志方案 C1）、最底下只借思路的两条出处。
// 页的主体在 SettingsWindow.cs 的 BuildAbout。
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KittyTools;

internal sealed partial class SettingsWindow
{
    /// <summary>链接第二排：看日志、导出诊断包（每个操作一行，出了问题导出来发给我们）。</summary>
    private static StackPanel LogLinks()
    {
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center };
        var logs = new HyperlinkButton { Content = T("查看日志") };
        ToolTipService.SetToolTip(logs, T("每个操作一行：只有发生了什么和数字，不含你的内容"));
        logs.Click += (_, _) => LogWindow.ShowWindow();
        links.Children.Add(logs);
        var export = new HyperlinkButton { Content = T("导出诊断包…") };
        ToolTipService.SetToolTip(export, T("日志、环境信息和闪退摘要打成一个 zip，存到桌面"));
        export.Click += (_, _) => _ = Diagnostics.ExportAsync();
        links.Children.Add(export);
        PlainLinks(links);
        return links;
    }

    /// <summary>两排链接照 mac 的 .plain 按钮：没有内边距，字和字之间就是那 16。</summary>
    private static void PlainLinks(StackPanel links)
    {
        foreach (var link in links.Children.OfType<HyperlinkButton>())
        {
            link.Padding = new Thickness(0);
        }
    }

    /// <summary>
    /// 出处的最后两条（mac keepAwakeCredit、scrollCredit）：只借了思路、没抄代码，不用随包带许可全文，所以没有「许可全文」那个链接。
    /// 单独一个函数、在 BuildAbout 之后调：前面几条（带许可的）还会加，这两条一直在它们后面，顺序同 mac。
    /// 顺手把所有出处收成一组：行距 4，「许可全文」和旁边的字一样大（mac credits）。
    /// </summary>
    private void BuildIdeaCredits()
    {
    }
}
