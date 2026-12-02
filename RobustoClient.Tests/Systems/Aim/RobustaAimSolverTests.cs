using System;
using System.Numerics;
using FluentAssertions;
using RobustoClient.Patches;
using RobustoClient.Systems;
using RobustoClient.Systems.Aim;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Xunit;

namespace RobustoClient.Tests.Systems.Aim;

public class RobustaAimSolverTests
{
    private const float BulletSpeed = 40f;

    [Fact]
    public void StationaryTarget_NeedsNoLead()
    {
        var solved = RobustaAimSolver.TrySolveFlightTime(new Vector2(10f, 0f), Vector2.Zero, BulletSpeed, out var flightTime);

        solved.Should().BeTrue();
        flightTime.Should().BeApproximately(0.25f, 0.001f);
        RobustaAimSolver.LeadOffset(Vector2.Zero, flightTime, 1f).Should().Be(Vector2.Zero);
    }

    [Fact]
    public void PerpendicularStrafe_LeadPointMatchesTheRealIntercept()
    {
        var targetPos = new Vector2(10f, 0f);
        var targetVel = new Vector2(0f, 4f);

        RobustaAimSolver.TrySolveFlightTime(targetPos, targetVel, BulletSpeed, out var flightTime)
            .Should().BeTrue();

        var lead = RobustaAimSolver.LeadOffset(targetVel, flightTime, 1f);
        var aimPoint = targetPos + lead;

        // Where the bullet actually is once it has flown the solved time.
        var direction = Vector2.Normalize(aimPoint);
        var bulletPos = direction * BulletSpeed * flightTime;

        // Where the target actually is after the same time.
        var targetAtImpact = targetPos + targetVel * flightTime;

        (bulletPos - targetAtImpact).Length().Should().BeLessThan(0.01f);
    }

    [Fact]
    public void TargetMovingTowardsShooter_StillIntercepts()
    {
        var targetPos = new Vector2(10f, 0f);
        var targetVel = new Vector2(-3f, 0f);

        RobustaAimSolver.TrySolveFlightTime(targetPos, targetVel, BulletSpeed, out var flightTime)
            .Should().BeTrue();

        var aimPoint = targetPos + RobustaAimSolver.LeadOffset(targetVel, flightTime, 1f);
        var bulletPos = Vector2.Normalize(aimPoint) * BulletSpeed * flightTime;

        (bulletPos - (targetPos + targetVel * flightTime)).Length().Should().BeLessThan(0.01f);
    }

    [Fact]
    public void TargetOutrunningTheProjectile_FallsBackToStraightLineTime()
    {
        var solved = RobustaAimSolver.TrySolveFlightTime(
            new Vector2(10f, 0f),
            new Vector2(60f, 0f),
            BulletSpeed,
            out var flightTime);

        solved.Should().BeFalse();
        flightTime.Should().BeApproximately(10f / BulletSpeed, 0.001f);
        float.IsFinite(flightTime).Should().BeTrue();
    }

    [Fact]
    public void ZeroSpeed_ProducesNoFlightTime()
    {
        RobustaAimSolver.TrySolveFlightTime(new Vector2(10f, 0f), new Vector2(0f, 4f), 0f, out var flightTime)
            .Should().BeTrue();

        flightTime.Should().Be(0f);
    }

    [Fact]
    public void LeadOffset_ScalesWithDamping()
    {
        var relVel = new Vector2(0f, 4f);

        RobustaAimSolver.LeadOffset(relVel, 0.25f, 1f).Y.Should().BeApproximately(1f, 0.001f);
        RobustaAimSolver.LeadOffset(relVel, 0.25f, 0.5f).Y.Should().BeApproximately(0.5f, 0.001f);
        RobustaAimSolver.LeadOffset(relVel, 0.25f, 0f).Should().Be(Vector2.Zero);
    }

    [Fact]
    public void ToLocalOffset_RoundTripsThroughTheTargetRotation()
    {
        var worldOffset = new Vector2(1.5f, -0.75f);
        var targetRot = new Angle(MathF.PI / 2f);

        var local = RobustaAimSolver.ToLocalOffset(worldOffset, targetRot);
        var recovered = targetRot.RotateVec(local);

        recovered.X.Should().BeApproximately(worldOffset.X, 0.0001f);
        recovered.Y.Should().BeApproximately(worldOffset.Y, 0.0001f);
    }

