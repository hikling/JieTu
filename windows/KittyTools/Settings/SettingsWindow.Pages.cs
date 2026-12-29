// 设置窗换页（PLAN-v53，照 mac 0.12.0 SettingsNavigation、LaterSections、SettingsPageCache）：
// - 点侧栏一行：这一刻只挪选中块，16 ms 后才建右边的页；等着的时候又点了别的，只建最后点的那一页（Core SettingsPick）。别处直接换页以它为准。
// - 换页、推进、返回都瞬时：不淡入、不滑入。
// - 长的页（剪贴板、快捷键、资源管理器右键、「命令和别名」、一条提醒）先建第一屏那几组，往下的一批一批隔 16 ms 补（Later）；
//   同一处重建、返回、要落到某一行、开着读屏、窗口不在前台时一次建全。
// - 剪贴板、快捷键这两页（控件最多）切走后先放着：30 秒内切回来原样挂上、停在原来滚到的地方；最多放一张，设置存过一次（控件是照当时的值建的，
//   不是绑定）、换了外观、窗口藏起来或最小化就丢掉。
// - 「上次停在哪一页」不在换页时存：关窗、设置窗失去前台、退出时才存（存一次设置，热键、各功能的开关都要跟着查一遍，压在点下去的那一下里）。
using System.Diagnostics;
using KittyTools.Core;
using KittyTools.Infrastructure;
using KittyTools.Ui;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KittyTools;

internal sealed partial class SettingsWindow
{
    /// <summary>建好的一页：表单那一栏和建它时记下的东西。换一页就是新的一份；切走的页先放着时原样留着。</summary>
    private sealed class PageForm(StackPanel? content = null)
    {
        /// <summary>表单那一栏：同一页重建时接着用原来那一栏（滚动位置照旧），换页是新的一栏；限制最大阅读宽 720 DIP 并居中。</summary>
        // 透明底：功能关着时变灰的行不接点击（IsHitTestVisible = false），滚轮落在它们上面时也要能滚动这一页
        public StackPanel Content { get; } = content ?? new StackPanel
        {
            Spacing = 8,
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };

        /// <summary>这一页上登记过的行（SettingsIndex 的 id → 那一行）。</summary>
        public Dictionary<string, FrameworkElement> Anchors { get; } = new(StringComparer.Ordinal);

        public List<Action> BrowserRefreshers { get; } = new();

        /// <summary>快捷键页（和命令表）：动作 → 那一行 / 录制框 / 清除钮 / 它所在那一节的标题。</summary>
        public Dictionary<string, Border> HotKeyCards { get; } = new();

        public Dictionary<string, Button> HotKeyBoxes { get; } = new();

        public Dictionary<string, Button> HotKeyClears { get; } = new();

        public Dictionary<string, FrameworkElement> HotKeySections { get; } = new();

        /// <summary>功能关着时从哪一行起变灰、哪几样除外（ApplyGate）。</summary>
        public Feature? GateFeature { get; set; }

        public int GateFrom { get; set; }

        public HashSet<UIElement> Ungated { get; } = new();

        /// <summary>页头右边的总开关。</summary>
        public ToggleSwitch? HeaderSwitch { get; set; }

        /// <summary>每张列表最后选到的那一行（「−」删它）和它的「−」按钮。</summary>
        public Dictionary<string, Border> ListPicked { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, Button> ListRemove { get; } = new(StringComparer.Ordinal);

        /// <summary>这一页上的程序名单被同步换成另一份了没有（OnSyncChanged 看它；页上没有名单时是 null）。</summary>
        public Func<bool>? ListReplaced { get; set; }

        /// <summary>切走再回来时现读一遍的（剪贴板「图片当前占用」）。</summary>
        public List<Action> Returns { get; } = new();

        /// <summary>设置存过一次之后重读的：页头那一句（子页的「现在的状态」，AddSubpageHeader）、「恢复默认」亮不亮（ResetButton）。</summary>
        public Action? Status { get; set; }
    }

