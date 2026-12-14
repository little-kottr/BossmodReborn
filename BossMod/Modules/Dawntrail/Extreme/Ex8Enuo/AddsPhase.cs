namespace BossMod.Dawntrail.Extreme.Ex8Enuo;

sealed class LoomingShadowAdd(BossModule module) : Components.Adds(module, (uint)OID.LoomingShadow);

sealed class AggressiveShadowAdd(BossModule module) : Components.Adds(module, (uint)OID.AggressiveShadow);

sealed class SupportShadowAdds(BossModule module) : Components.AddsMulti(module, [(uint)OID.ProtectiveShadow, (uint)OID.SoothingShadow]);

sealed class BeaconAdd(BossModule module) : Components.Adds(module, (uint)OID.BeaconInTheDark);

sealed class LoomingEmptinessKB(BossModule module) : Components.SimpleKnockbacks(module, (uint)AID.LoomingEmptinessKnockback, 20f);

sealed class LoomingEmptinessKillZone(BossModule module) : Components.SimpleAOEs(module, (uint)AID.LoomingEmptinessKillzone, 8f);

sealed class EmptyShadowTower(BossModule module) : Components.CastTowers(module, (uint)AID.EmptyShadow, 7f)
{
    private BitMask badsoakers;

    // Game8: healers and ranged take the west side of the add phase, tanks and melee the east side
    // (towers and cones in 15 kills: healers west 60/60, tanks east 60/60, melee east 56/57, physical ranged west 28/28, Summoner west 26/30)
    private BitMask Game8Side(WPos tower)
    {
        BitMask mask = default;
        if (!Service.Config.Get<Ex8EnuoConfig>().Game8Assignments || MathF.Abs(tower.X - Arena.Center.X) < 1f)
        {
            return mask;
        }
        var west = tower.X < Arena.Center.X;
        foreach (var (slot, member) in Raid.WithSlot(true, true, true))
        {
            var wantsWest = member.Role is Role.Healer or Role.Ranged;
            if (wantsWest != west)
            {
                mask.Set(slot);
            }
        }
        return mask;
    }

    // Game8 macro: the four towers of a set are taken in turn clockwise from the A marker (north) - MT, ST, H1, H2 in the tank and healer
    // set, D1, D2, D3, D4 in the other. 11 Dec recording (Bard as D3): the damage dealers stood in turns 1 to 4 in that order in 4 of 4 sets,
    // tanks and healers in 3 of 4 (one tower left empty in the fourth). Players without a party slot keep the west/east split above.
    private static readonly PartyRolesConfig _roles = Service.Config.Get<PartyRolesConfig>();

    private static int Game8Turn(PartyRolesConfig.Assignment a) => a switch
    {
        PartyRolesConfig.Assignment.MT or PartyRolesConfig.Assignment.M1 => 0,
        PartyRolesConfig.Assignment.OT or PartyRolesConfig.Assignment.M2 => 1,
        PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.R1 => 2,
        PartyRolesConfig.Assignment.H2 or PartyRolesConfig.Assignment.R2 => 3,
        _ => -1
    };

    private void Game8Turns()
    {
        if (Towers.Count != 4 || !Service.Config.Get<Ex8EnuoConfig>().Game8Assignments)
        {
            return;
        }
        var towers = CollectionsMarshal.AsSpan(Towers);
        var center = Arena.Center;
        Span<float> angle = stackalloc float[4]; // compass angle, clockwise from north
        for (var i = 0; i < 4; ++i)
        {
            var d = towers[i].Position - center;
            var a = MathF.Atan2(d.X, -d.Z);
            angle[i] = a < 0f ? a + MathF.Tau : a;
        }
        for (var i = 0; i < 4; ++i)
        {
            var turn = 0;
            for (var j = 0; j < 4; ++j)
            {
                if (j != i && angle[j] < angle[i])
                {
                    ++turn;
                }
            }
            var side = Game8Side(towers[i].Position);
            var mask = badsoakers;
            foreach (var (slot, member) in Raid.WithSlot(true, true, true))
            {
                var want = Game8Turn(_roles[Raid.Members[slot].ContentId]);
                if (want >= 0 ? want != turn : side[slot])
                {
                    mask.Set(slot);
                }
            }
            towers[i].ForbiddenSoakers = mask;
        }
    }

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.VoidTurbulanceCone)
        {
            var slot = Raid.FindSlot(targetID);
            badsoakers.Set(slot);
            // the marks and the towers come in the same moment: a mark that arrives second still has to reach the towers
            if (slot >= 0)
            {
                var towers = CollectionsMarshal.AsSpan(Towers);
                for (var i = 0; i < towers.Length; ++i)
                {
                    towers[i].ForbiddenSoakers.Set(slot);
                }
                Game8Turns();
            }
        }
    }
    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.VoidalTurbulenceCone)
        {
            badsoakers = default;
        }
    }
    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == WatchedAction)
        {
            Towers.Add(new(spell.LocXZ, Radius, MinSoakers, MaxSoakers, activation: Module.CastFinishAt(spell), actorID: caster.InstanceID, forbiddenSoakers: badsoakers | Game8Side(spell.LocXZ)));
            Game8Turns();
        }
    }
}

//Cone halfangle is an estimate here, but 30 Degrees looks pretty close.
sealed class VoidalTurbulanceCone(BossModule module) : Components.BaitAwayIcon(module, new AOEShapeCone(60f, 30f.Degrees()), (uint)IconID.VoidTurbulanceCone, (uint)AID.VoidalTurbulenceCone)
{
    public override Actor? BaitSource(Actor target)
    {
        var enemies = Module.Enemies((uint)OID.LoomingShadow);
        var count = enemies.Count;
        if (count == 0)
        {
            return null;
        }
        return enemies[0];
    }
}
// The add's own cast bar (DemonEyeCastbar, 4.0 s) ends about 1.1 s before the gaze lands; the helper's cast (DemonEyeGaze, 5.0 s) is the gaze itself.
// Measured on 12-14: cast bar event 3.97 s after it appears, gaze 5.10 s. Timed by the cast bar, the character turned back before the gaze had landed.
sealed class DemonEye(BossModule module) : Components.CastGaze(module, (uint)AID.DemonEyeGaze);

sealed class DrainTouch(BossModule module) : Components.CastInterruptHint(module, (uint)AID.DrainTouch);

sealed class WeightofNothing(BossModule module) : Components.BaitAwayCast(module, (uint)AID.WeightOfNothing, new AOEShapeRect(100f, 4f));

sealed class CurseoftheFlesh(BossModule module) : Components.CleansableDebuff(module, (uint)SID.Disease);
sealed class Nothingness(BossModule module) : Components.SimpleAOEs(module, (uint)AID.Nothingness, new AOEShapeRect(100f, 2f));
sealed class SelfDestruct(BossModule module) : Components.RaidwideCast(module, (uint)AID.SelfDestruct);