    [Fact]
    public void LeadDamping_KeepsFullLeadForAStraightRunner()
    {
        var damping = 1f;
        var velocity = new Vector2(0f, 4f);

        for (var i = 0; i < 20; i++)
            damping = RobustaAimSolver.LeadDamping(velocity, velocity, damping);

        damping.Should().BeApproximately(1f, 0.01f);
    }

    [Fact]
    public void LeadDamping_DropsForATargetThatReverses()
    {
        var damping = 1f;
        var velocity = new Vector2(0f, 4f);

        for (var i = 0; i < 20; i++)
        {
            var reversed = -velocity;
            damping = RobustaAimSolver.LeadDamping(reversed, velocity, damping);
            velocity = reversed;
        }

        damping.Should().BeLessThan(0.3f);
    }

    [Fact]
    public void FirstVisibleSample_PrefersTheCentreAndSkipsOccludedSamples()
    {
        Span<Vector2> samples = stackalloc Vector2[3];
        samples[0] = Vector2.Zero;
        samples[1] = new Vector2(0f, 0.2f);
        samples[2] = new Vector2(0f, -0.2f);

        RobustaAimSolver.FirstVisibleSample(samples, _ => true).Should().Be(0);

        RobustaAimSolver.FirstVisibleSample(samples, sample => sample.Y > 0f).Should().Be(1);

        RobustaAimSolver.FirstVisibleSample(samples, _ => false).Should().Be(-1);
    }

    [Fact]
    public void TryBuildRay_ProducesAUnitDirectionAndTheSegmentLength()
    {
        var from = new Vector2(1f, 2f);
        var to = new Vector2(9f, 6f);

        RobustaAimSolver.TryBuildRay(from, to, 66, out var ray, out var length)
            .Should().BeTrue();

        // A scaled direction silently disables the raycast's maxLength cutoff, which was what made
        // geometry behind the target count as a blocker.
        ray.Direction.Length().Should().BeApproximately(1f, 0.0001f);
        length.Should().BeApproximately(Vector2.Distance(from, to), 0.0001f);
        ray.CollisionMask.Should().Be(66);
    }

