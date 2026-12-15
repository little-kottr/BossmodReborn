namespace BossMod.Dawntrail.Extreme.Ex7Doomtrain;

sealed class Shockwave(BossModule module) : Components.RaidwideInstant(module, (uint)AID.Shockwave, 5.7d)
{
    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        base.OnEventCast(caster, spell);
        if (spell.Action.ID == (uint)AID.ShockwaveVisual)
        {
            Activation = WorldState.FutureTime(Delay);
        }
    }
}

sealed class DerailmentSiege(BossModule module) : Components.GenericTowers(module)
{
    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID is (uint)AID.DerailmentSiegeVisual5 or (uint)AID.DerailmentSiegeVisual6 or (uint)AID.DerailmentSiegeVisual7 or (uint)AID.DerailmentSiegeVisual8)
        {
            Towers.Add(new(spell.LocXZ, 5f, 1, PartyState.MaxPartySize, activation: Module.CastFinishAt(spell)));
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.DerailmentSiegeVisual5:
            case (uint)AID.DerailmentSiegeVisual6:
            case (uint)AID.DerailmentSiegeVisual7:
            case (uint)AID.DerailmentSiegeVisual8:
                ++NumCasts;
                Towers.Clear();
                break;
            case (uint)AID.DerailmentSiege1:
                ++NumCasts;
                break;
        }
    }
}

sealed class Derail(BossModule module) : Components.CastCounter(module, (uint)AID.Derail1);

sealed class Launchpad(BossModule module) : BossComponent(module)
{
    private WPos? _pad;
    private const float Radius = 2f;

    public override void OnMapEffect(byte index, uint state)
    {
        if (state == 0x00020001u && index is >= 0x0A and <= 0x0C)
        {
            _pad = new(100f, 212.5f + 50f * (index - 0x0A));
        }
    }

    private bool Relevant(Actor actor) => _pad is WPos pad && actor.PosRot.Z < pad.Z + Radius;

    public override void DrawArenaBackground(int pcSlot, Actor pc)
    {
        if (Relevant(pc))
        {
            Arena.ZoneCircle(_pad!.Value, Radius, Colors.SafeFromAOE);
        }
    }

    public override void AddHints(int slot, Actor actor, TextHints hints)
    {
        if (Relevant(actor))
        {
            hints.Add("Get to launchpad!", !actor.Position.InCircle(_pad!.Value, Radius));
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (Relevant(actor))
        {
            hints.AddForbiddenZone(new SDInvertedCircle(_pad!.Value, Radius), DateTime.MaxValue);
        }
    }
}

sealed class ThirdRail(BossModule module) : Components.GenericAOEs(module, (uint)AID.ThirdRail)
{
    private static readonly AOEShapeCircle circle = new(4f);
    private readonly List<AOEInstance> _aoes = [with(8)];
    private readonly List<bool> _high = [with(8)];

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor)
    {
        var aoes = CollectionsMarshal.AsSpan(_aoes);
        var len = aoes.Length;
        var actorHigh = actor.PosRot.Y > 4f;
        for (var i = 0; i < len; ++i)
        {
            aoes[i].Risky = _high[i] == actorHigh;
        }
        return aoes;
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == WatchedAction)
        {
            _aoes.Add(new(circle, spell.LocXZ, default, Module.CastFinishAt(spell), actorID: caster.InstanceID));
            _high.Add(spell.Location.Y > 4f);
        }
    }

    public override void OnCastFinished(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == WatchedAction)
        {
            var count = _aoes.Count;
            var id = caster.InstanceID;
            for (var i = 0; i < count; ++i)
            {
                if (_aoes[i].ActorID == id)
                {
                    _aoes.RemoveAt(i);
                    _high.RemoveAt(i);
                    return;
                }
            }
        }
    }
}

sealed class ThirdRailBait(BossModule module) : BossComponent(module)
{
    private bool active = true;

    public override void DrawArenaForeground(int pcSlot, Actor pc)
    {
        if (active)
        {
            Arena.ZoneCircleOutline(pc.Position, 4f, Colors.Danger);
        }
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        if (spell.Action.ID == (uint)AID.ThirdRail)
        {
            active = false;
        }
    }
}

sealed class ZoomCounter(BossModule module) : Components.CastCounter(module, (uint)AID.Zoom);

sealed class Breathlight(BossModule module) : Components.GenericAOEs(module)
{
    private readonly ArenaChanges _arena = module.FindComponent<ArenaChanges>()!;
    private readonly List<(bool Air, DateTime Activation)> _casts = [with(2)];
    private AOEInstance[] _aoe = [];
    public bool Draw = true;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => Draw ? _aoe : [];

