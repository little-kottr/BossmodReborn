namespace BossMod.Dawntrail.Extreme.Ex5Necron;

[ConfigDisplay(Order = 0x012, Parent = typeof(DawntrailConfig))]
public sealed class Ex5NecronConfig : ConfigNode
{
    [PropertyDisplay("Mass Macabre: tower routes of the party macro", tooltip: "First towers: tanks and melee north, healers and ranged south. Then MT 5, ST 6, H1 5 > 8 > 10, H2 6 > 7 > 9, D1+D2 4 > 7 > 9, D3+D4 3 > 8 > 10, each tower only after the earlier one on the route is gone, and at the Memento Mori everyone takes the half of their next tower (MT, H1, D3, D4 west). Needs all eight party roles assigned. Also used by AI.")]
    public bool MassMacabreGame8 = true;

    [PropertyDisplay("Smite of Gloom: Game8 spread spots for the two ranged", tooltip: "The six non-tanks spread on the half the tanks are not on (2 columns x 3 rows): ranged take the south row, R1 the west column and R2 the east column. The side comes from the Memento Mori cast: the light half, where the macro puts everyone but the tanks. Also used by AI.")]
    public bool SmiteOfGloomGame8 = true;

    [PropertyDisplay("Shockwave stacks: DPS stack on their own partner", tooltip: "Pairs (Fourfold): M1 with MT, M2 with OT, R1 with H1, R2 with H2. Light parties (Twofold): MT/H1/M1/R1 with MT, the rest with OT. In Japanese Summoner kills the Summoner in the R2 slot always shared with a healer on the east side. AI stands on the partner; the two ranged stay in the partner's cone and prefer their pair's waymark (B or C inside, 2 or 3 outside, whichever the Aetherblight leaves safe).")]
    public bool ShockwaveGame8 = true;

    [PropertyDisplay("The End's Embrace: Game8 spread spots for the two ranged", tooltip: "Ranged take the inner south spots: R1 about (95, 104.5), R2 about (106, 106). Tanks and melee were north, healers on the outside south in the Japanese kills checked. Also used by AI.")]
    public bool TheEndsEmbraceGame8 = true;

    [PropertyDisplay("Grand Cross: Game8 pairs", tooltip: "Each pair has two base directions: MT+D1 north-west/north, ST+D2 north-east/east, H2+D4 south-east/south, H1+D3 south-west/west. Whoever has no marker takes the tower in front of the pair; whoever has the marker stands on the pair's other direction at the edge. Also used by AI. Needs party roles to be assigned.")]
    public bool GrandCrossGame8 = true;

    [PropertyDisplay("Fear of Death: Game8 spots for the two ranged", tooltip: "Both ranged spread on the south side while the pools and hands appear: R1 about (95.7, 111), R2 about (104, 110.5). Also used by AI.")]
    public bool FearOfDeathGame8 = true;

    [PropertyDisplay("Blue Shockwave: non-tanks stay put until the cone is about to land", tooltip: "The tanks carry the tankbuster cones to the north corners and the party stays in the middle (Japanese kills: the Summoner is 1.8 from the centre 4 seconds into the cast). With this on, AI only avoids a cone during its last 1.5 seconds instead of from the start of the cast.")]
    public bool TankbusterLateGame8 = true;
}

// Where the Summoner stood still (at least 4s within 1.5 units) in Japanese kills on FFLogs, keyed by the enemy cast that had just started.
// Kept only when the stop shows up in at least 60% of the kills and 80% of those stops lie within 4 units of each other.
// 6 Summoner kills.
sealed class Ex5IdleSpots(BossModule module) : Components.IdleSpots(module,
[
    (0u, 0, 103f, 103f), (44592u, 1, 100.5f, 101.5f), (44556u, 2, 103f, 100f), (44592u, 2, 100.5f, 99f), (44575u, 1, 100f, 100f),
    (44564u, 1, 105.5f, 98.5f), (45168u, 1, 103f, 90.5f)
]);

// 8 Japanese kills: of the caster Addles tied to a raidwide, 6 were on Fear of Death; nothing else more than twice.
sealed class Ex5AutoAddle(BossModule module) : Components.AutoAddle(module, [(uint)AID.FearOfDeath]);

