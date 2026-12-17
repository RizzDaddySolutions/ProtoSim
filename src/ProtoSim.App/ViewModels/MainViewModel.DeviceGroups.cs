using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Threading;
using ProtoSim.App.Mvvm;
using ProtoSim.App.Services;
using ProtoSim.Core;

namespace ProtoSim.App.ViewModels;

/// <summary>A collapsible group header in the device list.</summary>
public sealed class DeviceGroupViewModel(string name, bool expanded, Action<DeviceGroupViewModel> toggled) : ObservableObject
{
    private bool _isExpanded = expanded;
    private int _count;
    private int _running;

    public string Name { get; } = name;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value)) return;
            OnPropertyChanged(nameof(IsCollapsed));
            toggled(this);
        }
    }

    public bool IsCollapsed => !_isExpanded;

    public int Count { get => _count; set { if (SetProperty(ref _count, value)) OnPropertyChanged(nameof(Summary)); } }
    public int Running { get => _running; set { if (SetProperty(ref _running, value)) OnPropertyChanged(nameof(Summary)); } }

    public string Summary => _running > 0 ? $"{_running}/{_count} running" : $"{_count} device{(_count == 1 ? "" : "s")}";
}

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, DeviceGroupViewModel> _groups = new(StringComparer.OrdinalIgnoreCase);
    private bool _rebuildingNav;

    /// <summary>What the device list shows: group headers, each followed by its devices while expanded, then ungrouped devices.</summary>
    public ObservableCollection<object> DeviceNavItems { get; } = [];

    /// <summary>Names of the groups in use, sorted, for "Move to group" menus.</summary>
    public IReadOnlyList<string> DeviceGroupNames =>
        Devices.Select(d => d.Group).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase).ToList();

    public ICommand StartGroupCommand { get; private set; } = null!;
    public ICommand StopGroupCommand { get; private set; } = null!;

    /// <summary>The list's selection: a device, or a group header (clicking one collapses or expands it).</summary>
    public object? SelectedDeviceNavItem
    {
        get => _selectedDevice;
        set
        {
            if (_rebuildingNav) return;
            switch (value)
            {
                case DeviceGroupViewModel group:
                    group.IsExpanded = !group.IsExpanded;
                    // Keep the device that was selected; a header is never the selection.
                    Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SelectedDeviceNavItem)));
                    break;
                case DeviceViewModel device:
                    SelectedDevice = device;
                    break;
            }
        }
    }

    private void InitDeviceGroups()
    {
        StartGroupCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not DeviceGroupViewModel g) return;
            foreach (var d in DevicesIn(g.Name).Where(d => !d.IsRunning)) await d.StartAsync();
        });
        StopGroupCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not DeviceGroupViewModel g) return;
            foreach (var d in DevicesIn(g.Name).Where(d => d.IsRunning)) await d.StopAsync();
        });

        Devices.CollectionChanged += OnDevicesChangedForGroups;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectedDevice)) OnPropertyChanged(nameof(SelectedDeviceNavItem));
        };
    }

    public IEnumerable<DeviceViewModel> DevicesIn(string group) =>
        Devices.Where(d => string.Equals(d.Group, group, StringComparison.OrdinalIgnoreCase));

    /// <summary>Moves a device into a group (created on first use); an empty name takes it out of its group.</summary>
    public void MoveToGroup(DeviceViewModel device, string? group)
    {
        group = (group ?? string.Empty).Trim();
        // Reuse the spelling of an existing group that differs only in case.
        var existing = DeviceGroupNames.FirstOrDefault(g => string.Equals(g, group, StringComparison.OrdinalIgnoreCase));
        device.Group = existing ?? group;
        RevealInGroup(device);
    }

    /// <summary>Renames a group (merging it into another of that name); an empty name ungroups its devices.</summary>
    public void RenameGroup(string group, string? newName)
    {
        newName = (newName ?? string.Empty).Trim();
        var target = DeviceGroupNames.FirstOrDefault(g => !string.Equals(g, group, StringComparison.OrdinalIgnoreCase)
                                                          && string.Equals(g, newName, StringComparison.OrdinalIgnoreCase)) ?? newName;
        bool wasCollapsed = UiLayout.Current.CollapsedDeviceGroups.Contains(group, StringComparer.OrdinalIgnoreCase);
        foreach (var d in DevicesIn(group).ToList()) d.Group = target;
        if (wasCollapsed && target.Length > 0) SetCollapsed(target, true);
        SetCollapsed(group, false);
        RebuildDeviceNav();
    }

    /// <summary>Expands the device's group so the device can be seen in the list.</summary>
    private void RevealInGroup(DeviceViewModel device)
    {
        if (device.Group.Length > 0 && _groups.TryGetValue(device.Group, out var g) && !g.IsExpanded) g.IsExpanded = true;
        else if (device.Group.Length > 0) SetCollapsed(device.Group, false);
    }

    private void OnDevicesChangedForGroups(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null) foreach (DeviceViewModel d in e.OldItems) d.PropertyChanged -= OnDeviceChangedForGroups;
        if (e.NewItems != null) foreach (DeviceViewModel d in e.NewItems) d.PropertyChanged += OnDeviceChangedForGroups;
        if (e.Action == NotifyCollectionChangedAction.Reset)
            foreach (var d in Devices) { d.PropertyChanged -= OnDeviceChangedForGroups; d.PropertyChanged += OnDeviceChangedForGroups; }
        RebuildDeviceNav();
    }

    private void OnDeviceChangedForGroups(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceViewModel.Group)) RebuildDeviceNav();
        else if (e.PropertyName == nameof(DeviceViewModel.State)) UpdateGroupCounts();
    }

    private static void SetCollapsed(string group, bool collapsed)
    {
        var list = UiLayout.Current.CollapsedDeviceGroups;
        bool changed = collapsed
            ? !list.Contains(group, StringComparer.OrdinalIgnoreCase)
            : list.RemoveAll(g => string.Equals(g, group, StringComparison.OrdinalIgnoreCase)) > 0;
        if (collapsed && changed) list.Add(group);
        if (changed) UiLayout.Save();
    }

    private void OnGroupToggled(DeviceGroupViewModel group)
    {
        SetCollapsed(group.Name, !group.IsExpanded);
        RebuildDeviceNav();
    }

    private void RebuildDeviceNav()
    {
        var names = DeviceGroupNames;
        foreach (var stale in _groups.Keys.Except(names, StringComparer.OrdinalIgnoreCase).ToList()) _groups.Remove(stale);

        var items = new List<object>();
        foreach (var name in names)
        {
            if (!_groups.TryGetValue(name, out var g))
            {
                bool collapsed = UiLayout.Current.CollapsedDeviceGroups.Contains(name, StringComparer.OrdinalIgnoreCase);
                g = _groups[name] = new DeviceGroupViewModel(name, !collapsed, OnGroupToggled);
            }
            items.Add(g);
            if (g.IsExpanded) items.AddRange(DevicesIn(name));
        }
        items.AddRange(Devices.Where(d => d.Group.Length == 0));

        if (!items.SequenceEqual(DeviceNavItems))
        {
            _rebuildingNav = true;
            try
            {
                DeviceNavItems.Clear();
                foreach (var item in items) DeviceNavItems.Add(item);
            }
            finally { _rebuildingNav = false; }
            OnPropertyChanged(nameof(SelectedDeviceNavItem));
        }
        UpdateGroupCounts();
        OnPropertyChanged(nameof(DeviceGroupNames));
    }

    private void UpdateGroupCounts()
    {
        foreach (var g in _groups.Values)
        {
            var devices = DevicesIn(g.Name).ToList();
            g.Count = devices.Count;
            g.Running = devices.Count(d => d.IsRunning);
        }
    }
}
