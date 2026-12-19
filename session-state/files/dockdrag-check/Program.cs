using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProtoSim.App;
using ProtoSim.App.Services;
using ProtoSim.App.ViewModels;
using ProtoSim.App.Views;

var layoutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProtoSim", "ui-layout.json");
var backup = File.Exists(layoutPath) ? File.ReadAllBytes(layoutPath) : null;
int failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) failures++; }

try
{
    var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
    AppBuilder.Configure<SmokeApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithLifetime(lifetime);
    var l = UiLayout.Current;
    l.LocalEndpointsUndocked = l.RemoteEndpointsUndocked = l.RemoteEndpointsOnTop = l.LogicUndocked = l.ProjectTagsUndocked = false;
    l.LogicSidePanelHidden = false;
    l.LocalEndpointsWindow = l.RemoteEndpointsWindow = l.LogicWindow = l.ProjectTagsWindow = null;
    l.LogicHiddenPanels = [];

    var vm = new MainViewModel(App.CreateCatalog(out var errors), errors) { ShowLinksPanel = true };
    var w = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
    lifetime.MainWindow = w;
    w.Show();
    Pump();

    T Field<T>(object o, string name) => (T)o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(o)!;
    Window? LocalWindow() => Field<Window?>(w, "_localNavWindow");
    Point Center(Visual v, Visual relativeTo, double fx = 0.5, double fy = 0.5) =>
        v.TranslatePoint(new Point(v.Bounds.Width * fx, v.Bounds.Height * fy), relativeTo)!.Value;
    TextBlock Text(Visual root, string text) => root.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text);
    bool PreviewVisible() => lifetime.Windows.Any(x => x.WindowDecorations == WindowDecorations.None && x.IsVisible);

    var navGrid = w.FindControl<Grid>("NavGrid")!;
    var localPanel = w.FindControl<Grid>("LocalNavPanel")!;

    // A click on the header without moving does nothing.
    var title = Center(Text(w, "LOCAL ENDPOINTS"), w);
    w.MouseDown(title, MouseButton.Left);
    w.MouseUp(title, MouseButton.Left);
    Pump();
    Check(LocalWindow() == null, "click on the header does not undock");

    // Drag out, drop below remote endpoints.
    w.MouseDown(title, MouseButton.Left);
    w.MouseMove(title + new Point(3, 2), RawInputModifiers.LeftMouseButton);
    Pump();
    Check(LocalWindow() == null, "a small move does not undock");
    w.MouseMove(new Point(w.Bounds.Width + 300, 60), RawInputModifiers.LeftMouseButton);
    Pump();
    var floating = LocalWindow();
    Check(floating is { IsVisible: true }, "dragging the header undocks local endpoints into a window");
    Check(UiLayout.Current.LocalEndpointsUndocked, "undocked state is saved");
    Check(!PreviewVisible(), "no dock preview away from zones");
    var below = Center(navGrid, w, 0.5, 0.85);
    w.MouseMove(below, RawInputModifiers.LeftMouseButton);
    Pump();
    Check(PreviewVisible(), "dock preview shows over the lower half");
    var screen = w.PointToScreen(below);
    Check(floating!.Position.X <= screen.X && floating.Position.Y <= screen.Y, "floating window follows the pointer");
    w.MouseUp(below, MouseButton.Left);
    Pump();
    Check(LocalWindow() == null, "dropping on a zone docks the panel");
    Check(UiLayout.Current.RemoteEndpointsOnTop && Grid.GetRow(localPanel) == 2, "local endpoints are now below remote endpoints");
    Check(!PreviewVisible(), "dock preview closed after the drop");

    // Escape puts a panel undocked by the drag back.
    title = Center(Text(w, "LOCAL ENDPOINTS"), w);
    w.MouseDown(title, MouseButton.Left);
    w.MouseMove(title + new Point(80, -60), RawInputModifiers.LeftMouseButton);
    Pump();
    Check(LocalWindow() != null, "second drag undocks");
    w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    Pump();
    Check(LocalWindow() == null && !UiLayout.Current.LocalEndpointsUndocked, "Escape redocks");
    w.MouseUp(title, MouseButton.Left);

    // Drag a floating panel by its header (inside the floating window) back on top.
    var remoteDock = w.FindControl<Button>("RemoteDockButton")!;
    remoteDock.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump();
    var remoteWindow = Field<Window?>(w, "_remoteNavWindow");
    Check(remoteWindow != null, "button still undocks remote endpoints");
    var start = Center(Text(remoteWindow!, "REMOTE ENDPOINTS"), remoteWindow!);
    remoteWindow!.MouseDown(start, MouseButton.Left);
    remoteWindow.MouseMove(start + new Point(40, 40), RawInputModifiers.LeftMouseButton);
    Pump();
    var targetScreen = navGrid.PointToScreen(new Point(navGrid.Bounds.Width / 2, 30));
    remoteWindow.MouseMove(remoteWindow.PointToClient(targetScreen), RawInputModifiers.LeftMouseButton);
    Pump();
    Check(PreviewVisible(), "preview shows when a floating panel is over the left panel");
    remoteWindow.MouseUp(remoteWindow.PointToClient(targetScreen), MouseButton.Left);
    Pump();
    Check(Field<Window?>(w, "_remoteNavWindow") == null, "floating remote endpoints dock by drag");
    Check(!UiLayout.Current.RemoteEndpointsOnTop || Grid.GetRow(localPanel) == 2, "order is consistent");

    // Logic designer.
    vm.ShowLogicCommand.Execute(null);
    Pump();
    var view = w.GetVisualDescendants().OfType<LogicView>().First();
    var grip = view.FindControl<Border>("DesignerGrip")!;
    var g = Center(grip, w);
    w.MouseDown(g, MouseButton.Left);
    w.MouseMove(g + new Point(100, 80), RawInputModifiers.LeftMouseButton);
    Pump();
    Check(vm.LogicWindow is { IsVisible: true } && vm.Logic.IsUndocked, "dragging the grip undocks the designer");
    var content = w.FindControl<ContentControl>("MainContent")!;
    var mid = Center(content, w);
    w.MouseMove(mid, RawInputModifiers.LeftMouseButton);
    Pump();
    Check(PreviewVisible(), "preview shows over the main content");
    w.MouseUp(mid, MouseButton.Left);
    Pump();
    Check(vm.LogicWindow == null && !vm.Logic.IsUndocked && ReferenceEquals(vm.Selected, vm.Logic), "dropping docks the designer");

    // Designer floating → drag it back by the grip inside its own window.
    g = Center(w.GetVisualDescendants().OfType<LogicView>().First().FindControl<Border>("DesignerGrip")!, w);
    w.MouseDown(g, MouseButton.Left);
    w.MouseMove(g + new Point(100, 80), RawInputModifiers.LeftMouseButton);
    w.MouseMove(new Point(w.Bounds.Width + 300, 60), RawInputModifiers.LeftMouseButton);
    Pump();
    w.MouseUp(new Point(w.Bounds.Width + 300, 60), MouseButton.Left);
    Pump();
    var lw = vm.LogicWindow!;
    Check(lw.IsVisible, "designer stays floating when dropped away from zones");
    var lv = lw.GetVisualDescendants().OfType<LogicView>().First();
    var lg = Center(lv.FindControl<Border>("DesignerGrip")!, lw);
    lw.MouseDown(lg, MouseButton.Left);
    lw.MouseMove(lg + new Point(30, 30), RawInputModifiers.LeftMouseButton);
    Pump();
    var contentScreen = content.PointToScreen(new Point(content.Bounds.Width / 2, content.Bounds.Height / 2));
    lw.MouseMove(lw.PointToClient(contentScreen), RawInputModifiers.LeftMouseButton);
    Pump();
    lw.MouseUp(lw.PointToClient(contentScreen), MouseButton.Left);
    Pump();
    Check(vm.LogicWindow == null && !vm.Logic.IsUndocked, "floating designer docks by dragging its grip");

    // Project tags.
    view = w.GetVisualDescendants().OfType<LogicView>().First();
    var tagsTitle = Center(Text(view, "Project tags"), w);
    var expander = view.FindControl<Expander>("ProjectTagsPanel")!;
    bool expanded = expander.IsExpanded;
    w.MouseDown(tagsTitle, MouseButton.Left);
    w.MouseMove(tagsTitle + new Point(150, -40), RawInputModifiers.LeftMouseButton);
    Pump();
    var tagsWindow = Field<Window?>(view, "_projectTagsWindow");
    Check(tagsWindow is { IsVisible: true }, "dragging the Project tags header undocks it");
    var column = view.FindControl<Grid>("PanelColumn")!;
    var colMid = Center(column, w);
    w.MouseMove(colMid, RawInputModifiers.LeftMouseButton);
    Pump();
    Check(PreviewVisible(), "preview shows over the block panel column");
    w.MouseUp(colMid, MouseButton.Left);
    Pump();
    Check(Field<Window?>(view, "_projectTagsWindow") == null && expander.Parent == column, "dropping docks Project tags");
    Check(expander.IsExpanded == expanded, "dragging the header does not toggle the expander");

    tagsTitle = Center(Text(view, "Project tags"), w);
    w.MouseDown(tagsTitle, MouseButton.Left);
    w.MouseUp(tagsTitle, MouseButton.Left);
    Pump();
    Check(expander.IsExpanded != expanded && Field<Window?>(view, "_projectTagsWindow") == null, "a click still toggles the expander");

    foreach (var x in lifetime.Windows.ToArray()) if (x != w) x.Close();
}
catch (Exception ex)
{
    Console.WriteLine("FAIL exception: " + ex);
    failures++;
}
finally
{
    if (backup != null) File.WriteAllBytes(layoutPath, backup);
    else if (File.Exists(layoutPath)) File.Delete(layoutPath);
}
Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;

static void Pump()
{
    for (int i = 0; i < 5; i++)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        foreach (var w in (Application.Current!.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)!.Windows) w.UpdateLayout();
    }
}

class SmokeApp : App
{
    public override void OnFrameworkInitializationCompleted() { }
}
