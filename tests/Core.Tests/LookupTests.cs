using ProtoSim.Core.Data;
using ProtoSim.Core.Lookups;
using ProtoSim.Core.Project;
using ProtoSim.Core.Simulation;
using System.Text.Json;

namespace ProtoSim.Core.Tests;

public class LookupTests
{
    private static LookupTable Conditions(params string[] patterns) =>
        new() { Name = "Conditions", Patterns = [.. patterns], FirstNumber = 0, Values = ["High pressure", "Low flow", "Motor fault"] };

    private static SimTag Tag(string name, TagDataType type = TagDataType.String)
    {
        var store = new NamedTagStore();
        return new SimTag { Name = name, Address = name, DataType = type, Binding = store.Bind(name, type) };
    }

    [Theory]
    [InlineData("PMP-x.CNDx.DESC", "PMP-01.CND1.DESC", 1)]
    [InlineData("PMP-x.CNDx.DESC", "pmp-127.cnd16.desc", 16)]
    [InlineData("PMP-xx.CNDx.DESC", "PMP-1.CND2.DESC", 2)]
    [InlineData("PMP-##.CND#.DESC", "PMP-01.CND12.DESC", 12)]
    [InlineData("CNDx", "CND", null)]
    [InlineData("CNDx", "CND0", 0)]
    [InlineData("CNDx", "CND03", 3)]
    [InlineData("PMP-x.CNDx", "PMP-07.CND", null)] // the missing number is the condition's, not the pump's
    [InlineData("*.CNDx.DESC", "Site/PMP-01.CND13.DESC", 13)]
    [InlineData("*x", "CND12", 12)]
    [InlineData("*x", "CND", null)]
    [InlineData("*x*", "CND12.DESC", 12)]
    [InlineData("CND1x", "CND12", 12)]
    [InlineData("Mixerx.Max", "Mixer2.Max", 2)] // the x's in Mixer and Max are letters
    [InlineData("Mixerx.Max", "Mixer.Max", null)]
    [InlineData("Maxx", "Max12", 12)]
    [InlineData("PMP*.DESC", "PMP100.DESC", null)]
    [InlineData("Status", "Status", null)]
    [InlineData("CNDx", "CND99999999999", int.MaxValue)]
    public void Pattern_matches_and_picks_the_last_number(string pattern, string name, int? number)
    {
        Assert.True(new LookupPattern(pattern).Match(name, out var n));
        Assert.Equal(number, n);
    }

    [Theory]
    [InlineData("PMP-x.CNDx.DESC", "PMP-01.CND1.DESC.CV")]
    [InlineData("PMP-x.CNDx.DESC", "PMP-01.CND1xDESC")]
    [InlineData("CNDx", "CNDA")]
    [InlineData("CND#", "CNDx")]
    [InlineData("PMP-XX", "PMP-01")]
    public void Pattern_does_not_match(string pattern, string name) => Assert.False(new LookupPattern(pattern).Match(name, out _));

    [Fact]
    public void Tags_get_the_value_for_their_number_and_become_read_only()
    {
        var first = Tag("PMP-01.CND0.DESC");
        var second = Tag("PMP-02.CND1.DESC");
        first.Writable = true;
        Assert.True(first.Binding!.RemoteWritable);
        var set = new LookupSet([Conditions("PMP-xx.CNDx.DESC")]);
        set.Apply([first, second]);
        Assert.Equal("High pressure", first.Binding!.Read());
        Assert.Equal("Low flow", second.Binding!.Read());
        Assert.False(first.Binding.RemoteWritable);
        Assert.False(first.CanEditValue);
        Assert.Equal("Set by the lookup table 'Conditions'.", first.ReadOnlyReason);

        first.Binding.Write("something else");
        set.Apply([first]);
        Assert.Equal("High pressure", first.Binding.Read());

        LookupSet.Empty.Apply([first]); // the table was removed: the value stays, and can be changed again
        Assert.Equal("High pressure", first.Binding.Read());
        Assert.True(first.CanEditValue);
        Assert.True(first.Binding.RemoteWritable);
    }

    [Fact]
    public void Numbers_without_a_value_other_types_and_remote_sources_are_left_alone()
    {
        var beyond = Tag("CND3");
        var number = Tag("CND1", TagDataType.Int32);
        var remote = Tag("CND1");
        remote.ClientId = "client";
        var set = new LookupSet([Conditions("CNDx")]);
        set.Apply([beyond, number, remote]);
        Assert.All([beyond, number, remote], t => Assert.Null(t.Lookup));
        Assert.Equal(["No value for number 3", "Not a String tag", "Uses a remote tag"], set.Match([beyond, number, remote]).Select(m => m.Match!.Problem(m.Tag)));
    }

    [Fact]
    public void The_first_number_picks_the_first_value()
    {
        var table = Conditions("CNDx");
        table.FirstNumber = 5;
        SimTag[] tags = [Tag("CND4"), Tag("CND5"), Tag("CND7"), Tag("CND8"), Tag("CND")];
        new LookupSet([table]).Apply(tags);
        Assert.Equal([null, "High pressure", "Motor fault", null, "High pressure"], tags.Select(t => t.Lookup?.Value));
    }

