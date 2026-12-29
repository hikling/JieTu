// 设置窗极速换页引擎（常驻挂载多页容器 + 空闲预热）：
// - 7 大核心根页各自拥有独立的 MountedPageView（PinnedHost + ScrollViewer），永久挂载在 _pagesHost 的可视树中。
// - 切换根页仅切换 Visibility.Visible / Collapsed（< 0.3ms），零 ControlTemplate 卸载重建、零 LeaveImpl/EnterImpl、零 UpdateLayout 卡顿，滚动位置原生保留。
// - 启动或首次打开设置后按低优先级逐页后台预热并预排版（Measure），首次点击任意标签页同样瞬开。
using System.Diagnostics;
using KittyTools.Core;
using KittyTools.Infrastructure;
using KittyTools.Ui;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KittyTools;

internal sealed partial class SettingsWindow
{
    private sealed class PageForm(StackPanel? content = null)
    {
        public StackPanel Content { get; } = content ?? new StackPanel
        {
            Spacing = 8,
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };

        public Dictionary<string, FrameworkElement> Anchors { get; } = new(StringComparer.Ordinal);

        public List<Action> BrowserRefreshers { get; } = new();

        public Dictionary<string, Border> HotKeyCards { get; } = new();

        public Dictionary<string, Button> HotKeyBoxes { get; } = new();

        public Dictionary<string, Button> HotKeyClears { get; } = new();

        public Dictionary<string, FrameworkElement> HotKeySections { get; } = new();

        public Feature? GateFeature { get; set; }

        public int GateFrom { get; set; }

        public HashSet<UIElement> Ungated { get; } = new();

        public ToggleSwitch? HeaderSwitch { get; set; }

        public Dictionary<string, Border> ListPicked { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, Button> ListRemove { get; } = new(StringComparer.Ordinal);

        public Func<bool>? ListReplaced { get; set; }

        public List<Action> Returns { get; } = new();

        public Action? Status { get; set; }
    }

    private sealed class MountedPageView
    {
        public Grid Root { get; }
        public Border PinnedHost { get; }
        public StackPanel Pinned { get; }
        public ScrollViewer Scroll { get; }
        public PageForm Form { get; set; }

