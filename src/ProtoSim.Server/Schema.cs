using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;
using ProtoSim.Runtime;

namespace ProtoSim.Server;

/// <summary>One editable settings property, described the way the desktop property grid shows it.</summary>
internal sealed class PropertySchemaDto
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Group { get; set; } = "General";
    public int Order { get; set; }
    /// <summary>bool, enum, multiline, integer, number or text.</summary>
    public string Kind { get; set; } = "text";
    public bool Nullable { get; set; }
    public List<string>? Choices { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
}

internal sealed class PluginSchemaDto
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string AddressHelp { get; set; } = string.Empty;
    public string DefaultTagAddress { get; set; } = string.Empty;
    public bool SupportsClient { get; set; }
    public bool SupportsWordOrder { get; set; }
    public bool SupportsWrites { get; set; }
    public bool SupportsBrowsing { get; set; }
    public bool ClientWriteAccessConfigurable { get; set; } = true;
    public List<PropertySchemaDto> ServerSettings { get; set; } = [];
    public List<PropertySchemaDto>? ClientSettings { get; set; }
    public JsonElement? DefaultClientSettings { get; set; }
}

internal sealed class SchemaDto
{
    public List<PluginSchemaDto> Plugins { get; set; } = [];
    public List<PropertySchemaDto> Faults { get; set; } = [];
    public List<string> DataTypes { get; set; } = [.. Enum.GetNames<TagDataType>()];
    public List<string> WordOrders { get; set; } = [.. Enum.GetNames<WordOrder>()];
    public List<string> SimulationKinds { get; set; } = [.. Enum.GetNames<SimulationKind>()];
    public int MinScanMs { get; set; } = LogicSetup.MinScanMs;
    public int MaxScanMs { get; set; } = LogicSetup.MaxScanMs;
    /// <summary>The scenario box's starting text and its Insert example text, as in the desktop app.</summary>
    public string ScenarioHelp { get; set; } = ScenarioScript.Help;
    public string ScenarioExample { get; set; } = ScenarioScript.Example;
}

internal sealed class PortSchemaDto
{
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = "Number";
    public string? FallbackParam { get; set; }
    public double Default { get; set; }
    public string Help { get; set; } = string.Empty;
}

internal sealed class ParamSchemaDto
{
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = "Number";
    public string Default { get; set; } = string.Empty;
    public string Help { get; set; } = string.Empty;
    public string[]? Choices { get; set; }
}

internal sealed class BlockSchemaDto
{
    public string Type { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<PortSchemaDto> Inputs { get; set; } = [];
    public List<PortSchemaDto> Outputs { get; set; } = [];
    public List<ParamSchemaDto> Parameters { get; set; } = [];
}

internal sealed class AreaInfoDto
{
    public string Name { get; set; } = string.Empty;
    public string ShortName { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public int Count { get; set; }
    public bool RemoteWritable { get; set; }
}

internal sealed class CredentialsInfoDto
{
    public bool RequiresAuthentication { get; set; }
    public string TokenUrl { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public int ActiveTokenCount { get; set; }
}

internal sealed class DatabaseInfoDto
{
    public string Path { get; set; } = string.Empty;
    public long Version { get; set; }
    public List<DatabaseCollectionInfo> Collections { get; set; } = [];
}

/// <summary>What a device can do beyond tags: register areas, API credentials and a document database.</summary>
internal sealed class DeviceCapabilitiesDto
{
    public List<AreaInfoDto> Areas { get; set; } = [];
    public CredentialsInfoDto? Credentials { get; set; }
    public DatabaseInfoDto? Database { get; set; }
    public ProgramInfoDto? Program { get; set; }
}

/// <summary>The device runs an imported PLC program (Program tab).</summary>
internal sealed class ProgramInfoDto
{
    public List<string> FileTypes { get; set; } = [];
    public string FileDescription { get; set; } = string.Empty;
}

/// <summary>Describes protocols, settings and logic blocks so the browser client can build the same editors as the desktop app.</summary>
internal static class Schema
{
    public static SchemaDto Build(PluginCatalog catalog)
    {
        var schema = new SchemaDto { Faults = Properties(typeof(FaultSettings)) };
        foreach (var plugin in catalog.Plugins)
        {
            var dto = new PluginSchemaDto
            {
                Id = plugin.Id,
                DisplayName = plugin.DisplayName,
                Description = plugin.Description,
                AddressHelp = plugin.AddressHelp,
                DefaultTagAddress = SafeDefaultAddress(plugin),
                SupportsClient = plugin.SupportsClient,
                SupportsWordOrder = plugin.SupportsWordOrder,
                SupportsWrites = plugin.SupportsLinkWrites,
                ServerSettings = Properties(plugin.ServerSettingsType),
            };
            if (plugin.SupportsClient && plugin.ClientSettingsType is { } clientType)
            {
                dto.ClientSettings = Properties(clientType);
                try
                {
                    var settings = plugin.CreateClientSettings();
                    dto.DefaultClientSettings = ProjectSerializer.ToElement(settings);
                    var client = plugin.CreateClient(settings, new ClientContext(new TrafficLog()));
                    dto.SupportsBrowsing = client is IProtocolTagBrowser;
                    dto.ClientWriteAccessConfigurable = client is not IProtocolTagAccess;
                    client.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException)
                {
                    // The plugin can't describe its client without a configuration; the editor still works without these hints.
                }
            }
            schema.Plugins.Add(dto);
        }
        return schema;
    }

