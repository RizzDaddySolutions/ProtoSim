using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using ProtoSim.App.Services;

namespace ProtoSim.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, DeviceGroupViewModel> _clientGroups = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ClientViewModel> _groupClients = [];
    private bool _rebuildingClientNav;
    private bool _suspendClientNav;
    public ObservableCollection<object> ClientNavItems { get; } = [];
    public IReadOnlyList<string> ClientGroupNames => Clients.Select(c => c.Group).Where(g => g.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g, StringComparer.OrdinalIgnoreCase).ToList();

    public object? SelectedClientNavItem
    {
        get => _selectedClient;
        set
        {
            if (_rebuildingClientNav) return;
            if (value is DeviceGroupViewModel group)
            {
                group.IsExpanded = !group.IsExpanded;
                Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SelectedClientNavItem)));
            }
            else if (value is ClientViewModel client) SelectedClient = client;
        }
    }

    private void InitClientGroups()
    {
        Clients.CollectionChanged += OnClientsChangedForGroups;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectedClient)) OnPropertyChanged(nameof(SelectedClientNavItem));
        };
    }

    public IEnumerable<ClientViewModel> ClientsIn(string group) =>
        Clients.Where(c => string.Equals(c.Group, group, StringComparison.OrdinalIgnoreCase));

    private List<ClientViewModel> ClientDisplayOrder()
    {
        var result = new List<ClientViewModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var client in Clients)
        {
            if (client.Group.Length == 0) result.Add(client);
            else if (seen.Add(client.Group)) result.AddRange(ClientsIn(client.Group));
        }
        return result;
    }

    private void ApplyClientOrder(List<ClientViewModel> order)
    {
        for (int i = 0; i < order.Count; i++)
        {
            int at = Clients.IndexOf(order[i]);
            if (at != i) Clients.Move(at, i);
        }
    }

    public void MoveClientToGroup(ClientViewModel client, string? group)
    {
        group = (group ?? string.Empty).Trim();
        var target = ClientGroupNames.FirstOrDefault(g => string.Equals(g, group, StringComparison.OrdinalIgnoreCase)) ?? group;
        _suspendClientNav = true;
        try
        {
            client.Group = target;
            var order = ClientDisplayOrder();
            if (target.Length > 0)
            {
                order.Remove(client);
                int last = order.FindLastIndex(c => string.Equals(c.Group, target, StringComparison.OrdinalIgnoreCase));
                order.Insert(last < 0 ? order.Count : last + 1, client);
            }
            ApplyClientOrder(order);
        }
        finally { _suspendClientNav = false; }
        RevealClientGroup(client);
        RebuildClientNav();
    }

    public void RenameClientGroup(string group, string? newName)
    {
        newName = (newName ?? string.Empty).Trim();
        var target = ClientGroupNames.FirstOrDefault(g => !string.Equals(g, group, StringComparison.OrdinalIgnoreCase)
            && string.Equals(g, newName, StringComparison.OrdinalIgnoreCase)) ?? newName;
        bool collapsed = UiLayout.Current.CollapsedClientGroups.Contains(group, StringComparer.OrdinalIgnoreCase);
        _suspendClientNav = true;
        try
        {
            foreach (var client in ClientsIn(group).ToList()) client.Group = target;
            ApplyClientOrder(ClientDisplayOrder());
        }
        finally { _suspendClientNav = false; }
        SetClientGroupCollapsed(group, false);
        if (collapsed && target.Length > 0)
        {
            SetClientGroupCollapsed(target, true);
            if (_clientGroups.TryGetValue(target, out var existing)) existing.IsExpanded = false;
        }
        _clientGroups.Remove(group);
        RebuildClientNav();
    }

    public bool DropClient(ClientViewModel client, DeviceDrop where, ClientViewModel? target, string? group, Func<string, string?>? askGroupName = null)
    {
        if (ReferenceEquals(client, target)) return false;
        if (where == DeviceDrop.Onto && target != null && target.Group.Length > 0) where = DeviceDrop.After;
        string? newGroup = null;
        if (where == DeviceDrop.Onto)
        {
            if (target == null) return false;
            newGroup = askGroupName?.Invoke(UniqueName("Group", ClientGroupNames));
            if (string.IsNullOrWhiteSpace(newGroup)) return false;
            newGroup = ClientGroupNames.FirstOrDefault(g => string.Equals(g, newGroup.Trim(), StringComparison.OrdinalIgnoreCase)) ?? newGroup.Trim();
        }
        _suspendClientNav = true;
        try
        {
            var order = ClientDisplayOrder();
            order.Remove(client);
            switch (where)
            {
                case DeviceDrop.Before or DeviceDrop.After when target != null:
                    client.Group = target.Group;
                    order.Insert(order.IndexOf(target) + (where == DeviceDrop.After ? 1 : 0), client);
                    break;
                case DeviceDrop.Onto when target != null:
                    target.Group = newGroup!;
                    client.Group = newGroup!;
                    order.Insert(order.IndexOf(target) + 1, client);
                    break;
                case DeviceDrop.IntoGroup when !string.IsNullOrEmpty(group):
                    client.Group = group;
                    int last = order.FindLastIndex(c => string.Equals(c.Group, group, StringComparison.OrdinalIgnoreCase));
                    order.Insert(last < 0 ? order.Count : last + 1, client);
                    break;
                case DeviceDrop.BeforeGroup when !string.IsNullOrEmpty(group):
                    client.Group = string.Empty;
                    int first = order.FindIndex(c => string.Equals(c.Group, group, StringComparison.OrdinalIgnoreCase));
                    order.Insert(first < 0 ? order.Count : first, client);
                    break;
                default:
                    client.Group = string.Empty;
                    order.Add(client);
                    break;
            }
            ApplyClientOrder(order);
            ApplyClientOrder(ClientDisplayOrder());
        }
        finally { _suspendClientNav = false; }
        RevealClientGroup(client);
        RebuildClientNav();
        SelectedClient = client;
        return true;
    }

    private void RevealClientGroup(ClientViewModel client)
    {
        if (client.Group.Length == 0) return;
        if (_clientGroups.TryGetValue(client.Group, out var group) && !group.IsExpanded) group.IsExpanded = true;
        else SetClientGroupCollapsed(client.Group, false);
    }

    private void OnClientsChangedForGroups(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var current = Clients.ToHashSet();
        foreach (var old in _groupClients.Except(current).ToArray())
        {
            old.PropertyChanged -= OnClientChangedForGroups;
            _groupClients.Remove(old);
        }
        foreach (var client in current.Except(_groupClients))
        {
            client.PropertyChanged += OnClientChangedForGroups;
            _groupClients.Add(client);
        }
        RebuildClientNav();
    }

    private void OnClientChangedForGroups(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClientViewModel.Group)) RebuildClientNav();
        else if (e.PropertyName == nameof(ClientViewModel.State)) UpdateClientGroupCounts();
    }

    private static void SetClientGroupCollapsed(string group, bool collapsed)
    {
        var list = UiLayout.Current.CollapsedClientGroups;
        bool changed = collapsed ? !list.Contains(group, StringComparer.OrdinalIgnoreCase)
            : list.RemoveAll(g => string.Equals(g, group, StringComparison.OrdinalIgnoreCase)) > 0;
        if (collapsed && changed) list.Add(group);
        if (changed) UiLayout.Save();
    }

    private void RebuildClientNav()
    {
        if (_suspendClientNav) return;
        var names = ClientGroupNames;
        foreach (var stale in _clientGroups.Keys.Except(names, StringComparer.OrdinalIgnoreCase).ToList()) _clientGroups.Remove(stale);
        var items = new List<object>();
        var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var client in Clients)
        {
            if (client.Group.Length == 0) { items.Add(client); continue; }
            if (!shown.Add(client.Group)) continue;
            var name = names.First(n => string.Equals(n, client.Group, StringComparison.OrdinalIgnoreCase));
            if (!_clientGroups.TryGetValue(name, out var group))
            {
                bool collapsed = UiLayout.Current.CollapsedClientGroups.Contains(name, StringComparer.OrdinalIgnoreCase);
                group = _clientGroups[name] = new DeviceGroupViewModel(name, !collapsed, g =>
                {
                    SetClientGroupCollapsed(g.Name, !g.IsExpanded);
                    RebuildClientNav();
                });
            }
            items.Add(group);
            if (group.IsExpanded) items.AddRange(ClientsIn(name));
        }
        if (!items.SequenceEqual(ClientNavItems))
        {
            _rebuildingClientNav = true;
            try
            {
                ClientNavItems.Clear();
                foreach (var item in items) ClientNavItems.Add(item);
            }
            finally { _rebuildingClientNav = false; }
            OnPropertyChanged(nameof(SelectedClientNavItem));
        }
        UpdateClientGroupCounts();
        OnPropertyChanged(nameof(ClientGroupNames));
    }

    private void UpdateClientGroupCounts()
    {
        foreach (var group in _clientGroups.Values)
        {
            var clients = ClientsIn(group.Name).ToList();
            group.Count = clients.Count;
            group.Running = clients.Count(c => c.Session.IsRunning);
        }
    }
}
