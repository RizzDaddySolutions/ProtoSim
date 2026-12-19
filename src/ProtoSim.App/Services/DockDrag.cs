using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ProtoSim.App.Services;

/// <summary>A place a dragged panel can be dropped. <see cref="Bounds"/> is in <see cref="Host"/> coordinates.</summary>
public sealed record DockZone(Visual Host, Rect Bounds, string Label, Action Dock);

public sealed class DockDragOptions
{
    /// <summary>The floating window when the panel is undocked, otherwise null.</summary>
    public required Func<Window?> FloatingWindow { get; init; }

    /// <summary>Undocks the panel into a floating window (shown without activation) and returns it.</summary>
    public required Func<Window?> Undock { get; init; }

    /// <summary>Puts a panel that was undocked by this drag back where it was (Escape).</summary>
    public required Action Redock { get; init; }

    /// <summary>The places the panel can be docked into, evaluated when a drag starts.</summary>
    public required Func<IEnumerable<DockZone>> Zones { get; init; }
}

/// <summary>
/// Drag a panel's header to undock it into a floating window, move the window with the pointer, and drop it on a
/// highlighted zone to dock it again. Escape cancels. Buttons, menus and text boxes inside the header keep working.
/// </summary>
public static class DockDrag
{
    private const double Threshold = 8;
    private static Session? _active;

    public static bool IsDragging => _active is { Dragging: true };

