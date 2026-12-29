// JieTu 快捷控制台（托盘左键 / 双击桌面图标 / 全局快捷键打开）：
// 曜石石墨实底指挥台：品牌顶栏 + 2×2 核心 Bento 卡片（真实矢量图标 + 快捷键帽）+ 快捷工具胶囊区 + 实时状态与更新底栏。
using KittyTools.Core;
using KittyTools.Infrastructure;
using KittyTools.Ui;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.Win32.Foundation;

namespace KittyTools;

internal sealed partial class HomePanel : Window
{
    private const long ReopenGuardMs = 300;
    private const double PanelWidth = 464;

    private static HomePanel? _instance;
    private static long _hiddenAt;

    private readonly UserControl _keys;
    private readonly Border _shell;
    private readonly StackPanel _content = new();
    private readonly List<ButtonBase> _navButtons = new();
    private readonly HWND _hwnd;

    private int? _selection;
    private bool _visible;
    private bool _hiding;
    private HWND _previous;
    private double _scale = 1;
    private string? _builtSignature;
    private double _cachedHeightDip;
    private Func<int, PixelRect> _frameFor = height => new PixelRect(0, 0, 0, height);

    private HomePanel()
    {
        Title = T("{0} 快捷控制台", Paths.ProductName);
        _shell = new Border
        {
            Width = PanelWidth,
            Child = _content,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseLayoutRounding = true,
        };
        _keys = new UserControl
        {
            Content = _shell,
            IsTabStop = true,
            UseSystemFocusVisuals = false,
            UseLayoutRounding = true,
            RequestedTheme = Theme.ElementTheme,
        };
        _keys.KeyDown += OnKeyDown;

        RecordingHost.Changed += OnLiveStateChanged;
        AudioHost.Changed += OnLiveStateChanged;
        PinHost.Changed += OnLiveStateChanged;
        PasteQueueHost.Changed += OnLiveStateChanged;
        AppUpdater.Changed += OnLiveStateChanged;

        AutomationProperties.SetName(_keys, T("JieTu 快捷控制台"));
        Content = _keys;
        ExtendsContentIntoTitleBar = true;

        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Closing += (_, args) =>
        {
            args.Cancel = true;
            HideSelf(restoreForeground: true);
        };
        _hwnd = (HWND)WinRT.Interop.WindowNative.GetWindowHandle(this);
        Activated += OnActivated;
    }

    public static bool IsVisible => _instance?._visible == true;

    internal static IntPtr HandleForProbe => _instance is null ? IntPtr.Zero : Pointer(_instance._hwnd);

    private static unsafe IntPtr Pointer(HWND hwnd) => (IntPtr)hwnd.Value;

    public static void ShowFromTray(int x, int y, bool keyboard)
    {
        if (!keyboard && Environment.TickCount64 - _hiddenAt < ReopenGuardMs)
        {
            return;
        }

        if (IsVisible)
        {
            Hide(restoreForeground: false);
            return;
        }

        Show((x, y));
    }

    public static void Toggle()
    {
        if (IsVisible)
        {
            Hide(restoreForeground: true);
        }
        else
        {
            ShowAtCursor();
        }
    }

    public static void ShowAtCursor() => Show(null);

    public static void Hide(bool restoreForeground) => _instance?.HideSelf(restoreForeground);

    public static void Prewarm()
    {
        try
        {
            _instance ??= new HomePanel();
            _instance.EnsureBuilt(appearing: true);
        }
        catch (Exception ex)
        {
            Log.Warn($"home.prewarm-failed {ex.GetType().Name}");
        }
    }

    internal static void ProbeMove(HomeMove direction)
    {
        if (_instance is not { _visible: true } panel || panel._navButtons.Count == 0)
        {
            return;
        }

        var step = direction is HomeMove.Left or HomeMove.Up ? -1 : 1;
        var next = panel._selection is { } cur
            ? Math.Clamp(cur + step, 0, panel._navButtons.Count - 1)
            : 0;
        panel.Select(next);
    }

    private static void Show((int X, int Y)? tray)
    {
        try
        {
            _instance ??= new HomePanel();
            _instance.ShowSelf(tray);
        }
        catch (Exception ex)
        {
            Log.Error("home.show-failed", ex);
        }
    }

