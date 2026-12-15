namespace BossMod.Dawntrail.Extreme.Ex6GuardianArkveld;

sealed class WyvernsWeal(BossModule module) : Components.GenericBaitAway(module)
{
    private readonly AOEShapeRect rect = new(60f, 3f);
    public int NumFinishedLasers;

    // Party macro "beam bait: east, west, east". Positions from 15 Japanese kills, t = seconds after the first marker; the boss stays at the north edge.
    //  +0  marker 1: the marked player goes east of the boss (107.5, 82.4), everyone else west (90.6, 83.9; all 105 unmarked players were west at +8).
    //  +8  laser 1 is cast at the east; its target walks over to the west group (there by +14).
    // +10  marker 2: that player just stays in the west group.
    // +17  stack markers on the healers, +18 laser 2 is cast at the west. Everyone leaves for the stacks when the markers appear
    //      (the laser's target a second after its cast starts): ST group east (115.7, 92.2), MT group north-east (109.1, 83.7). Stacks go off at +26.
    // +19  marker 3: that player takes the stack as usual, then stands at (111.3, 85.2) for laser 3 (+27.5) and runs west once it is cast.
    //      The ST group runs west ahead of the beam right after the stack, about (85, 91) by +34; the spread markers appear at +32.
    private readonly List<(Actor target, DateTime at)> _marks = [];
    private readonly List<DateTime> _lasers = [];
    private DateTime _stackSeenAt;
    private DateTime _stackDoneAt;
    private bool _spreadSeen;
    private bool _mirror;

