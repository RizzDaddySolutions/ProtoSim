using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProtoSim.Core.Simulation;

namespace ProtoSim.App.Views;

/// <summary>Runs a single routine instance while its panel is open.</summary>
public sealed class RoutinePanelWindow : Window
{
    private readonly RoutineRunner _runner;
    private readonly CancellationTokenSource _stop = new();
    private readonly TextBlock _status = new() { Text = "Connecting…", TextWrapping = TextWrapping.Wrap };
    private readonly List<(RoutineRunner.PointState Point, TextBlock Value, TextBlock Error)> _rows = [];
    private Task? _loop;
    private bool _closing;
    private bool _finished;

    public RoutinePanelWindow(string instanceName, RoutineRunner runner)
    {
        _runner = runner;
        Title = $"Routine · {instanceName}";
        Width = 850; Height = 680; MinWidth = 500; MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(24) };
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 16) };
        header.Children.Add(new TextBlock { Text = instanceName, FontSize = 25, FontWeight = FontWeight.SemiBold });
        header.Children.Add(_status); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var close = new Button { Content = "Stop and close", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        close.Click += (_, _) => Close(); DockPanel.SetDock(close, Dock.Bottom); root.Children.Add(close);
        var cards = new StackPanel { Spacing = 10 };
        foreach (var point in runner.Points)
        {
            var card = new Border { Padding = new Thickness(16), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
            card.Classes.Add("card");
            var content = new StackPanel { Spacing = 7 };
            content.Children.Add(new TextBlock { Text = point.Definition.Name, FontSize = 17, FontWeight = FontWeight.SemiBold });
            var role = point.Definition.Input && point.Definition.Output ? "INPUT / OUTPUT" : point.Definition.Input ? "INPUT" : "OUTPUT";
            content.Children.Add(new TextBlock { Text = $"{role} · {point.Point.DataType} · {point.Point.Address}", FontSize = 11, TextWrapping = TextWrapping.Wrap });
            var value = new TextBlock { Text = "—", FontSize = 20 };
            var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
            content.Children.Add(value); content.Children.Add(error);
            if (point.Definition.Input)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var box = new TextBox { PlaceholderText = point.Point.DataType.ToString(), MinWidth = 180 };
                var boolean = new ComboBox { ItemsSource = new[] { "false", "true" }, PlaceholderText = "Select value", MinWidth = 180 };
                bool isBoolean = point.Point.DataType == ProtoSim.Core.Data.TagDataType.Bool;
                var write = new Button { Content = "Write" };
                write.Click += async (_, _) =>
                {
                    write.IsEnabled = false;
                    try
                    {
                        var text = isBoolean ? boolean.SelectedItem as string ?? "" : box.Text ?? "";
                        await _runner.WriteAsync(point.Definition.Name, text, _stop.Token);
                        _status.Text = "Write accepted; waiting for readback.";
                    }
                    catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
                    catch (Exception ex) { _status.Text = $"Write failed: {ex.Message}"; }
                    finally { write.IsEnabled = !_stop.IsCancellationRequested; Refresh(); }
                };
                line.Children.Add(isBoolean ? boolean : box); line.Children.Add(write); content.Children.Add(line);
            }
            card.Child = content; cards.Children.Add(card); _rows.Add((point, value, error));
        }
        root.Children.Add(new ScrollViewer { Content = cards }); Content = root;
        Opened += (_, _) => _loop = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var started = System.Diagnostics.Stopwatch.StartNew();
                await _runner.ScanAsync(_stop.Token);
                Refresh();
                var errors = _runner.Points.Count(p => p.Error != null);
                _status.Text = errors == 0 ? $"Running · {_runner.IntervalMs} ms target scan" : $"{errors} point(s) have errors; logic is paused. Check the endpoint and retry failed writes.";
                var remaining = TimeSpan.FromMilliseconds(_runner.IntervalMs) - started.Elapsed;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, _stop.Token);
                else await Task.Yield();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _status.Text = $"Stopped: {ex.Message}";
            Refresh();
        }
    }

    private void Refresh()
    {
        foreach (var (point, value, error) in _rows) { value.Text = point.Value; error.Text = point.Error ?? ""; }
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_finished) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _stop.Cancel();
        try
        {
            if (_loop != null) await _loop;
            await _runner.DisposeAsync();
        }
        catch (Exception ex) { _status.Text = $"Disconnect failed: {ex.Message}"; _closing = false; return; }
        _finished = true;
        _stop.Dispose();
        Close();
    }
}