    [Fact]
    public void Without_numbers_the_tags_take_the_values_in_order()
    {
        var table = Conditions("CND*");
        table.Numbered = false;
        SimTag[] tags = [Tag("CND9"), Tag("CND2", TagDataType.Int32), Tag("Other"), Tag("CND.A"), Tag("CND1"), Tag("CND")];
        var set = new LookupSet([table]);
        set.Apply(tags);
        Assert.Equal(["High pressure", null, null, "Low flow", "Motor fault", null], tags.Select(t => t.Lookup?.Value));
        Assert.Equal("No value left in the list", set.Match(tags).Last().Match!.Problem(tags[^1]));
        set.Apply(tags.Skip(3)); // a tag was removed: the ones after it move up
        Assert.Equal("High pressure", tags[3].Binding!.Read());
    }

    [Fact]
    public void Renaming_a_tag_changes_its_value_and_the_first_table_wins()
    {
        var tag = Tag("CND");
        var set = new LookupSet([Conditions("CNDx"), new LookupTable { Name = "Other", Patterns = ["*x"], FirstNumber = 0, Values = ["Other 0", "Other 1"] }]);
        set.Apply([tag]);
        Assert.Equal("High pressure", tag.Binding!.Read());
        tag.Name = "CND2";
        set.Apply([tag]);
        Assert.Equal("Motor fault", tag.Binding.Read());
        tag.Name = "ALM1";
        set.Apply([tag]);
        Assert.Equal("Other 1", tag.Binding.Read());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Files_round_trip(bool json)
    {
        var tables = new List<LookupTable>
        {
            new() { Name = "Conditions, all", Patterns = ["PMP-xx.CNDx.DESC", "PMP-xx.CNDxx.DESC"], Values = ["High \"HH\" pressure", "", "Größe, 5 °C"] },
            new() { Name = "Empty", Patterns = ["A"] },
            new() { Name = "In order", Patterns = ["B*"], Numbered = false, FirstNumber = 0, Values = ["", "Two", ""] },
        };
        var read = LookupFiles.Read(LookupFiles.Write(tables, json));
        Assert.Equal(tables.Select(t => t.Name), read.Select(t => t.Name));
        Assert.Equal(tables[0].Patterns, read[0].Patterns);
        Assert.Equal(tables[0].Values, read[0].Values);
        Assert.Empty(read[1].Values);
        Assert.Equal(1, read[0].FirstNumber);
        Assert.False(read[2].Numbered);
        Assert.Equal(tables[2].Values, read[2].Values);
    }

    [Fact]
    public void Simple_csv_needs_only_pattern_and_value_and_numbers_may_be_out_of_order()
    {
        var simple = Assert.Single(LookupFiles.Read("pattern,value\nCNDx,First\nCNDx,Second\n"));
        Assert.Equal("CNDx", simple.Name);
        Assert.Equal(["First", "Second"], simple.Values);
        Assert.True(simple.Numbered);
        Assert.Equal(0, simple.FirstNumber);
        Assert.Equal(7, Assert.Single(LookupFiles.Read("Pattern,Number,Value\nCNDx,8,Second\nCNDx,7,First\n")).FirstNumber);
        var numbered = Assert.Single(LookupFiles.Read("Table,Pattern,Number,Value\nT,CNDx,2,Third\nT,,0,First\n"));
        Assert.Equal(["CNDx"], numbered.Patterns);
        Assert.Equal(["First", "", "Third"], numbered.Values);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("Name,Text\nA,B")]
    [InlineData("Pattern,Number,Value\nCNDx,-1,Minus")]
    [InlineData("Pattern,Numbered,Value\nCNDx,maybe,A")]
    [InlineData("Pattern,Number,Value\nCNDx,0,A\nCNDx,99999,B")]
    [InlineData("[{\"name\":\"a\",\"firstNumber\":-1}]")]
    [InlineData("[{\"values\":[\"a\"]}]")]
    [InlineData("[{\"name\":\"a\",\"values\":[1]}]")]
    public void Bad_files_are_refused(string text) => Assert.Throws<InvalidDataException>(() => LookupFiles.Read(text));

    [Fact]
    public void Import_replaces_tables_with_the_same_name()
    {
        var tables = new List<LookupTable> { Conditions("CNDx") };
        var id = tables[0].Id;
        var result = LookupFiles.Merge(tables, LookupFiles.Read("Table,Pattern,Value\nconditions,ALMx,One\nNew,Bx,Two\n"));
        Assert.Equal(new LookupImportResult(1, 1), result);
        Assert.Equal(id, tables[0].Id);
        Assert.Equal(["ALMx"], tables[0].Patterns);
        Assert.Equal(["One"], tables[0].Values);
        Assert.Equal(2, tables.Count);
    }

    [Fact]
    public void Project_files_keep_lookup_tables_and_older_files_have_none()
    {
        var doc = new ProjectDocument { LookupTables = [Conditions("CNDx")] };
        var json = JsonSerializer.Serialize(doc, ProjectSerializer.Options);
        var read = JsonSerializer.Deserialize<ProjectDocument>(json, ProjectSerializer.Options)!;
        Assert.Equal(doc.LookupTables[0].Values, Assert.Single(read.LookupTables).Values);
        Assert.Equal(0, read.LookupTables[0].FirstNumber);
        var older = JsonSerializer.Deserialize<LookupTable>("{\"name\":\"Old\"}", ProjectSerializer.Options)!;
        Assert.Equal((true, 1), (older.Numbered, older.FirstNumber)); // saved before the first number could be chosen
        Assert.Empty(JsonSerializer.Deserialize<ProjectDocument>("{}", ProjectSerializer.Options)!.LookupTables);
    }
}
