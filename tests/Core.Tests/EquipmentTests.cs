using ProtoSim.Core.Equipment;

namespace ProtoSim.Core.Tests;

public class EquipmentTests
{
    private static EquipmentTag Input(string reference, string label = "") => new() { Reference = reference, Label = label };
    private static EquipmentTag Output(string reference) => new() { Reference = reference, Direction = EquipmentTagDirection.Output };

    [Fact]
    public void A_panel_has_the_nodes_inputs_and_leaves_outputs_out()
    {
        var node = new EquipmentNode
        {
            Name = "Pump",
            Tags = [Input("PLC/Run"), Input("PLC/Speed"), Input("PLC/Pressure"), Input("PLC/Flow"), Output("PLC/Running")],
        };

        var section = Assert.Single(EquipmentTree.PanelSections(node));
        Assert.Equal(string.Empty, section.Heading);
        Assert.Equal(["PLC/Run", "PLC/Speed", "PLC/Pressure", "PLC/Flow"], section.Inputs.Select(t => t.Reference));
    }

    [Fact]
    public void Nodes_below_get_a_section_each_headed_by_their_path()
    {
        var node = new EquipmentNode
        {
            Name = "Line 1",
            Children =
            [
                new() { Name = "Pump 1", Tags = [Output("PLC/P1.Running")], Children = [new() { Name = "Motor", Tags = [Input("PLC/P1.Speed")] }] },
                new() { Name = "Valve", Tags = [Input("PLC/V1.Open")] },
            ],
        };

        var sections = EquipmentTree.PanelSections(node);
        Assert.Equal(["Pump 1 / Motor", "Valve"], sections.Select(s => s.Heading));
    }

    [Fact]
    public void Inputs_show_their_label_or_the_tag_name()
    {
        Assert.Equal("Speed", EquipmentTree.InputLabel(Input("PLC/Speed"), "PLC/Speed"));
        Assert.Equal("Pump speed", EquipmentTree.InputLabel(Input("PLC/Speed", " Pump speed "), "PLC/Speed"));
    }

    [Fact]
    public void References_are_rewritten_and_orphan_panels_removed()
    {
        var child = new EquipmentNode { Name = "Motor", Tags = [Input("Old/Speed")] };
        var root = new EquipmentNode { Name = "Pump", Children = [child] };
        var dashboard = new Dashboard { Panels = [new() { NodeId = child.Id }, new() { NodeId = "gone" }] };

        EquipmentTree.RewriteReferences([root], r => r.StartsWith("Old/") ? "New/" + r[4..] : null);
        EquipmentTree.RemoveOrphanPanels([root], [dashboard]);

        Assert.Equal("New/Speed", child.Tags[0].Reference);
        Assert.Equal(child.Id, Assert.Single(dashboard.Panels).NodeId);
        Assert.Same(child, EquipmentTree.Find([root], child.Id));
    }

    [Fact]
    public void Attached_logic_is_cloned_and_missing_instances_dropped()
    {
        var child = new EquipmentNode { Name = "Motor", Logic = ["a", "gone"] };
        var root = new EquipmentNode { Name = "Pump", Logic = ["b", "b"], Children = [child] };

        var copy = root.Clone();
        EquipmentTree.RemoveMissingLogic([root], ["a", "b"]);

        Assert.Equal(["b"], root.Logic);
        Assert.Equal(["a"], child.Logic);
        Assert.Equal(["a", "gone"], copy.Children[0].Logic);
    }

    [Fact]
    public void Read_only_points_are_shown_only_when_the_dashboard_includes_them()
    {
        var node = new EquipmentNode { Name = "Pump", Tags = [Input("PLC/Run"), Input("PLC/Locked"), Output("PLC/Running")] };
        bool Writable(EquipmentTag t) => EquipmentTree.IsInput(t) && t.Reference != "PLC/Locked";

        var section = Assert.Single(EquipmentTree.PanelSections(node, writable: Writable));
        Assert.Equal(["PLC/Run"], section.Inputs.Select(t => t.Reference));
        section = Assert.Single(EquipmentTree.PanelSections(node, includeReadOnly: true, writable: Writable));
        Assert.Equal(["PLC/Run", "PLC/Locked", "PLC/Running"], section.Inputs.Select(t => t.Reference));
    }

    [Fact]
    public void Dashboards_saved_with_include_outputs_load_as_include_read_only_points()
    {
        var d = System.Text.Json.JsonSerializer.Deserialize<Dashboard>("""{"name":"D","includeOutputs":true}""", ProtoSim.Core.Project.ProjectSerializer.Options)!;
        Assert.True(d.IncludeReadOnly);
        Assert.DoesNotContain("includeOutputs", System.Text.Json.JsonSerializer.Serialize(d, ProtoSim.Core.Project.ProjectSerializer.Options));
        var (read, _) = EquipmentFiles.ReadDashboard([], "Dashboard,IncludeOutputs,Node,Order,Hidden\r\nOld,True,,,\r\n");
        Assert.True(read.IncludeReadOnly);
    }

