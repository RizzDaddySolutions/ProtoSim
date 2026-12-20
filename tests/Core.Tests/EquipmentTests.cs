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
}
