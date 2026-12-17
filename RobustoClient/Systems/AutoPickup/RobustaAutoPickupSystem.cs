using System;
using System.Collections.Generic;
using Content.Shared.GameTicking;
using Content.Shared.Hands;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Input;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Storage;
using Content.Shared.Tag;
using Content.Shared.Whitelist;
using Content.Shared.Wieldable.Components;
using Robust.Client.GameObjects;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using RobustoClient.Systems.Abstract;
using RobustoClient.Systems.PlayerState;

namespace RobustoClient.Systems.AutoPickup;

/// <summary>
/// Grabs qualifying items the moment they become reachable, and makes room for them when the hands are
/// full. 
/// </summary>
public sealed partial class RobustaAutoPickupSystem : EntitySystem
{
    [Dependency] private readonly IPlayerManager _player = default!;
    [Dependency] private readonly IInputManager _input = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly InventorySystem _inventory = default!;
    [Dependency] private readonly ItemUtilitySystem _itemUtil = default!;
    [Dependency] private readonly PlayerStateUtility _playerState = default!;
    [Dependency] private readonly TagSystem _tag = default!;
    [Dependency] private readonly EntityWhitelistSystem _whitelist = default!;
    [Dependency] private readonly RobustaSyndicateDetectorSystem _syndicate = default!;
    [Dependency] private readonly RobustaAimSystem _aim = default!;
    [Dependency] private readonly RobustaInventoryViewerSystem _inventoryViewer = default!;
    [Dependency] private readonly EntityLookupSystem _lookup = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedContainerSystem _container = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    private const string MagazineSlot = "gun_magazine";
    private const string ChamberSlot = "gun_chamber";
    private const float PickupRange = SharedInteractionSystem.InteractionRange;

    // Prediction applies the step locally, so the next check waits for it.
    private const float StageDelay = 0.05f;

    private const float ScanInterval = 0.1f;

    // Grabs inside this window are follow-ups of one burst and wait the interval instead of First Pickup Delay.
    private const float FirstPickupGap = 3f;

    private static readonly string[] StowSlots = ["back", "belt", "pocket1", "pocket2", "pocket3", "pocket4"];

    // Reused, the scan runs on the frame path.
    private readonly HashSet<EntityUid> _nearby = new();

    private readonly Dictionary<EntityUid, TimeSpan> _selfDropped = new();

    private EntityUid? _grabTarget;
    private bool _grabMaySwap;
    private GrabStage _stage;
    private float _stageTimer;
    private int _stowStep;

    private EntityUid? _displaceTarget;
    private EntityUid? _displaceThenGrab;
    private bool _displaceAttempted;

    private TimeSpan _lastPickupAt = TimeSpan.MinValue;
    private TimeSpan? _firstPickupSeenAt;

    private bool _scanRan;

    private TimeSpan _nextPickupAt;
    private TimeSpan _nextScanAt;

    private enum GrabStage
    {
        SelectHand,
        MakeRoom,
        Stow
    }

    private enum HandState
    {
        Empty,
        Blocked,
        Full
    }

