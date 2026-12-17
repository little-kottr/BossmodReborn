using BossMod.Autorotation;
using BossMod.Pathfinding;
using System.Threading;

namespace BossMod.AI;

public struct Targeting(AIHints.Enemy target, float preferredRange = 3f, Positional preferredPosition = Positional.Any, bool preferTanking = false)
{
    public AIHints.Enemy Target = target;
    public readonly float PreferredRange = preferredRange;
    public Positional PreferredPosition = preferredPosition;
    public readonly bool PreferTanking = preferTanking;
}

// constantly follow master
sealed class AIBehaviour(AIController ctrl, RotationModuleManager autorot, Preset? aiPreset) : IDisposable
{
    public WorldState WorldState => autorot.Bossmods.WorldState;
    public float ForceMovementIn = float.MaxValue; // TODO: reconsider
    public Preset? AIPreset = aiPreset;
    private static readonly AIConfig _config = Service.Config.Get<AIConfig>();
    private readonly NavigationDecision.Context _naviCtx = new();
    private readonly NavigationDecision.Context _naviSprintCtx = new();
    private static readonly ActionTweaksConfig _tweaks = Service.Config.Get<ActionTweaksConfig>();
    private DateTime _lastNaviSeen; // last time the navigation had somewhere to go
    private bool _sprintPlanned; // the current navigation decision counts on Sprint, which is ready but not pressed yet
    private float _walkLeeway = float.MaxValue; // leeway of the same move without Sprint
    private NavigationDecision _naviDecision;
    private bool _afkMode;
    private bool _followMaster; // if true, our navigation target is master rather than primary target - this happens e.g. in outdoor or in dungeons during gathering trash
    // following through portals: where the followed party member was last seen, and where and until when to look for the thing they used
    private const float PortalJumpSq = 20f * 20f; // further than anyone moves between two updates, so a jump this size is a teleport
    private const float PortalNearSq = 30f * 30f; // the followed party member has to have been this close when they left
    private const float PortalReunitedSq = 20f * 20f;
    private const float PortalSearchSq = 8f * 8f;
    private const uint DutyExitOID = 0x1E850B; // the 'Exit' object of a duty, never to be used by accident
    private WPos _lastMasterPos;
    private bool _lastMasterKnown;
    private WPos _lastPlayerPos;
    private ushort _portalZone;
    private WPos _portalOrigin;
    private DateTime _portalUntil; // default while not looking for a portal
    public bool PursuingPortal => _portalUntil != default;
    private WPos _masterPrevPos;
    private WPos _masterMovementStart;
    private DateTime _masterLastMoved;
    private DateTime _navStartTime; // if current time is < this, navigation won't start
    private static readonly SemaphoreSlim _semaphore = new(1, 1);
    private static readonly Random random = new();
    private DateTime _freezeCircleStart;
    private DateTime _freezeCircleLast;
    private float _freezeCircleSign = 1f;
    private const float FreezeCircleRadius = 1f; // the circle is about the size of a letter waymark

    private bool cancel; // used to cancel autorotation AI preset during async

    public void Dispose() => cancel = true;

    // Reaction delay for a new destination: random around the configured value, since a person never reacts in exactly the same time twice.
    // Where Japanese Summoner logs show a consistent time between the cast bar that is up right now and the players starting to move,
    // that time (counted from the start of the cast) is the upper limit instead of the upper end of the variation.
    // Where ReactionWindowsData has a window for the cast bar (one experienced player's timing, per occurrence of the bar), the start falls inside
    // that window, counted from the start of the cast: some mechanics are moved on at once, others are deliberately waited out.
    private double ReactionDelay()
    {
        var mid = _config.MoveDelay;
        var spread = Math.Clamp(_config.MoveDelayVariation, 0f, 0.9f);
        var baseLo = mid * (1d - spread);
        var baseHi = mid * (1d + spread);
        var lo = baseLo;
        var hi = baseHi;
        if (_config.MoveDelayFromLogs)
        {
            var latest = float.MaxValue;
            foreach (var a in WorldState.Actors)
            {
                if (a.CastInfo is not { } cast || a.IsAlly || a.Type is not (ActorType.Enemy or ActorType.Helper) || cast.ElapsedTime >= latest)
                {
                    continue;
                }
                if (ReactionWindowsData.TryGet(cast.Action.ID, out var wlo, out var whi))
                {
                    latest = cast.ElapsedTime;
                    // if the window has already passed when the spot becomes known, the ordinary range applies
                    var from = Math.Max(baseLo, wlo - cast.ElapsedTime);
                    var to = (double)(whi - cast.ElapsedTime);
                    (lo, hi) = to >= from ? (from, to) : (baseLo, baseHi);
                }
                else if (ReactionTimingsData.Typical.TryGetValue(cast.Action.ID, out var typical))
                {
                    latest = cast.ElapsedTime;
                    // if the usual moment has already passed when the spot becomes known, the ordinary range applies
                    var remaining = typical - cast.ElapsedTime;
                    (lo, hi) = (baseLo, remaining >= baseLo ? remaining : baseHi);
                }
            }
        }
        var delay = lo + Random.Shared.NextDouble() * (hi - lo);
        // a wait must not eat the time needed to get there: with less than half a second to spare there is none at all
        // (the low end of the range used to be kept even then, which made a tight dodge late by design)
        return Math.Min(delay, Math.Max(0d, _naviDecision.LeewaySeconds - 0.5f));
    }

