using System.Text.Json;
using ProtoSim.Core.Data;
using ProtoSim.Core.Project;
using ProtoSim.Protocols.ModbusTcp;

namespace ProtoSim.ModbusTcp.Tests;

public class WordOrderSettingTests
{
    private static TagDocument Tag(TagDataType type, WordOrder order) => new() { Name = Guid.NewGuid().ToString(), Address = "HR:0", DataType = type, WordOrder = order };

    [Fact]
    public void Old_projects_take_the_order_most_multi_register_tags_used()
    {
        var settings = new ModbusServerSettings();
        var json = JsonDocument.Parse("""{ "port": 502 }""").RootElement;
        DeviceWordOrder.Migrate(settings, json,
        [
            Tag(TagDataType.Float32, WordOrder.CDAB),
            Tag(TagDataType.UInt32, WordOrder.CDAB),
            Tag(TagDataType.Int32, WordOrder.ABCD),
            Tag(TagDataType.UInt16, WordOrder.DCBA), // single register: doesn't count
            Tag(TagDataType.UInt16, WordOrder.DCBA),
        ]);
        Assert.Equal(WordOrder.CDAB, settings.WordOrder);
    }

    [Fact]
    public void Projects_with_the_setting_keep_it()
    {
        var settings = new ModbusServerSettings { WordOrder = WordOrder.BADC };
        var json = JsonDocument.Parse("""{ "port": 502, "wordOrder": "BADC" }""").RootElement;
        DeviceWordOrder.Migrate(settings, json, [Tag(TagDataType.Float32, WordOrder.CDAB)]);
        Assert.Equal(WordOrder.BADC, settings.WordOrder);
    }

    [Fact]
    public void Setting_round_trips_through_the_project_format()
    {
        var json = ProjectSerializer.ToElement(new ModbusServerSettings { WordOrder = WordOrder.DCBA });
        var back = (ModbusServerSettings)ProjectSerializer.FromElement(json, typeof(ModbusServerSettings))!;
        Assert.Equal(WordOrder.DCBA, back.WordOrder);
    }
}
