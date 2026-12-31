// 剪贴板底部画廊卡片（曜石石墨重设计 + 实例复用池 Bind）：
// - 彻底告别旧版刺眼的 54px 高饱和彩虹顶栏与同步 GetAlphaMask 阴影，改为 38px 曜石石墨极简页眉（20px 圆角应用图标座 + 语义类型标签 + 收藏星标 + 相对时间）
// - 正文区扩大至 180px，代码/JSON/截图/色值均置于独立圆角内嵌画框中，阅读层次清爽克制
// - 底栏 30px：左侧「来源 · 字数/分辨率」（有备注优先显示备注），右侧常驻柔和键帽 Ctrl+1–9
// - 支持 Bind(...) 原地重绑条目数据，配合 ClipShelfView 虚拟化复用池实现横向滑动与打字筛选零 XAML 树销毁重建
using KittyTools.Core;
using KittyTools.Infrastructure;
using KittyTools.Ui;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace KittyTools;

internal sealed partial class ClipCardView : Grid
{
    private const double Width0 = ClipShelfLayout.CardWidth;
    private const double Height0 = ClipShelfLayout.CardHeight;
    private const double HeaderHeight = 38;
    private const double FooterHeight = 30;
    private const double BodyHeight = Height0 - HeaderHeight - FooterHeight;

    private static readonly Windows.UI.ViewManagement.UISettings Effects = new();

    private readonly Grid _surface;
    private readonly Border _ring;
    private readonly Border _hover;
    private readonly Border _headerHost;
    private readonly Border _check;
    private readonly Border _iconBadge;
    private readonly FontIcon _symbol;
    private readonly Image _appImage;
    private readonly TextBlock _kindLabel;
    private readonly FontIcon _star;
    private readonly TextBlock _whenLabel;
    private readonly Grid _bodyHost;
    private readonly Border _fadeMask;
    private readonly TextBlock _footerLabel;
    private readonly Border _keyCapHost;
    private readonly TextBlock _keyCapText;

    private ClipPreviewKey? _boundBody;
    private (string? Path, double Scale)? _iconKey;
    private long _iconToken;
    private bool _hovered;
    private bool _selected;
    private bool? _checked;

