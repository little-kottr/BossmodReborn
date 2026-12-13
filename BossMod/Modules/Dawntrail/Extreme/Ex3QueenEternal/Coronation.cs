namespace BossMod.Dawntrail.Extreme.Ex3QueenEternal;

sealed class Coronation(BossModule module) : Components.GenericAOEs(module, (uint)AID.RuthlessRegalia)
{
    public struct Group
    {
        public required Actor Source;
        public WPos Start; // where the terminal stood when the tethers appeared (the middle of an edge)
        public Actor? LeftPartner;
        public Actor? RightPartner;

        public readonly bool Contains(Actor player) => LeftPartner == player || RightPartner == player;
    }

    public readonly List<Group> Groups = [with(4)];
    private DateTime _activation;
    private readonly Ex3QueenEternalConfig _config = Service.Config.Get<Ex3QueenEternalConfig>();

    private static readonly AOEShapeRect _shape = new(100f, 6f);

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        var count = Groups.Count;
        if (count == 0)
            return [];
        var aoes = new AOEInstance[count];
        for (var i = 0; i < count; ++i)
        {
            var g = Groups[i];
            aoes[i] = new(_shape, g.Source.Position, g.Source.Rotation, _activation);
        }
        return aoes;
    }

    public override PlayerPriority CalcPriority(int pcSlot, Actor pc, int playerSlot, Actor player, ref uint customColor)
    {
        var count = Groups.Count;
        var index = -1;
        for (var i = 0; i < count; ++i)
        {
            var g = Groups[i];
            if (g.Contains(pc))
            {
                index = i;
                break;
            }
        }
        return index >= 0 && Groups[index].Contains(player) ? PlayerPriority.Interesting : PlayerPriority.Irrelevant;
    }

    // Game8 (Hamukatsu macro, game8.jp/ff14/641571): the eight players stand on the four edge middles and the four corners, so the beams
    // (12 wide, fired from between each terminal's two players) leave the rim and a cross through the middle free, and the radius 16
    // Atomic Ray circles do not overlap. Own recordings, 7 terminals where both partners stood on a marker: the right-hand tether (270)
    // was on the terminal's own edge middle and the left-hand one (271) on the corner clockwise from it in all 7.
    // 2026-12-11 21:16 and 23:56: with no spot given, the Bard stood near the middle of the arena, inside its own terminal's beam, both times.
    private WPos? Spot(Actor player)
    {
        if (!_config.CoronationGame8 || Groups.Count == 0 || _activation == default || WorldState.CurrentTime < _activation.AddSeconds(-9.6d))
        {
            return null; // the tethers have to be on screen for a moment before anyone runs
        }
        var center = new WPos(100f, 100f);
        var count = Groups.Count;
        for (var i = 0; i < count; ++i)
        {
            var g = Groups[i];
            if (!g.Contains(player))
            {
                continue;
            }
            var d = g.Start - center;
            if (d.LengthSq() < 100f)
            {
                return null;
            }
            var edge = Math.Abs(d.X) > Math.Abs(d.Z) ? new WDir(Math.Sign(d.X), 0f) : new WDir(0f, Math.Sign(d.Z));
            return center + 19f * (g.RightPartner == player ? edge : edge + new WDir(-edge.Z, edge.X));
        }
        return null;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);
        if (Spot(actor) is WPos spot)
        {
            hints.AddGoalSpot(spot, 1f, _activation);
            hints.GroundSpots.Add(spot); // for a host to mark on the floor: the corner or edge middle that is this player's
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (Spot(pc) is WPos spot)
        {
            Arena.ZoneCircleOutline(spot, 1f, Colors.Safe);
        }
        foreach (ref var g in Groups.AsSpan())
        {
            Arena.Actor(g.Source, Colors.Object, true);
            if (g.Contains(pc))
            {
                if (g.LeftPartner != null)
                    Arena.AddLine(g.LeftPartner.Position, g.Source.Position);
                if (g.RightPartner != null)
                    Arena.AddLine(g.RightPartner.Position, g.Source.Position);
            }
        }
    }

    public override void OnTethered(Actor source, in ActorTetherInfo tether)
    {
        if (tether.ID is (uint)TetherID.CoronationL or (uint)TetherID.CoronationR)
        {
            _activation = WorldState.FutureTime(10.1d);
            var count = Groups.Count;
            var index = -1;
            for (var i = 0; i < count; ++i)
            {
                var g = Groups[i];
                if (g.Source.InstanceID == tether.Target)
                {
                    index = i;
                    break;
                }
            }
            if (index < 0 && WorldState.Actors.Find(tether.Target) is var target && target != null)
            {
                index = Groups.Count;
                Groups.Add(new() { Source = target, Start = target.Position });
            }
            if (index >= 0)
            {
                ref var group = ref Groups.Ref(index);
                ref var partner = ref tether.ID == (uint)TetherID.CoronationL ? ref group.LeftPartner : ref group.RightPartner;
                if (partner != null)
                    ReportError($"Both {source} and {partner} have identical tether");
                partner = source;
            }
        }
    }
}

sealed class AtomicRay(BossModule module) : Components.SpreadFromCastTargets(module, (uint)AID.AtomicRayAOE, 16f);