    public async Task Execute(Actor player, Actor master)
    {
        // lots of assumptions made in this AI are broken by being in flight (or diving)
        // e.g. being inside an obstacle is fine, AOEs may not reach the player depending on vertical distance, etc
        if (WorldState.Client.Flying)
        {
            return;
        }

        if (await _semaphore.WaitAsync(0).ConfigureAwait(false))
        {
            try
            {
                ForceMovementIn = float.MaxValue;
                if (player.IsDead)
                {
                    return;
                }

                // keep master in focus
                if (_config.FocusTargetMaster)
                {
                    FocusMaster(master);
                }

                _afkMode = _config.AutoAFK && !master.InCombat && (WorldState.CurrentTime - _masterLastMoved).TotalSeconds > _config.AFKModeTimer;
                var gazeImminent = autorot.Hints.ForbiddenDirections.Count != 0 && autorot.Hints.ForbiddenDirections.Ref(0).activation <= WorldState.FutureTime(0.5d);
                var pyreticImminent = autorot.Hints.ImminentSpecialMode.mode == AIHints.SpecialMode.Pyretic && autorot.Hints.ImminentSpecialMode.activation <= WorldState.FutureTime(1d);
                var misdirectionMode = autorot.Hints.ImminentSpecialMode.mode == AIHints.SpecialMode.Misdirection && autorot.Hints.ImminentSpecialMode.activation <= WorldState.CurrentTime;
                var forbidTargeting = _config.ForbidActions || _afkMode || gazeImminent || pyreticImminent;
                var hadNavi = _naviDecision.Destination != null;
                var hints = autorot.Hints;
                var playerTarget = autorot.WorldState.Actors.Find(player.TargetID);
                Targeting target = default;
                if (!forbidTargeting && AIPreset != null && (!_config.ForbidAIMovementMounted || _config.ForbidAIMovementMounted && player.MountId == default))
                {
                    target = SelectPrimaryTarget(player, master);
                    if (_config.ManualTarget)
                    {
                        if (playerTarget != null)
                        {
                            target.Target = new AIHints.Enemy(playerTarget, 100, false);
                        }
                        else
                        {
                            target = default;
                        }
                    }
                    if (target.Target != null || TargetIsForbidden(player.TargetID))
                    {
                        hints.ForcedTarget ??= target.Target?.Actor;
                    }

                    AdjustTargetPositional(player, ref target);
                }

                var followTarget = _config.FollowTarget;
                _followMaster = master != player && _config.MovementMode == AIMovementMode.Full;

                // note: if there are pending knockbacks, don't update navigation decision to avoid fucking up positioning
                if (player.PendingKnockbacks.Count == 0)
                {
                    var naviDecision = followTarget && playerTarget != null
                        ? await BuildNavigationDecision(player, playerTarget, playerTarget, target).ConfigureAwait(false)
                        : await BuildNavigationDecision(player, master, playerTarget, target).ConfigureAwait(false);
                    _naviDecision = naviDecision;

                    // there is a difference between having a small positive leeway and having a negative one for pathfinding, prefer to keep positive
                    _naviDecision.LeewaySeconds = Math.Max(0f, _naviDecision.LeewaySeconds - 0.1f);

                    // walking is short of time and Sprint is ready: plan the move at Sprint speed, so that a cast in progress is finished
                    // whenever Sprint still gets us there (Sprint itself is pressed below, as soon as the cast lets it through)
                    _walkLeeway = _naviDecision.LeewaySeconds;
                    _sprintPlanned = false;
                    if (_config.SprintToSpot && _tweaks.PreventMovingSafetyRelease && !_afkMode && _naviDecision.Destination is { } walkDest && _walkLeeway < SprintPlan.ConsiderBelow
                        && (walkDest - player.Position).LengthSq() > SprintPlan.MinDistanceSq && SprintPlan.Ready(WorldState, player))
                    {
                        var sprint = await Task.Run(() => NavigationDecision.Build(_naviSprintCtx, WorldState.CurrentTime, hints, player, WorldState.Client.MoveSpeed * SprintPlan.SpeedFactor, forbiddenZoneCushion: _config.PreferredDistance)).ConfigureAwait(false);
                        var sprintLeeway = sprint.LeewaySeconds - SprintPlan.Margin - 0.1f;
                        if (sprint.Destination != null && sprintLeeway > _walkLeeway)
                        {
                            sprint.LeewaySeconds = sprintLeeway;
                            _naviDecision = sprint;
                            _sprintPlanned = true;
                        }
                    }
                }

                if (cancel)
                {
                    return;
                }

                var masterIsMoving = TrackMasterMovement(master);
                var moveWithMaster = masterIsMoving && _followMaster;
                ForceMovementIn = moveWithMaster || gazeImminent || pyreticImminent ? default : _naviDecision.LeewaySeconds;

                // the next step of a dodge that is already under way (a spot was shown less than 2.5 s ago) is taken at once: the reaction
                // time belongs to the first sign of a mechanic, not to every hop of a sequence that comes a second apart
                var followUp = _naviDecision.Destination != null && (WorldState.CurrentTime - _lastNaviSeen).TotalSeconds < 2.5d;
                if (_naviDecision.Destination != null)
                {
                    _lastNaviSeen = WorldState.CurrentTime;
                }
                if (_config.MoveDelay != 0d && !hadNavi && _naviDecision.Destination != null)
                {
                    _navStartTime = WorldState.FutureTime(followUp ? Math.Min(0.1d, ReactionDelay()) : ReactionDelay());
                }

                if (!forbidTargeting && !cancel)
                {
                    autorot.Preset = target.Target != null ? AIPreset : null;
                }
                if (WorldState.CurrentCFCID == 844u && player.FindStatus(2973u) != null) // spinning in alzadaal, expand if needed for other content
                {
                    if (hints.SpinDirection == null && _naviDecision.Destination is WPos dest)
                    {
                        hints.SpinDirection = player.DirectionTo(dest).ToAngle();
                    }
                }
                UpdateMovement(player, master, gazeImminent || pyreticImminent, misdirectionMode ? hints.MisdirectionThreshold : default, !forbidTargeting || _config.SprintToSpot && !_afkMode && !gazeImminent && !pyreticImminent ? hints.ActionsToExecute : null);
            }
            finally
            {
                _semaphore.Release();
            }
        }
    }

