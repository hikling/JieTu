// 剪贴板「双栏网格」样式（grid）：
// - 悬浮窗口内的 2 列等高 Bento 卡片矩阵（112 DIP 高），同屏展示 6~8 张多行正文、代码块与缩略大图。
// - 内置虚拟化画布与卡片实例复用池（_pool），支持 ↑↓←→ 四向键盘导航、多选、右键菜单与拖出粘贴。
using KittyTools.Core;
using KittyTools.Infrastructure;
using KittyTools.Ui;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace KittyTools;

internal sealed partial class ClipGridView : Grid
{
    public const double CardHeight = 112;
    public const double Gap = 8;
    public const double Inset = 10;
    private const int Columns = 2;
    private const int MaxPoolSize = 24;

    private readonly ScrollViewer _scroll;
    private readonly Canvas _canvas;
    private readonly Dictionary<int, BentoCard> _realized = new();
    private readonly Stack<BentoCard> _pool = new();

    private IReadOnlyList<ClipEntry> _items = Array.Empty<ClipEntry>();
    private ClipRowContext _context = new(string.Empty, false, false, false, 1);
    private IReadOnlySet<long>? _checked;
    private int _selected = -1;
    private int _lastTapped = -1;

    public ClipGridView()
    {
        _canvas = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _scroll = new ScrollViewer
        {
            Content = _canvas,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            IsTabStop = false,
        };
        Children.Add(_scroll);
        _scroll.ViewChanged += (_, _) => Realize();
        SizeChanged += (_, _) => Realize();
    }

    public event Action<int, VirtualKeyModifiers>? ItemTapped;

    public event Action<int>? ItemDoubleTapped;

    public event Action<int, FrameworkElement, Point>? ItemRightTapped;

    public event Action<int, DragStartingEventArgs>? ItemDragStarting;

    public event Action<Windows.ApplicationModel.DataTransfer.DataPackageOperation>? ItemDropCompleted;

    public static double ContentHeightFor(int count)
    {
        if (count <= 0)
        {
            return 140;
        }

        var rows = Math.Min(4, (count + Columns - 1) / Columns);
        return Inset * 2 + rows * CardHeight + Math.Max(0, rows - 1) * Gap;
    }

    public void SetItems(IReadOnlyList<ClipEntry> items, ClipRowContext context, IReadOnlySet<long>? checkedIds, int selected)
    {
        _items = items;
        _context = context;
        _checked = checkedIds;
        _selected = selected;
        Realize(rebindAll: true);
    }

    public void SetSelection(int selected, MotionCurve curve)
    {
        if (_selected != selected && _realized.TryGetValue(_selected, out var old))
        {
            old.SetSelected(false);
        }

        _selected = selected;
        if (_realized.TryGetValue(selected, out var current))
        {
            current.SetSelected(true);
        }

        Reveal(selected, curve);
    }

    public void SetChecked(IReadOnlySet<long>? checkedIds)
    {
        _checked = checkedIds;
        _context = _context with { Multi = checkedIds is not null };
        foreach (var card in _realized.Values)
        {
            card.SetChecked(checkedIds is null ? null : checkedIds.Contains(card.Entry.Id));
        }
    }

    public void SetKeyHints(bool show)
    {
        _context = _context with { ShowsKeyHints = show };
        foreach (var card in _realized.Values)
        {
            card.SetKeyHint(show);
        }
    }

    public void ScrollToTop()
    {
        _scroll.ChangeView(null, 0, null, disableAnimation: true);
        Realize(topOffset: 0);
    }

    public void Reveal(int index, MotionCurve curve = MotionCurve.Instant)
    {
        if (index < 0 || index >= _items.Count)
        {
            return;
        }

        var row = index / Columns;
        var top = Inset + row * (CardHeight + Gap);
        var bottom = top + CardHeight;
        var viewTop = _scroll.VerticalOffset;
        var viewHeight = ViewportHeight;
        double? target = null;
        if (top - Inset < viewTop)
        {
            target = Math.Max(0, top - Inset);
        }
        else if (bottom + Inset > viewTop + viewHeight)
        {
            target = Math.Max(0, bottom + Inset - viewHeight);
        }

        if (target is { } y)
        {
            _scroll.UpdateLayout();
            _scroll.ChangeView(null, y, null, disableAnimation: curve == MotionCurve.Instant || Motion.Reduced);
            Realize(topOffset: y);
        }
    }

