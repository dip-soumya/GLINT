using GLINT.App.Components;
using GLINT.Core.Assistant;
using GLINT.Core.Focus;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace GLINT.App.Shell;

/// <summary>
/// The floating presence: a small, circular, always-on-top window that mirrors <see cref="IAssistantActivity"/>.
/// Click toggles the main window, drag moves it, right-click opens the menu.
/// </summary>
public sealed partial class OrbWindow : Window
{
    private readonly ISettingsStore _settings;
    private readonly ILogger<OrbWindow> _logger;
    private const int SizeDip = 68;
    private const int EdgeMarginDip = 24;
    private const int DragThresholdPx = 4;

    private const int CursorGapDip = 20;

    private readonly GlintOrb _orb = new();
    private readonly DispatcherQueueTimer _settleTimer;
    private readonly DispatcherQueueTimer _returnTimer;
    private readonly nint _hwnd;
    /// <summary>Where the orb lives while it is visiting the cursor; null when it is at home.</summary>
    private PointInt32? _home;
    private bool _pressed, _dragging;
    private NativeMethods.POINT _pressCursor;
    private PointInt32 _pressWindow;

    private readonly FocusService _focus;
    private readonly IUserPresence _presence;
    private readonly IForegroundWatcher _foreground;
    private readonly DispatcherQueueTimer _ambient;
    private bool _hiddenForFullscreen;
    internal static readonly TimeSpan DozeAfter = TimeSpan.FromMinutes(10);