    // returns null if we're to be idle, otherwise target to attack
    private Targeting SelectPrimaryTarget(Actor player, Actor master)
    {
        // we prefer not to switch targets unnecessarily, so start with current target - it could've been selected manually or by AI on previous frames
        // if current target is not among valid targets, clear it - this opens way for future target selection heuristics
        var targetId = autorot.Hints.ForcedTarget?.InstanceID ?? player.TargetID;
        AIHints.Enemy? target = null;
        var priorityTargets = autorot.Hints.PriorityTargetsSpan;
        var len = priorityTargets.Length;
        for (var i = 0; i < len; ++i)
        {
            var e = priorityTargets[i];
            if (e.Actor.InstanceID == targetId)
            {
                target = e;
                break;
            }
        }

        // if we don't have a valid target yet, use some heuristics to select some 'ok' target to attack
        // try assisting master, otherwise (if player is own master, or if master has no valid target) just select closest valid target
        if (target == null && master != player)
        {
            for (var i = 0; i < len; ++i)
            {
                var t = priorityTargets[i];
                {
                    if (master.TargetID == t.Actor.InstanceID)
                    {
                        target = t;
                        break;
                    }
                }
            }
        }

        if (target == null)
        {
            var bestDistSq = float.MaxValue;
            for (var i = 0; i < len; ++i)
            {
                var e = priorityTargets[i];
                var dsq = (e.Actor.Position - player.Position).LengthSq();
                if (dsq < bestDistSq)
                {
                    bestDistSq = dsq;
                    target = e;
                }
            }
        }

        // if the previous line returned no target, there aren't any priority targets at all - give up
        if (target == null)
        {
            return default;
        }

        // TODO: rethink all this... ai module should set forced target if it wants to switch... figure out positioning and stuff
        // now give class module a chance to improve targeting
        // typically it would switch targets for multidotting, or to hit more targets with AOE
        // in case of ties, it should prefer to return original target - this would prevent useless switches
        var targeting = new Targeting(target!, player.Role is Role.Melee or Role.Tank ? 3f : 24.5f);

        var pos = autorot.Hints.RecommendedPositional;
        if (pos.Target != null && targeting.Target.Actor == pos.Target)
        {
            targeting.PreferredPosition = pos.Pos;
        }

        return /*autorot.SelectTargetForAI(targeting) ??*/ targeting;
    }