    [Fact]
    public void TryBuildRay_RejectsDegenerateSegments()
    {
        RobustaAimSolver.TryBuildRay(Vector2.One, Vector2.One, 66, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void ExtendAlongRay_PushesThePointOutToTheRangeOnTheSameBearing()
    {
        var origin = new Vector2(1f, 1f);
        var intercept = new Vector2(4f, 5f);

        var extended = RobustaAimSolver.ExtendAlongRay(origin, intercept, 8f);

        // Same bearing, so the path still crosses the intercept, but at the full throw range.
        Vector2.Distance(origin, extended).Should().BeApproximately(8f, 0.001f);
        Vector2.Normalize(extended - origin).Should().Be(Vector2.Normalize(intercept - origin));
    }

    [Fact]
    public void ExtendAlongRay_LeavesAPointAlreadyAtOrPastTheRange()
    {
        var origin = Vector2.Zero;

        // Past the range: the throw is already clamped, so extending would only move the aim off the target.
        RobustaAimSolver.ExtendAlongRay(origin, new Vector2(10f, 0f), 8f).Should().Be(new Vector2(10f, 0f));

        // Exactly at the range: nothing to gain.
        RobustaAimSolver.ExtendAlongRay(origin, new Vector2(8f, 0f), 8f).Should().Be(new Vector2(8f, 0f));
    }

    [Fact]
    public void ExtendAlongRay_LeavesADegeneratePointAlone()
    {
        // A target standing on the shooter has no bearing to extend along.
        RobustaAimSolver.ExtendAlongRay(Vector2.One, Vector2.One, 8f).Should().Be(Vector2.One);
    }

    // --- Slip placement ---

    private const float ThrowSpeed = 11f;
    private const float ThrowRange = 8f;
    private const float TriggerSpeed = 3.5f;
    private const float MinLead = 1f;
    private const float TickLead = 0.033f;

    private static SlipLeadPlan Solve(Vector2 shooter, Vector2 target, Vector2 velocity, float netLead = TickLead)
        => RobustaAimSolver.SolveSlipLead(
            shooter, target, velocity, ThrowSpeed, ThrowRange, netLead, TriggerSpeed, MinLead);

    private static SlipLeadPlan SolveWithMargin(Vector2 shooter, Vector2 target, Vector2 velocity, float margin)
        => RobustaAimSolver.SolveSlipLead(
            shooter, target, velocity, ThrowSpeed, ThrowRange, TickLead, TriggerSpeed, margin);

    /// <summary>The inequality the solver must satisfy: the item settles before the target arrives.</summary>
    private static bool ArrivesInTime(Vector2 shooter, Vector2 target, Vector2 velocity, float lead, float netLead)
    {
        var distance = (target + Vector2.Normalize(velocity) * lead - shooter).Length();
        var settledAt = RobustaAimSolver.SlipReadyFraction * distance / ThrowSpeed +
                        RobustaAimSolver.SlipSettleSeconds + netLead;
        var arriveAt = lead / velocity.Length();
        return settledAt <= arriveAt + 0.0001f;
    }

    [Fact]
    public void SlipLead_PlacesAheadOfARunnerAndIsReadyInTime()
    {
        var shooter = Vector2.Zero;
        var target = new Vector2(5f, 0f);
        var velocity = new Vector2(0f, 4f);

        var plan = Solve(shooter, target, velocity);

        plan.Lead.Should().BeGreaterThan(0f);
        plan.Lead.Should().BeLessThan(ThrowRange);
        plan.ReadyInTime.Should().BeTrue();
        ArrivesInTime(shooter, target, velocity, plan.Lead, TickLead).Should().BeTrue();
    }

    [Fact]
    public void SlipLead_IsTheSmallestValidLead()
    {
        var shooter = Vector2.Zero;
        var target = new Vector2(5f, 0f);
        var velocity = new Vector2(0f, 4f);

        var plan = Solve(shooter, target, velocity);

        // Slightly closer is too late: the peel would still be sliding when they walk over the spot.
        ArrivesInTime(shooter, target, velocity, plan.Lead - 0.05f, TickLead).Should().BeFalse();
        ArrivesInTime(shooter, target, velocity, plan.Lead, TickLead).Should().BeTrue();
    }

    [Fact]
    public void SlipLead_LeavesRoomForTheSlideAfterLanding()
    {
        // The old solver declared the item ready the moment it was steppable, which is about 78% of the way
        // to the aim point, so the target crossed the spot before the peel settled there.
        var velocity = new Vector2(0f, 4.5f);
        var plan = Solve(Vector2.Zero, new Vector2(5f, 0f), velocity, netLead: 0f);

        plan.Lead.Should().BeGreaterThan(velocity.Length() * RobustaAimSolver.SlipSettleSeconds);
    }

    [Fact]
    public void SlipLead_MarginIsUsedWhenItExceedsTheDeadline()
    {
        var shooter = Vector2.Zero;
        var target = new Vector2(5f, 0f);
        var velocity = new Vector2(0f, 4.5f);

        var plan = SolveWithMargin(shooter, target, velocity, 4f);

        plan.Lead.Should().BeApproximately(4f, 0.001f);
        ArrivesInTime(shooter, target, velocity, plan.Lead, TickLead).Should().BeTrue();
    }

    [Fact]
    public void SlipLead_MarginIsCappedByTheThrowRange()
    {
        var shooter = Vector2.Zero;
        var target = new Vector2(5f, 0f);
        var velocity = new Vector2(0f, 4.5f);

        var plan = SolveWithMargin(shooter, target, velocity, 100f);

        var distance = (target + Vector2.Normalize(velocity) * plan.Lead - shooter).Length();
        distance.Should().BeLessThanOrEqualTo(ThrowRange + 0.001f);
        plan.Lead.Should().BeGreaterThan(0f);
    }

    [Fact]
    public void SlipLead_WalkingTarget_IsStillPlacedAhead()
    {
        // Walking is 2.5 m/s, under the 3.5 m/s step-trigger threshold. Such a target cannot slip on this
        // pass, but it still has a heading, so the item belongs in their path rather than under their feet.
        var shooter = Vector2.Zero;
        var target = new Vector2(5f, 0f);
        var velocity = new Vector2(0f, 2.5f);

        var plan = Solve(shooter, target, velocity);

        plan.Lead.Should().BeApproximately(MinLead, 0.001f);
        var point = target + Vector2.Normalize(velocity) * plan.Lead;
        point.Y.Should().BeGreaterThan(target.Y, "the item must land in front of them, not where they were");
    }

    [Fact]
    public void SlipLead_StationaryTarget_GetsTheItemUnderfoot()
    {
        Solve(Vector2.Zero, new Vector2(5f, 0f), Vector2.Zero).Lead.Should().Be(0f);
    }

    [Fact]
    public void SlipLead_BarelyMovingTarget_CountsAsStationary()
    {
        // Below the heading epsilon there is no direction of travel worth leading along.
        Solve(Vector2.Zero, new Vector2(5f, 0f), new Vector2(0f, 0.2f)).Lead.Should().Be(0f);
    }

    [Fact]
    public void SlipLead_UnreachableTarget_ReportsNoPlacement()
    {
        // Far away and every lead out of range.
        Solve(Vector2.Zero, new Vector2(10f, 0f), new Vector2(0f, 40f)).Lead.Should().BeLessThan(0f);
    }

    [Fact]
    public void SlipLead_TargetBeyondThrowRange_ReportsNoPlacement()
    {
        Solve(Vector2.Zero, new Vector2(10f, 0f), new Vector2(0f, 4f)).Lead.Should().BeLessThan(0f);
    }

    [Fact]
    public void SlipLead_RecedingTarget_ThrowDistanceStaysInRange()
    {
        // The regression this guards: bounding the search by the lead instead of the throw distance let a
        // receding target ask for a throw past range, which the server clamps short and lands behind them.
        var shooter = Vector2.Zero;
        var target = new Vector2(5f, 0f);
        var velocity = new Vector2(4f, 0f);

        var plan = Solve(shooter, target, velocity);

        plan.Lead.Should().BeGreaterThanOrEqualTo(0f);
        var distance = (target + Vector2.Normalize(velocity) * plan.Lead - shooter).Length();
        distance.Should().BeLessThanOrEqualTo(ThrowRange + 0.001f);
    }

    [Fact]
    public void SlipLead_RecedingTargetOutOfReach_StillGivesTheFurthestPoint()
    {
        // Seven metres away and running: no in-range throw lands before they pass the spot. The answer is
        // the furthest point the throw can reach, flagged as late, not a bail that drops the throw back to
        // the raw cursor.
        var plan = Solve(Vector2.Zero, new Vector2(7f, 0f), new Vector2(4f, 0f));

        plan.Lead.Should().BeGreaterThan(0f);
        plan.ReadyInTime.Should().BeFalse();
        (new Vector2(7f, 0f) + new Vector2(plan.Lead, 0f)).X.Should().BeLessThanOrEqualTo(ThrowRange + 0.001f);
    }

    [Fact]
    public void SlipLead_TargetBeyondRangeWalkingTowardsTheShooter_StillPlacesAheadOfThem()
    {
        // The reachable lead is not monotonic for an approaching target, which the old bisection assumed.
        var plan = Solve(Vector2.Zero, new Vector2(9f, 0f), new Vector2(-4f, 0f));

        plan.Lead.Should().BeGreaterThan(0f);
        var point = new Vector2(9f, 0f) + new Vector2(-1f, 0f) * plan.Lead;
        (point - Vector2.Zero).Length().Should().BeLessThanOrEqualTo(ThrowRange + 0.001f);
    }

    [Fact]
    public void SlipLead_NeverExceedsThrowRange()
    {
        var plan = Solve(Vector2.Zero, new Vector2(7f, 0f), new Vector2(0f, 6f));

        plan.Lead.Should().BeLessThanOrEqualTo(ThrowRange);

        var distance = (new Vector2(7f, 0f) + new Vector2(0f, plan.Lead) - Vector2.Zero).Length();
        distance.Should().BeLessThanOrEqualTo(ThrowRange + 0.001f);
    }

    [Fact]
    public void SlipLead_NetworkDelayRequiresMoreLead()
    {
        var shooter = Vector2.Zero;
        var target = new Vector2(5f, 0f);
        var velocity = new Vector2(0f, 4f);

        var noLag = Solve(shooter, target, velocity, netLead: 0f);
        var withLag = Solve(shooter, target, velocity, netLead: 0.1f);

        withLag.Lead.Should().BeGreaterThan(noLag.Lead);
    }

    [Fact]
    public void SlipLead_TargetWalkingTowardsTheShooter_PlacesCloserThanAwayFromIt()
    {
        var shooter = Vector2.Zero;
        var target = new Vector2(5f, 0f);

        var approaching = Solve(shooter, target, new Vector2(-4f, 0f));
        var receding = Solve(shooter, target, new Vector2(4f, 0f));

        // A target walking at the thrower needs less lead than one walking away, because the peel and the
        // target close the distance from opposite ends.
        approaching.Lead.Should().BeLessThanOrEqualTo(receding.Lead);
    }

    [Fact]
    public void SlipLead_AcrossDistancesAndSpeeds_StaysInRangeAndAhead()
    {
        float[] distances = [2f, 4f, 6f, 7.5f];
        float[] speeds = [0f, 0.2f, 2.5f, 3.4f, 3.6f, 4.5f, 6f];

        foreach (var distance in distances)
        {
            foreach (var speed in speeds)
            {
                var shooter = Vector2.Zero;
                var target = new Vector2(distance, 0f);
                var velocity = new Vector2(0f, speed);

                var plan = Solve(shooter, target, velocity);

                if (plan.Lead < 0f)
                    continue;

                var point = speed > 0f
                    ? target + Vector2.Normalize(velocity) * plan.Lead
                    : target;

                (point - shooter).Length().Should().BeLessThanOrEqualTo(
                    ThrowRange + 0.001f,
                    $"distance {distance}, speed {speed} must stay inside throw range");

                point.Y.Should().BeGreaterThanOrEqualTo(
                    target.Y - 0.001f,
                    $"distance {distance}, speed {speed} must never place the item behind the target");
            }
        }
    }

    [Fact]
    public void WithinReach_AcceptsInsideAndBoundary()
    {
        var origin = new MapCoordinates(Vector2.Zero, new MapId(1));

        RobustaAimSolver.WithinReach(new MapCoordinates(new Vector2(3f, 4f), new MapId(1)), origin, 5f)
            .Should().BeTrue("a point exactly at the limit is still reachable");
        RobustaAimSolver.WithinReach(new MapCoordinates(new Vector2(1f, 1f), new MapId(1)), origin, 5f)
            .Should().BeTrue();
    }

    [Fact]
    public void WithinReach_RejectsOutsideAndOtherMaps()
    {
        var origin = new MapCoordinates(Vector2.Zero, new MapId(1));

        RobustaAimSolver.WithinReach(new MapCoordinates(new Vector2(5.01f, 0f), new MapId(1)), origin, 5f)
            .Should().BeFalse();
        RobustaAimSolver.WithinReach(new MapCoordinates(Vector2.Zero, new MapId(2)), origin, 5f)
            .Should().BeFalse("a point on another map is never in reach");
    }

    [Fact]
    public void SlipLead_DistantTargetWalkingTowardsShooter_ClampsLeadIntoThrowRange()
    {
        var shooter = Vector2.Zero;
        var target = new Vector2(12f, 0f);
        var velocity = new Vector2(-4f, 0f);

        var plan = Solve(shooter, target, velocity);

        plan.Lead.Should().BeGreaterThanOrEqualTo(4f - 0.001f);
        var point = target + Vector2.Normalize(velocity) * plan.Lead;
        (point - shooter).Length().Should().BeLessThanOrEqualTo(ThrowRange + 0.001f);
    }

    [Theory]
    // 1 is the target, 2 a weapon in its hands, 3 a wall beside it.
    [InlineData(1, 1, true, "the target itself is not a blocker")]
    [InlineData(2, 1, true, "a held weapon hangs off the target")]
    [InlineData(3, 1, false, "a wall is a real blocker")]
    public void IsInChain_MatchesSelfAndDescendantsOnly(int hit, int root, bool expected, string because)
    {
        var parents = new Dictionary<EntityUid, EntityUid?>
        {
            [new EntityUid(1)] = null,
            [new EntityUid(2)] = new EntityUid(1),
            [new EntityUid(3)] = null,
        };

        EntityUid? ParentOf(EntityUid uid) => parents.TryGetValue(uid, out var parent) ? parent : null;

        RobustaAimSolver.IsInChain(new EntityUid(hit), new EntityUid(root), ParentOf)
            .Should().Be(expected, because);
    }

    [Fact]
    public void IsInChain_StopsOnACycle()
    {
        // A malformed chain must terminate rather than spin.
        var parents = new Dictionary<EntityUid, EntityUid?>
        {
            [new EntityUid(1)] = new EntityUid(2),
            [new EntityUid(2)] = new EntityUid(1),
        };

        EntityUid? ParentOf(EntityUid uid) => parents.TryGetValue(uid, out var parent) ? parent : null;

        RobustaAimSolver.IsInChain(new EntityUid(1), new EntityUid(9), ParentOf).Should().BeFalse();
    }
}