    private void UpdateAOE()
    {
        if (_casts.Count == 0)
        {
            _aoe = [];
            return;
        }
        var (air, activation) = _casts[0];
        _aoe = [new(air ? _arena.AirShape : _arena.GroundShape, Arena.Center, default, activation)];
    }

    public override void OnCastStarted(Actor caster, ActorCastInfo spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.ThunderousBreathFirstVisual:
                AddCasts(false);
                break;
            case (uint)AID.HeadlightFirstVisual:
                AddCasts(true);
                break;
        }
        void AddCasts(bool airFirst)
        {
            _casts.Add((airFirst, Module.CastFinishAt(spell)));
            _casts.Add((!airFirst, Module.CastFinishAt(spell, 2.5d)));
            UpdateAOE();
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        if (spell.Action.ID is (uint)AID.Headlight or (uint)AID.ThunderousBreath)
        {
            ++NumCasts;
            if (_casts.Count != 0)
            {
                _casts.RemoveAt(0);
                UpdateAOE();
            }
        }
    }

    public override void AddGlobalHints(Actor actor, GlobalHints hints)
    {
        if (!Draw && _casts.Count != 0)
        {
            hints.Add(_casts[0].Air ? "Next: ground safe" : "Next: platform safe");
        }
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);
        if (_casts.Count != 0 && _casts[0].Air)
        {
            var portals = _arena.Portals;
            var count = portals.Count;
            var act = _casts[0].Activation;
            for (var i = 0; i < count; ++i)
            {
                hints.AddForbiddenZone(new SDCircle(portals[i].Entrance, 1.5f), act);
            }
        }
    }
}

sealed class Plummet(BossModule module) : Components.SpreadFromCastTargets(module, (uint)AID.Plummet, 8f)
{
    // Radius 8 circles on 2, 3 and 5 players in car 5 and on 4 in car 6. In 50 Japanese kills nobody takes two of them (49-50 of 50
    // per set), but one is shared freely: for the first set both light parties stand in the north corners. Where the physical ranged
    // stood when the circles landed (doom_plummet4.py, marked / not marked):
    //   2 circles: north-west corner 11 of 14 / 23 of 36
    //   3 circles: west rim upper or centre 5 each, north-west corner 4 of 18 / north middle 13, north-west corner 6 of 32
    //   5 circles: west rim lower 7, south-west corner 6, west rim upper 4 of 32 / west rim lower 4 of 18, the rest scattered
    //   car 6:     west rim upper 3, south-west corner 3 of 9 / west rim lower 4, south-west corner 3 of 9
    // So R1 gets the most used spot, and the next one in its list when that would mean a second circle. Other roles are left to the
    // plain spread logic.
    private static readonly WDir NW = new(-9f, -14.2f), NE = new(9f, -14.2f), NMid = new(0f, -14.2f), WUp = new(-9f, -5f), WLow = new(-9f, 5f),
        SW = new(-9f, 14.2f), Mid = new(0f, 0f), MidUp = new(0f, -6f);
    private static readonly WDir[][] _marked = [[NW, NE], [WUp, Mid, NW], [WLow, SW, WUp], [WUp, SW, WLow]];
    private static readonly WDir[][] _unmarked = [[NW, MidUp], [NMid, NW, Mid], [WLow, Mid, MidUp], [WLow, SW, Mid]];
    private readonly Ex7DoomtrainConfig _config = Service.Config.Get<Ex7DoomtrainConfig>();
    private int _setSize;
    private int _choice = -1;

    public override void Update()
    {
        base.Update();
        if (Spreads.Count == 0)
        {
            _setSize = 0;
            _choice = -1;
        }
        else if (Spreads.Count > _setSize)
        {
            _setSize = Spreads.Count;
        }
    }