    public override void Initialize()
    {
        base.Initialize();
        // A fork may already own the exclusive directed subscriptions on HandsComponent.
        SubscribeLocalEvent<EntRemovedFromContainerMessage>(OnHandEmptied);
        SubscribeLocalEvent<EntInsertedIntoContainerMessage>(OnHandFilled);
        SubscribeNetworkEvent<RoundRestartCleanupEvent>(_ => Reset());
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        if (!RobustaConfig.AutoPickup.Enabled ||
            _player.LocalSession?.AttachedEntity is not { } local ||
            !TryComp<HandsComponent>(local, out var hands))
        {
            Reset();
            return;
        }

        // AutoConstruct, AutoReload and AutoHack all move items through the same hands. Stepping on
        // their drops would fight them for the same slots.
        if (_itemUtil.IsBusy)
            return;

        UpdateWatch();

        // A swap drops the weakest carried item first, so the normal path grabs the better one into a
        // free hand. No second state machine needed.
        if (_displaceTarget != null)
        {
            AdvanceDisplace(frameTime, local, hands);
            return;
        }

        if (_grabTarget != null)
        {
            AdvanceGrab(frameTime, local, hands);
            return;
        }

        if (_timing.CurTime < _nextPickupAt)
            return;

        _scanRan = false;
        bool found = TrySelectTarget(local, out var target, out bool maySwap, out var displace);

        if (!found)
        {
            if (_scanRan)
                _firstPickupSeenAt = null;
            return;
        }

        // First Pickup Delay applies only to the first grab.
        if (IsFirstPickupOfBurst(_lastPickupAt, _timing.CurTime, FirstPickupGap))
        {
            _firstPickupSeenAt ??= _timing.CurTime;

            float firstDelay = RobustaConfig.AutoPickup.FirstPickupDelay;
            if (firstDelay > 0f && _timing.CurTime < _firstPickupSeenAt.Value + TimeSpan.FromSeconds(firstDelay))
                return;
        }
        else
        {
            _firstPickupSeenAt = null;
        }

        if (displace is { } displaced)
        {
            _displaceTarget = displaced;
            _displaceThenGrab = target;
            _displaceAttempted = false;
            _stageTimer = 0f;
            AdvanceDisplace(frameTime, local, hands);
            return;
        }

        _grabTarget = target;
        _grabMaySwap = maySwap;
        _stage = GrabStage.SelectHand;
        _stageTimer = 0f;
        _stowStep = 0;

        // The first stage runs now.
        AdvanceSelectHand(local, hands);
    }

    // Frees the hand holding the item a swap displaces.
    private void AdvanceDisplace(float frameTime, EntityUid local, HandsComponent hands)
    {
        if (_displaceTarget is not { } displaced || !Exists(displaced))
        {
            EndDisplace();
            return;
        }

        if (!_displaceAttempted)
        {
            _displaceAttempted = true;
            _nextSwapAt = _timing.CurTime + TimeSpan.FromSeconds(SwapInterval);
            _stowStep = 0;

            if (!_itemUtil.TryEquipByPredicate(uid => uid == displaced, "displace"))
                EndDisplace();

            return;
        }

        // The fetch is a queued sequence, so the hand only holds the displaced item once the utility is
        // idle. The frame loop already returns early while it is busy, so this is only a safety net.
        if (_itemUtil.IsBusy)
            return;

        _stageTimer += frameTime;
        if (_stageTimer < StageDelay)
            return;

        // Each stow step gets its own delay, so prediction can apply one before the next reads the hand.
        _stageTimer = 0f;

        var active = _hands.GetActiveHand(local);
        if (active == null || _itemUtil.GetHeldInHand(local, hands, active) != displaced)
        {
            EndDisplace();
            return;
        }

        // Store it before dropping: a swap should not litter the floor when there is room.
        if (TryStowOrDrop(local, displaced))
            return;

        EndDisplace();
    }

    // The displaced item is usually stored, so it is still carried and the scan would swap it again
    // instead of taking what it made room for.
    private void EndDisplace()
    {
        _displaceTarget = null;
        _displaceAttempted = false;
        _stageTimer = 0f;
        _stowStep = 0;

        if (_displaceThenGrab is { } target)
        {
            _displaceThenGrab = null;
            _nextPickupAt = TimeSpan.Zero;

            if (Exists(target))
            {
                _grabTarget = target;
                _grabMaySwap = true;

                // The hand that held the displaced item is free now, so the first stow step is the only wait.
                _stage = GrabStage.SelectHand;
                return;
            }
        }

        _nextPickupAt = TimeSpan.Zero;
    }

    private void AdvanceGrab(float frameTime, EntityUid local, HandsComponent hands)
    {
        if (_grabTarget is not { } target || !Exists(target))
        {
            EndGrab();
            return;
        }

        _stageTimer += frameTime;
        if (_stageTimer < StageDelay)
            return;

        _stageTimer = 0f;

        switch (_stage)
        {
            case GrabStage.SelectHand:
                AdvanceSelectHand(local, hands);
                break;

            case GrabStage.MakeRoom:
                AdvanceMakeRoom(local, hands);
                break;

            case GrabStage.Stow:
                AdvanceStow(local, hands);
                break;
        }
    }