// First Smite of Gloom (radius 10 spread on everyone). In 6 Japanese kills and one recorded JP party pull the tanks took one half of the arena
// and the other six a 2x3 grid on the other half: melee north row (z 86), healers middle row (z ~100), ranged south row (z 114);
// columns at x 107/117 (party east) or 83/93 (party west). The caster was always in the eastern column, the physical ranged in the western one.
// The ranged and the healers get a spot here. 49 kills: the healers stand on the middle row (z 100.2), H1 in the physical ranged's
// column (83.0 or 106.7; 33 of 49 within 3) and H2 in the caster's (93.2 or 117.2; 38 of 49).
// The party is in place several seconds before the 3.7s cast, so this starts with the Memento Mori cast 8.1s before it.
// That cast also gives the side (the macro's light half): 44566 -> party east in 21 of 21 kills, 44565 -> party west in 29 of 29.
// The Summoner is on the party half 2.4s (median) after the cast starts, so the spot appears 1s into the cast.
// The spot is a role spot: the stock "stay 10 away from everyone" circles of neighbours still walking in do not push the character off it.
sealed class SmiteOfGloomGame8(BossModule module) : BossComponent(module)
{
    private readonly Ex5NecronConfig _config = Service.Config.Get<Ex5NecronConfig>();
    private readonly PartyRolesConfig _roles = Service.Config.Get<PartyRolesConfig>();
    private bool _active;
    private bool _armedOnce;
    private bool _seen;
    private int _castSide; // +1 party east, -1 party west, 0 unknown (then read from the party)
    private DateTime _seenAt;
    private DateTime _resolveAt;

    private const double SeenReaction = 1d;

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (_seen)
        {
            return;
        }
        if (spell.Action.ID is (uint)AID.MementoMori1 or (uint)AID.MementoMori2 && !_armedOnce)
        {
            _armedOnce = true;
            _active = true;
            _castSide = spell.Action.ID == (uint)AID.MementoMori1 ? 1 : -1;
            _seenAt = WorldState.CurrentTime;
            _resolveAt = WorldState.FutureTime(12d);
        }
        else if (spell.Action.ID == (uint)AID.SmiteOfGloom)
        {
            _active = true;
            _resolveAt = Module.CastFinishAt(spell);
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.SmiteOfGloom)
        {
            _active = false;
            _seen = true;
        }
    }

    public override void Update()
    {
        if (_active && WorldState.CurrentTime > _resolveAt.AddSeconds(2d))
        {
            _active = false;
        }
    }

    // +1 party on the east half, -1 west, 0 not clear yet
    private int PartySide(Actor self)
    {
        int west = 0, east = 0, tanksWest = 0, tanksEast = 0;
        foreach (var member in Raid.WithoutSlot(false, true, true))
        {
            if (member == self)
            {
                continue;
            }
            var x = member.Position.X;
            if (member.Role == Role.Tank)
            {
                if (x < 100f)
                {
                    ++tanksWest;
                }
                else
                {
                    ++tanksEast;
                }
            }
            else if (x < 98f)
            {
                ++west;
            }
            else if (x > 102f)
            {
                ++east;
            }
        }
        if (west >= 4 && east == 0)
        {
            return -1;
        }
        if (east >= 4 && west == 0)
        {
            return 1;
        }
        if (tanksWest == 2 && tanksEast == 0)
        {
            return 1;
        }
        if (tanksEast == 2 && tanksWest == 0)
        {
            return -1;
        }
        return 0;
    }

    private WPos? Spot(Actor actor, PartyRolesConfig.Assignment assignment)
    {
        if (!_active || !_config.SmiteOfGloomGame8 || assignment is not (PartyRolesConfig.Assignment.R1 or PartyRolesConfig.Assignment.R2 or PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.H2))
        {
            return null;
        }
        if (WorldState.CurrentTime < _seenAt.AddSeconds(SeenReaction))
        {
            return null;
        }
        var side = _castSide != 0 ? _castSide : PartySide(actor);
        if (side == 0)
        {
            return null;
        }
        var r2 = assignment is PartyRolesConfig.Assignment.R2 or PartyRolesConfig.Assignment.H2; // the eastern one of the two; H2 goes with R2, H1 with R1
        // one unit in from the south and east edges: the platform has no wall (Japanese Summoners stand at 117.4, 114.4)
        return new(side > 0 ? (r2 ? 117f : 106.5f) : (r2 ? 93.5f : 83.2f), assignment is PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.H2 ? 100.2f : 114f);
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (Spot(actor, assignment) is WPos spot)
        {
            hints.AddGoalSpot(spot, 1f, _resolveAt);
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (Spot(pc, _roles[Raid.Members[pcSlot].ContentId]) is WPos spot)
        {
            Arena.ZoneCircleOutline(spot, 1f, Colors.Safe);
        }
    }
}

