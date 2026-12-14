namespace BossMod.Dawntrail.Extreme.Ex8Enuo;

sealed class Meteorain(BossModule module) : Components.RaidwideCast(module, (uint)AID.Meteorain);

sealed class Almagest(BossModule module) : Components.RaidwideCast(module, (uint)AID.Almagest);

// IUnderfootWarning on the Vacuum zones: the orbs and their rings are dark on a dark floor, a host outlines the one the player stands in
sealed class VacuumAOE(BossModule module) : Components.Voidzone(module, 7f, FindVacuums), IUnderfootWarning
{
    private static Actor[] FindVacuums(BossModule module)
    {
        var enemies = module.Enemies((uint)OID.VoidVacuum);
        var count = enemies.Count;
        if (count == 0)
        {
            return [];
        }
        var vacs = new Actor[count];
        var index = 0;
        for (var i = 0; i < enemies.Count; ++i)
        {
            var z = enemies[i];
            // These appear at the start of the mechanic at Arena.Center and zoom out to their final locations, we only care about showing them while they're standing still and not in the Center. They die after exploding.
            if (z.Renderflags == 0 && !z.Position.AlmostEqual(module.Arena.Center, 2f) && z.LastFrameMovement == default)
            {
                vacs[index++] = z;
            }
        }
        return vacs[..index];
    }
}

sealed class VacuumArc1(BossModule module) : Components.SimpleAOEs(module, (uint)AID.SilentTorrentArc1, new AOEShapeDonutSector(17f, 19f, 20f.Degrees())), IUnderfootWarning;

sealed class VacuumArc2(BossModule module) : Components.SimpleAOEs(module, (uint)AID.SilentTorrentArc2, new AOEShapeDonutSector(17f, 19f, 30f.Degrees())), IUnderfootWarning;

sealed class VacuumArc3(BossModule module) : Components.SimpleAOEs(module, (uint)AID.SilentTorrentArc3, new AOEShapeDonutSector(17f, 19f, 10f.Degrees())), IUnderfootWarning;
sealed class VacuumTelegraph(BossModule module) : Components.SimpleAOEGroups(module, [(uint)AID.SilentTorrentDash, (uint)AID.SilentTorrentDash2, (uint)AID.SilentTorrentDash3], new AOEShapeCircle(7f)), IUnderfootWarning;

sealed class DeepFreezeFlares(BossModule module) : Components.SpreadFromCastTargets(module, (uint)AID.DeepFreeze, 10f);

sealed class DeepFreeze(BossModule module) : Components.StayMove(module)
{
    // keep moving a little past the debuff: the tankbusters land together with it, so the circle should end after them
    private DateTime[] _keepMovingUntil = [];

    public override void Update()
    {
        for (var i = 0; i < _keepMovingUntil.Length; ++i)
        {
            if (_keepMovingUntil[i] != default && WorldState.CurrentTime > _keepMovingUntil[i])
            {
                _keepMovingUntil[i] = default;
                PlayerStates[i] = default;
            }
        }
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.DeepFreeze)
        {
            for (var i = 0; i < PlayerStates.Length; ++i)
            {
                PlayerStates[i] = new(Requirement.Move, WorldState.FutureTime(spell.RemainingTime));
            }
        }
    }
    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.FreezingUp && Raid.FindSlot(actor.InstanceID) is var slot && slot >= 0)
        {
            PlayerStates[slot] = new(Requirement.Move, WorldState.CurrentTime, finish: status.ExpireAt);
            if (slot < _keepMovingUntil.Length)
            {
                _keepMovingUntil[slot] = default;
            }
        }
    }
    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.FreezingUp && Raid.FindSlot(actor.InstanceID) is var slot && slot >= 0)
        {
            if (_keepMovingUntil.Length != PlayerStates.Length)
            {
                _keepMovingUntil = new DateTime[PlayerStates.Length];
            }
            PlayerStates[slot] = new(Requirement.Move, WorldState.CurrentTime);
            _keepMovingUntil[slot] = WorldState.FutureTime(0.7d);
        }
    }
}

sealed class LightlessWorld(BossModule module) : Components.RaidwideCast(module, (uint)AID.LightlessWorldCastbar);

sealed class PassageOfNaught(BossModule module) : Components.SimpleAOEGroups(module, [(uint)AID.PassageOfNaught, (uint)AID.PassageOfNaught2, (uint)AID.PassageOfNaught1], new AOEShapeRect(80f, 8f));

sealed class ShroudedHoly(BossModule module) : Components.StackWithCastTargets(module, (uint)AID.ShroudedHolyTargets, 6f, 4, 4);

sealed class DimensionZero(BossModule module) : Components.GenericBaitStack(module, (uint)AID.DimensionZeroHits)
{
    private int hits = 0;
    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.DimensionZeroTarget)
        {
            var p = WorldState.Actors.Find(targetID);
            if (p != null)
            {
                hits = 0; //reset your counter, dummy.
                CurrentBaits.Add(new(Module.PrimaryActor, p, new AOEShapeRect(60f, 4f)));
            }
        }
    }
    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.DimensionZeroHits)
        {
            hits++;
            if (hits >= 3)
            {
                CurrentBaits.Clear();
            }
        }
    }
}

sealed class ArenaChanges(BossModule module) : BossComponent(module)
{
    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.LoomingEmptinessKillzone)
        {
            Arena.Bounds = new ArenaBoundsCircle(40f); // encompasses the towers, haven't tested for a real border.
        }
    }

    public override void OnActorDeath(Actor actor)
    {
        if (actor.OID == (uint)OID.BeaconInTheDark)
        {
            Arena.Bounds = new ArenaBoundsCircle(20f); // back to normal when the last add dies
        }
    }
}

[ModuleInfo(BossModuleInfo.Maturity.Contributed, PrimaryActorOID = (uint)OID.Enuo, Contributors = "HerStolenLight", GroupType = BossModuleInfo.GroupType.CFC, GroupID = 1116u, NameID = 14749u, PlanLevel = 0)]
public sealed class Ex8Enuo(WorldState ws, Actor primary) : BossModule(ws, primary, new(100f, 100f), new ArenaBoundsCircle(20f))
{
    private Actor? _castingadd;
    private Actor? _breachadd;
    public Actor? CastingAdd() => _castingadd;
    public Actor? BeaconAdd() => _breachadd;

    protected override void UpdateModule()
    {
        _castingadd ??= GetActor((uint)OID.LoomingShadow);
        _breachadd ??= GetActor((uint)OID.BeaconInTheDark);
    }
}

