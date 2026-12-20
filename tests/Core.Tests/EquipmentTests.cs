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
    public void Outputs_are_shown_when_the_dashboard_includes_them()
    {
        var node = new EquipmentNode { Name = "Pump", Tags = [Input("PLC/Run"), Output("PLC/Running")] };

        var section = Assert.Single(EquipmentTree.PanelSections(node, includeOutputs: true));
        Assert.Equal(["PLC/Run", "PLC/Running"], section.Inputs.Select(t => t.Reference));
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
}