// Shockwave cones are baited on tanks (two stacks of four) or on tanks and healers (four pairs). Stock logic lets a DPS join any of them.
// Japanese kills: pairs were always tank + melee and healer + ranged, the ranged on the same side as their healer.
// Waymarks (macro): A B C D are the pairs' inner spots, 1 2 3 4 the outer ones. 50 Summoner kills: at the cone the Summoner stood on C (98) or 3 (97)
// in 195 of 201, pairs and light parties alike, and the physical ranged on B or 2 the same way (137 of 139). Inner or outer follows the Aetherblight
// that resolves with the cone (donut / side lines -> inner, circle / middle line -> outer; 139 of 139).
// A Blight (5s cast, cone at 7s): the Summoner is on the marker 2.5s after the cast starts. A Season (cone at 18.4s) is a row of Aetherblights
// first; the pair takes its inner or outer waymark for each of them. Recorded pull: the healer used Rescue to put the character on the pair's
// waymark twice (while it shadowed the tank walking back from his tankbuster corner instead of waiting on the waymark like the rest of the group,
// and 13s before a Season cone while it stood elsewhere), so the waymark is held from 1s into the cast.
sealed class ShockwaveGame8(BossModule module) : BossComponent(module)
{
    private readonly Ex5NecronConfig _config = Service.Config.Get<Ex5NecronConfig>();
    private readonly PartyRolesConfig _roles = Service.Config.Get<PartyRolesConfig>();

    private static readonly WPos[] _inner = [new(97.6f, 91.5f), new(102.4f, 91.5f)]; // waymarks B, C
    private static readonly WPos[] _outer = [new(92.4f, 98.4f), new(107.6f, 98.4f)]; // waymarks 2, 3
    private static readonly AOEShapeCone _inPartnerCone = new(100f, 7f.Degrees()); // the pair cone is 20 degrees wide, the light party one 30
    private DateTime _seenAt;