    public static void Attach(Control handle, DockDragOptions options)
    {
        handle.Cursor = new Cursor(StandardCursorType.SizeAll);
        handle.AddHandler(InputElement.PointerPressedEvent, (_, e) => OnPressed(handle, options, e), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static void OnPressed(Control handle, DockDragOptions options, PointerPressedEventArgs e)
    {
        if (_active != null || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
        if (IsInteractive(e.Source as Visual, handle) || TopLevel.GetTopLevel(handle) is not { } top) return;
        _active = new Session(handle, options, top, e);
    }

    /// <summary>True when the press started on a control with its own click behavior inside the handle.</summary>
    private static bool IsInteractive(Visual? source, Control handle)
    {
        for (var v = source; v != null && !ReferenceEquals(v, handle); v = v.GetVisualParent())
            if (v is Button or MenuItem or Menu or TextBox or ComboBox or ToggleSwitch or CheckBox or Slider) return true;
        return false;
    }

    /// <summary>Screen rectangle of a zone, or null when its host is not on screen.</summary>
    public static PixelRect? ScreenRect(DockZone zone)
    {
        if (zone.Host is not Visual host || !host.IsAttachedToVisualTree() || zone.Bounds.Width <= 0 || zone.Bounds.Height <= 0) return null;
        if (host is Control { IsEffectivelyVisible: false }) return null;
        try
        {
            var a = host.PointToScreen(zone.Bounds.TopLeft);
            var b = host.PointToScreen(zone.Bounds.BottomRight);
            return new PixelRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>The smallest zone containing the screen point, ignoring zones inside <paramref name="dragged"/>.</summary>
    public static DockZone? HitTest(IEnumerable<DockZone> zones, PixelPoint screen, Window? dragged = null)
    {
        DockZone? best = null;
        long bestArea = long.MaxValue;
        foreach (var zone in zones)
        {
            if (dragged != null && TopLevel.GetTopLevel(zone.Host) == dragged) continue;
            if (ScreenRect(zone) is not { } r || !r.Contains(screen)) continue;
            long area = (long)r.Width * r.Height;
            if (area < bestArea) { best = zone; bestArea = area; }
        }
        return best;
    }

    private sealed class Session
    {
        private readonly Control _handle;
        private readonly DockDragOptions _options;
        private readonly TopLevel _top;
        private readonly IPointer _pointer;
        private readonly Point _pressInHandle;
        private readonly PixelPoint _start;
        private readonly double _scale;
        private Window? _window;
        private PixelPoint _offset;
        private PixelPoint? _originalPosition;
        private bool _undockedHere;
        private bool _capturing;
        private List<DockZone> _zones = [];
        private DockZone? _target;
        private readonly List<Visual> _adorned = [];
        private Window? _preview;
        private TextBlock? _previewLabel;

        public bool Dragging { get; private set; }

        public Session(Control handle, DockDragOptions options, TopLevel top, PointerPressedEventArgs e)
        {
            _handle = handle;
            _options = options;
            _top = top;
            _pointer = e.Pointer;
            _pressInHandle = e.GetPosition(handle);
            _scale = top.RenderScaling;
            _start = top.PointToScreen(e.GetPosition(top));
            top.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            top.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            top.AddHandler(InputElement.PointerCaptureLostEvent, OnCaptureLost, RoutingStrategies.Direct, handledEventsToo: true);
            top.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        private PixelPoint Screen(PointerEventArgs e) => _top.PointToScreen(e.GetPosition(_top));

        private void OnMoved(object? sender, PointerEventArgs e)
        {
            if (e.Pointer != _pointer) return;
            var screen = Screen(e);
            if (!Dragging)
            {
                if (!e.GetCurrentPoint(_top).Properties.IsLeftButtonPressed) { End(); return; }
                double dx = screen.X - _start.X, dy = screen.Y - _start.Y;
                if (Math.Sqrt(dx * dx + dy * dy) < Threshold * _scale) return;
                BeginDrag();
                if (_window == null) { End(); return; }
            }
            e.Handled = true;
            _window!.Position = new PixelPoint(screen.X - _offset.X, screen.Y - _offset.Y);
            UpdateTarget(screen);
        }

        private void BeginDrag()
        {
            Dragging = true;
            _capturing = true;
            _pointer.Capture(_top);
            _capturing = false;
            _window = _options.FloatingWindow();
            if (_window != null)
            {
                _originalPosition = _window.Position;
                _offset = new PixelPoint(_start.X - _window.Position.X, _start.Y - _window.Position.Y);
                if (_window.WindowState == WindowState.Maximized)
                {
                    _window.WindowState = WindowState.Normal;
                    _offset = new PixelPoint((int)(120 * _scale), (int)(14 * _scale));
                }
            }
            else
            {
                _window = _options.Undock();
                _undockedHere = _window != null;
                if (_window != null) _offset = UndockOffset(_window);
            }
            if (_window == null) return;
            _zones = _options.Zones().ToList();
            ShowOutlines();
        }

        /// <summary>Keeps the grabbed point of the header under the pointer, or puts the pointer on the title bar.</summary>
        private PixelPoint UndockOffset(Window window)
        {
            try
            {
                if (TopLevel.GetTopLevel(_handle) == window)
                {
                    var p = _handle.PointToScreen(_pressInHandle);
                    return new PixelPoint(p.X - window.Position.X, p.Y - window.Position.Y);
                }
            }
            catch (InvalidOperationException) { }
            double s = window.RenderScaling;
            return new PixelPoint((int)((Math.Min(_pressInHandle.X, 240) + 24) * s), (int)(14 * s));
        }

        private void UpdateTarget(PixelPoint screen)
        {
            var target = HitTest(_zones, screen, _window);
            if (ReferenceEquals(target, _target)) return;
            _target = target;
            if (target == null || ScreenRect(target) is not { } rect) { _preview?.Hide(); return; }
            ShowPreview(rect, target.Label);
        }

        private void ShowPreview(PixelRect rect, string label)
        {
            if (_preview == null)
            {
                var accent = Accent();
                _previewLabel = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, FontSize = 13 };
                _preview = new Window
                {
                    WindowDecorations = WindowDecorations.None, Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                    CanResize = false, IsHitTestVisible = false, Focusable = false, Background = Brushes.Transparent,
                    TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
                    Content = new Border
                    {
                        Background = new SolidColorBrush(accent, 0.28), BorderBrush = new SolidColorBrush(accent), BorderThickness = new Thickness(2),
                        CornerRadius = new CornerRadius(8),
                        Child = new Border
                        {
                            Background = new SolidColorBrush(accent), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 5),
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = _previewLabel,
                        },
                    },
                };
            }
            _previewLabel!.Text = label;
            double s = _window?.DesktopScaling ?? _scale;
            _preview.Width = rect.Width / s;
            _preview.Height = rect.Height / s;
            _preview.Position = rect.Position;
            if (!_preview.IsVisible) _preview.Show();
            _preview.Position = rect.Position;
        }

        private static Color Accent() =>
            Application.Current?.TryGetResource("SystemAccentColor", Application.Current.ActualThemeVariant, out var v) == true && v is Color c
                ? c : Color.FromRgb(0x00, 0x78, 0xD4);

        /// <summary>Dashed outlines on every zone so the user can see where the panel can go.</summary>
        private void ShowOutlines()
        {
            var accent = Accent();
            foreach (var group in _zones.GroupBy(z => z.Host))
            {
                if (group.Key is not Visual host || !host.IsAttachedToVisualTree() || TopLevel.GetTopLevel(host) == _window) continue;
                var canvas = new Canvas { IsHitTestVisible = false };
                foreach (var zone in group)
                {
                    var box = new Border
                    {
                        Width = Math.Max(0, zone.Bounds.Width - 4), Height = Math.Max(0, zone.Bounds.Height - 4),
                        BorderBrush = new SolidColorBrush(accent, 0.9), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8),
                        Background = new SolidColorBrush(accent, 0.06),
                        Child = new TextBlock
                        {
                            Text = zone.Label, Foreground = new SolidColorBrush(accent), FontWeight = FontWeight.SemiBold, FontSize = 12,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
                            TextAlignment = TextAlignment.Center, Margin = new Thickness(8),
                        },
                    };
                    Canvas.SetLeft(box, zone.Bounds.X + 2);
                    Canvas.SetTop(box, zone.Bounds.Y + 2);
                    canvas.Children.Add(box);
                }
                AdornerLayer.SetAdorner(host, canvas);
                _adorned.Add(host);
            }
        }

        private void OnReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.Pointer != _pointer) return;
            if (!Dragging) { End(); return; }
            e.Handled = true;
            var target = _target;
            var window = _window;
            End();
            if (target != null) Dispatcher.UIThread.Post(target.Dock);
            else if (window != null) Dispatcher.UIThread.Post(() => { if (window.IsVisible) window.Activate(); });
        }

        private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (!_capturing && Dragging && e.Pointer == _pointer) End();
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            bool dragging = Dragging;
            var window = _window;
            var original = _originalPosition;
            bool undocked = _undockedHere;
            End();
            if (!dragging) return;
            if (undocked) Dispatcher.UIThread.Post(_options.Redock);
            else if (window != null && original is { } p) window.Position = p;
        }

        private void End()
        {
            if (!ReferenceEquals(_active, this)) return;
            _active = null;
            _top.RemoveHandler(InputElement.PointerMovedEvent, OnMoved);
            _top.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);
            _top.RemoveHandler(InputElement.PointerCaptureLostEvent, OnCaptureLost);
            _top.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            if (Dragging && _pointer.Captured == _top)
            {
                _capturing = true;
                _pointer.Capture(null);
                _capturing = false;
            }
            foreach (var host in _adorned) AdornerLayer.SetAdorner(host, null);
            _adorned.Clear();
            _preview?.Close();
            _preview = null;
            Dragging = false;
        }
    }
}
