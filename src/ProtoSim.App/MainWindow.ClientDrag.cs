using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProtoSim.App.ViewModels;

namespace ProtoSim.App;

public partial class MainWindow
{
    private ClientViewModel? _dragClient;
    private Avalonia.Point _clientDragStart;
    private bool _clientDragging;
    private (MainViewModel.DeviceDrop Where, ClientViewModel? Target, string? Group)? _clientDrop;

    private void OnClientListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(ClientList);
        if (!point.Properties.IsLeftButtonPressed) return;
        var item = ClientItemAt(e.GetPosition(ClientList));
        if (item?.DataContext is DeviceGroupViewModel group)
        {
            // A header isn't selectable: a click just collapses or expands its group.
            group.IsExpanded = !group.IsExpanded;
            e.Handled = true;
            return;
        }
        _dragClient = item?.DataContext as ClientViewModel;
        _clientDragStart = point.Position;
        _clientDragging = false;
    }

    private void OnClientListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragClient == null) return;
        var pos = e.GetPosition(ClientList);
        if (!_clientDragging)
        {
            if (!e.GetCurrentPoint(ClientList).Properties.IsLeftButtonPressed) { _dragClient = null; return; }
            if (Math.Abs(pos.X - _clientDragStart.X) < 6 && Math.Abs(pos.Y - _clientDragStart.Y) < 6) return;
            _clientDragging = true;
            e.Pointer.Capture(ClientList);
        }
        UpdateClientDropTarget(pos);
        e.Handled = true;
    }

    private void OnClientListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_clientDragging || _dragClient is not { } device || _vm is not { } vm)
        {
            _dragClient = null;
            return;
        }
        var drop = _clientDrop;
        e.Pointer.Capture(null);
        EndClientDrag();
        e.Handled = true;
        if (drop is not { } d) return;
        // After the release finishes, so a name prompt doesn't run inside the input event.
        Dispatcher.UIThread.Post(() => vm.DropClient(device, d.Where, d.Target, d.Group,
            suggestion => Views.TextPromptDialog.Ask("New group",
                $"Name the group for {d.Target?.Name} and {device.Name}. Endpoints in a group are listed together and the group can be collapsed.", suggestion)));
    }

    private void EndClientDrag()
    {
        _clientDragging = false;
        _dragClient = null;
        _clientDrop = null;
        ClientDropLine.IsVisible = ClientDropBox.IsVisible = ClientDropHint.IsVisible = false;
    }

    private ListBoxItem? ClientItemAt(Avalonia.Point position) =>
        (ClientList.InputHitTest(position) as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    private void UpdateClientDropTarget(Avalonia.Point pos)
    {
        ClientDropLine.IsVisible = ClientDropBox.IsVisible = ClientDropHint.IsVisible = false;
        _clientDrop = null;
        var item = ClientItemAt(pos);
        if (item == null)
        {
            // Below the last item: out of any group, to the end.
            var last = ClientList.GetVisualDescendants().OfType<ListBoxItem>().LastOrDefault();
            if (last?.TranslatePoint(new Avalonia.Point(0, last.Bounds.Height), ClientDragOverlay) is { } bottom && pos.Y >= bottom.Y - 2)
            {
                _clientDrop = (MainViewModel.DeviceDrop.End, null, null);
                ShowClientLine(bottom.Y, last.Bounds.Width);
                ShowClientHint(_dragClient!.Group.Length > 0 ? "Move out of group, to the end" : "Move to the end", bottom.Y + 4);
            }
            return;
        }
        if (item.TranslatePoint(new Avalonia.Point(0, 0), ClientDragOverlay) is not { } top) return;
        double h = item.Bounds.Height, w = item.Bounds.Width, y = pos.Y - top.Y;
        switch (item.DataContext)
        {
            case ClientViewModel target when ReferenceEquals(target, _dragClient):
                return;
            case ClientViewModel target when y < h * 0.3:
                _clientDrop = (MainViewModel.DeviceDrop.Before, target, null);
                ShowClientLine(top.Y, w);
                break;
            case ClientViewModel target when y > h * 0.7:
                _clientDrop = (MainViewModel.DeviceDrop.After, target, null);
                ShowClientLine(top.Y + h, w);
                break;
            case ClientViewModel target:
                _clientDrop = (MainViewModel.DeviceDrop.Onto, target, null);
                ShowClientBox(top, w, h);
                ShowClientHint(target.Group.Length > 0 ? $"Add to group {target.Group}" : $"Group with {target.Name}…", top.Y + h + 2);
                break;
            case DeviceGroupViewModel group when y < h * 0.3:
                _clientDrop = (MainViewModel.DeviceDrop.BeforeGroup, null, group.Name);
                ShowClientLine(top.Y, w);
                break;
            case DeviceGroupViewModel group:
                _clientDrop = (MainViewModel.DeviceDrop.IntoGroup, null, group.Name);
                ShowClientBox(top, w, h);
                ShowClientHint($"Add to group {group.Name}", top.Y + h + 2);
                break;
        }
    }

    private void ShowClientLine(double y, double width)
    {
        Canvas.SetLeft(ClientDropLine, 4);
        Canvas.SetTop(ClientDropLine, Math.Max(0, y - 1.5));
        ClientDropLine.Width = Math.Max(0, width - 8);
        ClientDropLine.IsVisible = true;
    }

    private void ShowClientBox(Avalonia.Point topLeft, double width, double height)
    {
        Canvas.SetLeft(ClientDropBox, topLeft.X + 2);
        Canvas.SetTop(ClientDropBox, topLeft.Y + 1);
        ClientDropBox.Width = Math.Max(0, width - 4);
        ClientDropBox.Height = Math.Max(0, height - 2);
        ClientDropBox.IsVisible = true;
    }

    private void ShowClientHint(string text, double y)
    {
        ClientDropHintText.Text = text;
        Canvas.SetLeft(ClientDropHint, 10);
        Canvas.SetTop(ClientDropHint, Math.Min(y, Math.Max(0, ClientDragOverlay.Bounds.Height - 26)));
        ClientDropHint.IsVisible = true;
    }
}