    public override bool KeepOnPhaseChange => true;

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID is (uint)AID.TwofoldBlight or (uint)AID.FourfoldBlight or (uint)AID.TheSecondSeason or (uint)AID.TheFourthSeason)
        {
            _seenAt = WorldState.CurrentTime;
        }
    }

    // the pair's waymark for the two ranged and the two healers (49 kills: H1 on B or 2, H2 on C or 3 at 196 of 197 cones): the inner or the outer one, whichever the next Aetherblight leaves safe
    private WPos? Marker(PartyRolesConfig.Assignment assignment)
    {
        if (!_config.ShockwaveGame8 || assignment is not (PartyRolesConfig.Assignment.R1 or PartyRolesConfig.Assignment.R2 or PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.H2))
        {
            return null;
        }
        var baits = Module.FindComponent<Shockwave>()?.CurrentBaits;
        if (baits == null || baits.Count == 0)
        {
            return null;
        }
        if (WorldState.CurrentTime < _seenAt.AddSeconds(1d))
        {
            return null;
        }
        var blight = Module.FindComponent<Aetherblight>();
        var i = assignment is PartyRolesConfig.Assignment.R2 or PartyRolesConfig.Assignment.H2 ? 1 : 0;
        var inner = Snap(_inner[i]);
        var outer = Snap(_outer[i]);
        var innerHit = blight?.NextHits(inner);
        var outerHit = blight?.NextHits(outer);
        if (innerHit == null || outerHit == null || innerHit == outerHit)
        {
            return null;
        }
        return innerHit.Value ? outer : inner;
    }

    // Parties place the eight waymarks a little differently and letter them differently (recorded: outer east spot at (107.9, 98.0) as "3" in one
    // party and at (109.3, 97.9) as "D" in the next, whose group then stood at (110, 98)). So take the real waymark closest to the nominal spot.
    private WPos Snap(WPos nominal)
    {
        var best = nominal;
        var bestSq = 3.5f * 3.5f;
        for (var w = Waymark.A; w < Waymark.Count; ++w)
        {
            if (WorldState.Waymarks[w] is { } placed)
            {
                var pos = new WPos(placed.XZ());
                var sq = (pos - nominal).LengthSq();
                if (sq < bestSq)
                {
                    best = pos;
                    bestSq = sq;
                }
            }
        }
        return best;
    }

    private (WPos pos, DateTime activation)? Partner(PartyRolesConfig.Assignment assignment)
    {
        if (!_config.ShockwaveGame8)
        {
            return null;
        }
        var baits = Module.FindComponent<Shockwave>()?.CurrentBaits;
        if (baits == null || baits.Count == 0)
        {
            return null;
        }
        var pairs = baits.Count > 2;
        var want = assignment switch
        {
            PartyRolesConfig.Assignment.M1 => PartyRolesConfig.Assignment.MT,
            PartyRolesConfig.Assignment.M2 => PartyRolesConfig.Assignment.OT,
            PartyRolesConfig.Assignment.R1 => pairs ? PartyRolesConfig.Assignment.H1 : PartyRolesConfig.Assignment.MT,
            PartyRolesConfig.Assignment.R2 => pairs ? PartyRolesConfig.Assignment.H2 : PartyRolesConfig.Assignment.OT,
            PartyRolesConfig.Assignment.H1 => pairs ? PartyRolesConfig.Assignment.Unassigned : PartyRolesConfig.Assignment.MT,
            PartyRolesConfig.Assignment.H2 => pairs ? PartyRolesConfig.Assignment.Unassigned : PartyRolesConfig.Assignment.OT,
            _ => PartyRolesConfig.Assignment.Unassigned
        };
        if (want == PartyRolesConfig.Assignment.Unassigned)
        {
            return null;
        }
        for (var i = 0; i < baits.Count; ++i)
        {
            var target = baits[i].Target;
            var slot = Raid.FindSlot(target.InstanceID);
            if (slot >= 0 && _roles[Raid.Members[slot].ContentId] == want)
            {
                return (target.Position, baits[i].Activation);
            }
        }
        return null;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (Partner(assignment) is not { } partner)
        {
            // a healer who carries one of the four pair cones holds the pair's waymark and lets its ranged partner come to it
            if (assignment is PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.H2 && Marker(assignment) is WPos own)
            {
                var mine = Module.FindComponent<Shockwave>()!.CurrentBaits;
                for (var i = 0; i < mine.Count; ++i)
                {
                    if (mine[i].Target == actor)
                    {
                        hints.AddGoalSpot(own, 1.5f, mine[i].Activation);
                        break;
                    }
                }
            }
            return;
        }
        if (Marker(assignment) is WPos marker)
        {
            // Hold the pair's waymark and let the cone come to it. Only when nobody who carries a cone is at the waymark with 2.5s to go,
            // step into the partner's cone instead.
            var atMarker = false;
            var baits = Module.FindComponent<Shockwave>()!.CurrentBaits;
            for (var i = 0; i < baits.Count; ++i)
            {
                atMarker |= (baits[i].Target.Position - marker).LengthSq() <= 9f;
            }
            if (!atMarker && WorldState.CurrentTime >= partner.activation.AddSeconds(-2.5d))
            {
                var origin = Module.PrimaryActor.Position;
                hints.AddForbiddenZone(_inPartnerCone.InvertedDistance(origin, Angle.FromDirection(partner.pos - origin)), partner.activation);
            }
            else
            {
                hints.AddGoalSpot(marker, 1.5f, partner.activation);
            }
        }
        else
        {
            hints.AddForbiddenZone(new SDInvertedCircle(partner.pos, 1.5f), partner.activation);
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        var role = _roles[Raid.Members[pcSlot].ContentId];
        if (Partner(role) is { } partner)
        {
            Arena.ZoneCircleOutline(Marker(role) ?? partner.pos, 1.5f, Colors.Safe);
        }
    }
}