    private void AdjustTargetPositional(Actor player, ref Targeting targeting)
    {
        if (targeting.Target == null || targeting.PreferredPosition == Positional.Any)
        {
            return; // nothing to adjust
        }

        if (targeting.PreferredPosition == Positional.Front)
        {
            // 'front' is tank-specific positional; no point doing anything if we're not tanking target
            if (targeting.Target.Actor.TargetID != player.InstanceID)
            {
                targeting.PreferredPosition = Positional.Any;
            }

            return;
        }

        // if target-of-target is player, don't try flanking, it's probably impossible... - unless target is currently casting (TODO: reconsider?)
        // skip if targeting a dummy, they don't rotate
        if (targeting.Target.Actor.TargetID == player.InstanceID && targeting.Target.Actor.CastInfo == null && targeting.Target.Actor.NameID != 541u)
        {
            targeting.PreferredPosition = Positional.Any;
        }
    }

    private async Task<NavigationDecision> BuildNavigationDecision(Actor player, Actor master, Actor? playerTarget, Targeting targeting)
    {
        var hints = autorot.Hints;
        if (_config.ForbidMovement || _config.ForbidAIMovementMounted && player.MountId != default
            || hints.ImminentSpecialMode.mode is AIHints.SpecialMode.NoMovement or AIHints.SpecialMode.Pyretic && hints.ImminentSpecialMode.activation <= WorldState.FutureTime(1d))
        {
            return new() { LeewaySeconds = float.MaxValue };
        }

        if (_config.MovementMode == AIMovementMode.PositionalOnly)
        {
            return await BuildPositionalDecision(player, playerTarget).ConfigureAwait(false);
        }

        if (hints.ImminentSpecialMode.mode == AIHints.SpecialMode.Freezing && hints.ImminentSpecialMode.activation <= WorldState.FutureTime(2.1d))
        {
            // "keep moving" mechanics: run a very small circle about the size of a letter waymark (radius 1, one lap in about a second).
            // The old code picked a new random direction every frame, which barely moved the character and could drift anywhere.
            var freezeNow = WorldState.CurrentTime;
            if ((freezeNow - _freezeCircleLast).TotalSeconds > 1d)
            {
                _freezeCircleStart = freezeNow;
                _freezeCircleSign = random.Next(2) == 0 ? 1f : -1f;
            }
            _freezeCircleLast = freezeNow;
            var freezeTurn = _freezeCircleSign * MathF.Max(1f, WorldState.Client.MoveSpeed) / FreezeCircleRadius * (float)(freezeNow - _freezeCircleStart).TotalSeconds;
            hints.ForcedMovement = new Vector3(MathF.Sin(freezeTurn), 0f, MathF.Cos(freezeTurn));
            return new() { LeewaySeconds = float.MaxValue };
        }

        Actor? forceDestination = null;
        var interactTarget = hints.InteractWithTarget;
        if (interactTarget != null)
        {
            forceDestination = interactTarget;
        }
        else if (_followMaster)
        {
            forceDestination = master;
        }

        _followMaster = interactTarget == null && (_config.FollowDuringCombat || !master.InCombat || (_masterPrevPos - _masterMovementStart).LengthSq() > 100f) && (_config.FollowDuringActiveBossModule || autorot.Bossmods.ActiveModule?.StateMachine.ActiveState == null) && (_config.FollowOutOfCombat || master.InCombat);

        // boss-fight stance for a follower (e.g. a healer that follows the tank): instead of following, idle near the boss
        Actor? stanceBoss = null;
        var bossModule = autorot.Bossmods.ActiveModule;
        if (_config.BossFightStance != AIBossFightStance.Follow && master != player && interactTarget == null && bossModule?.StateMachine.ActiveState != null
            && bossModule.PrimaryActor is { IsDeadOrDestroyed: false, IsTargetable: true, IsAlly: false } primary)
        {
            stanceBoss = primary;
            _followMaster = false;
        }

        if (forceDestination != null && forceDestination != master)
        {
            hints.GoalZones.Add(AIHints.GoalProximity(forceDestination, 5f, 100f));
        }
        if (_followMaster)
        {
            var target = playerTarget;
            if ((!_config.FollowTarget || _config.FollowTarget && target == null) && master != player)
            {
                autorot.Hints.GoalZones.Add(AIHints.GoalSingleTarget(master, Positional.Any, _config.FollowTarget && player.InCombat ? _config.MaxDistanceToTarget : _config.MaxDistanceToSlot));
            }
            else if (_config.FollowTarget && target != null && AIPreset == null)
            {
                var positional = _config.FollowRSRDesiredPositional && hints.RSRDesiredPositional != Positional.Any
                    ? hints.RSRDesiredPositional
                    : _config.DesiredPositional;
                var mindist = _config.MinDistance;
                var maxdist = _config.MaxDistanceToTarget;
                if (positional is Positional.Rear or Positional.Flank && (target.CastInfo == null && target.NameID != 541u && target.TargetID == player.InstanceID || target.Omnidirectional)) // if player is target, rear/flank is usually impossible unless target is casting
                {
                    positional = Positional.Any;
                }

                hints.GoalZones.Add(AIHints.GoalSingleTarget(master, positional, positional != Positional.Any ? 2.6f : maxdist));

                if (mindist != default && target.InstanceID != player.InstanceID && interactTarget == null)
                {
                    var hitboxradius = target.HitboxRadius;
                    var maxAdj = hitboxradius + maxdist;
                    var min = hitboxradius + mindist;
                    var max = maxAdj > min ? maxAdj : min + 1f;
                    hints.GoalZones.Add(AIHints.GoalDonut(target.Position, min, max, 2f));
                }
            }
            return await Task.Run(() => NavigationDecision.Build(_naviCtx, WorldState.CurrentTime, autorot.Hints, player, autorot.Bossmods.WorldState.Client.MoveSpeed, forbiddenZoneCushion: _config.PreferredDistance)).ConfigureAwait(false);
        }

        // TODO: remove this once all rotation modules are fixed
        if (autorot.Hints.GoalZones.Count == 0 && targeting.Target != null)
        {
            autorot.Hints.GoalZones.Add(AIHints.GoalSingleTarget(targeting.Target.Actor, targeting.PreferredPosition, targeting.PreferredRange));
        }

        if (stanceBoss != null)
        {
            if (player.Role == Role.Healer && bossModule != null && IsExtraLargeBoss(bossModule, stanceBoss))
            {
                AddMiddleOfArenaGoal(hints, bossModule);
            }
            else if (_config.BossFightStance == AIBossFightStance.South)
            {
                AddSouthOfBossGoal(hints, stanceBoss);
            }
            else
            {
                AddBehindBossGoals(hints, player, master, stanceBoss);
            }
        }

        return await Task.Run(() => NavigationDecision.Build(_naviCtx, WorldState.CurrentTime, autorot.Hints, player, autorot.Bossmods.WorldState.Client.MoveSpeed, _config.PreferredDistance)).ConfigureAwait(false);
    }