    private void AdvanceSelectHand(EntityUid local, HandsComponent hands)
    {
        var active = _hands.GetActiveHand(local);

        if (active != null && HandStateOf(local, hands, active) == HandState.Empty)
        {
            ClickNow(local);
            return;
        }

        foreach (var hand in hands.Hands.Keys)
        {
            if (HandStateOf(local, hands, hand) != HandState.Empty)
                continue;

            // Handled on both sides, so the active hand is already this one by the next stage.
            RaisePredictiveEvent(new RequestSetHandEvent(hand));
            _stage = GrabStage.SelectHand;
            return;
        }

        // Every hand is occupied. Swapping is what Priority buys.
        if (!_grabMaySwap)
        {
            EndGrab();
            return;
        }

        _stage = GrabStage.MakeRoom;
        _stowStep = 0;
    }

    private void AdvanceMakeRoom(EntityUid local, HandsComponent hands)
    {
        var active = _hands.GetActiveHand(local);
        if (active == null)
        {
            EndGrab();
            return;
        }

        if (HandStateOf(local, hands, active) == HandState.Empty)
        {
            ClickNow(local);
            return;
        }

        var held = _itemUtil.GetHeldInHand(local, hands, active);

        // A virtual item cannot be stowed: it is a pull or the second hand of a wield, and it goes away
        // by releasing the pull or unwielding the item in the other hand.
        if (held is { } virtualItem && HasComp<VirtualItemComponent>(virtualItem))
        {
            // The pull occupies a hand through a virtual item, so the hand only frees up once the pull is gone.
            if (TryComp<PullerComponent>(local, out var puller) && puller.Pulling != null)
            {
                SendInput(local, ContentKeyFunctions.ReleasePulledObject);
                return;
            }

            if (TryUnwieldAny(local))
                return;

            EndGrab();
            return;
        }

        if (held is not { } item)
        {
            ClickNow(local);
            return;
        }

        // A wielded item keeps a second hand occupied, so it has to come out of the wield first.
        if (TryComp<WieldableComponent>(item, out var wieldable) && wieldable.Wielded)
        {
            RaisePredictiveEvent(new RequestUseInHandEvent());
            return;
        }

        if (TryStowOrDrop(local, item))
            return;

        EndGrab(immediate: true);
    }

    // The wieldable is the item in the real hand, not the virtual item that occupies the second one.
    private bool TryUnwieldAny(EntityUid local)
    {
        foreach (var held in _itemUtil.EnumerateHeld(local))
        {
            if (!TryComp<WieldableComponent>(held, out var wieldable) || !wieldable.Wielded)
                continue;

            RaisePredictiveEvent(new RequestUseInHandEvent());
            return true;
        }

        return false;
    }

    // Runs in the same frame the hand became free.
    private void ClickNow(EntityUid local)
    {
        if (_grabTarget is not { } target || !Exists(target))
        {
            EndGrab();
            return;
        }

        _itemUtil.ClickEntity(local, target);

        // A category marked Instant Store is never wanted in a hand
        if (ShouldInstantStore(target))
        {
            _stage = GrabStage.Stow;
            _stowStep = 0;
            return;
        }

        EndGrab();
    }

    // One classification per grab, and grabs are rate limited, so the prototype resolution behind it is
    // not on a hot path.
    private bool ShouldInstantStore(EntityUid item)
    {
        if (Categorize(item) is not var (category, _))
            return false;

        return RobustaConfig.AutoPickup.For(category).InstantStore;
    }

    // When no category opts out, Locked stays fully exclusive and the general scan is skipped.
    private static bool AnyCategoryIgnoresLocked()
    {
        var settings = RobustaConfig.AutoPickup;

        foreach (var category in AllCategories)
        {
            if (settings.For(category).IgnoreLocked)
                return true;
        }

        return false;
    }

