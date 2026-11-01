using GLINT.App.Components;
using GLINT.Core.Assistant;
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

    private readonly GlintOrb _orb = new();
    private readonly DispatcherQueueTimer _settleTimer;
    private readonly nint _hwnd;
    private bool _pressed, _dragging;
    private NativeMethods.POINT _pressCursor;
    private PointInt32 _pressWindow;

    public OrbWindow(IAssistantActivity activity, ISettingsStore settings, ILogger<OrbWindow> logger)
    {
        (_settings, _logger) = (settings, logger);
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
        _settleTimer.Tick += (_, _) => _orb.SetState(AssistantState.Idle);

        activity.StateChanged += (_, state) => DispatcherQueue.TryEnqueue(() => Render(state));
        AppWindow.Closing += (_, e) =>
        {
            if (App.Current.IsExiting) return;
            e.Cancel = true; // Alt+F4 on the orb hides it rather than killing GLINT.
            AppWindow.Hide();
        };
    }

    public void Show()
    {
        AppWindow.Show(activateWindow: false);
    }

    private void Render(AssistantState state)
    {
        _settleTimer.Stop();
        _orb.SetState(state);
        if (state is AssistantState.Completed or AssistantState.Error)
        {
            _settleTimer.Interval = TimeSpan.FromSeconds(state == AssistantState.Completed ? 2.5 : 5);
            _settleTimer.Start();
        }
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
            _logger.LogWarning(ex, "Could not persist orb position");
        }
    }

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
        else _ = SavePositionAsync();
    }
}