        public MountedPageView()
        {
            Form = new PageForm();
            Pinned = new StackPanel
            {
                Padding = new Thickness(24, 12, 24, 12),
                MaxWidth = 768,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            PinnedHost = new Border
            {
                BorderBrush = Theme.Brush("Kitty.Hairline", Theme.Argb(20, 0, 0, 0)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = Pinned,
                Visibility = Visibility.Collapsed,
            };
            Scroll = new ScrollViewer
            {
                Content = Form.Content,
                Padding = new Thickness(24, 14, 16, 28),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            Root = new Grid { Visibility = Visibility.Collapsed };
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Root.Children.Add(PinnedHost);
            Grid.SetRow(Scroll, 1);
            Root.Children.Add(Scroll);
        }

        public void SyncPinnedVisibility()
            => PinnedHost.Visibility = Pinned.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Grid _pagesHost = null!;
    private readonly Dictionary<string, MountedPageView> _mountedRoots = new(StringComparer.Ordinal);
    private readonly HashSet<string> _builtRoots = new(StringComparer.Ordinal);
    private MountedPageView _subpageView = null!;
    private MountedPageView _activeView = null!;
    private DispatcherQueueTimer? _prewarmTimer;

    private ScrollViewer _scroll => _activeView.Scroll;

    private StackPanel _pinned => _activeView.Pinned;

    private PageForm _page = null!;

    private string? _builtPage;

    private int _builtDepth;

    private readonly List<double> _leftAt = new();

    private void InitPagesHost()
    {
        _pagesHost = new Grid();
        _subpageView = new MountedPageView();
        _pagesHost.Children.Add(_subpageView.Root);
        _activeView = GetOrCreateRootView("general");
        _activeView.Root.Visibility = Visibility.Visible;
        _page = _activeView.Form;
        _content = _page.Content;
    }

    private MountedPageView GetOrCreateRootView(string page)
    {
        if (!_mountedRoots.TryGetValue(page, out var view))
        {
            view = new MountedPageView();
            _mountedRoots[page] = view;
            _pagesHost.Children.Add(view.Root);
        }

        return view;
    }

    private void SwitchActiveView(MountedPageView target)
    {
        if (!ReferenceEquals(_activeView, target))
        {
            _activeView.Root.Visibility = Visibility.Collapsed;
            _activeView = target;
        }

        _activeView.Root.Visibility = Visibility.Visible;
        _page = _activeView.Form;
        _content = _page.Content;
    }

    private void RepaintMountedHairlines(Brush hairline)
    {
        _subpageView.PinnedHost.BorderBrush = hairline;
        foreach (var view in _mountedRoots.Values)
        {
            view.PinnedHost.BorderBrush = hairline;
        }
    }

    /// <summary>在后台空闲时逐页预建并预测量全部 7 个根设置页，确保首次点击任意页也 <1ms 瞬切。</summary>
    internal void StartIdlePrewarm()
    {
        if (IsClosed || BuildsAtOnce)
        {
            return;
        }

        if (_prewarmTimer is null)
        {
            _prewarmTimer = DispatcherQueue.CreateTimer();
            _prewarmTimer.Interval = TimeSpan.FromMilliseconds(28);
            _prewarmTimer.IsRepeating = true;
            _prewarmTimer.Tick += (_, _) => PrewarmNextRootPage();
        }

        if (!_prewarmTimer.IsRunning)
        {
            _prewarmTimer.Start();
        }
    }

    private void PrewarmNextRootPage()
    {
        if (IsClosed || _recordingAction is not null || _subpage is not null || _serviceDetail is not null)
        {
            _prewarmTimer?.Stop();
            return;
        }

        var nextTag = Pages.Select(p => p.Tag).FirstOrDefault(tag => !_builtRoots.Contains(tag));
        if (nextTag is null)
        {
            _prewarmTimer?.Stop();
            return;
        }

        var watch = Stopwatch.StartNew();
        var savedView = _activeView;
        var savedPage = _page;
        var savedContent = _content;
        var savedCurrentTag = _currentPage;
        try
        {
            _currentPage = nextTag;
            var view = GetOrCreateRootView(nextTag);
            view.Form = new PageForm(view.Form.Content);
            _activeView = view;
            _page = view.Form;
            _content = view.Form.Content;
            _content.Children.Clear();
            view.Pinned.Children.Clear();

            BuildBody(nextTag);
            AddResetRow();
            ApplyGate();
            SettingsUi.GroupCards(_content, _content.Spacing);
            view.SyncPinnedVisibility();
            // 预触发一次 Measure，让 WinUI 提前实例化子控件模板，真正切页时零延迟
            view.Root.Measure(new Windows.Foundation.Size(768, 620));
            _builtRoots.Add(nextTag);
            Log.Info($"settings.prewarm {nextTag} ms={watch.ElapsedMilliseconds}");
        }
        catch (Exception ex)
        {
            Log.Warn($"settings.prewarm-failed {nextTag} {ex.GetType().Name}");
            _prewarmTimer?.Stop();
        }
        finally
        {
            _currentPage = savedCurrentTag;
            _activeView = savedView;
            _page = savedPage;
            _content = savedContent;
        }
    }

    private int RouteDepth()
        => (_subpage is { } sub && sub != SettingsIndex.Advanced ? SettingsIndex.Parent(_currentPage, sub) is null ? 1 : 2 : 0)
           + (_serviceDetail is not null ? 1 : 0);

    // ---- 侧栏点了一页

    private void SelectPage(string tag)
    {
        if (_recordingAction is not null && tag != _currentPage)
        {
            return;
        }

        if (!_pick.Pick(tag))
        {
            UpdateNavSelection();
            return;
        }

        if (_builtRoots.Contains(tag) || (tag == _builtPage && !_stale && _subpage is null && _serviceDetail is null))
        {
            CommitPick();
            return;
        }

        UpdateNavSelection();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, CommitPick);
    }

    private void CommitPick()
    {
        if (_pick.Commit() is not { } tag || IsClosed)
        {
            return;
        }

        if (tag == _builtPage && !_stale && _subpage is null && _serviceDetail is null)
        {
            UpdateNavSelection();
            return;
        }

        _serviceDetail = null;
        _subpage = null;
        BuildPage(tag);
    }

    // ---- 建一页 / 切一页

    internal static bool BuildsAtOnce { get; set; }

    private void BuildPage(string page, bool whole = false)
    {
        var watch = Stopwatch.StartNew();
        StopPreviews();
        if (page != "translate")
        {
            _serviceDetail = null;
        }

        if (_subpageOwner != page)
        {
            _subpage = null;
        }

        if (_recordingAction is { } recording && page != _builtPage)
        {
            StopRecording(recording, null);
        }

        var pageChanged = page != _builtPage;
        var arriving = pageChanged || RouteDepth() != _builtDepth;
        if (pageChanged)
        {
            _retiredShown.Clear();
        }

        _currentPage = page;
        _stale = false;
        var openSheet = _advanced;
        _advanced = null;
        StopPageTimers();
        _backAction = null;
        _titleOverride = null;

        // 极速路径：切换到已挂载的根页（只切 Visibility，不拆卸可视树、不强制 UpdateLayout）
        if (arriving && _subpage is null && _serviceDetail is null && _builtRoots.Contains(page) && !BuildsAtOnce)
        {
            var view = GetOrCreateRootView(page);
            SwitchActiveView(view);
            _leftAt.Clear();
            foreach (var refresh in view.Form.Returns)
            {
                refresh();
            }

            if (page == "about")
            {
                RefreshUpdateCard();
            }

            if (openSheet is not null)
            {
                DismissSheet(openSheet.Card, animate: false);
            }

            UpdateBack();
            _builtPage = _currentPage;
            _builtDepth = 0;
            RememberPage(pageChanged: true);
            _whatsNewShown = WhatsNew.Shown(_currentPage, WhatsNewHost.Current(), _whatsNewShown);
            RebuildSidebar();
            Log.Info($"settings.switch {page} ms={watch.Elapsed.TotalMilliseconds:F2}");
            return;
        }

        var was = _scroll.VerticalOffset;
        var sheet = _subpage == SettingsIndex.Advanced;
        if (sheet)
        {
            _subpage = null;
        }

        var isRootTarget = _subpage is null && _serviceDetail is null;
        var targetView = isRootTarget ? GetOrCreateRootView(page) : _subpageView;
        SwitchActiveView(targetView);

        targetView.Form = new PageForm(targetView.Form.Content);
        _page = targetView.Form;
        _content = _page.Content;
        _content.Children.Clear();
        _pinned.Children.Clear();

        BuildBody(page);
        AddResetRow();
        ApplyGate();
        SettingsUi.GroupCards(_content, _content.Spacing);
        targetView.SyncPinnedVisibility();

        if (isRootTarget && !sheet && !BuildsAtOnce)
        {
            _builtRoots.Add(page);
        }
        else if (!isRootTarget)
        {
            // 进入子页时标记父根页在返回时刷新摘要行（「已启用 1 个服务」「30 天 · 1 GB」等）
            _builtRoots.Remove(page);
        }

        if (!isRootTarget || !pageChanged)
        {
            if (ScrollTarget(pageChanged, was, RouteDepth()) is { } y)
            {
                if (y > 0)
                {
                    _scroll.UpdateLayout();
                }

                _scroll.ChangeView(null, y, null, disableAnimation: true);
            }
        }
        else
        {
            _leftAt.Clear();
            _scroll.ChangeView(null, 0, null, disableAnimation: true);
        }

        if (sheet)
        {
            _subpage = SettingsIndex.Advanced;
            ShowAdvancedSheet(_currentPage, () => BuildBody(_currentPage), openSheet?.Page == _currentPage ? openSheet : null);
        }

        if (openSheet is not null)
        {
            DismissSheet(openSheet.Card, animate: _advanced is null && openSheet.Page == _currentPage);
        }

        UpdateBack();
        _builtPage = _currentPage;
        _builtDepth = RouteDepth();
        RememberPage(pageChanged);
        _whatsNewShown = WhatsNew.Shown(_currentPage, WhatsNewHost.Current(), _whatsNewShown);
        RebuildSidebar();

        var sub = _subpage is null ? string.Empty : "." + _subpage;
        Log.Info($"settings.build {_currentPage}{sub} ms={watch.ElapsedMilliseconds}");
        StartIdlePrewarm();
    }

    private string? _spokenPreview;

    private void StopPreviews()
    {
        ReminderSound.StopPreview();
        if (_spokenPreview is { } text && Speech.Speaking == text)
        {
            Speech.Stop();
        }

        _spokenPreview = null;
    }

    private double? ScrollTarget(bool arriving, double was, int depth)
    {
        if (arriving)
        {
            _leftAt.Clear();
            return 0;
        }

        if (depth == _builtDepth)
        {
            return null;
        }

        var back = depth < _leftAt.Count ? _leftAt[depth] : 0;
        var kept = Math.Min(depth, _builtDepth);
        if (_leftAt.Count > kept)
        {
            _leftAt.RemoveRange(kept, _leftAt.Count - kept);
        }

        if (depth < _builtDepth)
        {
            return back;
        }

        _leftAt.Add(was);
        while (_leftAt.Count < depth)
        {
            _leftAt.Add(0);
        }

        return 0;
    }

    private static void Later(Action build) => build();

    private void DropParked()
    {
        _prewarmTimer?.Stop();
        _builtRoots.Clear();
    }

    // ---- 记住停在哪一页

    private void RememberPage(bool pageChanged)
    {
        if (_sidebarQuery.Length > 0 && !ListedPages(_sidebarQuery)
                .Any(page => SettingsSidebar.SidebarPage(page) == SettingsSidebar.SidebarPage(_currentPage)))
        {
            _sidebarQuery = string.Empty;
            _search.Text = string.Empty;
        }

        if (pageChanged && SettingsSidebar.GroupTitle(_currentPage) is { } group &&
            SettingsService.Current.SettingsCollapsedGroups?.Remove(group) == true)
        {
            SaveOwn();
        }
    }

    internal void RememberLastPage()
    {
        if (!_pick.ShouldRemember(SettingsService.Current.SettingsLastPage))
        {
            return;
        }

        SettingsService.Current.SettingsLastPage = _currentPage;
        SaveOwn();
    }

    private void SaveOwn()
    {
        _savingOwn = true;
        try
        {
            SettingsService.Save();
        }
        finally
        {
            _savingOwn = false;
        }
    }

    private bool _savingOwn;

    // ---- 删掉了的选项

    private readonly HashSet<string> _retiredShown = new(StringComparer.Ordinal);

    private FrameworkElement? RetiredRow(string id, Func<FrameworkElement> build)
    {
        if (!_retiredShown.Contains(id))
        {
            if (SettingsIndex.Find(id) is not { } item || !SettingsIndex.IsListed(item, IsChanged))
            {
                return null;
            }

            _retiredShown.Add(id);
        }

        return Anchor(id, build());
    }

    private void RecheckRetired()
    {
        if (_retiredShown.Any(id => SettingsIndex.Find(id) is { } item && !SettingsIndex.IsListed(item, IsChanged)))
        {
            _stale = true;
        }

        _retiredShown.Clear();
    }

    internal static bool IsChanged(string key) => false;
}