    // The boss-fight idle spots are weak on purpose: every weight is below 1, so any goal zone from a boss module or a rotation outweighs them
    // and they only decide where to stand when nothing else has an opinion.

    // An extra-large boss stands at the edge of the arena or outside it (the Endsinger, Queen Eternal): "south of it" and "behind it" are no
    // places to stand, and a healer left to those rules ends up anywhere (2026-12-17, the Endsinger: 17.6 from the middle when Galaxias
    // threw everyone 13 outward). There a healer idles near the middle of the arena, where a knockback from the middle is survivable and
    // the whole party is in range of the area heals: within 6.5 of the centre, H1 a little to the west and H2 a little to the east so the
    // two do not share one spot.
    private static bool IsExtraLargeBoss(BossModule module, Actor boss)
    {
        var arena = module.Arena;
        return boss.HitboxRadius >= 15f || (boss.Position - arena.Center).Length() + 1f >= arena.Bounds.Radius;
    }

    private void AddMiddleOfArenaGoal(AIHints hints, BossModule module)
    {
        var center = module.Arena.Center;
        var side = Service.Config.Get<PartyRolesConfig>()[WorldState.Party.Members[PartyState.PlayerSlot].ContentId] switch
        {
            PartyRolesConfig.Assignment.H1 => -1f, // west
            PartyRolesConfig.Assignment.H2 => 1f, // east
            _ => 0f
        };
        const float radiusSq = 6.5f * 6.5f;
        hints.GoalZones.Add(p =>
        {
            var offset = p - center;
            if (offset.LengthSq() > radiusSq)
            {
                return 0f;
            }

            return side != 0f && offset.X * side > 0.5f ? 0.5f : 0.4f; // the own half is slightly better; +X is east
        });
    }

