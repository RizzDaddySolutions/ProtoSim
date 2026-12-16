using ProtoSim.Core.Data;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Core.Tests;

/// <summary>Tags with identical simulation settings must still produce different live values.</summary>
public sealed class SimulationSeedTests
{
    private static SimTag Tag(NamedTagStore store, string name, SimulationKind kind, string address = "")
    {
        address = address.Length > 0 ? address : name;
        var tag = new SimTag
        {
            Name = name, Address = address, DataType = TagDataType.Float64,
            Simulation = new SimulationSettings { Enabled = true, Kind = kind, Min = 0, Max = 100, Step = 1, IntervalMs = 10 },
        };
        tag.Binding = store.Bind(address + "#" + Guid.NewGuid(), TagDataType.Float64);
        return tag;
    }

    private static double[] Run(IReadOnlyList<SimTag> tags, double t)
    {
        foreach (var tag in tags) SimulationEngine.Step(tag, t);
        return tags.Select(x => (double)x.Binding!.Read()).ToArray();
    }

    [Theory]
    [InlineData(SimulationKind.Sine)]
    [InlineData(SimulationKind.Ramp)]
    [InlineData(SimulationKind.Triangle)]
    [InlineData(SimulationKind.Random)]
    [InlineData(SimulationKind.RandomWalk)]
    [InlineData(SimulationKind.Counter)]
    public void SameSettings_DifferentTags_GetDifferentValues(SimulationKind kind)
    {
        var store = new NamedTagStore();
        var tags = Enumerable.Range(1, 8).Select(i => Tag(store, $"Tag{i}", kind)).ToList();

        var values = Run(tags, 1.0);
        values = Run(tags, 2.0);

        Assert.True(values.Distinct().Count() >= 6, $"{kind}: {string.Join(", ", values)}");
    }

    [Fact]
    public void Square_And_Toggle_DoNotAllMoveTogether()
    {
        var store = new NamedTagStore();
        foreach (var kind in new[] { SimulationKind.Square, SimulationKind.Toggle })
        {
            var tags = Enumerable.Range(1, 16).Select(i => Tag(store, $"{kind}{i}", kind)).ToList();
            var values = Run(tags, 1.0);
            Assert.Contains(0.0, values);
            Assert.Contains(100.0 * (kind == SimulationKind.Square ? 1 : 0.01), values);
        }
    }

    [Fact]
    public void Seed_IsStableAcrossInstances_AndFollowsTheName()
    {
        var a = new SimTag { Name = "Pump1.Speed", Address = "HR:10" };
        var b = new SimTag { Name = "Pump1.Speed", Address = "HR:10" };
        Assert.Equal(a.Seed, b.Seed);
        Assert.Equal(SimTag.StableSeed("Pump1.Speed", "HR:10", 0), a.Seed); // not string.GetHashCode: same every run

        b.Name = "Pump2.Speed";
        Assert.NotEqual(a.Seed, b.Seed);
    }

    [Fact]
    public void Engine_SaltsTagsThatWouldCollide()
    {
        using var engine = new SimulationEngine();
        var a = new SimTag { Name = "Temp", Address = "HR:0" };
        var b = new SimTag { Name = "Temp", Address = "HR:0" }; // same tag on a copy of the device
        engine.Add(a);
        engine.Add(b);
        Assert.NotEqual(a.Seed, b.Seed);
        Assert.Equal(0, a.SeedSalt);
    }

    [Fact]
    public void RandomSequence_IsReproduciblePerTag()
    {
        var s1 = new NamedTagStore();
        var s2 = new NamedTagStore();
        var first = Tag(s1, "Flow", SimulationKind.Random);
        var second = Tag(s2, "Flow", SimulationKind.Random);
        for (int i = 0; i < 5; i++)
        {
            SimulationEngine.Step(first, i);
            SimulationEngine.Step(second, i);
            Assert.Equal(first.Binding!.Read(), second.Binding!.Read());
        }
    }
}