    private WPos? RangedSpot(Actor actor)
    {
        if (_setSize == 0 || !_config.Game8Assignments)
        {
            return null;
        }
        var car = Module.FindComponent<ArenaChanges>()?.Car ?? 0u;
        var set = car >= 6u ? 3 : _setSize <= 2 ? 0 : _setSize == 3 ? 1 : 2;
        var marked = IsSpreadTarget(actor);
        var list = (marked ? _marked : _unmarked)[set];
        var c = Arena.Center;
        var spreads = CollectionsMarshal.AsSpan(Spreads);
        // the spot already chosen first, so the ring does not jump while it stays usable
        for (var n = _choice >= 0 ? -1 : 0; n < list.Length; ++n)
        {
            var i = n < 0 ? Math.Min(_choice, list.Length - 1) : n;
            var spot = c + list[i];
            var mine = (actor.Position - spot).LengthSq();
            var others = 0;
            for (var k = 0; k < spreads.Length; ++k)
            {
                var t = spreads[k].Target;
                if (t == actor || !t.Position.InCircle(spot, 8.5f))
                {
                    continue;
                }
                // marked: someone else's circle on this spot counts when they are there first (or are a tank, whose corner it is)
                if (!marked || t.Role == Role.Tank || (t.Position - spot).LengthSq() < mine)
                {
                    ++others;
                }
            }
            if (others <= (marked ? 0 : 1))
            {
                _choice = i;
                return spot;
            }
        }
        _choice = -1;
        return null; // every listed spot would mean a second circle: the plain spread logic decides
    }

    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);
        if (assignment == PartyRolesConfig.Assignment.R1 && RangedSpot(actor) is WPos spot)
        {
            // a role spot: shown where it is, also while standing on it, and a circle shared there (one at most, see above) does not push
            // the character off it
            hints.AddGoalSpot(spot, 1f, Spreads.Count != 0 ? Spreads[0].Activation : default);
        }
    }
}

sealed class HailOfThunder(BossModule module) : Components.GenericAOEs(module)
{
    private static readonly AOEShapeCircle circle = new(16f);
    private static readonly WDir[] sources = [new(default, -10f), new(-4.8f, default), new(default, 10f), new(4.8f, default)];
    private readonly List<Actor> _indicators = module.Enemies((uint)OID.ArcaneRevelation);
    private AOEInstance[] _aoe = [];
    private DateTime _nextActivation;
    private int _advance;
    private int _lastPos;

    public override ReadOnlySpan<AOEInstance> ActiveAOEs(int slot, Actor actor) => _aoe;

    public override void Update()
    {
        if (_advance == 0)
        {
            return;
        }
        if (_indicators.Count == 0)
        {
            ReportError("Indicator not found, can't predict AOE");
            _advance = 0;
            return;
        }
        var indicator = _indicators[0];
        var movement = indicator.LastFrameMovement;
        if (movement == default)
        {
            return;
        }
        var center = Arena.Center;
        var sign = MathF.Sign(movement.OrthoL().Dot(indicator.DirectionTo(center)));
        _lastPos = ((_lastPos + _advance * sign) % 4 + 4) % 4;
        var pos = (center + sources[_lastPos]).Quantized();
        _aoe = [new(circle, pos, default, _nextActivation, shapeDistance: circle.Distance(pos, default))];
        _advance = 0;
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.HailOfThunderVisual2:
                Predict(2, 7.5d);
                break;
            case (uint)AID.HailOfThunderVisual3:
                Predict(3, 10.5d);
                break;
            case (uint)AID.HailOfThunderVisual1:
                Predict(4, 13.4d);
                break;
            case (uint)AID.HailOfThunder1:
                _advance = 0;
                _aoe = [];
                ++NumCasts;
                break;
        }
        void Predict(int steps, double delay)
        {
            _advance = steps;
            _nextActivation = WorldState.FutureTime(delay);
        }
    }
}

sealed class DesignatedConductor(BossModule module) : Components.GenericStackSpread(module)
{
    private BitMask _conductors;

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.DesignatedConductor)
        {
            _conductors.Set(Raid.FindSlot(actor.InstanceID));
        }
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.DesignatedConductor)
        {
            _conductors.Clear(Raid.FindSlot(actor.InstanceID));
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        switch (spell.Action.ID)
        {
            case (uint)AID.HailOfThunderVisual2:
                Predict(7.5d);
                break;
            case (uint)AID.HailOfThunderVisual3:
                Predict(10.5d);
                break;
            case (uint)AID.HailOfThunderVisual1:
                Predict(13.4d);
                break;
            case (uint)AID.HyperconductivePlasma:
                if (Stacks.Count != 0)
                {
                    Stacks.RemoveAt(0);
                }
                break;
        }
        void Predict(double delay)
        {
            var party = Raid.WithSlot(false, true, true);
            var len = party.Length;
            var act = WorldState.FutureTime(delay);
            for (var i = 0; i < len; ++i)
            {
                ref readonly var p = ref party[i];
                if (_conductors[p.Item1])
                {
                    Stacks.Add(new(p.Item2, 13f, 3, PartyState.MaxPartySize, act));
                }
            }
        }
    }
}