// The End's Embrace (radius 3 spread). Japanese Summoner kills: tanks outer north, melee inner north, healers outer south, ranged inner south;
// the R2 Summoner stood at about (106, 104-110), the other ranged at about (95, 104).
// Healers (49 kills): first time H1 x 88 (42 of 49 within 3) and H2 x 112.3 (44 of 49), z 104-110; second time on the party's row,
// H1 x 87.5 and H2 x 112.3 (45 and 44 of 49).
sealed class TheEndsEmbraceGame8(BossModule module) : BossComponent(module)
{
    private readonly Ex5NecronConfig _config = Service.Config.Get<Ex5NecronConfig>();
    private readonly PartyRolesConfig _roles = Service.Config.Get<PartyRolesConfig>();
    private bool _active;
    private int _count;
    private DateTime _seenAt;
    private DateTime _resolveAt;

    public override bool KeepOnPhaseChange => true;

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.TheEndsEmbraceVisual)
        {
            _active = true;
            ++_count;
            _seenAt = WorldState.CurrentTime;
            _resolveAt = Module.CastFinishAt(spell, 0.5d);
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.TheEndsEmbrace)
        {
            _active = false;
        }
    }

    public override void Update()
    {
        if (_active && WorldState.CurrentTime > _resolveAt.AddSeconds(3d))
        {
            _active = false;
        }
    }

    // 15 Japanese Summoner kills. First time: fixed spots (R2 104.5, 107). Second time the party forms one east-west row,
    // north (z 92.5, 10 kills) or south (z 103.5, 4 kills) of the middle, R1 at x 93 and R2 at x 107; the row is read from the party.
    private WPos? Spot(PartyRolesConfig.Assignment assignment, Actor actor)
    {
        if (!_active || !_config.TheEndsEmbraceGame8 || assignment is not (PartyRolesConfig.Assignment.R1 or PartyRolesConfig.Assignment.R2 or PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.H2))
        {
            return null;
        }
        if (WorldState.CurrentTime < _seenAt.AddSeconds(1d))
        {
            return null; // the cast bar has to be up for a moment before anyone walks to a spread spot
        }
        var r2 = assignment is PartyRolesConfig.Assignment.R2 or PartyRolesConfig.Assignment.H2; // the eastern one of the two; H2 goes with R2, H1 with R1
        if (_count <= 1)
        {
            return assignment is PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.H2 ? (r2 ? new WPos(112.3f, 106f) : new WPos(88f, 107f)) : r2 ? new WPos(104.5f, 107f) : new WPos(95f, 104.5f);
        }
        int north = 0, south = 0;
        foreach (var p in Raid.WithoutSlot(false, true, true))
        {
            if (p == actor)
            {
                continue;
            }
            if (p.Position.Z < 98f)
            {
                ++north;
            }
            else
            {
                ++south;
            }
        }
        if (Math.Abs(north - south) < 3)
        {
            return null;
        }
        return new WPos(assignment is PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.H2 ? (r2 ? 112.3f : 87.5f) : r2 ? 107f : 93f, north > south ? 92.5f : 103.5f);
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (Spot(assignment, actor) is WPos spot)
        {
            hints.AddGoalSpot(spot, 1.5f, _resolveAt);
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (Spot(_roles[Raid.Members[pcSlot].ContentId], pc) is WPos spot)
        {
            Arena.ZoneCircleOutline(spot, 1.5f, Colors.Safe);
        }
    }
}

// The platform has no wall. In a recorded pull every cell inside was covered by someone's spread circle, the character took the least bad one at
// the east edge, overshot it by 0.07 (x 118.07) and fell to its death. Pathfinding treats the edge cells as ordinary floor, so a 0.7 strip along
// all four edges is always forbidden for the AI.
sealed class EdgeGuardGame8(BossModule module) : BossComponent(module)
{
    private static readonly SDInvertedRect _inside = new(new WPos(100f, 100f), new WDir(0f, 1f), 14.3f, 14.3f, 17.3f);

    public override bool KeepOnPhaseChange => true;

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints) => hints.AddForbiddenZone(_inside);
}

// Shared helpers for the Game8 (Lucrezia) macro of Extreme Necron: game8.jp/ff14/709448
static class Ex5Game8
{
    public static readonly Ex5NecronConfig Config = Service.Config.Get<Ex5NecronConfig>();
    public static readonly PartyRolesConfig Roles = Service.Config.Get<PartyRolesConfig>();

