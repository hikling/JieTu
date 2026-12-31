// 剪贴板「分栏速览」样式（split）的右侧常驻高清大预览台：
// - 左侧 42% 为固定行高零跳动列表，右侧 58% 为独立完整内容预览区 + 底部结构化元信息栏。
// - 支持长文本全文滚动（保留搜索高亮）、语法着色代码/JSON（支持原文/美化一键切换）、高清截图预览（附带识别出的 OCR 文字）、色值点击复制与链接卡片。
using KittyTools.Core;
using KittyTools.Infrastructure;
using KittyTools.Ui;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace KittyTools;

internal sealed partial class ClipSplitPreview : Grid
{
    private readonly Border _headerBorder;
    private readonly Border _typeBadge;
    private readonly TextBlock _typeText;
    private readonly FontIcon _starIcon;
    private readonly HyperlinkButton _prettyButton;
    private readonly Border _shortcutPill;
    private readonly TextBlock _shortcutText;
    private readonly ScrollViewer _scroll;
    private readonly Grid _bodyHost;
    private readonly Border _footerBorder;
    private readonly Image _sourceIcon;
    private readonly TextBlock _metaPrimary;
    private readonly TextBlock _metaTime;
    private readonly TextBlock _noteLine;

    private ClipPreviewKey? _shown;
    private (string? Path, double Scale)? _iconKey;
    private bool? _dark;
    private bool _emptyShown;
    private long _iconToken;
    private Action? _togglePretty;

    public ClipSplitPreview()
    {
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- 顶栏（类型胶囊 + 收藏星标 + JSON 美化切换 + 快捷粘贴键帽）
        var header = new Grid
        {
            Padding = new Thickness(14, 0, 14, 0),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _typeText = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold };
        _typeBadge = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _typeText,
        };
        header.Children.Add(_typeBadge);

        _starIcon = new FontIcon
        {
            Glyph = Glyphs.StarFilled,
            FontSize = 12,
            Foreground = Theme.Brush("Kitty.Favorite", Color.FromArgb(255, 245, 158, 11)),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        SetColumn(_starIcon, 1);
        header.Children.Add(_starIcon);

        _prettyButton = new HyperlinkButton
        {
            FontSize = 12,
            Padding = new Thickness(4, 2, 4, 2),
            IsTabStop = false,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _prettyButton.Click += (_, _) => _togglePretty?.Invoke();
        SetColumn(_prettyButton, 3);
        header.Children.Add(_prettyButton);

        _shortcutText = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11 };
        _shortcutPill = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _shortcutText,
        };
        SetColumn(_shortcutPill, 4);
        header.Children.Add(_shortcutPill);

