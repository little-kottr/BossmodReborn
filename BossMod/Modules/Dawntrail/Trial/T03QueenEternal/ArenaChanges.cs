namespace BossMod.Dawntrail.Trial.T03QueenEternal;

sealed class ArenaChanges(BossModule module) : BossComponent(module)
{
    private readonly WPos SplitArenaCenter = new(100f, 94f);
    private BitMask gravity;
    private readonly DateTime[] _gravityEnd = new DateTime[64];

    public override void OnMapEffect(byte index, uint state)
    {
        if (index == 0x01 && state == 0x00040004u)
        {
            SetArena(new ArenaBoundsSquare(20f), new(100f, 100f));
        }
        else if (state == 0x00020001u)
        {
            switch (index)
            {
                case 0x00: // x arena
                    var arenaX = T03QueenEternal.GetXArena();
                    SetArena(arenaX, arenaX.Center);
                    break;
                case 0x02: // disjointed rect arena
                    var arenaSplit = T03QueenEternal.GetSplitArena();
                    SetArena(arenaSplit, arenaSplit.Center);
                    break;
            }
        }
    }

    public override void OnActorPlayActionTimelineEvent(Actor actor, ushort id)
    {
        if (id == 0x2BFE) // final phase arena
        {
            SetArena(new ArenaBoundsRect(20f, 15f), new(100f, 105f));
        }
    }

    private void SetArena(ArenaBounds bounds, WPos center)
    {
        Arena.Bounds = bounds;
        Arena.Center = center;
    }

    public override void OnStatusGain(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.GravitationalAnomaly && Raid.FindSlot(actor.InstanceID) is var slot && slot >= 0)
        {
            gravity.Set(slot);
            if (slot < _gravityEnd.Length)
            {
                _gravityEnd[slot] = status.ExpireAt;
            }
        }
    }

    public override void OnStatusLose(Actor actor, ref ActorStatus status)
    {
        if (status.ID == (uint)SID.GravitationalAnomaly && Raid.FindSlot(actor.InstanceID) is var slot && slot >= 0)
        {
            gravity.Clear(slot);
        }
    }

    // While anyone floats the two platforms are joined into one rectangle, so the gap between them (x 96-104) looks like floor. It is a hole
    // for whoever does not float, and for a floating player from the moment Gravitational Anomaly ends (2026-12-17 04:55: the Astrologian
    // stood at (97.8, 99.7) when it ran out and fell).
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        if (Arena.Center != SplitArenaCenter || Arena.Bounds is not ArenaBoundsRect)
        {
            return;
        }
        var from = slot >= 0 && slot < _gravityEnd.Length && gravity[slot] ? _gravityEnd[slot] : WorldState.CurrentTime;
        hints.AddForbiddenZone(new SDRect(new WPos(100f, 85f), new WPos(100f, 103f), 4.5f), from);
    }

    public override void Update()
    {
        if (Arena.Center != SplitArenaCenter)
        {
            return;
        }
        var raid = Raid.WithSlot(false, true, true);
        var len = raid.Length;

        var countGravityAnomaly = 0;
        for (var i = 0; i < len; ++i)
        {
            if (gravity[raid[i].Item1])
            {
                ++countGravityAnomaly;
            }
        }
        var isRect = Arena.Bounds is ArenaBoundsRect;
        if (countGravityAnomaly != 0 && !isRect)
        {
            SetArena(new ArenaBoundsRect(12f, 8f), SplitArenaCenter);
        }
        else if (countGravityAnomaly == 0 && isRect)
        {
            SetArena(T03QueenEternal.GetSplitArena(), SplitArenaCenter);
        }
    }
}