    // Grand Cross pairs and their two base directions (compass degrees): MT+D1 NW/N, ST+D2 NE/E, H2+D4 SE/S, H1+D3 SW/W
    public static (float diagonal, float cardinal)? GrandCrossBase(PartyRolesConfig.Assignment a) => a switch
    {
        PartyRolesConfig.Assignment.MT or PartyRolesConfig.Assignment.M1 => (315f, 0f),
        PartyRolesConfig.Assignment.OT or PartyRolesConfig.Assignment.M2 => (45f, 90f),
        PartyRolesConfig.Assignment.H2 or PartyRolesConfig.Assignment.R2 => (135f, 180f),
        PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.R1 => (225f, 270f),
        _ => null
    };

    public static float Compass(WPos p, WPos center) => (180f - Angle.FromDirection(p - center).Deg + 360f) % 360f;

    private static bool SameSector(float towerCompass, (float diagonal, float cardinal) b)
    {
        static float Diff(float x, float y) => MathF.Abs((x - y + 540f) % 360f - 180f);
        return Diff(towerCompass, b.diagonal) < 20f || Diff(towerCompass, b.cardinal) < 20f;
    }

    // everyone who does not belong to the pair this tower stands in front of; empty if the option is off or roles are not set up
    public static BitMask GrandCrossTowerMask(BossModule module, WPos tower)
    {
        BitMask mask = default;
        if (!Config.GrandCrossGame8)
        {
            return mask;
        }
        var assignments = Roles.AssignmentsPerSlot(module.WorldState.Party);
        if (assignments.Length != 8)
        {
            return mask;
        }
        var compass = Compass(tower, module.Center);
        var owners = 0;
        for (var i = 0; i < 8; ++i)
        {
            if (GrandCrossBase(assignments[i]) is { } b && SameSector(compass, b))
            {
                ++owners;
            }
            else
            {
                mask.Set(i);
            }
        }
        return owners == 2 ? mask : default;
    }

    // Mass Macabre routes of the party macro "(4233)", towers by map effect index:
    //      9   7            1A  1B
    //    3   1   4        1D  1C  1E
    //    5   2   6        1F  21  20
    //      8  10            22  23
    // MT 1 > 5, ST 1 > 6, H1 2 > 5 > 8 > 10, H2 2 > 6 > 7 > 9, D1+D2 1 > 4 > 7 > 9, D3+D4 2 > 3 > 8 > 10.
    // 50 Japanese Summoner kills: tower 2 goes off 7.2s after the cast starts, 3 at 13.3s, 8 at 21.1s, 10 at 27.6s.
    // All ten towers appear together and anything left at 30s wipes the party, so a later tower on a route stays closed for that player until the
    // earlier ones are gone; in a recorded pull the nearest open tower (10) won over the next one (3) and tower 3 was never filled.
    private static readonly ulong[] _routeMT = [0x1C, 0x1F], _routeOT = [0x1C, 0x20], _routeH1 = [0x21, 0x1F, 0x22, 0x23], _routeH2 = [0x21, 0x20, 0x1B, 0x1A],
        _routeMelee = [0x1C, 0x1E, 0x1B, 0x1A], _routeRanged = [0x21, 0x1D, 0x22, 0x23];

    private static ulong[] MacabreRoute(PartyRolesConfig.Assignment a) => a switch
    {
        PartyRolesConfig.Assignment.MT => _routeMT,
        PartyRolesConfig.Assignment.OT => _routeOT,
        PartyRolesConfig.Assignment.H1 => _routeH1,
        PartyRolesConfig.Assignment.H2 => _routeH2,
        PartyRolesConfig.Assignment.M1 or PartyRolesConfig.Assignment.M2 => _routeMelee,
        PartyRolesConfig.Assignment.R1 or PartyRolesConfig.Assignment.R2 => _routeRanged,
        _ => []
    };

    // party roles per slot if the option is on and all eight are assigned, otherwise null
    public static PartyRolesConfig.Assignment[]? MacabreAssignments(BossModule module)
    {
        if (!Config.MassMacabreGame8)
        {
            return null;
        }
        var assignments = Roles.AssignmentsPerSlot(module.WorldState.Party);
        return assignments.Length == 8 ? assignments : null;
    }

