using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using RobustoClient.Systems.Construction.Blueprints;
using Xunit;

namespace RobustoClient.Tests.Systems.Construction;

public class PlacementCompatibilityTests
{
    [Fact]
    public void CanBindPlacementOperationsAndInspectDependenciesOnLoadedEngine()
    {
        var assembly = typeof(Robust.Client.Placement.PlacementHijack).Assembly;
        var type = assembly.GetType("Robust.Client.Placement.PlacementSystem")
            ?? assembly.GetType("Robust.Client.Placement.PlacementManager", throwOnError: true)!;
        var placement = new BlueprintPlacement(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type));
        Assert.False(placement.IsActive);
        Assert.Null(placement.ActiveBlueprint);
        foreach (var field in typeof(RobustaBlueprintManager).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
            Assert.NotNull(field.FieldType);
    }

    [Fact]
    public void ModCanLoadWithoutEitherVersionSpecificPlacementType()
    {
        using var file = File.OpenRead(typeof(RobustaBlueprintManager).Assembly.Location);
        using var image = new PEReader(file);
        var metadata = image.GetMetadataReader();
        var references = metadata.TypeReferences.Select(metadata.GetTypeReference)
            .Where(t => metadata.GetString(t.Namespace) == "Robust.Client.Placement")
            .Select(t => metadata.GetString(t.Name));
        Assert.DoesNotContain(references, name => name is "IPlacementManager" or "PlacementManager" or "PlacementSystem");
    }
}