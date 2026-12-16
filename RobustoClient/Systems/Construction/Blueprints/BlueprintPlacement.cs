using Robust.Client.Placement;
using Robust.Shared.Enums;

namespace RobustoClient.Systems.Construction.Blueprints;

internal sealed class BlueprintPlacement
{
    private readonly Action<PlacementInformation, PlacementHijack> _begin;
    private readonly Func<bool> _active;
    private readonly Func<Direction> _direction;
    private readonly Func<PlacementHijack?> _hijack;
    public Action Clear { get; }
    public bool IsActive => _active();
    public Direction Direction => _direction();
    public BlueprintPlacementHijack? ActiveBlueprint => IsActive ? _hijack() as BlueprintPlacementHijack : null;

    internal BlueprintPlacement(object instance)
    {
        T Bind<T>(string name) where T : Delegate => instance.GetType().GetMethod(name,
            typeof(T).GetMethod("Invoke")!.GetParameters().Select(p => p.ParameterType).ToArray())
            ?.CreateDelegate<T>(instance) ?? throw new MissingMethodException(instance.GetType().FullName, name);

        _begin = Bind<Action<PlacementInformation, PlacementHijack>>("BeginPlacing");
        Clear = Bind<Action>("Clear");
        _active = Bind<Func<bool>>("get_IsActive");
        _direction = Bind<Func<Direction>>("get_Direction");
        _hijack = Bind<Func<PlacementHijack?>>("get_Hijack");
    }

    public static BlueprintPlacement? Resolve(IEntityManager entities)
    {
        var assembly = typeof(PlacementHijack).Assembly;
        object? instance = null;
        if (assembly.GetType("Robust.Client.Placement.PlacementSystem") is {} system)
            entities.EntitySysManager.TryGetEntitySystem(system, out instance);
        if (instance == null && assembly.GetType("Robust.Client.Placement.IPlacementManager") is {} legacy)
            IoCManager.Instance?.TryResolveType(legacy, out instance);
        if (instance == null) return null;
        try { return new BlueprintPlacement(instance); }
        catch (MissingMethodException) { return null; }
        catch (ArgumentException) { return null; }
    }

    public void Begin(PlacementHijack hijack) =>
        _begin(new PlacementInformation { IsTile = false, PlacementOption = "SnapgridCenter" }, hijack);
}