    private static readonly WPos _west = new(90.6f, 83.9f);
    private static readonly WPos _beamEast1 = new(107.5f, 82.4f);
    private static readonly WPos _beamEast3 = new(111.3f, 85.2f);
    private static readonly WPos _stackEast = new(115.7f, 92.2f);
    private static readonly WPos _stackNorthEast = new(109.1f, 83.7f);
    private static readonly WPos _westRun = new(85f, 91f);
    private static readonly WPos _westRunNorth = new(91.5f, 84.5f); // the MT group after its north-east stack: back to the west spot (14 sets, 46 of 51 players)

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.WyvernsWeal)
        {
            CurrentBaits.Add(new(Module.PrimaryActor, actor, rect, WorldState.FutureTime(8.1d)));
            _marks.Add((actor, WorldState.CurrentTime));
        }
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.WyvernsWealFirst:
                if (CurrentBaits.Count != 0)
                {
                    CurrentBaits.RemoveAt(0);
                }
                _lasers.Add(WorldState.CurrentTime);
                break;
            case (uint)AID.WhiteFlash:
                if (_stackSeenAt == default)
                {
                    _stackSeenAt = WorldState.CurrentTime;
                }
                break;
            case (uint)AID.WildEnergy:
                _spreadSeen = true;
                break;
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.WhiteFlash && _stackDoneAt == default)
        {
            _stackDoneAt = WorldState.CurrentTime;
        }
    }

    public override void OnActorModelStateChange(Actor actor, byte modelState, byte animState1, byte animState2)
    {
        if (actor == Module.PrimaryActor && modelState == 0 && animState1 == 0 && animState2 == 1)
        {
            ++NumFinishedLasers;
        }
    }

    public override void Update()
    {
        // Some parties do it the other way round (west, east, west). Where the others gather for beam 1 decides it; settled when laser 1 is cast.
        if (_marks.Count == 0 || _lasers.Count != 0 || WorldState.CurrentTime < _marks[0].at.AddSeconds(4d))
        {
            return;
        }
        var first = _marks[0].target;
        var pc = Raid.Player();
        int west = 0, east = 0;
        var party = Raid.WithoutSlot(false, true, true);
        for (var i = 0; i < party.Length; ++i)
        {
            var p = party[i];
            if (p == first || p == pc || p.Position.Z > 92f)
            {
                continue;
            }
            if (p.Position.X < 96f)
            {
                ++west;
            }
            else if (p.Position.X > 104f)
            {
                ++east;
            }
        }
        _mirror = east >= 4 && west <= 1;
    }

    private static WPos? StackSpot(int lightParty) => lightParty == 2 ? _stackEast : lightParty == 1 ? _stackNorthEast : null;

    private WPos? RawSpot(int marked, int lightParty, DateTime now)
    {
        if (_stackDoneAt != default)
        {
            if (now < _stackDoneAt.AddSeconds(0.5d))
            {
                return StackSpot(lightParty);
            }
            if (marked == 2)
            {
                return _lasers.Count < 3 || now < _lasers[2].AddSeconds(Ex6Game8.Reaction) ? _beamEast3 : _westRun;
            }
            // beam 3 starts in the east, 0.8 y from the north-east stack spot, and sweeps west: both groups leave right after the stacks
            return lightParty == 2 ? _westRun : lightParty == 1 ? _westRunNorth : null;
        }
        if (_stackSeenAt != default)
        {
            if (marked == 1 && (_lasers.Count < 2 || now < _lasers[1].AddSeconds(Ex6Game8.Reaction)))
            {
                return _west;
            }
            return now < _stackSeenAt.AddSeconds(Ex6Game8.Reaction) ? _west : StackSpot(lightParty);
        }
        if (marked == 0 && (_lasers.Count == 0 || now < _lasers[0].AddSeconds(Ex6Game8.Reaction)))
        {
            return _beamEast1;
        }
        return _west;
    }

    private WPos? Game8Spot(int slot, Actor actor, PartyRolesConfig.Assignment assignment)
    {
        if (!Ex6Game8.Config.WealGame8 || _marks.Count == 0 || _spreadSeen)
        {
            return null;
        }
        var now = WorldState.CurrentTime;
        if (now < _marks[0].at.AddSeconds(Ex6Game8.Reaction))
        {
            return null;
        }
        var marked = -1;
        for (var i = 0; i < _marks.Count; ++i)
        {
            if (_marks[i].target == actor)
            {
                marked = i;
                break;
            }
        }
        var raw = RawSpot(marked, Ex6Game8.LightParty(assignment), now);
        if (raw == null)
        {
            return null;
        }
        var spot = _mirror ? new WPos(200f - raw.Value.X, raw.Value.Z) : raw.Value;
        // stack phase: if the healer carrying this group's stack ended up somewhere else, go with the healer
        if (_stackSeenAt != default && _stackDoneAt == default && now >= _stackSeenAt.AddSeconds(5d)
            && Ex6Game8.OwnStackTarget(Module, slot) is Actor healer && healer != actor && !healer.Position.InCircle(spot, 4.5f) && (raw.Value == _stackEast || raw.Value == _stackNorthEast))
        {
            return null;
        }
        return spot;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        var spot = Game8Spot(slot, actor, assignment);
        if (spot == null)
        {
            base.AddAIHints(slot, actor, assignment, hints);
            return;
        }
        // The macro keeps the group next to the marked player on purpose, so the generic "keep the bait away from the others" hints are left out here;
        // the lasers themselves are still dodged through WyvernsWealAOE.
        hints.AddGoalSpot(spot.Value, 1.5f, WorldState.FutureTime(1.5d));
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        base.DrawArenaForeground(pcSlot, pc);
        var spot = Game8Spot(pcSlot, pc, Ex6Game8.Roles[Raid.Members[pcSlot].ContentId]);
        if (spot != null)
        {
            Arena.ZoneCircleOutline(spot.Value, 1.5f, Colors.Safe);
        }
    }
}

// I don't think its possible to predict the exact locations of this, so this might be the best we can do.
// the laser wil follow a random different player if the target dies
sealed class WyvernsWealAOE(BossModule module) : Components.SimpleAOEGroups(module, [(uint)AID.WyvernsWealFirst, (uint)AID.WyvernsWealRepeat], new AOEShapeRect(60f, 3f));