    private static bool IsDown(VirtualKey key)
        => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void ShowSelf((int X, int Y)? tray)
    {
        OverlayHost.Hide(restoreForeground: false);
        var before = Foreground.Get();
        _previous = before != default && !Foreground.IsOurs(before) && !RunningProcesses.IsShellWindow(Pointer(before))
            ? before
            : HotKeyBlocker.FrontBefore;
        _keys.RequestedTheme = Theme.ElementTheme;
        EnsureBuilt(appearing: true);
        Place(tray, _cachedHeightDip);
        _visible = true;
        WindowReveal.WhenDrawn(this, () =>
        {
            Activate();
            Foreground.Restore(_hwnd);
        });
        DispatcherQueue.TryEnqueue(() => _keys.Focus(FocusState.Programmatic));
        Log.Info($"home.show tray={tray is not null} actions={_navButtons.Count}");
    }

    private string CurrentStateSignature()
        => $"{Theme.EffectiveTheme}|{Theme.AccentColor}|{RecordingHost.IsRecording}|{RecordingHost.IsPaused}|" +
           $"{AudioHost.IsRecording}|{AudioHost.IsArmed}|{AudioHost.IsPaused}|{PinHost.Count}|{PinHost.AllHidden}|" +
           $"{PasteQueueHost.IsActive}|{AppUpdater.Status}|{AppUpdater.Latest?.Version}|{(int)(AppUpdater.Progress * 100)}|" +
           $"{TranslateCoordinator.HasEnabledAiService}|{SettingsService.Current.TranslateScreenshotOverlay}|" +
           string.Concat(Features.Listed.Select(f => Features.IsOn(f) ? '1' : '0')) + "|" +
           $"{ShortcutFor(HotKeyActions.Screenshot)}|{ShortcutFor(HotKeyActions.ScreenshotTranslate)}|" +
           $"{ShortcutFor(HotKeyActions.Clipboard)}|{ShortcutFor(HotKeyActions.Record)}";

    private void EnsureBuilt(bool appearing)
    {
        var sig = CurrentStateSignature();
        if (sig == _builtSignature && _cachedHeightDip > 0)
        {
            if (appearing)
            {
                _selection = null;
            }

            return;
        }

        _builtSignature = sig;
        Rebuild(appearing);
        _cachedHeightDip = MeasurePanelHeight();
    }

    private void Place((int X, int Y)? tray, double heightDip)
    {
        if (tray is { } point)
        {
            if (!Tray.TryGetIconRect(out var left, out var top, out var right, out var bottom))
            {
                (left, top, right, bottom) = (point.X, point.Y, point.X, point.Y);
            }

            var x = (left + right) / 2;
            var y = (top + bottom) / 2;
            var display = Displays.AtPoint(x, y);
            _scale = display.Scale <= 0 ? 1 : display.Scale;
            var edge = HomeLayout.Edge(Displays.MonitorBoundsAt(x, y), display.Work, x, y);
            var width = MonitorLayout.Pixels(PanelWidth, _scale);
            var gap = MonitorLayout.Pixels(HomeLayout.TaskbarGap, _scale);
            _frameFor = height =>
            {
                var (originX, originY) = HomeLayout.NearTray(display.Work, edge, left, top, right, bottom, width, height, gap);
                return new PixelRect(originX, originY, width, height);
            };
        }
        else
        {
            var at = Displays.AtCursor();
            _scale = at.Scale <= 0 ? 1 : at.Scale;
            var rect = MonitorLayout.Overlay(at.Work, _scale, PanelWidth, heightDip, MonitorLayout.ClipboardTopFraction);
            _frameFor = height => MonitorLayout.Clamp(rect with { Height = height }, at.Work);
        }

        ApplyHeight(heightDip);
    }

    private double MeasurePanelHeight()
    {
        _shell.Measure(new Size(PanelWidth, double.PositiveInfinity));
        var desired = _shell.DesiredSize.Height;
        return Math.Clamp(Math.Ceiling(desired), 260, 680);
    }

    private void ApplyHeight(double heightDip)
    {
        var rect = _frameFor(MonitorLayout.Pixels(heightDip, _scale));
        AppWindow.MoveAndResize(HudFrame.WithFrame(this, new RectInt32(rect.X, rect.Y, rect.Width, rect.Height)));
    }