    // present: bit (index - 0x1A) set for every tower that still stands
    public static BitMask MassMacabreRouteMask(PartyRolesConfig.Assignment[]? assignments, ulong towerIndex, uint present)
    {
        BitMask mask = default;
        if (assignments == null)
        {
            return mask;
        }
        for (var i = 0; i < 8; ++i)
        {
            var route = MacabreRoute(assignments[i]);
            var at = Array.IndexOf(route, towerIndex);
            var closed = at < 0;
            for (var j = 0; j < at && !closed; ++j)
            {
                closed = (present & 1u << (int)(route[j] - 0x1Aul)) != 0;
            }
            if (closed)
            {
                mask.Set(i);
            }
        }
        return mask;
    }

    // first tower on the player's route that still stands (0 if none)
    public static ulong NextMacabreTower(PartyRolesConfig.Assignment a, uint present)
    {
        var route = MacabreRoute(a);
        for (var i = 0; i < route.Length; ++i)
        {
            if ((present & 1u << (int)(route[i] - 0x1Aul)) != 0)
            {
                return route[i];
            }
        }
        return 0;
    }

    // where to wait for a small tower while still vulnerable: 4.3 from its centre on the side facing the middle of the player's half
    public static WPos? MacabreWaitSpot(ulong tower) => tower switch
    {
        0x1Dul => new(89.2f, 98f),
        0x1Eul => new(110.8f, 98f),
        0x1Ful => new(89.2f, 102f),
        0x20ul => new(110.8f, 102f),
        0x1Aul => new(91f, 92.3f),
        0x1Bul => new(109f, 92.3f),
        0x22ul => new(91f, 107.7f),
        0x23ul => new(109f, 107.7f),
        _ => null
    };

    // The Memento Mori inside Mass Macabre splits the arena for about 10s; each player has to be on the half of the next tower on the route.
    // At the end of that cast the Summoner was west in 41 of 46 kills and the physical ranged in 45 of 45.
    public static bool? MassMacabreWest(PartyRolesConfig.Assignment a) => a switch
    {
        PartyRolesConfig.Assignment.MT or PartyRolesConfig.Assignment.H1 or PartyRolesConfig.Assignment.R1 or PartyRolesConfig.Assignment.R2 => true,
        PartyRolesConfig.Assignment.OT or PartyRolesConfig.Assignment.H2 or PartyRolesConfig.Assignment.M1 or PartyRolesConfig.Assignment.M2 => false,
        _ => null
    };
}