    // south side of the boss, within the configured distance of its hitbox
    private static void AddSouthOfBossGoal(AIHints hints, Actor boss)
    {
        var bossPos = boss.Position;
        var outer = boss.HitboxRadius + _config.BossFightDistance;
        var outerSq = outer * outer;
        var ring = boss.HitboxRadius + Math.Max(0f, _config.BossFightDistance - 4f);
        var ringSq = ring * ring;
        hints.GoalZones.Add(p =>
        {
            var offset = p - bossPos;
            var distSq = offset.LengthSq();
            if (distSq > outerSq || distSq < 0.01f)
            {
                return 0f;
            }

            var south = offset.Z / MathF.Sqrt(distSq); // +Z is south
            if (south <= 0f)
            {
                return 0f;
            }

            // within 45 degrees of due south and in the outer part of the allowed distance is best, the rest of the south side is acceptable
            return south > 0.7071f && distSq >= ringSq ? 0.5f : 0.25f;
        });
    }

    // far side of the boss from whoever it is attacking: within range of that player first, then the distance band, then the side
    private void AddBehindBossGoals(AIHints hints, Actor player, Actor master, Actor boss)
    {
        var tank = WorldState.Actors.Find(boss.TargetID);
        if (tank == null || tank == player || !tank.IsAlly || tank.IsDead)
        {
            tank = master;
        }

        var bossPos = boss.Position;
        var outer = boss.HitboxRadius + _config.BossFightDistance;
        var inner = boss.HitboxRadius + Math.Max(0f, _config.BossFightDistance - 4f);
        hints.GoalZones.Add(AIHints.GoalSingleTarget(tank, _config.BossFightTankRange, 0.4f));
        hints.GoalZones.Add(AIHints.GoalDonut(bossPos, inner, outer, 0.1f));

        var away = bossPos - tank.Position;
        var awayLen = away.Length();
        if (awayLen < 0.5f)
        {
            return; // the tank stands inside the boss, so no side counts as behind
        }

        var awayDir = away / awayLen;
        hints.GoalZones.Add(p =>
        {
            var offset = p - bossPos;
            var dist = offset.Length();
            if (dist < 0.1f)
            {
                return 0f;
            }

            var cos = awayDir.Dot(offset) / dist;
            return cos > 0.7071f ? 0.2f : cos > 0f ? 0.1f : 0f; // within 45 degrees of straight behind, else anywhere on the far half
        });
    }

    private async Task<NavigationDecision> BuildPositionalDecision(Actor player, Actor? target)
    {
        const float positionalRange = 2.6f;
        const float positionalCushion = 0.5f;
        var idle = new NavigationDecision() { LeewaySeconds = float.MaxValue };
        var hints = autorot.Hints;
        if (target == null || target.IsAlly || target.IsDead || target.Omnidirectional || !player.InCombat || player.FindStatus((uint)ClassShared.SID.TrueNorth) != null)
        {
            return idle;
        }

        var positional = AchievablePositional(player, target, WantedPositional(target));
        if (positional == Positional.Any)
        {
            return idle;
        }

        var pos = player.Position;
        var meleeRange = target.HitboxRadius + player.HitboxRadius + 3f;
        if ((pos - target.Position).LengthSq() > meleeRange * meleeRange || AIHints.InPositional(pos, target, positional, positionalRange))
        {
            return idle;
        }

        var forbidden = hints.ForbiddenZones;
        var count = forbidden.Count;
        for (var i = 0; i < count; ++i)
        {
            if (forbidden[i].shapeDistance.Contains(pos))
            {
                return idle;
            }
        }

        hints.GoalZones.Clear();
        hints.GoalZones.Add(AIHints.GoalSingleTarget(target, positional, positionalRange, positionalCushion));
        return await Task.Run(() => NavigationDecision.Build(_naviCtx, WorldState.CurrentTime, hints, player, WorldState.Client.MoveSpeed, _config.PreferredDistance)).ConfigureAwait(false);
    }

    private Positional WantedPositional(Actor target)
    {
        var hints = autorot.Hints;
        if (_config.FollowRSRDesiredPositional && hints.RSRDesiredPositional != Positional.Any)
        {
            return hints.RSRDesiredPositional;
        }

        var recommended = hints.RecommendedPositional;
        return recommended.Target == target && recommended.Pos != Positional.Any ? recommended.Pos : _config.DesiredPositional;
    }

    private static Positional AchievablePositional(Actor player, Actor target, Positional positional)
    {
        var tanking = target.TargetID == player.InstanceID;
        return positional switch
        {
            Positional.Flank or Positional.Rear when tanking && target.CastInfo == null && target.NameID != 541u => Positional.Any,
            Positional.Front when !tanking => Positional.Any,
            _ => positional
        };
    }

