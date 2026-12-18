using ProtoSim.Core.Logic;
using ProtoSim.Core.Project;
using ProtoSim.Core.Simulation;
using ProtoSim.Runtime;

namespace ProtoSim.Server.Tests;

public sealed class RoutinePersistenceTests
{
    [Fact]
    public async Task ServerRetainsRoutineDefinitionsAcrossApplyAndReload()
    {
        var directory = Path.Combine(Path.GetTempPath(), "protosim-routines-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "project.psim");
        try
        {
            var template = new RoutineTemplate { Name = "Mixer", PluginId = "modbus-tcp", Parameters = [new LogicParameter { Name = "Unit" }] };
            var instance = new RoutineInstance { Name = "Mixer 2", TemplateId = template.Id, Arguments = { ["Unit"] = "2" } };
            await using (var runtime = new SimulatorRuntime(BuiltInPlugins.CreateCatalog(null, out _), path, directory))
            {
                await runtime.ReplaceAsync(new ProjectDocument { Routines = [template], RoutineInstances = [instance] });
                var document = await runtime.ToDocumentAsync();
                document.Routines[0].Name = "Updated";
                Assert.Equal("Mixer", Assert.Single((await runtime.ToDocumentAsync()).Routines).Name);
                await runtime.ApplyAsync(document);
                await runtime.SaveAsync();
            }
            await using var reloaded = new SimulatorRuntime(BuiltInPlugins.CreateCatalog(null, out _), path, directory);
            await reloaded.OpenAsync();
            var saved = await reloaded.ToDocumentAsync();
            Assert.Equal("Updated", Assert.Single(saved.Routines).Name);
            Assert.Equal("2", Assert.Single(saved.RoutineInstances).Arguments["Unit"]);
            Assert.Equal(template.Id, saved.RoutineInstances[0].TemplateId);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