// Grand Cross: the four players with a spread marker stand on the other base direction of their pair, at the edge, while the partner takes the tower.
// 15 kills: Summoner with the tower stood S 8 / SE 2 (round 1) and SE 10 / S 6 (round 2); with the marker SE 10, S 4, E 4 (round 1) and S 8, SE 2 (round 2).
sealed class GrandCrossGame8(BossModule module) : BossComponent(module)
{
    private BitMask _marked;
    private bool? _towersDiagonal;
    private int _sets;
    private DateTime _waitUntil;
    private readonly byte[] _home = new byte[PartyState.MaxPartySize]; // 0 not chosen yet, 1 the pair's diagonal, 2 its cardinal

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.GrandCross && Raid.FindSlot(actor.InstanceID) is var slot && slot >= 0)
        {
            _marked.Set(slot);
        }
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.Shock)
        {
            var compass = Ex5Game8.Compass(spell.LocXZ, Arena.Center);
            _towersDiagonal = MathF.Abs((compass % 90f) - 45f) < 20f;
            _waitUntil = default;
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.Shock)
        {
            if (_towersDiagonal != null && ++_sets == 1)
            {
                _waitUntil = WorldState.FutureTime(8d); // the second set appears 6.4s after the first one resolves
                Array.Clear(_home);
            }
            _marked = default;
            _towersDiagonal = null;
        }
    }

    private WPos? Spot(int slot, PartyRolesConfig.Assignment a)
    {
        if (!Ex5Game8.Config.GrandCrossGame8 || _towersDiagonal == null || !_marked[slot] || Ex5Game8.GrandCrossBase(a) is not { } b)
        {
            return null;
        }
        var compass = _towersDiagonal.Value ? b.cardinal : b.diagonal;
        return Arena.Center + 7.5f * (180f - compass).Degrees().ToDirection();
    }

    // Between the two tower sets nothing else places the player. Own pull 2026-12-11 22:57:59: the R1 had taken the west tower, the next
    // two sweeping lines were predicted either side of it, and the dodge alone took it to the north, next to the melee, where its spread
    // marker then appeared. 50 Japanese kills, 2.5s after the first towers: physical ranged SW 28 / W 20 / S 1 of 49, casters SE 28 / S 17 /
    // E 6 of 56, melee and tanks north to east, healers south-east to west, all about 6.8 from the middle: everyone stays in their own
    // pair's sector. The spot is whichever of the pair's two directions the player is nearer to when the first towers resolve (whoever
    // took a tower stays by it), and it changes to the other one only when a line is about to cross it and not the other.
    private WPos? Home(int slot, Actor actor, PartyRolesConfig.Assignment a)
    {
        if (!Ex5Game8.Config.GrandCrossGame8 || WorldState.CurrentTime >= _waitUntil || Ex5Game8.GrandCrossBase(a) is not { } b)
        {
            return null;
        }
        var diagonal = Arena.Center + 6.8f * (180f - b.diagonal).Degrees().ToDirection();
        var cardinal = Arena.Center + 6.8f * (180f - b.cardinal).Degrees().ToDirection();
        if ((uint)slot >= (uint)_home.Length)
        {
            return diagonal;
        }
        ref var choice = ref _home[slot];
        if (choice == 0)
        {
            choice = (byte)((actor.Position - cardinal).LengthSq() < (actor.Position - diagonal).LengthSq() ? 2 : 1);
        }
        var (current, other) = choice == 2 ? (cardinal, diagonal) : (diagonal, cardinal);
        if (Crossed(slot, actor, current) && !Crossed(slot, actor, other))
        {
            choice = (byte)(choice == 2 ? 1 : 2);
            current = other;
        }
        return current;
    }

    private bool Crossed(int slot, Actor actor, WPos pos)
    {
        var lines = Module.FindComponent<GrandCrossRect>();
        if (lines == null)
        {
            return false;
        }
        foreach (ref readonly var aoe in lines.ActiveAOEs(slot, actor))
        {
            if (aoe.Check(pos))
            {
                return true;
            }
        }
        return false;
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if ((Spot(slot, assignment) ?? Home(slot, actor, assignment)) is WPos spot)
        {
            hints.GoalZones.Add(AIHints.GoalProximity(spot, 30f, 20f));
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        var assignment = Ex5Game8.Roles[Raid.Members[pcSlot].ContentId];
        if ((Spot(pcSlot, assignment) ?? Home(pcSlot, pc, assignment)) is WPos spot)
        {
            Arena.ZoneCircleOutline(spot, 1f, Colors.Safe);
        }
    }
}

// Fear of Death: everyone spreads loosely on their own side while the pools and hands appear. Both ranged stand south:
// physical ranged around (95.7, 111) 30/56 within 3, Summoner around (104, 110.5) 26/30 south or south-east.
sealed class FearOfDeathGame8(BossModule module) : BossComponent(module)
{
    private DateTime _until;
    private bool _active => WorldState.CurrentTime < _until;

    public override bool KeepOnPhaseChange => true;

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.FearOfDeath)
        {
            _until = WorldState.FutureTime(18d); // raidwide 5 s, pools, then the hands lock on about 10 s later
        }
        else if (spell.Action.ID == (uint)AID.ChokingGraspAOE1)
        {
            _until = default; // the hands have picked their targets
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID == (uint)AID.ChokingGraspBait)
        {
            _until = default;
        }
    }

    private WPos? Spot(PartyRolesConfig.Assignment a) => !_active || !Ex5Game8.Config.FearOfDeathGame8 ? null : a switch
    {
        PartyRolesConfig.Assignment.R1 => new WPos(95.7f, 111f),
        PartyRolesConfig.Assignment.R2 => new WPos(104f, 110.5f),
        _ => null
    };

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (Spot(assignment) is WPos spot)
        {
            hints.GoalZones.Add(AIHints.GoalProximity(spot, 30f, 20f));
        }
    }

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (Spot(Ex5Game8.Roles[Raid.Members[pcSlot].ContentId]) is WPos spot)
        {
            Arena.ZoneCircleOutline(spot, 1f, Colors.Safe);
        }
    }
}