    private void FocusMaster(Actor master)
    {
        var masterChanged = Service.TargetManager.FocusTarget?.EntityId != master.InstanceID;
        if (masterChanged)
        {
            ctrl.SetFocusTarget(master);
            _masterPrevPos = _masterMovementStart = master.Position;
            _masterLastMoved = WorldState.CurrentTime.AddSeconds(-1d);
        }
    }

    // Called every update, also while the followed party member is out of sight.
    // When they jump away or vanish out of combat, the nearest usable object next to where they were is very likely what took them
    // (a dungeon portal, a lift, a shortcut). Mark it for use: navigation walks to it and the plugin interacts once in range.
    public void TrackPortalUse(Actor player, Actor? master)
    {
        var now = WorldState.CurrentTime;
        var playerPos = player.Position;
        var zone = WorldState.CurrentZone;
        var playerJumped = zone != _portalZone || (playerPos - _lastPlayerPos).LengthSq() > PortalJumpSq;
        var masterWasNear = (_lastMasterPos - _lastPlayerPos).LengthSq() < PortalNearSq;
        _lastPlayerPos = playerPos;
        if (zone != _portalZone)
        {
            _portalZone = zone;
            _lastMasterKnown = false;
        }

        if (!_config.FollowThroughPortals || master == player || _config.ForbidMovement || _config.MovementMode != AIMovementMode.Full)
        {
            _portalUntil = default;
            _lastMasterKnown = false;
            return;
        }

        if (master != null)
        {
            var pos = master.Position;
            if (_lastMasterKnown && masterWasNear && !player.InCombat && !master.InCombat
                && (pos - _lastMasterPos).LengthSq() > PortalJumpSq && (pos - playerPos).LengthSq() > PortalJumpSq)
            {
                _portalOrigin = _lastMasterPos;
                _portalUntil = now.AddSeconds(20d);
            }
            _lastMasterPos = pos;
            _lastMasterKnown = true;
        }
        else if (_lastMasterKnown)
        {
            _lastMasterKnown = false;
            if (masterWasNear && !player.InCombat)
            {
                _portalOrigin = _lastMasterPos;
                _portalUntil = now.AddSeconds(20d);
            }
        }

        if (_portalUntil == default)
        {
            return;
        }

        var reunited = master != null && (master.Position - playerPos).LengthSq() < PortalReunitedSq;
        if (now > _portalUntil || playerJumped || player.InCombat || reunited)
        {
            _portalUntil = default;
            return;
        }

        var hints = autorot.Hints;
        if (hints.InteractWithTarget != null)
        {
            return; // a module already wants something used
        }

        Actor? best = null;
        var bestDistSq = PortalSearchSq;
        foreach (var a in WorldState.Actors)
        {
            if (a.Type != ActorType.EventObj || !a.IsTargetable || a.IsDestroyed || a.OID == DutyExitOID)
            {
                continue;
            }

            var distSq = (a.Position - _portalOrigin).LengthSq();
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = a;
            }
        }
        hints.InteractWithTarget = best;
    }

    private bool TrackMasterMovement(Actor master)
    {
        // keep track of master movement
        // idea is that if master is moving forward (e.g. running in outdoor or pulling trashpacks in dungeon), we want to closely follow and not stop to cast
        var masterIsMoving = true;
        if (master.Position != _masterPrevPos)
        {
            _masterLastMoved = WorldState.CurrentTime;
            _masterPrevPos = master.Position;
        }
        else if ((WorldState.CurrentTime - _masterLastMoved).TotalSeconds > 0.5d)
        {
            // master has stopped, consider previous movement finished
            _masterMovementStart = _masterPrevPos;
            masterIsMoving = false;
        }
        // else: don't consider master to have stopped moving unless he's standing still for some small time

        return masterIsMoving;
    }

    private void UpdateMovement(Actor player, Actor master, bool gazeOrPyreticImminent, Angle misdirectionAngle, ActionQueue? queueForSprint)
    {
        if (gazeOrPyreticImminent)
        {
            // gaze or pyretic imminent, drop any movement - we should have moved to safe zone already...
            ctrl.NaviTargetPos = null;
            ctrl.NaviTargetVertical = null;
            ctrl.ForceCancelCastMechanicAI = true;
        }
        else if (misdirectionAngle != default && _naviDecision.Destination is WPos destination)
        {
            ctrl.AllowInterruptingCastByMovement = true;
            var dir = destination - player.Position;
            var distSq = dir.LengthSq();
            var threshold = 45f.Degrees();
            var forceddir = WorldState.Client.ForcedMovementDirection;
            var allowMovement = forceddir.AlmostEqual(Angle.FromDirection(dir), threshold.Rad);
            if (allowMovement)
            {
                allowMovement = CalculateUnobstructedPathLength(forceddir) >= Math.Min(3f, distSq);
            }

            ctrl.NaviTargetPos = allowMovement && distSq >= 0.01f ? destination : null;

            float CalculateUnobstructedPathLength(Angle dir)
            {
                var start = _naviCtx.Map.WorldToGrid(player.Position);
                var startx = start.x;
                var starty = start.y;
                if (!_naviCtx.Map.InBounds(startx, starty))
                {
                    return 0f;
                }

                var end = _naviCtx.Map.WorldToGrid(player.Position + 100f * dir.ToDirection());
                var startG = _naviCtx.Map.PixelMaxG[_naviCtx.Map.GridToIndex(startx, starty)];
                var pixels = _naviCtx.Map.EnumeratePixelsInLine(startx, starty, end.x, end.y);
                var len = pixels.Length;
                for (var i = 0; i < len; ++i)
                {
                    var p = pixels[i];
                    var px = p.x;
                    var py = p.y;
                    if (!_naviCtx.Map.InBounds(px, py) || _naviCtx.Map.PixelMaxG[_naviCtx.Map.GridToIndex(px, py)] < startG)
                    {
                        var dest = _naviCtx.Map.GridToWorld(px, py, 0.5f, 0.5f);
                        return (dest - player.Position).LengthSq();
                    }
                }
                return float.MaxValue;
            }

            // debug
            //void drawLine(WPos from, WPos to, uint color) => Camera.Instance!.DrawWorldLine(new(from.X, player.PosRot.Y, from.Z), new(to.X, player.PosRot.Y, to.Z), color);
            //var toDest = _naviDecision.Destination.Value - player.Position;
            //drawLine(player.Position, _naviDecision.Destination.Value, Colors.Safe);
            //drawLine(_naviDecision.Destination.Value, _naviDecision.Destination.Value + toDest.Normalized().OrthoL(), Colors.Safe);
            //drawLine(player.Position, ctrl.NaviTargetPos.Value, Colors.Danger);
        }
        else
        {
            var toDest = _naviDecision.Destination != null ? _naviDecision.Destination.Value - player.Position : default;
            var distSq = toDest.LengthSq();
            ctrl.NaviTargetPos = WorldState.CurrentTime >= _navStartTime ? _naviDecision.Destination : null;
            ctrl.NaviTargetVertical = master != player ? master.PosRot.Y : null;
            // note: don't decide whether movement may interrupt a cast here - this runs off the main thread on a stale player.CastInfo, which misses casts that were just started
            // the controller makes that decision each frame from the leeway and the live cast state
            ctrl.AllowInterruptingCastByMovement = false;
            ctrl.NaviLeewaySeconds = _naviDecision.LeewaySeconds;
            ctrl.ForceCancelCastMechanicAI = false;
            ctrl.ForceCancelCastOtherAI = false;

            //var cameraFacing = _ctrl.CameraFacing;
            //var dot = cameraFacing.Dot(_ctrl.TargetRot.Value);
            //if (dot < -0.707107f)
            //    _ctrl.TargetRot = -_ctrl.TargetRot.Value;
            //else if (dot < 0.707107f)
            //    _ctrl.TargetRot = cameraFacing.OrthoL().Dot(_ctrl.TargetRot.Value) > 0 ? _ctrl.TargetRot.Value.OrthoR() : _ctrl.TargetRot.Value.OrthoL();

            // sprint, if not in combat and far enough away from destination
            // in combat: sprint when the spot is more than 5 away and walking would arrive with less than half a second to spare
            // (stock waited until there was no time left at all, and used the lowest priority)
            // a move planned on Sprint presses it as soon as walking alone would have a second or less to spare
            var sprintInCombat = player.InCombat && distSq > 25f && (_sprintPlanned ? _walkLeeway <= 1f : _naviDecision.LeewaySeconds <= (_config.SprintToSpot ? 0.5f : 0f));
            if (player.InCombat ? sprintInCombat : player != master && distSq > 400f)
            {
                queueForSprint?.Push(ActionDefinitions.IDSprint, player, sprintInCombat && _config.SprintToSpot ? ActionQueue.Priority.High : ActionQueue.Priority.Minimal + 100f);
            }
        }
    }

    private bool TargetIsForbidden(ulong actorId)
    {
        var forbiddenTargets = autorot.Hints.ForbiddenTargetsSpan;
        var len = forbiddenTargets.Length;
        for (var i = 0; i < len; ++i)
        {
            var e = forbiddenTargets[i];
            if (e.Actor.InstanceID == actorId)
            {
                return true;
            }
        }
        return false;
    }
}