    private double ViewportWidth => _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : ActualWidth > 0 ? ActualWidth : 760;

    private double ViewportHeight => _scroll.ViewportHeight > 0 ? _scroll.ViewportHeight : ActualHeight > 0 ? ActualHeight : 380;

    private (int Start, int End, double Width) _visibleRange = (-1, -1, 0);

    private void Recycle(BentoCard card)
    {
        card.SetHovered(false);
        if (_pool.Count < MaxPoolSize)
        {
            card.Visibility = Visibility.Collapsed;
            _pool.Push(card);
        }
        else
        {
            _canvas.Children.Remove(card);
        }
    }

    /// <summary>面板收起并空闲后才放掉复用池中的卡片和缩略图，不动仍然可见的卡片。</summary>
    public void ReleaseIdlePool()
    {
        while (_pool.TryPop(out var card))
        {
            _canvas.Children.Remove(card);
        }
    }

    private void Realize(bool rebindAll = false, double? topOffset = null)
    {
        var viewportWidth = ViewportWidth;
        var rows = (_items.Count + Columns - 1) / Columns;
        var height = rows == 0 ? 0 : Inset * 2 + rows * CardHeight + (rows - 1) * Gap;
        if (_canvas.Width != viewportWidth)
        {
            _canvas.Width = viewportWidth;
        }

        if (_canvas.Height != height)
        {
            _canvas.Height = height;
        }

        var top = topOffset ?? _scroll.VerticalOffset;
        var stride = CardHeight + Gap;
        var firstRow = Math.Max(0, (int)Math.Floor((top - CardHeight) / stride));
        var lastRow = (int)Math.Ceiling((top + ViewportHeight + CardHeight) / stride);
        var start = Math.Clamp(firstRow * Columns, 0, _items.Count);
        var end = Math.Clamp((lastRow + 1) * Columns, start, _items.Count);

        var width = Math.Max(200, Math.Floor((viewportWidth - Inset * 2 - Gap) / Columns));

        // 同一批可见卡片内的滚动只移动画布。数据改变时即使索引相同也要重新绑定。
        if (!rebindAll && _visibleRange == (start, end, width))
        {
            return;
        }

        _visibleRange = (start, end, width);
        foreach (var index in _realized.Keys)
        {
            if ((index < start || index >= end) && _realized.Remove(index, out var old))
            {
                Recycle(old);
            }
        }

        for (var index = start; index < end; index++)
        {
            var entry = _items[index];
            var isChecked = _checked is null ? (bool?)null : _checked.Contains(entry.Id);
            var isSelected = index == _selected;
            var col = index % Columns;
            var row = index / Columns;
            var x = Inset + col * (width + Gap);
            var y = Inset + row * stride;

            if (_realized.TryGetValue(index, out var existing))
            {
                if (rebindAll || Math.Abs(existing.Width - width) >= 1)
                {
                    existing.Width = width;
                    existing.Bind(entry, index, _context, isChecked, isSelected);
                }

                if (Canvas.GetLeft(existing) != x)
                {
                    Canvas.SetLeft(existing, x);
                }
                continue;
            }

            BentoCard card;
            if (_pool.Count > 0)
            {
                card = _pool.Pop();
                card.Visibility = Visibility.Visible;
            }
            else
            {
                card = CreateCard();
                _canvas.Children.Add(card);
            }

            card.Width = width;
            card.Bind(entry, index, _context, isChecked, isSelected);
            _realized[index] = card;
            Canvas.SetLeft(card, x);
            Canvas.SetTop(card, y);
        }
    }