    private void HideSelf(bool restoreForeground)
    {
        if (!_visible)
        {
            return;
        }

        _hiding = true;
        try
        {
            _visible = false;
            _hiddenAt = Environment.TickCount64;
            WindowReveal.SetCloaked(_hwnd, true);
            AppWindow.Hide();
            Log.Info($"home.hide restore={restoreForeground}");
            if (restoreForeground && _previous != default)
            {
                Foreground.Restore(_previous);
            }
        }
        finally
        {
            _hiding = false;
        }
    }

    private void OnActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && _visible && !_hiding)
        {
            HideSelf(restoreForeground: false);
        }
    }

    private void OnLiveStateChanged()
        => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_visible)
            {
                _builtSignature = null;
                return;
            }

            _builtSignature = null;
            EnsureBuilt(appearing: false);
            ApplyHeight(_cachedHeightDip);
            RefocusSelection();
        });

    private void Rebuild(bool appearing)
    {
        _content.Children.Clear();
        _navButtons.Clear();

        var dark = Theme.EffectiveTheme == ElementTheme.Dark;
        var hairline = Theme.Brush("Kitty.Hairline", dark ? Theme.Argb(28, 255, 255, 255) : Theme.Argb(24, 24, 24, 27));
        _shell.Background = SettingsUi.FormBackground();

        _content.Children.Add(BuildHeader(dark, hairline));
        _content.Children.Add(BuildHeroGrid(dark, hairline));
        _content.Children.Add(BuildQuickTools(dark, hairline));

        if (BuildActiveStrip(dark, hairline) is { } activeStrip)
        {
            _content.Children.Add(activeStrip);
        }

        _content.Children.Add(BuildFooter(dark, hairline));

        if (appearing)
        {
            _selection = null;
        }
        else if (_selection >= _navButtons.Count)
        {
            _selection = _navButtons.Count == 0 ? null : _navButtons.Count - 1;
        }
    }

    private Border BuildHeader(bool dark, Brush hairline)
    {
        var row = new Grid { Height = 48, Padding = new Thickness(16, 0, 10, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var icon = SettingsWindow.AppIconImage(22);
        icon.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(icon);
        brand.Children.Add(new TextBlock
        {
            Text = "JieTu",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        brand.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Theme.Brush("Kitty.Fill.Control", dark ? Theme.Argb(22, 255, 255, 255) : Theme.Argb(16, 24, 24, 27)),
            Child = new TextBlock
            {
                Text = T("快捷控制台"),
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = Theme.SecondaryText(),
            },
        });
        row.Children.Add(brand);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(HeaderIconButton(Glyphs.Settings, T("设置（Ctrl+,）"), () =>
        {
            HideSelf(restoreForeground: false);
            ShellRuntime.Instance?.ShowSettings(welcome: false);
        }));
        controls.Children.Add(HeaderIconButton(Glyphs.Close, T("收起（Esc）"), () => HideSelf(restoreForeground: true)));
        Grid.SetColumn(controls, 2);
        row.Children.Add(controls);

        return new Border
        {
            BorderBrush = hairline,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = row,
        };
    }

    private static Button HeaderIconButton(string glyph, string tooltip, Action onClick)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 13, Foreground = Theme.SecondaryText() },
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            AllowFocusOnInteraction = false,
            IsTabStop = false,
        };
        SettingsUi.Plain(button,
            Theme.Brush("Kitty.Fill.Hover", Theme.Argb(14, 128, 128, 128)),
            Theme.Brush("Kitty.Fill.Selected", Theme.Argb(24, 128, 128, 128)));
        ToolTipService.SetToolTip(button, tooltip);
        AutomationProperties.SetName(button, tooltip);
        button.Click += (_, _) => onClick();
        return button;
    }

    private Grid BuildHeroGrid(bool dark, Brush hairline)
    {
        var recording = RecordingHost.IsRecording;
        var grid = new Grid
        {
            Padding = new Thickness(14, 14, 14, 10),
            ColumnSpacing = 10,
            RowSpacing = 10,
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var cards = new[]
        {
            (Row: 0, Col: 0,
                Action: HotKeyActions.Screenshot,
                Feature: Feature.Screenshot,
                Title: T("截图与标注"),
                Subtitle: T("区域 · 窗口 · 钉图"),
                Glyph: FeatureIcons.Screenshot,
                Accent: Theme.Value(0x2563EB, 0x60A5FA),
                Highlight: false),
            (Row: 0, Col: 1,
                Action: HotKeyActions.ScreenshotTranslate,
                Feature: Feature.Translate,
                Title: T("AI 截图翻译"),
                Subtitle: SettingsService.Current.TranslateScreenshotOverlay ? T("自动识语种 · 原位盖图") : T("自动识语种 · 浮窗翻译"),
                Glyph: FeatureIcons.TranslateScreenshot,
                Accent: Theme.Value(0x059669, 0x34D399),
                Highlight: false),
            (Row: 1, Col: 0,
                Action: HotKeyActions.Clipboard,
                Feature: Feature.Clipboard,
                Title: T("剪贴板历史"),
                Subtitle: T("搜索 · 预览 · 粘贴队列"),
                Glyph: FeatureIcons.Clipboard,
                Accent: Theme.Value(0x4F46E5, 0x818CF8),
                Highlight: false),
            (Row: 1, Col: 1,
                Action: HotKeyActions.Record,
                Feature: Feature.Recording,
                Title: recording ? T("停止录屏") : T("录屏与录音"),
                Subtitle: recording ? T("录制进行中 · 点击停止保存") : T("区域录制 · 系统声 · 压缩"),
                Glyph: recording ? Glyphs.Stop : FeatureIcons.Record,
                Accent: Theme.Value(0xE11D48, 0xFB7185),
                Highlight: recording),
        };

        foreach (var item in cards)
        {
            var enabled = Features.IsOn(item.Feature);
            var shortcut = enabled ? ShortcutFor(item.Action) : null;
            var card = BuildBentoCard(
                item.Title,
                enabled ? item.Subtitle : T("已关闭 · 点击前往启用"),
                item.Glyph,
                item.Accent,
                shortcut,
                enabled,
                item.Highlight,
                dark,
                hairline,
                () =>
                {
                    if (enabled)
                    {
                        RunAction(item.Action);
                    }
                    else
                    {
                        HideSelf(restoreForeground: false);
                        ShellRuntime.Instance?.ShowSettingsSubpage("general", "features");
                    }
                });
            Grid.SetRow(card, item.Row);
            Grid.SetColumn(card, item.Col);
            grid.Children.Add(card);
        }

        return grid;
    }

    private Button BuildBentoCard(
        string title,
        string subtitle,
        string glyph,
        Color accent,
        string? shortcut,
        bool enabled,
        bool activeHighlight,
        bool dark,
        Brush hairline,
        Action onClick)
    {
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(dark ? (byte)42 : (byte)26, accent.R, accent.G, accent.B)),
            Child = KindTile.MonoIcon(glyph, 18, accent),
        };
        topRow.Children.Add(badge);

        if (shortcut is not null)
        {
            var cap = KeyCap.Create(shortcut);
            cap.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(cap, 2);
            topRow.Children.Add(cap);
        }

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(topRow);
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = activeHighlight ? new SolidColorBrush(accent) : Theme.PrimaryText(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        text.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 12,
            Foreground = Theme.SecondaryText(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        body.Children.Add(text);

        var surface = SettingsUi.BoxBackground();
        var hover = new SolidColorBrush(dark ? Color.FromArgb(255, 0x24, 0x24, 0x2A) : Color.FromArgb(255, 0xF3, 0xF3, 0xF6));
        var pressed = new SolidColorBrush(dark ? Color.FromArgb(255, 0x2A, 0x2A, 0x31) : Color.FromArgb(255, 0xEA, 0xEA, 0xEE));
        var border = activeHighlight ? new SolidColorBrush(Color.FromArgb(140, accent.R, accent.G, accent.B)) : hairline;

        var button = new Button
        {
            Content = body,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(12, 11, 12, 11),
            MinHeight = 88,
            CornerRadius = new CornerRadius(10),
            Background = surface,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Opacity = enabled ? 1.0 : 0.55,
            AllowFocusOnInteraction = false,
            UseSystemFocusVisuals = false,
        };
        button.Resources["ButtonBackground"] = surface;
        button.Resources["ButtonBackgroundPointerOver"] = hover;
        button.Resources["ButtonBackgroundPressed"] = pressed;
        button.Resources["ButtonBorderBrush"] = border;
        button.Resources["ButtonBorderBrushPointerOver"] = new SolidColorBrush(dark ? Theme.Argb(56, 255, 255, 255) : Theme.Argb(48, 24, 24, 27));
        button.Resources["ButtonBorderBrushPressed"] = border;

        var index = _navButtons.Count;
        button.Click += (_, _) => onClick();
        button.GotFocus += (_, _) => _selection = index;
        ToolTipService.SetToolTip(button, shortcut is not null ? $"{title}  {shortcut}" : title);
        AutomationProperties.SetName(button, title);
        _navButtons.Add(button);
        return button;
    }

    private StackPanel BuildQuickTools(bool dark, Brush hairline)
    {
        var section = new StackPanel { Padding = new Thickness(14, 2, 14, 12), Spacing = 7 };
        section.Children.Add(new TextBlock
        {
            Text = T("更多快捷工具"),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.TertiaryText(),
            Margin = new Thickness(2, 0, 0, 0),
        });

        var audioOn = AudioHost.IsRecording;
        var candidates = new List<(string Action, Feature Feature, string Label, string Glyph, bool Danger)>
        {
            (HotKeyActions.SelectionTranslate, Feature.Translate, T("划词翻译"), FeatureIcons.TranslateSelection, false),
            (HotKeyActions.InputTranslate, Feature.Translate, T("输入翻译"), FeatureIcons.TranslateInput, false),
            (HotKeyActions.Ocr, Feature.Screenshot, T("截图识字"), FeatureIcons.ScreenshotText, false),
            (HotKeyActions.ShotHistory, Feature.Screenshot, T("截图历史"), FeatureIcons.ScreenshotHistory, false),
            (HotKeyActions.ScreenshotLast, Feature.Screenshot, T("上次区域"), FeatureIcons.ScreenshotLast, false),
            (HotKeyActions.Audio, Feature.Recording, audioOn ? T("停止录音") : T("录音"), audioOn ? Glyphs.Stop : FeatureIcons.RecordAudio, audioOn),
        };

        var visible = candidates.Where(item => Features.IsOn(item.Feature)).ToList();
        if (visible.Count == 0)
        {
            section.Children.Add(new TextBlock
            {
                Text = T("核心功能均已关闭，可在「设置 › 通用 › 功能」中重新开启"),
                FontSize = 12,
                Foreground = Theme.SecondaryText(),
                Margin = new Thickness(2, 2, 0, 0),
            });
            return section;
        }

        const int columns = 3;
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (var col = 0; col < columns; col++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var rows = (visible.Count + columns - 1) / columns;
        for (var row = 0; row < rows; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < visible.Count; i++)
        {
            var item = visible[i];
            var shortcut = ShortcutFor(item.Action);
            var chip = BuildQuickChip(item.Label, item.Glyph, shortcut, item.Danger, dark, hairline, () => RunAction(item.Action));
            Grid.SetRow(chip, i / columns);
            Grid.SetColumn(chip, i % columns);
            grid.Children.Add(chip);
        }

        section.Children.Add(grid);
        return section;
    }

    private StackPanel? BuildActiveStrip(bool dark, Brush hairline)
    {
        var items = new List<(string Label, string Glyph, bool Danger, Action Run)>();
        var recording = RecordingHost.IsRecording || (AudioHost.IsRecording && !AudioHost.IsArmed);
        if (recording)
        {
            var paused = RecordingHost.IsRecording ? RecordingHost.IsPaused : AudioHost.IsPaused;
            items.Add((paused ? T("继续录制") : T("暂停录制"), Glyphs.Pause, false, () => RunAction(HotKeyActions.RecordPause)));
        }

        if (PinHost.Count > 0)
        {
            items.Add((PinHost.AllHidden ? T("显示全部钉图") : T("隐藏全部钉图"), Glyphs.Pin, false, () =>
            {
                HideSelf(restoreForeground: true);
                PinHost.ToggleHidden();
            }));
            items.Add((T("关闭全部钉图"), Glyphs.Unpin, true, () =>
            {
                HideSelf(restoreForeground: true);
                PinHost.CloseAllByUser();
            }));
        }

        if (PasteQueueHost.IsActive)
        {
            items.Add((T("停止粘贴队列"), Glyphs.Stop, true, () =>
            {
                HideSelf(restoreForeground: true);
                PasteQueueHost.StopByUser();
            }));
        }

        if (items.Count == 0)
        {
            return null;
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Padding = new Thickness(14, 0, 14, 12),
        };
        foreach (var item in items)
        {
            row.Children.Add(BuildQuickChip(item.Label, item.Glyph, null, item.Danger, dark, hairline, item.Run));
        }

        return row;
    }

    private Button BuildQuickChip(string label, string glyph, string? shortcut, bool danger, bool dark, Brush hairline, Action onClick)
    {
        var ink = danger ? Theme.Critical() : Theme.PrimaryText();
        var iconInk = danger ? Theme.Critical() : Theme.SecondaryText();
        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        line.Children.Add(KindTile.MonoIcon(glyph, 14, iconInk).View);
        line.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var surface = SettingsUi.BoxBackground();
        var hover = new SolidColorBrush(dark ? Color.FromArgb(255, 0x24, 0x24, 0x2A) : Color.FromArgb(255, 0xF1, 0xF1, 0xF5));
        var pressed = new SolidColorBrush(dark ? Color.FromArgb(255, 0x2B, 0x2B, 0x32) : Color.FromArgb(255, 0xE7, 0xE7, 0xEC));

        var button = new Button
        {
            Content = line,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(8, 7, 8, 7),
            MinHeight = 34,
            CornerRadius = new CornerRadius(8),
            Background = surface,
            BorderBrush = hairline,
            BorderThickness = new Thickness(1),
            AllowFocusOnInteraction = false,
            UseSystemFocusVisuals = false,
        };
        button.Resources["ButtonBackground"] = surface;
        button.Resources["ButtonBackgroundPointerOver"] = hover;
        button.Resources["ButtonBackgroundPressed"] = pressed;
        button.Resources["ButtonBorderBrush"] = hairline;
        button.Resources["ButtonBorderBrushPointerOver"] = hairline;
        button.Resources["ButtonBorderBrushPressed"] = hairline;

        var index = _navButtons.Count;
        button.Click += (_, _) => onClick();
        button.GotFocus += (_, _) => _selection = index;
        ToolTipService.SetToolTip(button, shortcut is not null ? $"{label}  {shortcut}" : label);
        AutomationProperties.SetName(button, label);
        _navButtons.Add(button);
        return button;
    }

    private Border BuildFooter(bool dark, Brush hairline)
    {
        var bar = new Grid
        {
            Height = 42,
            Padding = new Thickness(14, 0, 10, 0),
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        bar.Children.Add(BuildFooterStatus(dark));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(FooterButton(T("设置"), "Ctrl+,", T("设置"), () => ShellRuntime.Instance?.ShowSettings(welcome: false)));
        actions.Children.Add(FooterButton(T("退出"), "Ctrl+Q", T("退出 JieTu"), Quit));
        Grid.SetColumn(actions, 1);
        bar.Children.Add(actions);

        return new Border
        {
            Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x10, 0x10, 0x13) : Color.FromArgb(255, 0xEF, 0xEF, 0xF2)),
            BorderBrush = hairline,
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0),
            Child = bar,
        };
    }

    private UIElement BuildFooterStatus(bool dark)
    {
        if (AppUpdater.Status == UpdateStatus.Downloading)
        {
            var pct = (int)Math.Round(AppUpdater.Progress * 100);
            return UpdatePill(T("正在下载更新 {0}%", pct), dark, () =>
            {
                HideSelf(restoreForeground: false);
                ShellRuntime.Instance?.ShowSettings(welcome: false, page: "about");
            });
        }

        if (AppUpdater.Status == UpdateStatus.Installing)
        {
            return UpdatePill(T("正在安装更新…"), dark, () =>
            {
                HideSelf(restoreForeground: false);
                ShellRuntime.Instance?.ShowSettings(welcome: false, page: "about");
            });
        }

        if (AppUpdater.Latest is { } rel)
        {
            return UpdatePill(T("发现 v{0} · 更新", rel.Version), dark, () =>
            {
                HideSelf(restoreForeground: false);
                ShellRuntime.Instance?.ShowSettings(welcome: false, page: "about");
            });
        }

        var onCount = Features.Listed.Count(Features.IsOn);
        var statusText = TranslateCoordinator.HasEnabledAiService
            ? T("AI 翻译就绪 · {0} 项运行中", onCount)
            : T("{0} 项核心功能运行中", onCount);

        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        status.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = Theme.Success(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        status.Children.Add(new TextBlock
        {
            Text = statusText,
            FontSize = 12,
            Foreground = Theme.SecondaryText(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return status;
    }

    private static Button UpdatePill(string label, bool dark, Action onClick)
    {
        var accent = Theme.Value(0x059669, 0x34D399);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 6, Height = 6, Fill = new SolidColorBrush(accent), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(accent),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var fill = new SolidColorBrush(Color.FromArgb(dark ? (byte)38 : (byte)26, accent.R, accent.G, accent.B));
        var hover = new SolidColorBrush(Color.FromArgb(dark ? (byte)54 : (byte)40, accent.R, accent.G, accent.B));
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = 24,
            CornerRadius = new CornerRadius(6),
            Background = fill,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            AllowFocusOnInteraction = false,
            IsTabStop = false,
        };
        button.Resources["ButtonBackground"] = fill;
        button.Resources["ButtonBackgroundPointerOver"] = hover;
        button.Resources["ButtonBackgroundPressed"] = hover;
        button.Click += (_, _) => onClick();
        return button;
    }

    private Button FooterButton(string title, string key, string automationName, Action run)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        content.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            Foreground = Theme.SecondaryText(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var cap = KeyCap.Create(key);
        AutomationProperties.SetAccessibilityView(cap, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        content.Children.Add(cap);

        var button = new Button
        {
            Content = content,
            Padding = new Thickness(6, 3, 6, 3),
            MinHeight = 0,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            AllowFocusOnInteraction = false,
            IsTabStop = false,
        };
        SettingsUi.Plain(button,
            Theme.Brush("Kitty.Fill.Hover", Theme.Argb(14, 128, 128, 128)),
            Theme.Brush("Kitty.Fill.Selected", Theme.Argb(24, 128, 128, 128)));
        AutomationProperties.SetName(button, automationName);
        button.Click += (_, _) =>
        {
            HideSelf(restoreForeground: false);
            run();
        };
        return button;
    }

    private static string? ShortcutFor(string action)
    {
        var shortcut = ShellRuntime.Instance?.HotKeys.ShortcutFor(action);
        return string.IsNullOrWhiteSpace(shortcut) ? null : shortcut;
    }

    private void RunAction(string actionId)
    {
        var runtime = ShellRuntime.Instance;
        HideSelf(restoreForeground: true);
        Log.Info($"home.run {actionId}");
        ShellRuntime.Settled(actionId, () => runtime?.RunAction(actionId));
    }

    private void Select(int index)
    {
        if (index < 0 || index >= _navButtons.Count)
        {
            return;
        }

        _selection = index;
        _navButtons[index].Focus(FocusState.Keyboard);
    }

    private void RefocusSelection()
    {
        if (_selection is { } index && index < _navButtons.Count)
        {
            _navButtons[index].Focus(FocusState.Keyboard);
        }
        else
        {
            _keys.Focus(FocusState.Programmatic);
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var control = IsDown(VirtualKey.Control);
        if (control && e.Key == (VirtualKey)188 /* VK_OEM_COMMA */)
        {
            e.Handled = true;
            HideSelf(restoreForeground: false);
            ShellRuntime.Instance?.ShowSettings(welcome: false);
            return;
        }

        if (control && e.Key == VirtualKey.Q && !IsDown(VirtualKey.Shift) && !IsDown(VirtualKey.Menu))
        {
            e.Handled = true;
            HideSelf(restoreForeground: false);
            Quit();
            return;
        }

        if (control && e.Key == VirtualKey.W && !IsDown(VirtualKey.Shift) && !IsDown(VirtualKey.Menu))
        {
            e.Handled = true;
            HideSelf(restoreForeground: true);
            return;
        }

        if (control || IsDown(VirtualKey.Menu))
        {
            return;
        }

        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            HideSelf(restoreForeground: true);
            return;
        }

        if (_navButtons.Count == 0)
        {
            return;
        }

        int? next = e.Key switch
        {
            VirtualKey.Right => _selection is { } c ? Math.Min(c + 1, _navButtons.Count - 1) : 0,
            VirtualKey.Left => _selection is { } c ? Math.Max(c - 1, 0) : 0,
            VirtualKey.Down => _selection is { } c ? Math.Min(c + 2, _navButtons.Count - 1) : 0,
            VirtualKey.Up => _selection is { } c ? Math.Max(c - 2, 0) : 0,
            VirtualKey.Tab => IsDown(VirtualKey.Shift)
                ? (_selection is { } c ? (c - 1 + _navButtons.Count) % _navButtons.Count : _navButtons.Count - 1)
                : (_selection is { } c2 ? (c2 + 1) % _navButtons.Count : 0),
            _ => null,
        };
        if (next is { } target)
        {
            e.Handled = true;
            Select(target);
        }
    }

    private static void Quit() => ShellRuntime.Instance?.Exit(installUpdate: true);
}