    private PageForm _page = null!;

    /// <summary>右边此刻摆着的是哪一页（建好时记下）：和要建的不一样就是换页。</summary>
    private string? _builtPage;

    /// <summary>摆着的推进了几层（0 = 那一页本身），和推进每一层之前滚到了哪：返回时滚回去（mac 的 NavigationStack 留着底下那一页）。</summary>
    private int _builtDepth;

    private readonly List<double> _leftAt = new();

    /// <summary>推进了几层：子页（怎么写脚本是两层）、详情、翻译服务详情各算一层；「高级…」是表单，不算；插件的页是换页。</summary>
    private int RouteDepth()
        => (_subpage is { } sub && sub != SettingsIndex.Advanced ? SettingsIndex.Parent(_currentPage, sub) is null ? 1 : 2 : 0)
           + (_serviceDetail is not null ? 1 : 0);

    // ---- 侧栏点了一页（已缓存页 0ms 同步切换；首次未缓存页先立即高亮侧栏再建页，零“点不动”卡顿感）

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

        // 已在内存缓存或本页无需重建：0ms 同步瞬切
        if (_pageCache.ContainsKey(tag) || (tag == _builtPage && !_stale && _subpage is null && _serviceDetail is null))
        {
            CommitPick();
            return;
        }

        // 首次构建该页：当帧先把侧栏选中高亮画出去，下一消息立刻构建并写入缓存
        UpdateNavSelection();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, CommitPick);
    }

    /// <summary>换到点的那一页，从子页、详情回到那一页本身。点的就是正看着的那一页（没推进子页）时什么都不用建。</summary>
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

    // ---- 建一页

    /// <summary>自检一次建全、切走的页不留（SettingsProbe、UiSnapshotProbe 建完马上读页面上的东西）。</summary>
    internal static bool BuildsAtOnce { get; set; }

    /// <summary>whole：一次建全（马上要滚到某一行）。</summary>
    private void BuildPage(string page, bool whole = false)
    {
        var watch = Stopwatch.StartNew();
        StopPreviews();
        if (page != "translate")
        {
            _serviceDetail = null;
        }

        // 子页、「高级」只属于它那一页：从别处换到另一页时收起（PLAN-v28 X2）
        if (_subpageOwner != page)
        {
            _subpage = null;
        }

        var arriving = page != _builtPage;
        ParkedPage? parked = null;
        if (arriving)
        {
            parked = LeavePage(page);
            // 删掉了的选项：换页回来就照此刻的值重新看列不列（RetiredRow）
            _retiredShown.Clear();
        }

        _currentPage = page;
        _stale = false;
        // 开着的「高级…」表单先留着：同一页重建（拨开关、恢复默认）时换上新建的那份、不重演入场、滚动和焦点照旧（PLAN-v44 复查 B2）
        var openSheet = _advanced;
        _advanced = null;
        StopPageTimers();
        _backAction = null;
        _titleOverride = null;
        if (parked is not null && _subpage is null && _serviceDetail is null)
        {
            RestorePage(parked);
            Log.Info($"settings.restore {page}");
        }
        else
        {
            var was = _scroll.VerticalOffset;
            _page = arriving ? new PageForm() : new PageForm(_page.Content);
            _content = _page.Content;
            _content.Children.Clear();
            _pinned.Children.Clear();
            _scroll.Content = _content;
            // 「高级…」是盖在页面上的表单（PLAN-v44，mac AdvancedSheet）：先照常建页面本身，建完再把「高级」建进表单
            var sheet = _subpage == SettingsIndex.Advanced;
            if (sheet)
            {
                _subpage = null;
            }

            // 始终一次性建全当前页，杜绝分批弹出造成的跳动与卡顿感
            BuildBody(page);
            AddResetRow();
            ApplyGate();
            SettingsUi.GroupCards(_content, _content.Spacing);
            // 建的时候详情页那一条可能已经没了（退回了列表），所以建完再看推进了几层
            if (ScrollTarget(arriving, was, RouteDepth()) is { } y)
            {
                if (y > 0)
                {
                    // 刚建好还没排过版，长度是 0，当场滚不过去：先排一遍
                    _scroll.UpdateLayout();
                }

                _scroll.ChangeView(null, y, null, disableAnimation: true);
            }

            if (sheet)
            {
                _subpage = SettingsIndex.Advanced;
                ShowAdvancedSheet(_currentPage, () => BuildBody(_currentPage), openSheet?.Page == _currentPage ? openSheet : null);
            }

            var sub = _subpage is null ? string.Empty : "." + _subpage;
            Log.Info($"settings.build {_currentPage}{sub} ms={watch.ElapsedMilliseconds}");
        }

        if (openSheet is not null)
        {
            // 「完成」、Esc、返回：收回到工具栏下面（mac sheet）；换上了新的那份、换到别的页时直接撤
            DismissSheet(openSheet.Card, animate: _advanced is null && openSheet.Page == _currentPage);
        }

        // 没有一句说明、也没有总开关的页不画页头与底部分割线，表单从第一组开始
        _pinnedHost.Visibility = _pinned.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateBack();
        _builtPage = _currentPage;
        _builtDepth = RouteDepth();
        RememberPage(arriving);
        // 新功能标记：换到这一页时算一遍（看着的这页原来标着的留着，换页才没）
        _whatsNewShown = WhatsNew.Shown(_currentPage, WhatsNewHost.Current(), _whatsNewShown);
        RebuildSidebar();
    }

    /// <summary>在读着「朗读标题」试听的那句（提醒的详情）；别处的朗读不归设置管。</summary>
    private string? _spokenPreview;

    /// <summary>试听着的声音停掉（换页、重建、关窗；mac onDisappear）：提示音和「朗读标题」，翻译浮窗自己在读的不碰。</summary>
    private void StopPreviews()
    {
        ReminderSound.StopPreview();
        if (_spokenPreview is { } text && Speech.Speaking == text)
        {
            Speech.Stop();
        }

        _spokenPreview = null;
    }

    /// <summary>
    /// 建好之后滚到哪：换页、推进到顶上（推进前那一层滚到了 was，记下来），返回滚回那一层原来的地方，同一层重建不动（null）。
    /// _leftAt 的第 n 项是推进第 n + 1 层之前滚到的地方。
    /// </summary>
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
        // 一下推进两层（搜索落到「怎么写脚本」里）：中间那一层没看过，记成顶上
        while (_leftAt.Count < depth)
        {
            _leftAt.Add(0);
        }

        return 0;
    }

    /// <summary>保持调用兼容：直接同步构建，彻底消除分批渲染闪烁。</summary>
    private static void Later(Action build) => build();

    // ---- 全根页内存缓存：7 个核心设置页切走后原地常驻内存，切回 0ms 瞬开

    private sealed record ParkedPage(string Page, PageForm Form, List<UIElement> Pinned, double Offset);

    private readonly Dictionary<string, ParkedPage> _pageCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 从此刻那一页换到 next：把当前根页缓存进内存字典，并尝试直接取出 next 的缓存。
    /// </summary>
    private ParkedPage? LeavePage(string next)
    {
        if (_recordingAction is { } recording)
        {
            StopRecording(recording, null);
        }

        if (_builtPage is { } leaving && _builtDepth == 0 && _advanced is null && !_stale && !BuildsAtOnce && AppWindow.IsVisible)
        {
            _pageCache[leaving] = new ParkedPage(leaving, _page, _pinned.Children.ToList(), _scroll.VerticalOffset);
        }

        return _pageCache.Remove(next, out var cached) ? cached : null;
    }

    /// <summary>缓存页原样挂回，停在原来滚到的位置；刷新动态统计项。</summary>
    private void RestorePage(ParkedPage parked)
    {
        _page = parked.Form;
        _content = parked.Form.Content;
        _pinned.Children.Clear();
        foreach (var element in parked.Pinned)
        {
            _pinned.Children.Add(element);
        }

        _leftAt.Clear();
        _scroll.Content = _content;
        _scroll.UpdateLayout();
        _scroll.ChangeView(null, parked.Offset, null, disableAnimation: true);
        foreach (var refresh in parked.Form.Returns)
        {
            refresh();
        }

        if (parked.Page == "about")
        {
            RefreshUpdateCard();
        }
    }

    /// <summary>清空全部缓存页（外部修改设置、切换深浅色主题、关窗时调用）。</summary>
    private void DropParked() => _pageCache.Clear();

    // ---- 记住停在哪一页

    /// <summary>
    /// 换到一页之后（PLAN-v23 W1 W7 W8，同 mac SettingsRoot.onChange(of: page)）：从别处跳过来、旧搜索词把它筛掉了就清掉搜索词；
    /// 它在收起的组里就把那组展开并记住。
    /// </summary>
    private void RememberPage(bool pageChanged)
    {
        // 侧栏里这一页那一行还列着就留着搜索词（mac keepsQuery：插件的页算「插件」那一行——搜「最近删除」停在便签页、‹ 回插件页时不清）；
        // 列着的页算上搜到的行所在的页（ListedPages，PLAN-v41 复查 A1）：点了「设置项」里的结果不清搜索词
        if (_sidebarQuery.Length > 0 && !ListedPages(_sidebarQuery)
                .Any(page => SettingsSidebar.SidebarPage(page) == SettingsSidebar.SidebarPage(_currentPage)))
        {
            _sidebarQuery = string.Empty;
            _search.Text = string.Empty;
        }

        // 只在换到这一页的那一下展开它所在的组（同 mac onChange(of: page)）：同一页重建时不动，点组标题收起来的就留着收起
        if (pageChanged && SettingsSidebar.GroupTitle(_currentPage) is { } group &&
            SettingsService.Current.SettingsCollapsedGroups?.Remove(group) == true)
        {
            SaveOwn();
        }
    }

    /// <summary>「上次停在哪一页」（mac SettingsNavigation.remember）：关窗、设置窗失去前台、退出时调，和存着的一样就不写。</summary>
    internal void RememberLastPage()
    {
        if (!_pick.ShouldRemember(SettingsService.Current.SettingsLastPage))
        {
            return;
        }

        SettingsService.Current.SettingsLastPage = _currentPage;
        SaveOwn();
    }

    /// <summary>设置窗自己记的东西（上次的页、收起的组、窗口位置）存盘：不算「别处存了设置」，不让下次切回来再整页重建一遍。</summary>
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

    // ---- 删掉了的选项（mac RetiredRows）

    /// <summary>这一页上列出来过的（改回默认当场不从手底下消失）；换页、关窗时清。</summary>
    private readonly HashSet<string> _retiredShown = new(StringComparer.Ordinal);

    /// <summary>
    /// 删掉了的选项那一行（名单在 Core SettingsIndex.Retired，搜索和启动器搜设置看同一条）：改过才列，没改过的人页面上就没有它、效果是默认值。
    /// 列出来以后就一直在，改回默认的那一下不消失，换页回来、关掉设置窗再打开才没有。build 建出那一行（自己加进页面），这里挂上锚。
    /// </summary>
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

    /// <summary>关窗：这一页上有改回默认的删掉了的行，下次打开时重建（窗口关掉只是藏起来，页面还是那一份）。</summary>
    private void RecheckRetired()
    {
        if (_retiredShown.Any(id => SettingsIndex.Find(id) is { } item && !SettingsIndex.IsListed(item, IsChanged)))
        {
            _stale = true;
        }

        _retiredShown.Clear();
    }

    /// <summary>这一项设置和默认值不一样（没接上读写的不算改过）。</summary>
    internal static bool IsChanged(string key) => false;
}