    private BentoCard CreateCard()
    {
        var card = new BentoCard { CanDrag = true };
        card.PointerEntered += (_, _) => card.SetHovered(true);
        card.PointerExited += (_, _) => card.SetHovered(false);
        card.PointerCanceled += (_, _) => card.SetHovered(false);
        card.Tapped += (_, args) =>
        {
            args.Handled = true;
            _lastTapped = card.Index;
            ItemTapped?.Invoke(card.Index, ClipShelfView.Modifiers());
        };
        card.DoubleTapped += (_, args) =>
        {
            args.Handled = true;
            ItemDoubleTapped?.Invoke(_lastTapped >= 0 && _lastTapped < _items.Count ? _lastTapped : card.Index);
        };
        card.RightTapped += (_, args) =>
        {
            args.Handled = true;
            ItemRightTapped?.Invoke(card.Index, card, args.GetPosition(card));
        };
        ClipListView.DimWhilePressed(card);
        card.DragStarting += (_, args) =>
        {
            card.Opacity = 1;
            ItemDragStarting?.Invoke(card.Index, args);
        };
        card.DropCompleted += (_, args) => ItemDropCompleted?.Invoke(args.DropResult);
        return card;
    }

    private sealed partial class BentoCard : Grid
    {
        private readonly Border _cardBorder;
        private readonly Border _ring;
        private readonly Border _hover;
        private readonly Border _check;
        private readonly FontIcon _symbol;
        private readonly Image _appIcon;
        private readonly TextBlock _headTitle;
        private readonly FontIcon _star;
        private readonly Border _keyCap;
        private readonly TextBlock _keyCapText;
        private readonly Grid _bodyHost;
        private readonly TextBlock _metaLeft;
        private readonly TextBlock _metaRight;

        private ClipPreviewKey? _boundBody;
        private (string? Path, double Scale)? _iconKey;
        private long _iconToken;
        private bool _selected;
        private bool _hovered;
        private bool? _checked;