    [Fact]
    public void Dropping_a_node_gives_each_node_with_tags_its_own_panel()
    {
        var motor = new EquipmentNode { Name = "Motor", Tags = [Input("PLC/Speed")] };
        var empty = new EquipmentNode { Name = "Frame" };
        var pump = new EquipmentNode { Name = "Pump", Tags = [Input("PLC/Run")], Children = [motor, empty] };
        var line = new EquipmentNode { Name = "Line", Children = [pump] };

        Assert.Equal([pump, motor], EquipmentTree.PanelNodes(line));
        Assert.Equal([empty], EquipmentTree.PanelNodes(empty));

        // The pump's panel leaves out the motor, which has a panel of its own.
        var section = Assert.Single(EquipmentTree.PanelSections(pump, ownPanels: new HashSet<string> { motor.Id }));
        Assert.Equal(["PLC/Run"], section.Inputs.Select(t => t.Reference));
    }

    [Fact]
    public void Tag_names_build_the_equipment_hierarchy()
    {
        var existing = new EquipmentNode { Name = "line1", Tags = [Input("PLC/Line1.Done")] };
        List<EquipmentNode> roots = [existing];

        var result = EquipmentTree.BuildFromTagNames(roots,
        [
            new("PLC/Line1.Pump1.Speed", "Line1.Pump1.Speed", EquipmentTagDirection.Input),
            new("PLC/Line1/Pump1/Running", "Line1/Pump1/Running", EquipmentTagDirection.Output),
            new("PLC/Line2.Mode", "Line2.Mode", EquipmentTagDirection.Input),
            new("PLC/Alarm", "Alarm", EquipmentTagDirection.Input),
            new("PLC/Line1.Done", "Line1.Done", EquipmentTagDirection.Input),
        ]);

        Assert.Equal(new EquipmentBuildResult(NodesAdded: 2, TagsAssigned: 3, WithoutPath: 1, AlreadyAssigned: 1), result);
        Assert.Equal(["line1", "Line2"], roots.Select(n => n.Name));
        var pump = Assert.Single(existing.Children);
        Assert.Equal("Pump1", pump.Name);
        Assert.Equal(["Speed", "Running"], pump.Tags.Select(t => t.Label));
        Assert.Equal(EquipmentTagDirection.Output, pump.Tags[1].Direction);
        Assert.Equal("PLC/Line2.Mode", Assert.Single(roots[1].Tags).Reference);
    }

    [Fact]
    public void Panels_leave_out_removed_items_and_keep_their_order()
    {
        var node = new EquipmentNode { Name = "Pump", Tags = [Input("PLC/A"), Input("PLC/B"), Input("PLC/C"), Input("PLC/D")] };
        var panel = new DashboardPanel { NodeId = node.Id, Hidden = ["plc/b"] };

        EquipmentTree.MoveItem(panel, ["PLC/A", "PLC/C", "PLC/D"], "PLC/D", "PLC/A", after: false);

        var section = Assert.Single(EquipmentTree.PanelSections(node, panel: panel));
        Assert.Equal(["PLC/D", "PLC/A", "PLC/C"], section.Inputs.Select(t => t.Reference));
    }

    [Fact]
    public void Panels_move_together_keeping_their_order()
    {
        List<string> list = ["a", "b", "c", "d", "e"];
        EquipmentTree.MoveTo(list, ["b", "d"], 5);
        Assert.Equal(["a", "c", "e", "b", "d"], list);
        EquipmentTree.MoveTo(list, ["b", "d"], 0);
        Assert.Equal(["b", "d", "a", "c", "e"], list);
        EquipmentTree.MoveTo(list, ["a"], 4);
        Assert.Equal(["b", "d", "c", "a", "e"], list);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_equipment_model_and_a_dashboard_round_trip_through_files(bool json)
    {
        var motor = new EquipmentNode { Name = "Motor, main", Tags = [Input("PLC/Speed", "Speed \"rpm\"")] };
        var pump = new EquipmentNode { Name = "Pump", Tags = [Output("PLC/Running")], Children = [motor, new() { Name = "Empty" }] };
        var dashboard = new Dashboard { Name = "Main", IncludeReadOnly = true, Panels = [new() { NodeId = motor.Id, Order = ["PLC/Speed"], Hidden = ["PLC/X"] }] };

        var equipmentText = EquipmentFiles.WriteEquipment([pump], json);
        var dashboardText = EquipmentFiles.WriteDashboard([pump], dashboard, json);

        List<EquipmentNode> roots = [];
        Assert.Equal(new EquipmentImportResult(3, 2, 0), EquipmentFiles.ReadEquipment(roots, equipmentText));
        Assert.Equal(new EquipmentImportResult(0, 0, 2), EquipmentFiles.ReadEquipment(roots, equipmentText));
        var copy = Assert.Single(roots);
        Assert.Equal(["Motor, main", "Empty"], copy.Children.Select(c => c.Name));
        Assert.Equal(EquipmentTagDirection.Output, copy.Tags[0].Direction);
        Assert.Equal("Speed \"rpm\"", copy.Children[0].Tags[0].Label);

        var (read, skipped) = EquipmentFiles.ReadDashboard(roots, dashboardText);
        Assert.Equal(0, skipped);
        Assert.Equal("Main", read.Name);
        Assert.True(read.IncludeReadOnly);
        var panel = Assert.Single(read.Panels);
        Assert.Equal(copy.Children[0].Id, panel.NodeId);
        Assert.Equal(["PLC/Speed"], panel.Order);
        Assert.Equal(["PLC/X"], panel.Hidden);
    }
}
