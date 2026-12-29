// 剪贴板面板多样式布局调度（list 经典列表 / cards 底部卡片 / grid 双栏网格 / split 分栏速览）：
// - 四种样式共享同一套状态、搜索、筛选、菜单、对话框与快捷键引擎（ClipboardPanel.xaml.cs）。
// - cards：贴齐屏幕底部横跨的横向画廊卡片（ClipShelfView + ClipCardView 复用池）。
// - grid：悬浮窗口内的 2 列 Bento 网格矩阵（ClipGridView 复用池 + ↑↓←→ 二维四向导航）。
// - split：左 42% 固定行高零跳动列表（复用 _list 禁透镜与图片行展开）+ 右 58% 常驻高清大预览台（ClipSplitPreview）。
using KittyTools.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace KittyTools;

public sealed partial class ClipboardPanel
{
    private string _panelStyle = "list";
    private ClipShelfView? _shelf;
    private ClipGridView? _grid;
    private Grid? _splitHost;
    private Border? _splitDivider;
    private ClipSplitPreview? _splitPreview;

    /// <summary>当前生效的面板样式（list / cards / grid / split）。</summary>
    internal string ActiveStyle => _panelStyle;

    /// <summary>是否为底部横跨卡片样式（浮层窗口按此决定底部横跨或悬浮可拖拽）。</summary>
    internal bool IsCards => _panelStyle == "cards";

    internal bool IsGrid => _panelStyle == "grid";

    internal bool IsSplit => _panelStyle == "split";

    private bool _cards => _panelStyle == "cards";

    /// <summary>顶栏正中那一组：搜索框 + 标签（cards 专用）。</summary>
    private StackPanel? _shelfMiddle;

    /// <summary>开对话框时压暗下面那排卡（点一下 = 取消）。</summary>
    private Border? _shelfScrim;

    private double CardsHeightDip => ClipShelfLayout.Height + (_dialogs.IsOpen ? _dialogs.CardHeight : 0);

    internal static string NormalizeStyle(string? raw)
        => raw is "cards" or "grid" or "split" ? raw : "list";

    private void ApplyStyle(string? rawStyle)
    {
        var target = NormalizeStyle(rawStyle);
        if (target == _panelStyle)
        {
            if (_splitDivider is not null)
            {
                _splitDivider.Background = Theme.Brush("Kitty.Hairline", Windows.UI.Color.FromArgb(24, 0, 0, 0));
            }

            return;
        }

        _palette.Close();
        _dialogs.Close();
        _quickLook?.Hide();

        LeaveCurrentStyle(_panelStyle);
        _panelStyle = target;
        EnterStyle(target);
        _footerActions = string.Empty;
    }

    private void LeaveCurrentStyle(string previous)
    {
        switch (previous)
        {
            case "cards":
                LeaveCards();
                break;
            case "grid":
                if (_grid is not null)
                {
                    ListHost.Children.Remove(_grid);
                }

                break;
            case "split":
                if (_splitHost is not null)
                {
                    _splitHost.Children.Remove(_list);
                    ListHost.Children.Remove(_splitHost);
                }

                break;
            default:
                ListHost.Children.Remove(_list);
                break;
        }
    }

    private void EnterStyle(string target)
    {
        switch (target)
        {
            case "cards":
                EnterCards();
                break;
            case "grid":
                EnsureGrid();
                ListHost.Children.Insert(0, _grid!);
                break;
            case "split":
                EnsureSplit();
                _splitDivider!.Background = Theme.Brush("Kitty.Hairline", Windows.UI.Color.FromArgb(24, 0, 0, 0));
                if (!_splitHost!.Children.Contains(_list))
                {
                    Grid.SetColumn(_list, 0);
                    _splitHost.Children.Insert(0, _list);
                }

                ListHost.Children.Insert(0, _splitHost);
                break;
            default:
                Grid.SetColumn(_list, 0);
                ListHost.Children.Insert(0, _list);
                break;
        }
    }

    private void EnsureGrid()
    {
        if (_grid is not null)
        {
            return;
        }

        _grid = new ClipGridView();
        _grid.ItemTapped += OnItemTapped;
        _grid.ItemDoubleTapped += OnItemDoubleTapped;
        _grid.ItemRightTapped += OnItemRightTapped;
        _grid.ItemDragStarting += OnItemDragStarting;
        _grid.ItemDropCompleted += result =>
        {
            if (result != Windows.ApplicationModel.DataTransfer.DataPackageOperation.None)
            {
                CloseUnlessPinned();
            }
        };
    }