    private static string SafeDefaultAddress(IProtocolPlugin plugin)
    {
        try { return plugin.DefaultTagAddress(1); }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException) { return string.Empty; }
    }

    /// <summary>The same properties, names, groups and order as the desktop property grid.</summary>
    internal static List<PropertySchemaDto> Properties(Type type)
    {
        var naming = ProjectSerializer.Options.PropertyNamingPolicy;
        return type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
            .Where(p => p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false)
            .Where(p => p.GetCustomAttribute<JsonIgnoreAttribute>() == null)
            .Select(p =>
            {
                var display = p.GetCustomAttribute<DisplayAttribute>();
                var underlying = System.Nullable.GetUnderlyingType(p.PropertyType);
                var t = underlying ?? p.PropertyType;
                var range = p.GetCustomAttribute<RangeAttribute>();
                var dto = new PropertySchemaDto
                {
                    Name = p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? naming?.ConvertName(p.Name) ?? p.Name,
                    DisplayName = display?.GetName() ?? SplitCamelCase(p.Name),
                    Description = display?.GetDescription() ?? string.Empty,
                    Group = display?.GetGroupName() ?? "General",
                    Order = display?.GetOrder() ?? 1000,
                    Nullable = underlying != null,
                    Kind = t == typeof(bool) ? "bool"
                        : t.IsEnum ? "enum"
                        : t == typeof(string) && p.GetCustomAttribute<DataTypeAttribute>()?.DataType == DataType.MultilineText ? "multiline"
                        : t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(uint) || t == typeof(ushort) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(ulong) ? "integer"
                        : t == typeof(double) || t == typeof(float) || t == typeof(decimal) ? "number"
                        : "text",
                    Choices = t.IsEnum ? [.. Enum.GetNames(t)] : null,
                };
                if (range != null)
                {
                    try
                    {
                        dto.Min = Convert.ToDouble(range.Minimum, System.Globalization.CultureInfo.InvariantCulture);
                        dto.Max = Convert.ToDouble(range.Maximum, System.Globalization.CultureInfo.InvariantCulture);
                    }
                    catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { }
                }
                return dto;
            })
            .OrderBy(p => p.Order)
            .ToList();
    }

    public static List<BlockSchemaDto> Blocks() => BlockLibrary.All.Select(b => new BlockSchemaDto
    {
        Type = b.Type,
        DisplayName = b.DisplayName,
        Category = b.Category,
        Description = b.Description,
        Inputs = b.Inputs.Select(Port).ToList(),
        Outputs = b.Outputs.Select(Port).ToList(),
        Parameters = b.Parameters.Select(p => new ParamSchemaDto { Name = p.Name, Kind = p.Kind.ToString(), Default = p.Default, Help = p.Help, Choices = p.Choices }).ToList(),
    }).ToList();

    private static PortSchemaDto Port(PortDef p) => new() { Name = p.Name, Kind = p.Kind.ToString(), FallbackParam = p.FallbackParam, Default = p.Default, Help = p.Help };

    public static DeviceCapabilitiesDto Capabilities(RuntimeDevice device)
    {
        var dto = new DeviceCapabilitiesDto
        {
            Areas = device.DataModel.Areas.Select(a => new AreaInfoDto
            {
                Name = a.Name, ShortName = a.ShortName, Kind = a.Kind.ToString(), Count = a.Count, RemoteWritable = a.IsRemoteWritable,
            }).ToList(),
        };
        if (device.DataModel is ICredentialProvider credentials)
        {
            dto.Credentials = new CredentialsInfoDto
            {
                RequiresAuthentication = credentials.RequiresAuthentication,
                TokenUrl = credentials.TokenUrl,
                BaseUrl = credentials.BaseUrl,
                ActiveTokenCount = credentials.ActiveTokenCount,
            };
        }
        if (device.DataModel is IJsonDatabaseHost database)
            dto.Database = new DatabaseInfoDto { Path = database.DatabasePath, Version = database.Version, Collections = [.. database.GetCollections()] };
        if (device.DataModel is IPlcProgramHost program)
            dto.Program = new ProgramInfoDto { FileTypes = [.. program.ProgramFileTypes], FileDescription = program.ProgramFileDescription };
        return dto;
    }

    private static string SplitCamelCase(string s) =>
        string.Concat(s.Select((c, i) => i > 0 && char.IsUpper(c) && !char.IsUpper(s[i - 1]) ? " " + c : c.ToString()));
}
