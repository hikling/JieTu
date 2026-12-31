// 剪贴板底部画廊卡片带（虚拟化 + 卡片实例复用池）：
// - 横向 ScrollViewer + Canvas，仅实例化可见区前后各 2 张卡。
// - 离开可见区或刷新搜索列表时将 ClipCardView 回收到 _pool 中原地 Bind(...) 复用，彻底根除滑动和打字时销毁/重建 XAML 子树的卡顿。
using KittyTools.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace KittyTools;

internal sealed partial class ClipShelfView : Grid
{
    private const int MaxPoolSize = 24;

    private readonly ScrollViewer _scroll;
    private readonly Canvas _canvas;
    private readonly Border _divider;
    private readonly Dictionary<int, ClipCardView> _realized = new();
    private readonly Stack<ClipCardView> _pool = new();
    private IReadOnlyList<ClipEntry> _items = Array.Empty<ClipEntry>();
    private ClipRowContext _context = new(string.Empty, false, false, false, 1);
    private IReadOnlySet<long>? _checked;
    private int _topped;
    private int _selected = -1;
    private int _lastTapped = -1;

    public ClipShelfView()
    {
        Height = ClipShelfLayout.CardHeight + 2 * ClipShelfLayout.StripPadding;
        VerticalAlignment = VerticalAlignment.Bottom;
        _canvas = new Canvas
        {
            Height = Height,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        _divider = new Border
        {
            Width = 1,
            Height = ClipShelfLayout.CardHeight - 40,
            Background = Theme.Brush("Kitty.Hairline", Windows.UI.Color.FromArgb(20, 0, 0, 0)),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _canvas.Children.Add(_divider);
        _scroll = new ScrollViewer
        {
            Content = _canvas,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            IsTabStop = false,
        };
        Children.Add(_scroll);
        _scroll.ViewChanged += (_, _) => Realize();
        SizeChanged += (_, _) => Realize(force: true);
        AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnWheel), handledEventsToo: true);
    }

    public event Action<int, VirtualKeyModifiers>? ItemTapped;

    public event Action<int>? ItemDoubleTapped;

    public event Action<int, FrameworkElement, Point>? ItemRightTapped;

    public event Action<int, DragStartingEventArgs>? ItemDragStarting;

    public event Action<Windows.ApplicationModel.DataTransfer.DataPackageOperation>? ItemDropCompleted;

    public void SetItems(IReadOnlyList<ClipEntry> items, int topped, ClipRowContext context, IReadOnlySet<long>? checkedIds, int selected)
    {
        _items = items;
        _topped = topped;
        _context = context;
        _checked = checkedIds;
        _selected = selected;

        var showsDivider = topped > 0 && topped < items.Count;
        _divider.Visibility = showsDivider ? Visibility.Visible : Visibility.Collapsed;
        if (showsDivider)
        {
            Canvas.SetLeft(_divider, ClipShelfLayout.X(topped, topped) - ClipShelfLayout.Gap / 2 - ClipShelfLayout.Divider / 2);
            Canvas.SetTop(_divider, ClipShelfLayout.StripPadding + 20);
        }

        Realize(rebindAll: true);
    }