    public OrbWindow(IAssistantActivity activity, ISettingsStore settings, ILogger<OrbWindow> logger,
        FocusService focus, IUserPresence presence, IForegroundWatcher foreground)
    {
        (_settings, _logger, _focus, _presence, _foreground) = (settings, logger, focus, presence, foreground);
        _hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        Title = "GLINT Orb";

        var surface = new Grid
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x0B, 0x0E, 0x14)),
            Children = { _orb },
            ContextFlyout = BuildMenu()
        };
        surface.PointerPressed += OnPointerPressed;
        surface.PointerMoved += OnPointerMoved;
        surface.PointerReleased += OnPointerReleased;
        surface.PointerCaptureLost += (_, _) => _pressed = _dragging = false;
        Content = surface;

        ConfigureChrome();

        // Completed/Error are momentary signals; the orb settles back to Idle on its own.
        _settleTimer = DispatcherQueue.CreateTimer();
        _settleTimer.IsRepeating = false;
        _settleTimer.Tick += (_, _) =>
        {
            _orb.SetState(AssistantState.Idle);
            ScheduleReturn();
        };
        _returnTimer = DispatcherQueue.CreateTimer();
        _returnTimer.IsRepeating = false;
        _returnTimer.Interval = TimeSpan.FromSeconds(3);
        _returnTimer.Tick += (_, _) => ReturnHome();

        activity.StateChanged += (_, state) => DispatcherQueue.TryEnqueue(() => Render(state));

        // Focus timer ring, game mode and dozing are cheap checks; once every two seconds is plenty.
        _ambient = DispatcherQueue.CreateTimer();
        _ambient.Interval = TimeSpan.FromSeconds(2);
        _ambient.Tick += (_, _) => Ambient();
        _ambient.Start();
        focus.Changed += (_, _) => DispatcherQueue.TryEnqueue(Ambient);
        AppWindow.Closing += (_, e) =>
        {
            if (App.Current.IsExiting) return;
            e.Cancel = true; // Alt+F4 on the orb hides it rather than killing GLINT.
            AppWindow.Hide();
        };
    }

    public nint Handle => _hwnd;

    private void Ambient()
    {
        var s = _settings.Current;
        _orb.SetFocus(_focus.Current?.Remaining(DateTimeOffset.Now));

        // Game mode: get out of the way of fullscreen games and videos, and come back afterwards.
        var fullscreen = s.GameMode && _foreground.Current()?.IsFullscreen == true;
        if (fullscreen && AppWindow.IsVisible) { AppWindow.Hide(); _hiddenForFullscreen = true; }
        else if (!fullscreen && _hiddenForFullscreen)
        {
            _hiddenForFullscreen = false;
            if (s.ShowOrb && s.Companion == CompanionStyle.Orb) Show();
        }

        var hour = DateTime.Now.Hour;
        var night = s.QuietFromHour != s.QuietUntilHour && (s.QuietFromHour < s.QuietUntilHour
            ? hour >= s.QuietFromHour && hour < s.QuietUntilHour
            : hour >= s.QuietFromHour || hour < s.QuietUntilHour);
        _orb.SetDozing(_presence.IdleTime >= DozeAfter || (night && _presence.IdleTime >= TimeSpan.FromMinutes(1)));
    }

    /// <summary>GLINT has something to say on its own (a reminder): come over to the cursor first, like someone walking up.</summary>
    public void ComeOver() => DispatcherQueue.TryEnqueue(HopToCursor);

    /// <summary>Mic loudness 0–1 while listening; safe to call from any thread.</summary>
    public void ShowMicLevel(float level) => DispatcherQueue.TryEnqueue(() => _orb.SetLevel(level));

    public void Show()
    {
        AppWindow.Show(activateWindow: false);
    }

    private void Render(AssistantState state)
    {
        _settleTimer.Stop();
        _returnTimer.Stop();
        _orb.SetState(state);
        if (state is AssistantState.Completed or AssistantState.Error)
        {
            _settleTimer.Interval = TimeSpan.FromSeconds(state == AssistantState.Completed ? 2.5 : 5);
            _settleTimer.Start();
        }
        else if (state == AssistantState.Listening) HopToCursor();
        else if (state == AssistantState.Idle) ScheduleReturn();
    }

    /// <summary>While you talk to GLINT, the orb sits next to your cursor (if enabled), then goes back home.</summary>
    private void HopToCursor()
    {
        if (!_settings.Current.OrbFollowsCursor || !AppWindow.IsVisible || _pressed || !NativeMethods.GetCursorPos(out var cursor)) return;
        var size = AppWindow.Size.Width;
        var gap = (int)Math.Round(CursorGapDip * NativeMethods.ScaleFor(_hwnd));
        var work = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest).WorkArea;
        var x = cursor.X + gap + size <= work.X + work.Width ? cursor.X + gap : cursor.X - gap - size;
        var y = cursor.Y + gap + size <= work.Y + work.Height ? cursor.Y + gap : cursor.Y - gap - size;
        _home ??= AppWindow.Position;
        AppWindow.Move(new PointInt32(Math.Clamp(x, work.X, work.X + work.Width - size), Math.Clamp(y, work.Y, work.Y + work.Height - size)));
    }

    private void ScheduleReturn()
    {
        if (_home is not null) _returnTimer.Start();
    }

    private void ReturnHome()
    {
        if (_home is not { } home || _pressed) return;
        AppWindow.Move(home);
        _home = null;
    }

    private void ConfigureChrome()
    {
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsAlwaysOnTop = true;
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
        }
        AppWindow.IsShownInSwitchers = false;
        NativeMethods.MakeFramelessPopup(_hwnd);
        NativeMethods.RemoveDwmBorder(_hwnd);
        NativeMethods.RemoveMinimumSize(_hwnd); // otherwise the window is widened past the orb

        var size = (int)Math.Round(SizeDip * NativeMethods.ScaleFor(_hwnd));
        AppWindow.MoveAndResize(InitialBounds(size));

        // Clip the HWND to a circle. Ownership of the region passes to the system on success.
        var region = NativeMethods.CreateEllipticRgn(0, 0, size + 1, size + 1);
        if (region != 0 && NativeMethods.SetWindowRgn(_hwnd, region, true) == 0) NativeMethods.DeleteObject(region);
    }

    /// <summary>Restores the saved spot if it is still on a connected monitor; otherwise bottom-right of the primary one.</summary>
    private RectInt32 InitialBounds(int size)
    {
        var s = _settings.Current;
        if (s.OrbX is int x && s.OrbY is int y &&
            DisplayArea.GetFromPoint(new PointInt32(x + size / 2, y + size / 2), DisplayAreaFallback.None) is not null)
            return new RectInt32(x, y, size, size);

        var work = DisplayArea.Primary.WorkArea;
        var margin = (int)Math.Round(EdgeMarginDip * NativeMethods.ScaleFor(_hwnd));
        return new RectInt32(work.X + work.Width - size - margin, work.Y + work.Height - size - margin, size, size);
    }

    private async Task SavePositionAsync()
    {
        var p = AppWindow.Position;
        try { await _settings.SaveAsync(_settings.Current with { OrbX = p.X, OrbY = p.Y }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-critical: the orb just starts in the default corner next time.
            LogPositionSaveFailed(_logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not persist orb position")]
    private static partial void LogPositionSaveFailed(ILogger logger, Exception ex);

    private MenuFlyout BuildMenu()
    {
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false, Placement = FlyoutPlacementMode.TopEdgeAlignedRight };
        menu.Items.Add(Item("Open GLINT", "", () => App.Current.ShowMainWindow()));
        menu.Items.Add(Item("Settings", "", () => App.Current.ShowMainWindow(openSettings: true)));
        menu.Items.Add(Item("Hide orb", "", () => AppWindow.Hide()));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Quit GLINT", "", () => App.Current.Quit()));
        return menu;

        static MenuFlyoutItem Item(string text, string glyph, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => action();
            return item;
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint((UIElement)sender).Properties.IsLeftButtonPressed) return;
        _pressed = ((UIElement)sender).CapturePointer(e.Pointer);
        _dragging = false;
        NativeMethods.GetCursorPos(out _pressCursor);
        _pressWindow = AppWindow.Position;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_pressed || !NativeMethods.GetCursorPos(out var now)) return;
        int dx = now.X - _pressCursor.X, dy = now.Y - _pressCursor.Y;
        if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < DragThresholdPx) return;
        _dragging = true;
        AppWindow.Move(new PointInt32(_pressWindow.X + dx, _pressWindow.Y + dy));
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_pressed) return;
        var wasClick = !_dragging;
        _pressed = _dragging = false;
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
        if (wasClick) App.Current.ToggleMainWindow();
        else
        {
            _home = null; // dragged somewhere new: that is home now
            _ = SavePositionAsync();
        }
    }
}