        _headerBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = header,
        };
        Children.Add(_headerBorder);

        // ---- 中部可滚动高清预览区
        _bodyHost = new Grid { Padding = new Thickness(14, 12, 14, 12) };
        _scroll = new ScrollViewer
        {
            Content = _bodyHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
        };
        SetRow(_scroll, 1);
        Children.Add(_scroll);

        // ---- 底部结构化元信息栏
        var footerStack = new StackPanel { Spacing = 4, Padding = new Thickness(14, 8, 14, 9) };
        var metaRow = new Grid { ColumnSpacing = 6 };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _sourceIcon = new Image
        {
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        metaRow.Children.Add(_sourceIcon);

        _metaPrimary = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetColumn(_metaPrimary, 1);
        metaRow.Children.Add(_metaPrimary);

        _metaTime = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetColumn(_metaTime, 2);
        metaRow.Children.Add(_metaTime);

        _noteLine = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed,
        };

        footerStack.Children.Add(metaRow);
        footerStack.Children.Add(_noteLine);

        _footerBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = footerStack,
        };
        SetRow(_footerBorder, 2);
        Children.Add(_footerBorder);
    }

    public ClipLinkLens? ActiveLinkLens { get; private set; }

    public void Clear()
    {
        _shown = null;
        _emptyShown = false;
        _togglePretty = null;
        _iconToken++;
        _iconKey = null;
        _sourceIcon.Source = null;
        _sourceIcon.Visibility = Visibility.Collapsed;
        ActiveLinkLens = null;
        _bodyHost.Children.Clear();
        _headerBorder.Visibility = Visibility.Collapsed;
        _footerBorder.Visibility = Visibility.Collapsed;
    }

    public void Show(ClipEntry? entry, int index, string query, double scale, bool prettyJson, Func<ClipEntry, string> displayText, Action togglePretty)
    {
        var dark = Theme.EffectiveTheme == ElementTheme.Dark;
        var changedTheme = _dark != dark;
        if (changedTheme)
        {
            _dark = dark;
            Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x19, 0x19, 0x1E) : Colors.White);
            var divider = new SolidColorBrush(dark ? Color.FromArgb(255, 0x26, 0x26, 0x2E) : Color.FromArgb(255, 0xE6, 0xE6, 0xEC));
            _headerBorder.BorderBrush = _footerBorder.BorderBrush = divider;
            _typeBadge.Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x27, 0x27, 0x30) : Color.FromArgb(255, 0xF0, 0xF0, 0xF5));
            _shortcutPill.Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x24, 0x24, 0x2C) : Color.FromArgb(255, 0xF4, 0xF4, 0xF8));
            _shortcutPill.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x33, 0x33, 0x3D) : Color.FromArgb(255, 0xE2, 0xE2, 0xE8));
            _typeText.Foreground = _noteLine.Foreground = Theme.PrimaryText();
            _shortcutText.Foreground = _metaPrimary.Foreground = Theme.SecondaryText();
            _metaTime.Foreground = Theme.TertiaryText();
        }

        if (entry is null)
        {
            if (_emptyShown && !changedTheme)
            {
                return;
            }

            Clear();
            _emptyShown = true;
            _bodyHost.Children.Add(new TextBlock
            {
                Text = T("选择左侧条目即可在此完整预览"),
                FontSize = 13,
                Foreground = Theme.TertiaryText(),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            return;
        }

        _emptyShown = false;
        _headerBorder.Visibility = Visibility.Visible;
        _footerBorder.Visibility = Visibility.Visible;
        _togglePretty = togglePretty;

        var form = entry.Form;
        _typeText.Text = ClipLensView.TypeTitle(entry, form);
        _starIcon.Visibility = entry.Favorite ? Visibility.Visible : Visibility.Collapsed;

        _prettyButton.Visibility = form == ContentForm.Json ? Visibility.Visible : Visibility.Collapsed;
        if (form == ContentForm.Json)
        {
            _prettyButton.Content = prettyJson ? T("原文") : T("美化");
        }

        _shortcutText.Text = index is >= 0 and < 9 ? $"Ctrl+{index + 1} · Enter" : "Enter";

        var key = ClipPreviewKey.For(entry, query, scale, dark, form == ContentForm.Json && prettyJson);
        if (_shown != key)
        {
            _shown = key;
            ActiveLinkLens = null;
            _bodyHost.Children.Clear();
            _bodyHost.Children.Add(BuildPreviewBody(entry, form, query, scale, displayText, dark));
            _scroll.ChangeView(null, 0, null, disableAnimation: true);
        }

        // 元信息栏
        if (_iconKey != (entry.SourceExe, scale))
        {
            _iconKey = (entry.SourceExe, scale);
            UpdateSourceIcon(entry, scale);
        }

        _metaPrimary.Text = ClipCardView.FooterDetail(entry);
        _metaTime.Text = $"{ClipLensView.ExactTime(entry.CopiedAt)} · {ClipRowView.Relative(entry.CopiedAt)}";

        if (!string.IsNullOrWhiteSpace(entry.Note))
        {
            _noteLine.Text = $"{T("备注")}：{entry.Note.Trim()}";
            _noteLine.Visibility = Visibility.Visible;
        }
        else
        {
            _noteLine.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateSourceIcon(ClipEntry entry, double scale)
    {
        _sourceIcon.Visibility = Visibility.Collapsed;
        _sourceIcon.Source = null;
        var token = ++_iconToken;
        if (ClipIcons.HasAppIcon(entry.SourceExe))
        {
            void ShowApp(ImageSource src)
            {
                if (_iconToken != token)
                {
                    return;
                }

                _sourceIcon.Source = src;
                _sourceIcon.Visibility = Visibility.Visible;
            }

            if (ClipIcons.AppIcon(entry.SourceExe!, scale, 16, ShowApp) is { } cached)
            {
                ShowApp(cached);
            }
        }
    }

    private FrameworkElement BuildPreviewBody(
        ClipEntry entry, ContentForm? form, string query, double scale, Func<ClipEntry, string> displayText, bool dark)
    {
        if (entry.Kind == ClipKind.Image)
        {
            var stack = new StackPanel { Spacing = 10 };
            var img = new Image
            {
                Stretch = Stretch.Uniform,
                MaxHeight = 250,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            void ShowImg(ImageSource src) => img.Source = src;
            var px = (int)Math.Min(640, Math.Ceiling(420 * Math.Max(1, scale)));
            if (ClipIcons.Strip(entry.Id, Paths.ImagesFile(entry.Id), px, ShowImg) is { } cached)
            {
                ShowImg(cached);
            }

            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x12, 0x12, 0x16) : Color.FromArgb(255, 0xF4, 0xF4, 0xF8)),
                BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x28, 0x28, 0x30) : Color.FromArgb(255, 0xE5, 0xE5, 0xEA)),
                BorderThickness = new Thickness(1),
                Child = img,
            });

            if (!string.IsNullOrWhiteSpace(entry.OcrText))
            {
                var ocrText = entry.OcrText.Trim();
                var ocrBlock = new TextBlock
                {
                    Text = ocrText,
                    FontSize = 12,
                    LineHeight = 18,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = false,
                    Foreground = Theme.SecondaryText(),
                };
                ClipCardView.ApplyQueryHighlight(ocrBlock, ocrText, query);
                var ocrPanel = new StackPanel { Spacing = 4 };
                ocrPanel.Children.Add(new TextBlock
                {
                    Text = T("图片识字（OCR）"),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Theme.TertiaryText(),
                });
                ocrPanel.Children.Add(ocrBlock);
                stack.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(10, 8, 10, 8),
                    Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x14, 0x14, 0x18) : Color.FromArgb(255, 0xF7, 0xF7, 0xFA)),
                    BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x26, 0x26, 0x2E) : Color.FromArgb(255, 0xE8, 0xE8, 0xEE)),
                    BorderThickness = new Thickness(1),
                    Child = ocrPanel,
                });
            }

            return stack;
        }

        if (entry.Kind == ClipKind.Files)
        {
            return ClipLensView.Files(entry.Files, scale);
        }

        var text = entry.Text ?? string.Empty;
        if (form == ContentForm.Color && ContentForms.Color(text) is { } rgba)
        {
            return ClipLensView.ColorSwatch(rgba);
        }

        if (form == ContentForm.Link && LinkPreviewRules.SingleUrl(text) is { } uri)
        {
            var stack = new StackPanel { Spacing = 10 };
            var link = new ClipLinkLens(uri);
            if (LinkPreviewService.Enabled && LinkPreviewService.Peek(uri) is { } cached)
            {
                link.Update(cached, animate: false);
            }

            ActiveLinkLens = link;
            stack.Children.Add(link);
            stack.Children.Add(new TextBlock
            {
                Text = text.Trim(),
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Theme.SecondaryText(),
            });
            return stack;
        }

        if (form is ContentForm.Code or ContentForm.Json)
        {
            var source = form == ContentForm.Json ? displayText(entry) : text;
            var shown = source.Length > 6000 ? source[..6000] : source;
            var codeBlock = new TextBlock
            {
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12,
                LineHeight = 18,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.Wrap,
            };
            ClipLensView.Colorize(codeBlock, shown, form == ContentForm.Json);
            ClipCardView.ApplyQueryHighlight(codeBlock, shown, query);
            return new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 9, 11, 9),
                Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x12, 0x12, 0x16) : Color.FromArgb(255, 0xF5, 0xF5, 0xF8)),
                BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x26, 0x26, 0x2E) : Color.FromArgb(255, 0xE6, 0xE6, 0xEC)),
                BorderThickness = new Thickness(1),
                Child = codeBlock,
            };
        }

        var full = text.Length > 8000 ? text[..8000] : text;
        var block = new TextBlock
        {
            Text = full,
            FontSize = 14,
            LineHeight = 22,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ClipLensView.Ink),
        };
        ClipCardView.ApplyQueryHighlight(block, full, query);
        return block;
    }
}