    public void SetSelection(int selected, MotionCurve curve)
    {
        if (_selected != selected && _realized.TryGetValue(_selected, out var old))
        {
            old.SetSelected(false, curve);
        }

        _selected = selected;
        if (_realized.TryGetValue(selected, out var current))
        {
            current.SetSelected(true, curve);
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

    public void Reveal(int index, MotionCurve curve = MotionCurve.Instant)
    {
        if (index < 0 || index >= _items.Count ||
            ClipShelfLayout.RevealTarget(index, _topped, _scroll.HorizontalOffset, ViewportWidth) is not { } target)
        {
            return;
        }

        _scroll.UpdateLayout();
        _scroll.ChangeView(target, null, null, disableAnimation: curve == MotionCurve.Instant || Motion.Reduced);
        Realize(offset: target);
    }

    public void ScrollToStart()
    {
        _scroll.ChangeView(0, null, null, disableAnimation: true);
        Realize(offset: 0);
    }

    public FrameworkElement? CardElement(int index) => _realized.TryGetValue(index, out var card) ? card : null;

    private double ViewportWidth => _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : ActualWidth > 0 ? ActualWidth : 1454;

    private void RecycleCard(ClipCardView card)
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

    private (int Start, int End) _visibleRange = (-1, -1);

    /// <summary>面板收起并空闲后才放掉复用池中的卡片和缩略图，不动仍然可见的卡片。</summary>
    public void ReleaseIdlePool()
    {
        while (_pool.TryPop(out var card))
        {
            _canvas.Children.Remove(card);
        }
    }

    private void Realize(bool force = false, double? offset = null, bool rebindAll = false)
    {
        var left = offset ?? _scroll.HorizontalOffset;
        var viewport = ViewportWidth;
        var width = Math.Max(ClipShelfLayout.ContentWidth(_items.Count, _topped), viewport);
        if (_canvas.Width != width)
        {
            _canvas.Width = width;
        }

        var (start, end) = ClipShelfLayout.Range(ClipShelfLayout.BandOf(left), viewport, _items.Count);
        if (!force && !rebindAll && _visibleRange == (start, end))
        {
            return;
        }

        _visibleRange = (start, end);
        foreach (var index in _realized.Keys)
        {
            if ((index < start || index >= end) && _realized.Remove(index, out var old))
            {
                RecycleCard(old);
            }
        }

        for (var index = start; index < end; index++)
        {
            var entry = _items[index];
            var isChecked = _checked is null ? (bool?)null : _checked.Contains(entry.Id);
            var isSelected = index == _selected;
            if (_realized.TryGetValue(index, out var existing))
            {
                if (rebindAll)
                {
                    existing.Bind(entry, index, _context, isChecked, isSelected);
                    Canvas.SetLeft(existing, ClipShelfLayout.X(index, _topped));
                }
                else if (force)
                {
                    existing.SetSelected(isSelected);
                }

                continue;
            }

            ClipCardView card;
            if (_pool.Count > 0)
            {
                card = _pool.Pop();
                card.Visibility = Visibility.Visible;
            }
            else
            {
                card = CreatePooledCard();
                _canvas.Children.Add(card);
            }

            card.Bind(entry, index, _context, isChecked, isSelected);
            _realized[index] = card;
            Canvas.SetLeft(card, ClipShelfLayout.X(index, _topped));
            Canvas.SetTop(card, ClipShelfLayout.StripPadding);
        }
    }

    private ClipCardView CreatePooledCard()
    {
        var card = new ClipCardView { CanDrag = true };
        card.PointerEntered += (_, _) => card.SetHovered(true);
        card.PointerExited += (_, _) => card.SetHovered(false);
        card.PointerCanceled += (_, _) => card.SetHovered(false);
        card.Tapped += (_, args) =>
        {
            args.Handled = true;
            _lastTapped = card.Index;
            ItemTapped?.Invoke(card.Index, Modifiers());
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

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (e.Handled || point.Properties.IsHorizontalMouseWheel)
        {
            return;
        }

        var target = Math.Clamp(_scroll.HorizontalOffset - point.Properties.MouseWheelDelta * 0.8, 0, _scroll.ScrollableWidth);
        _scroll.ChangeView(target, null, null, disableAnimation: true);
        e.Handled = true;
    }

    internal static VirtualKeyModifiers Modifiers()
    {
        var modifiers = VirtualKeyModifiers.None;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down))
        {
            modifiers |= VirtualKeyModifiers.Control;
        }

        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down))
        {
            modifiers |= VirtualKeyModifiers.Shift;
        }

        return modifiers;
    }
}