    private void EnsureSplit()
    {
        if (_splitHost is not null)
        {
            return;
        }

        _splitHost = new Grid();
        _splitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(43, GridUnitType.Star) });
        _splitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        _splitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(57, GridUnitType.Star) });

        _splitDivider = new Border
        {
            Width = 1,
            Background = Theme.Brush("Kitty.Hairline", Windows.UI.Color.FromArgb(24, 0, 0, 0)),
            IsHitTestVisible = false,
        };
        Grid.SetColumn(_splitDivider, 1);
        _splitHost.Children.Add(_splitDivider);

        _splitPreview = new ClipSplitPreview();
        Grid.SetColumn(_splitPreview, 2);
        _splitHost.Children.Add(_splitPreview);
    }

    private void UpdateSplitPreview()
    {
        if (!IsSplit || _splitPreview is null)
        {
            return;
        }

        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        _splitPreview.Show(
            SelectedEntry,
            _selected,
            Query,
            scale,
            _prettyJson,
            DisplayText,
            () =>
            {
                _prettyJson = !_prettyJson;
                UpdateSplitPreview();
            });
    }

    private void EnterCards()
    {
        if (_shelf is null)
        {
            _shelf = new ClipShelfView();
            _shelf.ItemTapped += OnItemTapped;
            _shelf.ItemDoubleTapped += OnItemDoubleTapped;
            _shelf.ItemRightTapped += OnItemRightTapped;
            _shelf.ItemDragStarting += OnItemDragStarting;
            _shelf.ItemDropCompleted += result =>
            {
                if (result != Windows.ApplicationModel.DataTransfer.DataPackageOperation.None)
                {
                    CloseUnlessPinned();
                }
            };
            _shelfScrim = new Border
            {
                Background = ClipDialogHost.Dim(),
                Visibility = Visibility.Collapsed,
                Child = _dialogs.Scrim(),
            };
            _shelfMiddle = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = ClipShelfLayout.MiddleGap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = new TranslateTransform(),
            };
            Root.SizeChanged += (_, _) => LayoutShelfBar();
            Footer.Left.SizeChanged += (_, _) => LayoutShelfBar();
            Footer.Right.SizeChanged += (_, _) => LayoutShelfBar();
        }

        Root.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        Root.RowDefinitions[1].Height = new GridLength(ClipShelfLayout.BarHeight);
        Root.RowDefinitions[2].Height = new GridLength(ClipShelfLayout.CardHeight + 2 * ClipShelfLayout.StripPadding);
        Root.Children.Remove(SearchLineControl);
        SearchLineControl.SetCapsule(true);
        SearchLineControl.SetTrailing(null);
        _shelfMiddle!.Children.Clear();
        _shelfMiddle.Children.Add(SearchLineControl);
        _shelfMiddle.Children.Add(TabSegment);
        Root.Children.Add(_shelfMiddle);
        Grid.SetRow(_shelfMiddle, 1);
        Grid.SetRow(Footer, 1);
        Footer.SetTopBar(true);
        Footer.Left.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetRow(ListHost, 2);
        ListHost.Children.Insert(0, _shelf);
        ListHost.Children.Insert(1, _shelfScrim!);
        ListHost.Children.Remove(_dialogs);
        Root.Children.Add(_dialogs);
        Grid.SetRow(_dialogs, 0);
        Grid.SetRowSpan(_dialogs, 3);
        _dialogs.SetCards(true);
    }

    private void LeaveCards()
    {
        Root.RowDefinitions[0].Height = GridLength.Auto;
        Root.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
        Root.RowDefinitions[2].Height = new GridLength(36);
        _shelfMiddle!.Children.Clear();
        Root.Children.Remove(_shelfMiddle);
        SearchLineControl.SetCapsule(false);
        SearchLineControl.Width = double.NaN;
        Root.Children.Insert(0, SearchLineControl);
        Grid.SetRow(SearchLineControl, 0);
        Grid.SetRow(Footer, 2);
        Footer.SetTopBar(false);
        Footer.Left.MaxWidth = double.PositiveInfinity;
        Footer.Left.HorizontalAlignment = HorizontalAlignment.Stretch;
        _shelfLayoutKey = string.Empty;
        Grid.SetRow(ListHost, 1);
        ListHost.Children.Remove(_shelf!);
        ListHost.Children.Remove(_shelfScrim!);
        Root.Children.Remove(_dialogs);
        ListHost.Children.Add(_dialogs);
        _dialogs.SetCards(false);
    }

    /// <summary>双栏网格（grid）的四向二维键盘导航：←→ 左右逐张、↑↓ 上下跨行（±2）、Home/End 首尾、Alt+←→ 搜索词跳词。</summary>
    private bool HandleGridKey(KeyRoutedEventArgs e, bool control, bool shift)
    {
        if (!IsDown(VirtualKey.Menu) && TabsShown && HandleTabKey(e, control && !shift, shift))
        {
            return true;
        }

        switch (e.Key)
        {
            case VirtualKey.Left or VirtualKey.Right when IsDown(VirtualKey.Menu):
                MoveSearchCaretByWord(e.Key == VirtualKey.Right, shift);
                e.Handled = true;
                return true;

            case VirtualKey.Left when !control:
                e.Handled = true;
                MoveSelection(-1, shift, e.KeyStatus.WasKeyDown, wraps: false);
                return true;

            case VirtualKey.Right when !control:
                e.Handled = true;
                MoveSelection(1, shift, e.KeyStatus.WasKeyDown, wraps: false);
                return true;

            case VirtualKey.Up when !control:
            {
                e.Handled = true;
                if (_selected >= 2)
                {
                    MoveSelection(-2, shift, e.KeyStatus.WasKeyDown, wraps: false);
                }

                return true;
            }

            case VirtualKey.Down when !control:
            {
                e.Handled = true;
                if (_visible.Count > 0 && _selected >= 0)
                {
                    var nextRow = _selected / 2 + 1;
                    var maxRow = (_visible.Count - 1) / 2;
                    if (nextRow <= maxRow)
                    {
                        var target = Math.Min(_visible.Count - 1, _selected + 2);
                        MoveSelection(target - _selected, shift, e.KeyStatus.WasKeyDown, wraps: false);
                    }
                }

                return true;
            }

            case VirtualKey.Home or VirtualKey.End when _visible.Count > 0 && SearchBox.Text.Length == 0:
            {
                e.Handled = true;
                var index = e.Key == VirtualKey.End ? _visible.Count - 1 : 0;
                _browsing = true;
                _checked.Clear();
                SetViewChecked(null);
                Select(index, MotionCurve.Instant);
                return true;
            }

            default:
                return false;
        }
    }

    private void MoveSearchCaretByWord(bool forward, bool shift)
    {
        var text = SearchBox.Text;
        var caret = SearchBox.SelectionStart + (forward ? SearchBox.SelectionLength : 0);
        var target = SearchWordBoundary(text, caret, forward);
        if (shift)
        {
            var anchor = forward ? SearchBox.SelectionStart : SearchBox.SelectionStart + SearchBox.SelectionLength;
            SearchBox.Select(Math.Min(anchor, target), Math.Abs(target - anchor));
        }
        else
        {
            SearchBox.Select(target, 0);
        }
    }

    private bool HandleCardKey(KeyRoutedEventArgs e, bool control, bool shift)
    {
        if (!IsDown(VirtualKey.Menu) && HandleTabKey(e, control, shift))
        {
            return true;
        }

        switch (e.Key)
        {
            case VirtualKey.Left or VirtualKey.Right when IsDown(VirtualKey.Menu):
                e.Handled = true;
                MoveSearchCaretByWord(e.Key == VirtualKey.Right, shift);
                return true;

            case VirtualKey.Left:
                e.Handled = true;
                MoveSelection(-1, shift, e.KeyStatus.WasKeyDown, wraps: false);
                return true;
            case VirtualKey.Right:
                e.Handled = true;
                MoveSelection(1, shift, e.KeyStatus.WasKeyDown, wraps: false);
                return true;
            case VirtualKey.Up or VirtualKey.Down:
                e.Handled = true;
                return true;
            case VirtualKey.Home or VirtualKey.End when _visible.Count > 0:
            {
                e.Handled = true;
                var index = e.Key == VirtualKey.End ? _visible.Count - 1 : 0;
                _browsing = true;
                _checked.Clear();
                SetViewChecked(null);
                Select(index, MotionCurve.Instant);
                var entry = _visible[index];
                ScreenReader.AnnounceSettled(this, () => ClipRowView.TitleText(entry),
                    () => entry.Kind switch { ClipKind.Image => null, ClipKind.Files => T("文件"), _ => T("文本") });
                return true;
            }

            default:
                return false;
        }
    }

    internal static int SearchWordBoundary(string text, int caret, bool forward)
    {
        var at = Math.Clamp(caret, 0, text.Length);
        if (forward)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            while (at < text.Length && !char.IsWhiteSpace(text[at]))
            {
                at++;
            }
        }
        else
        {
            while (at > 0 && char.IsWhiteSpace(text[at - 1]))
            {
                at--;
            }

            while (at > 0 && !char.IsWhiteSpace(text[at - 1]))
            {
                at--;
            }
        }

        return at;
    }

    private void SetViewChecked(IReadOnlySet<long>? checkedIds)
    {
        if (_cards)
        {
            _shelf?.SetChecked(checkedIds);
        }
        else if (IsGrid)
        {
            _grid?.SetChecked(checkedIds);
        }
        else
        {
            _list.SetChecked(checkedIds);
        }

        CloseGroupsIfUnchecked();
    }

    private void SetShelfScrim(bool shows)
    {
        if (_shelfScrim is { } scrim)
        {
            scrim.Visibility = shows && _cards ? Visibility.Visible : Visibility.Collapsed;
            Motion.FadeIn(scrim, MotionCurves.FadeInSeconds);
        }
    }

    private void LayoutShelfBar()
    {
        if (!_cards || _shelfMiddle is null || _tabSegment is null)
        {
            return;
        }

        var panel = Root.ActualWidth > 0 ? Root.ActualWidth : 1454;
        var infinite = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        Footer.Right.Measure(infinite);
        var right = Footer.Right.DesiredSize.Width;
        Footer.Left.MaxWidth = Math.Max(0, panel - 2 * ClipShelfLayout.BarPadding - right - 2 * ClipShelfLayout.Gutter - ClipShelfLayout.MiddleMin);
        Footer.Left.Measure(infinite);
        var left = Math.Min(Footer.Left.DesiredSize.Width, Footer.Left.MaxWidth);
        var key = $"{panel:F0}|{left:F0}|{right:F0}|{_tabsKey}";
        if (key == _shelfLayoutKey)
        {
            return;
        }

        _shelfLayoutKey = key;
        SearchLineControl.Width = ArrangeTabs(panel - 2 * ClipShelfLayout.BarPadding - left - right - 2 * ClipShelfLayout.Gutter);
        _shelfMiddle.Measure(infinite);
        var middle = _shelfMiddle.DesiredSize.Width;
        if (_shelfMiddle.RenderTransform is TranslateTransform shift)
        {
            shift.X = ClipShelfLayout.MiddleShift(panel, left, right, middle);
        }
    }

    private string _shelfLayoutKey = string.Empty;

    private void AnchorShelfPalette(string kind)
    {
        _palette.VerticalAlignment = VerticalAlignment.Top;
        if (kind == "actions")
        {
            _palette.HorizontalAlignment = HorizontalAlignment.Right;
            _palette.Margin = new Thickness(0, -6, ActionsRightInset(), 0);
            return;
        }

        FrameworkElement? anchor = kind == "groups" ? _groupsVerb : SearchLineControl;
        var x = anchor is null ? 12 : anchor.TransformToVisual(ListHost).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        _palette.HorizontalAlignment = HorizontalAlignment.Left;
        _palette.Margin = new Thickness(Math.Max(12, x - (kind == "groups" ? 8 : 0)), -6, 0, 0);
    }

    private double ActionsRightInset()
    {
        if (_actionsVerb is not { ActualWidth: > 0 } verb || ListHost.ActualWidth <= 0)
        {
            return 86;
        }

        var left = verb.TransformToVisual(ListHost).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        return Math.Max(0, ListHost.ActualWidth - (left + verb.ActualWidth - 4));
    }
}
