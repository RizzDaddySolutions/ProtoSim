using ProtoSim.Core.Data;

namespace ProtoSim.Core.Tests;

public sealed class ValueConverterTests
{
    [Fact]
    public void Float32Conversions_ReturnSingle()
    {
        Assert.IsType<float>(ValueConverter.Parse("110.96160125732422", TagDataType.Float32));
        Assert.IsType<float>(ValueConverter.FromDouble(110.96160125732422, TagDataType.Float32));
        Assert.IsType<float>(ValueConverter.Coerce(110.96160125732422, TagDataType.Float32));
        Assert.IsType<float>(ValueConverter.Coerce(null, TagDataType.Float32));
    }

    [Fact]
    public void Float64Conversions_ReturnDouble()
    {
        Assert.IsType<double>(ValueConverter.Parse("110.96160125732422", TagDataType.Float64));
        Assert.IsType<double>(ValueConverter.FromDouble(110.96160125732422, TagDataType.Float64));
        Assert.IsType<double>(ValueConverter.Coerce(110.96160125732422, TagDataType.Float64));
    }
}