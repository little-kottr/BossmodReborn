namespace BossMod.Dawntrail.Extreme.Ex6GuardianArkveld;

sealed class GuardianWyvernsSiegeflight(BossModule module) : Components.GenericAOEs(module)
{
    private readonly List<AOEInstance> _aoes = [with(3)];
    private readonly AOEShapeRect rectFirst = new(40f, 4f), rectGuardian = new(40f, 8f), rectWyvern = new(40f, 9f);
    private readonly List<(ulong actor, WDir offset)> offsets = [with(2)];

    // Game8 macro: "4:4, boss-relative after the dash: MT H1 D1 D2 at the boss's end, ST H2 D3 D4 in the middle; before the dash lean to the left as you face the boss".
    // 15 Japanese Summoner kills, in the frame of the dash (origin = arena centre, along = dash direction, right = boss's right; the boss stops about 14 past the centre):
    //   middle hit after the dash: ST group at (-1, 12) from the cast start on, MT group at about (13, 10);
    //   sides hit after the dash: ST group waits at (-2, 8) until the lane has been hit (6.5s), in the lane at (0, 0) by 9-10s; MT group at about (12, 0).
    private bool _dashSeen;
    private bool _guardian;
    private WDir _dash;
    private DateTime _seenAt;
    private DateTime _laneAt;

    private (WPos spot, DateTime deadline)? Game8Spot(int slot, PartyRolesConfig.Assignment assignment)
    {
        if (!_dashSeen || !Ex6Game8.Config.StacksGame8)
        {
            return null;
        }
        var now = WorldState.CurrentTime;
        var lp = Ex6Game8.LightParty(assignment);
        if (lp == 0 || now < _seenAt.AddSeconds(Ex6Game8.Reaction))
        {
            return null;
        }
        var right = new WDir(-_dash.Z, _dash.X);
        var c = Arena.Center;
        var resolve = _laneAt.AddSeconds(3.5d);
        WPos spot;
        var deadline = resolve;
        var waitingForLane = false;
        if (_guardian)
        {
            spot = lp == 2 ? c - 1f * _dash + 12f * right : c + 13f * _dash + 10f * right;
        }
        else if (now < _laneAt.AddSeconds(0.5d))
        {
            // between the lane (4 wide each side) and where the side hit is drawn (from 8)
            spot = lp == 2 ? c - 2f * _dash + 6.5f * right : c + 11f * _dash + 6.5f * right;
            deadline = _laneAt;
            waitingForLane = true;
        }
        else
        {
            spot = lp == 2 ? c : c + 12f * _dash;
            waitingForLane = now < _laneAt.AddSeconds(2.5d); // the healer needs a moment to step into the lane too
        }
        // if the healer carrying this group's stack stands somewhere else, leave it to the stack itself and go with the healer.
        // Not for that healer: they are the one who has to walk to the spot (12-15: the spot vanished for the Astrologian when the marker appeared)
        var target = Ex6Game8.OwnStackTarget(Module, slot);
        if (target != null && target != Raid[slot] && !waitingForLane && !target.Position.InCircle(spot, 4.5f))
        {
            return null;
        }
        return (spot, deadline);
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);
        var g = Game8Spot(slot, assignment);
        if (g != null)
        {
            hints.AddGoalSpot(g.Value.spot, _guardian ? 2f : 1.5f, g.Value.deadline);
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        var g = Game8Spot(pcSlot, Ex6Game8.Roles[Raid.Members[pcSlot].ContentId]);
        if (g != null)
        {
            Arena.ZoneCircleOutline(g.Value.spot, 1.5f, Colors.Safe);
        }
    }

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => CollectionsMarshal.AsSpan(_aoes);

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        var id = spell.Action.ID;
        if (id is (uint)AID.GuardianSiegeflight1 or (uint)AID.GuardianSiegeflight2 or (uint)AID.WyvernsSiegeflight1 or (uint)AID.WyvernsSiegeflight2)
        {
            _dashSeen = true;
            _guardian = id is (uint)AID.GuardianSiegeflight1 or (uint)AID.GuardianSiegeflight2;
            _dash = spell.Rotation.ToDirection();
            _seenAt = WorldState.CurrentTime;
            _laneAt = Module.CastFinishAt(spell);
        }
        switch (id)
        {
            case (uint)AID.GuardianSiegeflight1:
            case (uint)AID.GuardianSiegeflight2:
            case (uint)AID.WyvernsSiegeflight1:
            case (uint)AID.WyvernsSiegeflight2:
                AddAOE(rectFirst, spell.LocXZ, spell.Rotation);
                SortAOEs();
                break;
            case (uint)AID.GuardianResonanceRect1:
            case (uint)AID.GuardianResonanceRect2:
                AddAOE(rectGuardian, spell.LocXZ, spell.Rotation);
                SortAOEs();
                break;
            case (uint)AID.WyvernsRadianceSides1:
            case (uint)AID.WyvernsRadianceSides2:
            case (uint)AID.WyvernsRadianceSides3:
            case (uint)AID.WyvernsRadianceSides4:
                var loc = spell.LocXZ;
                var rot = spell.Rotation;
                var dir = -4f * rot.ToDirection();
                var offset = id is (uint)AID.WyvernsRadianceSides1 or (uint)AID.WyvernsRadianceSides4 ? dir.OrthoL() : dir.OrthoR();
                AddAOE(rectWyvern, loc + offset, rot);
                offsets.Add((caster.InstanceID, offset));
                SortAOEs();
                break;
        }
        void AddAOE(AOEShapeRect rect, WPos position, Angle rotation, double delay = default) => _aoes.Add(new(rect, position, rotation, Module.CastFinishAt(spell, delay), actorID: caster.InstanceID, shapeDistance: rect.Distance(position, rotation)));
        void SortAOEs()
        {
            var count = _aoes.Count;
            if (count == 2)
            {
                var aoes = CollectionsMarshal.AsSpan(_aoes);
                ref var aoe1 = ref aoes[0];
                ref var aoe2 = ref aoes[1];
                if (aoe1.Activation > aoe2.Activation)
                {
                    (aoe1, aoe2) = (aoe2, aoe1);
                }
            }
            else if (count == 3)
            {
                SortHelpers.SortAOEByActivation(_aoes);
            }
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.GuardianSiegeflight1:
            case (uint)AID.GuardianSiegeflight2:
            case (uint)AID.WyvernsSiegeflight1:
            case (uint)AID.WyvernsSiegeflight2:
            case (uint)AID.GuardianResonanceRect1:
            case (uint)AID.GuardianResonanceRect2:
            case (uint)AID.WyvernsRadianceSides1:
            case (uint)AID.WyvernsRadianceSides2:
            case (uint)AID.WyvernsRadianceSides3:
            case (uint)AID.WyvernsRadianceSides4:
                ++NumCasts;
                var count = _aoes.Count;
                if (count != 0)
                {
                    _aoes.RemoveAt(0);

                    if (count == 3)
                    {
                        var aoes = CollectionsMarshal.AsSpan(_aoes);
                        var offs = CollectionsMarshal.AsSpan(offsets);
                        var lenA = aoes.Length;
                        var lenO = offs.Length;

                        for (var i = 0; i < lenA; ++i)
                        {
                            ref var aoe = ref aoes[i];
                            for (var j = 0; j < lenO; ++j)
                            {
                                ref var o = ref offs[j];
                                if (o.actor == aoe.ActorID)
                                {
                                    aoe.Origin -= o.offset;
                                    break;
                                }
                            }
                        }
                    }
                    else if (count == 1)
                    {
                        offsets.Clear();
                    }
                }
                break;
        }
    }
}