    private void AdvanceStow(EntityUid local, HandsComponent hands)
    {
        var active = _hands.GetActiveHand(local);
        if (active == null || HandStateOf(local, hands, active) == HandState.Empty)
        {
            EndGrab();
            return;
        }

        if (_itemUtil.GetHeldInHand(local, hands, active) is not { } item)
        {
            EndGrab();
            return;
        }

        if (TryStowOrDrop(local, item))
            return;

        EndGrab(immediate: true);
    }

    // Walks eligible stow slots (inserting into storage via ClickEntity so empty-hand latency cannot
    // unequip worn gear, or equipping into empty slots) and drops the item once every slot fails.
    private bool TryStowOrDrop(EntityUid local, EntityUid item)
    {
        while (_stowStep < StowSlots.Length)
        {
            var slot = StowSlots[_stowStep++];
            if (!_inventory.TryGetSlotEntity(local, slot, out var existing))
                continue;

            if (existing == null)
            {
                RaisePredictiveEvent(new UseSlotNetworkMessage(slot));
                return true;
            }

            if (HasComp<StorageComponent>(existing.Value))
            {
                _itemUtil.ClickEntity(local, existing.Value);
                return true;
            }
        }

        // Record before SendInput because Drop synchronously triggers OnHandEmptied.
        _selfDropped[item] = _timing.CurTime + HeldExclusion;
        SendInput(local, ContentKeyFunctions.Drop);
        return false;
    }

    // Skip the pickup interval. Used after making room, where the wait would be pure latency.
    private void EndGrab(bool immediate = false)
    {
        _grabTarget = null;
        _grabMaySwap = false;
        _stage = GrabStage.SelectHand;
        _stageTimer = 0f;
        _stowStep = 0;
        _lastPickupAt = _timing.CurTime;

        // The first grab is instant
        var settings = RobustaConfig.AutoPickup;
        _nextPickupAt = immediate
            ? TimeSpan.Zero
            : _timing.CurTime + TimeSpan.FromSeconds(
                JitteredInterval(settings.PickupInterval, settings.IntervalNoise, _random.NextFloat()));
    }

    private void Reset()
    {
        _grabTarget = null;
        _grabMaySwap = false;
        _stage = GrabStage.SelectHand;
        _stageTimer = 0f;
        _stowStep = 0;
        _displaceTarget = null;
        _displaceThenGrab = null;
        _displaceAttempted = false;
        _nextSwapAt = TimeSpan.Zero;
        _nextPickupAt = TimeSpan.Zero;
        _nextScanAt = TimeSpan.Zero;
        _nextLockedRefreshAt = TimeSpan.Zero;
        _lastPickupAt = TimeSpan.MinValue;
        _firstPickupSeenAt = null;
        _scanRan = false;
        _carried.Clear();
        _carriedUids.Clear();
        _lockedScanUids.Clear();
        _scanSeen.Clear();
        _sources.Clear();
        _expired.Clear();
        _lockedPlayer = null;
        _lockedItems.Clear();
        _heldItems.Clear();
        _selfDropped.Clear();
    }

    private HandState HandStateOf(EntityUid player, HandsComponent hands, string hand)
    {
        if (_itemUtil.GetHeldInHand(player, hands, hand) is not { } item)
            return HandState.Empty;

        return HasComp<VirtualItemComponent>(item) ? HandState.Blocked : HandState.Full;
    }

    private void SendInput(EntityUid local, BoundKeyFunction function)
    {
        if (_player.LocalSession is not { } session)
            return;

        var coords = Transform(local).Coordinates;
        var message = new FullInputCmdMessage(
            _timing.CurTick,
            _timing.TickFraction,
            _input.NetworkBindMap.KeyFunctionID(function),
            BoundKeyState.Down,
            GetNetCoordinates(coords),
            ScreenCoordinates.Invalid,
            GetNetEntity(local));

        EntityManager.System<InputSystem>().HandleInputCommand(session, function, message);
    }

    private bool IsSelfDropped(EntityUid item)
    {
        if (!_selfDropped.TryGetValue(item, out var until))
            return false;

        if (_timing.CurTime < until)
            return true;

        _selfDropped.Remove(item);
        return false;
    }
}