    public ClipCardView()
    {
        Width = Width0;
        Height = Height0;
        IsTabStop = false;
        var corner = new CornerRadius(10);

        _ring = new Border
        {
            Margin = new Thickness(-2),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(2),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        Children.Add(_ring);

        _surface = new Grid
        {
            CornerRadius = corner,
            BorderThickness = new Thickness(1),
        };
        _surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        _surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(BodyHeight) });
        _surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterHeight) });
        Children.Add(_surface);

        // ---- 曜石石墨极简页眉（38px）
        _headerHost = new Border
        {
            Padding = new Thickness(11, 0, 11, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        var headerGrid = new Grid { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _check = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0),
            Visibility = Visibility.Collapsed,
            Child = new FontIcon
            {
                Glyph = Glyphs.Check,
                FontSize = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        headerGrid.Children.Add(_check);

        _symbol = new FontIcon
        {
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _appImage = new Image
        {
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var badgeContent = new Grid();
        badgeContent.Children.Add(_symbol);
        badgeContent.Children.Add(_appImage);
        _iconBadge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeContent,
        };
        SetColumn(_iconBadge, 1);
        headerGrid.Children.Add(_iconBadge);

        _kindLabel = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetColumn(_kindLabel, 2);
        headerGrid.Children.Add(_kindLabel);

        _star = new FontIcon
        {
            Glyph = Glyphs.StarFilled,
            FontSize = 11,
            Foreground = Theme.Brush("Kitty.Favorite", Color.FromArgb(255, 245, 158, 11)),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        SetColumn(_star, 3);
        headerGrid.Children.Add(_star);

        _whenLabel = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetColumn(_whenLabel, 4);
        headerGrid.Children.Add(_whenLabel);

        _headerHost.Child = headerGrid;
        _surface.Children.Add(_headerHost);

        // ---- 正文预览容器（180px）
        var bodyContainer = new Grid
        {
            Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, Width0, BodyHeight) },
        };
        _bodyHost = new Grid();
        _fadeMask = new Border
        {
            Height = 32,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        bodyContainer.Children.Add(_bodyHost);
        bodyContainer.Children.Add(_fadeMask);
        SetRow(bodyContainer, 1);
        _surface.Children.Add(bodyContainer);

        // ---- 底栏（30px：左来源/字数，右常驻柔和键帽）
        var footerGrid = new Grid
        {
            Padding = new Thickness(11, 0, 10, 0),
            ColumnSpacing = 6,
        };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _footerLabel = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footerGrid.Children.Add(_footerLabel);

        _keyCapText = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _keyCapHost = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5, 1, 5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _keyCapText,
        };
        SetColumn(_keyCapHost, 1);
        footerGrid.Children.Add(_keyCapHost);

        SetRow(footerGrid, 2);
        _surface.Children.Add(footerGrid);

        _hover = new Border
        {
            CornerRadius = corner,
            IsHitTestVisible = false,
            BackgroundTransition = ClipRowView.HoverFade(),
        };
        SetRowSpan(_hover, 3);
        _surface.Children.Add(_hover);
    }

    public ClipCardView(ClipEntry entry, int index, ClipRowContext context) : this()
    {
        Bind(entry, index, context, context.Multi ? false : null, selected: false);
    }

    internal ClipEntry Entry { get; private set; } = null!;

    internal int Index { get; private set; }

    public void Bind(ClipEntry entry, int index, ClipRowContext context, bool? isChecked, bool selected)
    {
        Entry = entry;
        Index = index;
        var dark = Theme.EffectiveTheme == ElementTheme.Dark;
        var paper = dark ? Color.FromArgb(255, 0x1C, 0x1C, 0x21) : Colors.White;
        var opaque = Theme.IsHighContrast || !Effects.AdvancedEffectsEnabled;
        var cardFill = opaque ? paper : Color.FromArgb(246, paper.R, paper.G, paper.B);
        var borderColor = dark ? Color.FromArgb(255, 0x2C, 0x2C, 0x34) : Color.FromArgb(255, 0xE4, 0xE4, 0xE8);
        var dividerColor = dark ? Color.FromArgb(255, 0x25, 0x25, 0x2C) : Color.FromArgb(255, 0xEE, 0xEE, 0xF2);

        _surface.Background = new SolidColorBrush(cardFill);
        _surface.BorderBrush = new SolidColorBrush(borderColor);
        _headerHost.BorderBrush = new SolidColorBrush(dividerColor);
        _iconBadge.Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x27, 0x27, 0x2F) : Color.FromArgb(255, 0xF1, 0xF1, 0xF5));

        var form = entry.Form;
        _kindLabel.Text = ClipLensView.TypeTitle(entry, form);
        _kindLabel.Foreground = Theme.PrimaryText();
        _whenLabel.Text = ClipRowView.Relative(entry.CopiedAt);
        _whenLabel.Foreground = Theme.TertiaryText();
        _star.Visibility = entry.Favorite ? Visibility.Visible : Visibility.Collapsed;

        _symbol.Glyph = SemanticGlyph(entry, form);
        _symbol.Foreground = Theme.SecondaryText();
        if (_iconKey != (entry.SourceExe, context.Scale))
        {
            _iconKey = (entry.SourceExe, context.Scale);
            UpdateSourceIcon(entry, context.Scale);
        }

        var key = ClipPreviewKey.For(entry, context.Query, context.Scale, dark);
        if (_boundBody != key)
        {
            _boundBody = key;
            _bodyHost.Children.Clear();
            _bodyHost.Children.Add(BuildBodyContent(entry, form, context, dark));

            var needsFade = entry.Kind == ClipKind.Text && form is not (ContentForm.Color or ContentForm.Link);
            _fadeMask.Visibility = needsFade ? Visibility.Visible : Visibility.Collapsed;
            if (needsFade)
            {
                _fadeMask.Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0, paper.R, paper.G, paper.B), Offset = 0 },
                        new GradientStop { Color = cardFill, Offset = 1 },
                    },
                };
            }
        }

        var hasNote = !string.IsNullOrWhiteSpace(entry.Note);
        var detail = hasNote ? ClipLens.TextTitle(entry.Note) : FooterDetail(entry);
        _footerLabel.Text = detail;
        _footerLabel.Foreground = hasNote ? Theme.SecondaryText() : Theme.TertiaryText();

        SetKeyHint(context.ShowsKeyHints);
        SetChecked(isChecked);
        SetSelected(selected, MotionCurve.Instant);

        AutomationProperties.SetName(
            this,
            $"{_kindLabel.Text}，{ClipRowView.TitleText(entry)}，{(entry.Note is { Length: > 0 } n ? n : detail)}，{_whenLabel.Text}{(entry.Favorite ? "，" + T("已收藏") : string.Empty)}");
        foreach (var child in Children)
        {
            SpokenGroup.Silence(child);
        }
    }

    private void UpdateSourceIcon(ClipEntry entry, double scale)
    {
        _symbol.Visibility = Visibility.Visible;
        _appImage.Visibility = Visibility.Collapsed;
        _appImage.Source = null;

        var token = ++_iconToken;
        if (ClipIcons.HasAppIcon(entry.SourceExe))
        {
            void ShowAppIcon(ImageSource source)
            {
                if (_iconToken != token)
                {
                    return;
                }

                _appImage.Source = source;
                _appImage.Visibility = Visibility.Visible;
                _symbol.Visibility = Visibility.Collapsed;
            }

            if (ClipIcons.AppIcon(entry.SourceExe!, scale, 20, ShowAppIcon) is { } cached)
            {
                ShowAppIcon(cached);
            }
        }
    }

    internal static string SemanticGlyph(ClipEntry entry, ContentForm? form) => entry.Kind switch
    {
        ClipKind.Image => Glyphs.Image,
        ClipKind.Files => Glyphs.File,
        _ => form switch
        {
            ContentForm.Code or ContentForm.Json => Glyphs.Code,
            ContentForm.Link => Glyphs.Link,
            ContentForm.Color => Glyphs.Palette,
            _ => Glyphs.Text,
        },
    };

    internal static string FooterDetail(ClipEntry entry)
    {
        var spec = entry.Kind switch
        {
            ClipKind.Image => entry.Width > 0 ? $"{entry.Width}×{entry.Height} · {ClipLensView.Size(entry.ImageBytes)}" : T("图片"),
            ClipKind.Files => T("{0} 个文件", entry.Files.Length),
            _ => ClipLensView.CharacterCount(entry.Text),
        };
        return string.IsNullOrWhiteSpace(entry.SourceTitle) ? spec : $"{entry.SourceTitle} · {spec}";
    }

    public void SetHovered(bool hovered)
    {
        _hovered = hovered;
        ApplyOverlay();
    }

    public void SetSelected(bool selected, MotionCurve curve = MotionCurve.Instant)
    {
        var changed = _selected != selected;
        _selected = selected;
        var dark = Theme.EffectiveTheme == ElementTheme.Dark;
        var ringColor = Theme.AccentColor;
        if (string.IsNullOrWhiteSpace(SettingsService.Current.Accent) || SettingsService.Current.Accent == "brand")
        {
            ringColor = dark ? Color.FromArgb(255, 0xF4, 0xF4, 0xF5) : Color.FromArgb(255, 0x18, 0x18, 0x1B);
        }

        _ring.BorderBrush = new SolidColorBrush(ringColor);
        if (changed && MotionCurves.Effective(curve, Motion.Reduced) is { } spring)
        {
            _ring.Visibility = Visibility.Visible;
            if (selected)
            {
                Motion.FadeIn(_ring, spring.Duration);
            }
            else
            {
                Motion.Fade(_ring, 0f, spring.Duration);
            }
        }
        else
        {
            _ring.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            if (selected)
            {
                Motion.Fade(_ring, 1f, 0.001);
            }
        }

        AutomationProperties.SetItemStatus(this, selected ? T("已选中") : string.Empty);
        ApplyOverlay();
    }

    public void SetChecked(bool? isChecked)
    {
        _checked = isChecked;
        _check.Visibility = isChecked is null ? Visibility.Collapsed : Visibility.Visible;
        var accent = Theme.AccentColor;
        _check.Background = new SolidColorBrush(isChecked == true ? accent : Colors.Transparent);
        _check.BorderBrush = isChecked == true ? new SolidColorBrush(accent) : Theme.SecondaryText();
        if (_check.Child is FontIcon checkIcon)
        {
            checkIcon.Foreground = new SolidColorBrush(Theme.OnAccentColor);
            checkIcon.Visibility = isChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        ApplyOverlay();
    }

    public void SetKeyHint(bool emphasized)
    {
        if (Index >= 9)
        {
            _keyCapHost.Visibility = Visibility.Collapsed;
            return;
        }

        var dark = Theme.EffectiveTheme == ElementTheme.Dark;
        _keyCapHost.Visibility = Visibility.Visible;
        _keyCapText.Text = $"Ctrl+{Index + 1}";
        if (emphasized)
        {
            _keyCapHost.Background = new SolidColorBrush(Theme.AccentColor);
            _keyCapHost.BorderBrush = new SolidColorBrush(Theme.AccentColor);
            _keyCapText.Foreground = new SolidColorBrush(Theme.OnAccentColor);
        }
        else
        {
            _keyCapHost.Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x26, 0x26, 0x2E) : Color.FromArgb(255, 0xF2, 0xF2, 0xF6));
            _keyCapHost.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x34, 0x34, 0x3E) : Color.FromArgb(255, 0xE2, 0xE2, 0xE8));
            _keyCapText.Foreground = Theme.SecondaryText();
        }
    }

    private void ApplyOverlay()
    {
        if (_checked == true)
        {
            var accent = Theme.AccentColor;
            _hover.Background = new SolidColorBrush(Color.FromArgb(32, accent.R, accent.G, accent.B));
        }
        else if (_hovered && !_selected)
        {
            _hover.Background = Theme.Brush("Kitty.Fill.Hover", Color.FromArgb(10, 0, 0, 0));
        }
        else
        {
            _hover.Background = new SolidColorBrush(Colors.Transparent);
        }
    }

    private static FrameworkElement BuildBodyContent(ClipEntry entry, ContentForm? form, ClipRowContext context, bool dark)
    {
        switch (entry.Kind)
        {
            case ClipKind.Image:
                return BuildPicture(entry, context.Scale, dark);
            case ClipKind.Files:
                return BuildFileList(entry.Files, context.Scale);
        }

        var text = entry.Text ?? string.Empty;
        if (form == ContentForm.Color && ContentForms.Color(text) is { } rgba)
        {
            var values = ClipPreviewRules.ColorValues(rgba);
            var light = ClipPreviewRules.IsLight(rgba);
            var fg = new SolidColorBrush(light ? Color.FromArgb(217, 0, 0, 0) : Colors.White);
            var subFg = new SolidColorBrush(light ? Color.FromArgb(150, 0, 0, 0) : Color.FromArgb(190, 255, 255, 255));
            var stack = new StackPanel
            {
                Spacing = 3,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            stack.Children.Add(new TextBlock
            {
                Text = values[0],
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = fg,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            if (values.Length > 1)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = values[1],
                    FontSize = 12,
                    Foreground = subFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }

            return new Border
            {
                Margin = new Thickness(10, 10, 10, 6),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(ClipLensView.ToColor(rgba)),
                BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                Child = stack,
            };
        }

        if (form == ContentForm.Link && ContentForms.FirstLink(text) is { } uri)
        {
            return BuildLink(uri, text);
        }

        if (form is ContentForm.Code or ContentForm.Json)
        {
            return BuildCode(text, form == ContentForm.Json, dark);
        }

        var shown = text.Length > 420 ? text[..420] : text;
        var block = new TextBlock
        {
            Text = shown,
            FontSize = 13,
            LineHeight = 20,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ClipLensView.Ink),
            Margin = new Thickness(12, 10, 12, 8),
        };
        ApplyQueryHighlight(block, shown, context.Query);
        return block;
    }

    internal static void ApplyQueryHighlight(TextBlock block, string shown, string query)
    {
        if (query.Length == 0)
        {
            return;
        }

        var highlighter = new TextHighlighter { Background = new SolidColorBrush(Color.FromArgb(89, 255, 204, 0)) };
        foreach (var (start, length) in Search.HitRanges(shown, query))
        {
            highlighter.Ranges.Add(new TextRange { StartIndex = start, Length = length });
        }

        if (highlighter.Ranges.Count > 0)
        {
            block.TextHighlighters.Add(highlighter);
        }
    }

    private static FrameworkElement BuildCode(string text, bool json, bool dark)
    {
        var source = json ? ClipPreviewRules.PrettyJson(text) ?? text : text;
        source = source.Length > 560 ? source[..560] : source;
        var block = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            LineHeight = 17,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
        };
        ClipLensView.Colorize(block, source, json);
        return new Border
        {
            Margin = new Thickness(10, 8, 10, 4),
            Padding = new Thickness(9, 8, 9, 8),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x13, 0x13, 0x17) : Color.FromArgb(255, 0xF5, 0xF5, 0xF8)),
            BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x26, 0x26, 0x2E) : Color.FromArgb(255, 0xE7, 0xE7, 0xEC)),
            BorderThickness = new Thickness(1),
            Child = block,
        };
    }

    private static FrameworkElement BuildPicture(ClipEntry entry, double scale, bool dark)
    {
        var image = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(6) };
        void Show(ImageSource source) => image.Source = source;
        var pixels = (int)Math.Min(640, Math.Ceiling((Width0 - 24) * Math.Max(1, scale)));
        if (ClipIcons.Strip(entry.Id, Paths.ImagesFile(entry.Id), pixels, Show) is { } cached)
        {
            Show(cached);
        }

        return new Border
        {
            Margin = new Thickness(10, 8, 10, 6),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x13, 0x13, 0x17) : Color.FromArgb(255, 0xF4, 0xF4, 0xF7)),
            BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x26, 0x26, 0x2E) : Color.FromArgb(255, 0xE6, 0xE6, 0xEB)),
            BorderThickness = new Thickness(1),
            Child = image,
        };
    }

    private static FrameworkElement BuildFileList(IReadOnlyList<string> paths, double scale)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(12, 10, 12, 8) };
        var thumbs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = -14 };
        var names = new StackPanel { Spacing = 2 };
        var single = paths.Count == 1;
        foreach (var path in paths.Take(3))
        {
            var thumb = new Grid { Width = 60, Height = 60 };
            var icon = new FontIcon { Glyph = Glyphs.File, FontSize = 40, Foreground = Theme.SecondaryText() };
            thumb.Children.Add(icon);
            thumbs.Children.Add(thumb);
            var name = new TextBlock
            {
                Text = ClipRowView.FileName(path),
                FontSize = 12,
                Foreground = new SolidColorBrush(ClipLensView.Ink),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = single ? TextWrapping.Wrap : TextWrapping.NoWrap,
                MaxLines = single ? 3 : 1,
            };
            names.Children.Add(name);
            ToolTipService.SetToolTip(thumb, path);
            _ = ClipLensView.CheckFileAsync(path, icon, name, thumb, thumb, (uint)Math.Round(60 * Math.Max(1, scale)));
        }

        panel.Children.Add(thumbs);
        panel.Children.Add(names);
        return panel;
    }

    private static FrameworkElement BuildLink(Uri uri, string text)
    {
        var lens = new ClipLinkLens(uri, LinkCardStyle.Shelf);
        if (!LinkPreviewService.Enabled)
        {
            return lens;
        }

        if (LinkPreviewService.Peek(uri) is { } cached)
        {
            lens.Update(cached, animate: false);
        }
        else if (LinkPreviewRules.CanFetch(uri) && !SensitiveText.LooksSensitive(text))
        {
            lens.Loaded += async (_, _) => await FetchAsync(lens);
        }

        return lens;
    }

    private static readonly SemaphoreSlim LinkFetches = new(2);

    private static async Task FetchAsync(ClipLinkLens lens)
    {
        await Task.Delay(250);
        if (lens.XamlRoot is null || !LinkPreviewService.Enabled)
        {
            return;
        }

        if (LinkPreviewService.Peek(lens.Uri) is { } already)
        {
            lens.Update(already, animate: false);
            return;
        }

        await LinkFetches.WaitAsync();
        try
        {
            if (lens.XamlRoot is null)
            {
                return;
            }

            lens.SetLoading(true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var cached = await LinkPreviewService.FetchAsync(lens.Uri, timeout.Token);
            if (cached is not null && LinkPreviewService.Enabled)
            {
                lens.Update(cached, animate: true);
            }
            else
            {
                lens.SetLoading(false);
            }
        }
        catch (Exception ex)
        {
            lens.SetLoading(false);
            Log.Warn($"clipboard.card-link-failed {ex.GetType().Name}");
        }
        finally
        {
            LinkFetches.Release();
        }
    }
}