        public BentoCard()
        {
            Height = CardHeight;
            IsTabStop = false;

            _ring = new Border
            {
                Margin = new Thickness(-1.5),
                CornerRadius = new CornerRadius(10.5),
                BorderThickness = new Thickness(2),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            Children.Add(_ring);

            var inner = new Grid
            {
                Padding = new Thickness(11, 9, 11, 8),
                RowSpacing = 5,
            };
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top Row
            var top = new Grid { ColumnSpacing = 6 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _check = new Border
            {
                Width = 15,
                Height = 15,
                CornerRadius = new CornerRadius(7.5),
                BorderThickness = new Thickness(1.3),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = new FontIcon
                {
                    Glyph = Glyphs.Check,
                    FontSize = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            top.Children.Add(_check);

            _symbol = new FontIcon { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _appIcon = new Image { Width = 14, Height = 14, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
            var iconHost = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            iconHost.Children.Add(_symbol);
            iconHost.Children.Add(_appIcon);
            SetColumn(iconHost, 1);
            top.Children.Add(iconHost);

            _headTitle = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center,
            };
            SetColumn(_headTitle, 2);
            top.Children.Add(_headTitle);

            _star = new FontIcon
            {
                Glyph = Glyphs.StarFilled,
                FontSize = 11,
                Foreground = Theme.Brush("Kitty.Favorite", Color.FromArgb(255, 245, 158, 11)),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            SetColumn(_star, 3);
            top.Children.Add(_star);

            _keyCapText = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11 };
            _keyCap = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(5, 1, 5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _keyCapText,
            };
            SetColumn(_keyCap, 4);
            top.Children.Add(_keyCap);

            inner.Children.Add(top);

            // Body
            _bodyHost = new Grid();
            SetRow(_bodyHost, 1);
            inner.Children.Add(_bodyHost);

            // Footer
            var foot = new Grid { ColumnSpacing = 8 };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _metaLeft = new TextBlock
            {
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _metaRight = new TextBlock
            {
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            foot.Children.Add(_metaLeft);
            SetColumn(_metaRight, 1);
            foot.Children.Add(_metaRight);
            SetRow(foot, 2);
            inner.Children.Add(foot);

            _cardBorder = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Child = inner,
            };
            Children.Add(_cardBorder);

            _hover = new Border
            {
                CornerRadius = new CornerRadius(9),
                IsHitTestVisible = false,
                BackgroundTransition = ClipRowView.HoverFade(),
            };
            Children.Add(_hover);
        }

        public ClipEntry Entry { get; private set; } = null!;

        public int Index { get; private set; }

        public void Bind(ClipEntry entry, int index, ClipRowContext context, bool? isChecked, bool selected)
        {
            Entry = entry;
            Index = index;
            var dark = Theme.EffectiveTheme == ElementTheme.Dark;
            _cardBorder.Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x1C, 0x1C, 0x22) : Colors.White);
            _cardBorder.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x2C, 0x2C, 0x35) : Color.FromArgb(255, 0xE3, 0xE3, 0xE8));

            var form = entry.Form;
            _headTitle.Text = !string.IsNullOrWhiteSpace(entry.Note)
                ? ClipLens.TextTitle(entry.Note)
                : entry.Kind == ClipKind.Text ? ClipLensView.TypeTitle(entry, form) : ClipRowView.TitleText(entry);
            _headTitle.Foreground = Theme.PrimaryText();
            _star.Visibility = entry.Favorite ? Visibility.Visible : Visibility.Collapsed;

            _symbol.Glyph = ClipCardView.SemanticGlyph(entry, form);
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
                _bodyHost.Children.Add(BuildBentoBody(entry, form, context, dark));
            }

            _metaLeft.Text = ClipCardView.FooterDetail(entry);
            _metaLeft.Foreground = Theme.TertiaryText();
            _metaRight.Text = ClipRowView.Relative(entry.CopiedAt);
            _metaRight.Foreground = Theme.TertiaryText();

            SetKeyHint(context.ShowsKeyHints);
            SetChecked(isChecked);
            SetSelected(selected);
            AutomationProperties.SetName(this, $"{_headTitle.Text}，{_metaLeft.Text}，{_metaRight.Text}");
        }

        private void UpdateSourceIcon(ClipEntry entry, double scale)
        {
            _symbol.Visibility = Visibility.Visible;
            _appIcon.Visibility = Visibility.Collapsed;
            _appIcon.Source = null;

            var token = ++_iconToken;
            if (ClipIcons.HasAppIcon(entry.SourceExe))
            {
                void ShowIcon(ImageSource source)
                {
                    if (_iconToken != token)
                    {
                        return;
                    }

                    _appIcon.Source = source;
                    _appIcon.Visibility = Visibility.Visible;
                    _symbol.Visibility = Visibility.Collapsed;
                }

                if (ClipIcons.AppIcon(entry.SourceExe!, scale, 16, ShowIcon) is { } cached)
                {
                    ShowIcon(cached);
                }
            }
        }

        public void SetSelected(bool selected)
        {
            _selected = selected;
            var dark = Theme.EffectiveTheme == ElementTheme.Dark;
            var ringColor = Theme.AccentColor;
            if (string.IsNullOrWhiteSpace(SettingsService.Current.Accent) || SettingsService.Current.Accent == "brand")
            {
                ringColor = dark ? Color.FromArgb(255, 0xF4, 0xF4, 0xF5) : Color.FromArgb(255, 0x18, 0x18, 0x1B);
            }

            _ring.BorderBrush = new SolidColorBrush(ringColor);
            _ring.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            ApplyOverlay();
        }

        public void SetHovered(bool hovered)
        {
            _hovered = hovered;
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
                _keyCap.Visibility = Visibility.Collapsed;
                return;
            }

            var dark = Theme.EffectiveTheme == ElementTheme.Dark;
            _keyCap.Visibility = Visibility.Visible;
            _keyCapText.Text = $"Ctrl+{Index + 1}";
            if (emphasized)
            {
                _keyCap.Background = new SolidColorBrush(Theme.AccentColor);
                _keyCap.BorderBrush = new SolidColorBrush(Theme.AccentColor);
                _keyCapText.Foreground = new SolidColorBrush(Theme.OnAccentColor);
            }
            else
            {
                _keyCap.Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x26, 0x26, 0x2E) : Color.FromArgb(255, 0xF2, 0xF2, 0xF6));
                _keyCap.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x34, 0x34, 0x3E) : Color.FromArgb(255, 0xE2, 0xE2, 0xE8));
                _keyCapText.Foreground = Theme.SecondaryText();
            }
        }

        private void ApplyOverlay()
        {
            if (_checked == true)
            {
                var accent = Theme.AccentColor;
                _hover.Background = new SolidColorBrush(Color.FromArgb(30, accent.R, accent.G, accent.B));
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

        private static FrameworkElement BuildBentoBody(ClipEntry entry, ContentForm? form, ClipRowContext context, bool dark)
        {
            if (entry.Kind == ClipKind.Image)
            {
                var grid = new Grid { ColumnSpacing = 8 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var caption = !string.IsNullOrWhiteSpace(entry.OcrText)
                    ? ClipLens.TextTitle(entry.OcrText)
                    : entry.Width > 0 ? $"{entry.Width} × {entry.Height} PNG" : T("屏幕截图");
                var textBlock = new TextBlock
                {
                    Text = caption,
                    FontSize = 12,
                    Foreground = Theme.SecondaryText(),
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ClipCardView.ApplyQueryHighlight(textBlock, caption, context.Query);
                grid.Children.Add(textBlock);

                var img = new Image { Stretch = Stretch.Uniform };
                void Show(ImageSource source) => img.Source = source;
                var px = (int)Math.Min(320, Math.Ceiling(92 * Math.Max(1, context.Scale)));
                if (ClipIcons.Strip(entry.Id, Paths.ImagesFile(entry.Id), px, Show) is { } cached)
                {
                    Show(cached);
                }

                var thumbFrame = new Border
                {
                    Width = 88,
                    Height = 52,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(3),
                    Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x13, 0x13, 0x17) : Color.FromArgb(255, 0xF4, 0xF4, 0xF7)),
                    BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x28, 0x28, 0x30) : Color.FromArgb(255, 0xE5, 0xE5, 0xEA)),
                    BorderThickness = new Thickness(1),
                    Child = img,
                };
                SetColumn(thumbFrame, 1);
                grid.Children.Add(thumbFrame);
                return grid;
            }

            if (entry.Kind == ClipKind.Files)
            {
                var names = string.Join(" · ", entry.Files.Take(3).Select(ClipRowView.FileName));
                return new TextBlock
                {
                    Text = names,
                    FontSize = 12,
                    Foreground = Theme.SecondaryText(),
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }

            var text = (entry.Text ?? string.Empty).Trim();
            if (form == ContentForm.Color && ContentForms.Color(text) is { } rgba)
            {
                var values = ClipPreviewRules.ColorValues(rgba);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(new Border
                {
                    Width = 36,
                    Height = 28,
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(ClipLensView.ToColor(rgba)),
                    BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)),
                    BorderThickness = new Thickness(1),
                });
                row.Children.Add(new TextBlock
                {
                    Text = values.Length > 1 ? $"{values[0]}  ·  {values[1]}" : values[0],
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 12,
                    Foreground = Theme.PrimaryText(),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                return row;
            }

            if (form is ContentForm.Code or ContentForm.Json)
            {
                var compact = text.Length > 180 ? text[..180] : text;
                compact = compact.Replace("\r\n", "\n");
                var codeText = new TextBlock
                {
                    Text = compact,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 12,
                    LineHeight = 16,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Theme.PrimaryText(),
                };
                ClipCardView.ApplyQueryHighlight(codeText, compact, context.Query);
                return new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 4, 8, 4),
                    Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x13, 0x13, 0x17) : Color.FromArgb(255, 0xF4, 0xF4, 0xF7)),
                    BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0x26, 0x26, 0x2E) : Color.FromArgb(255, 0xE7, 0xE7, 0xEC)),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = codeText,
                };
            }

            var snippet = text.Length > 220 ? text[..220] : text;
            var bodyText = new TextBlock
            {
                Text = snippet,
                FontSize = 12,
                LineHeight = 18,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Theme.SecondaryText(),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ClipCardView.ApplyQueryHighlight(bodyText, snippet, context.Query);
            return bodyText;
        }
    }
}
