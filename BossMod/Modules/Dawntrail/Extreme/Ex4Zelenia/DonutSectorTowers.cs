namespace BossMod.Dawntrail.Extreme.Ex4Zelenia;

sealed class DonutSectorTowers(BossModule module) : Components.GenericTowers(module, (uint)AID.ExplosionDonutSectorTower)
{
    private readonly FloorTiles _tiles = module.FindComponent<FloorTiles>()!;
    private BitMask forbidden;
    private int emblazoncounter;
    private int envccounter;
    private readonly List<(AOEShapeDonutSector shape, Angle rotation)> _roseTiles = []; // the tiles the four roses landed on

    public override void OnEventIcon(Actor actor, uint iconID, ulong targetID)
    {
        if (iconID == (uint)IconID.Emblazon)
        {
            forbidden.Set(Raid.FindSlot(targetID));
            if (++emblazoncounter == 4)
            {
                EnableHints = true;
                var towers = CollectionsMarshal.AsSpan(Towers);
                var len = towers.Length;
                for (var i = 0; i < len; ++i)
                {
                    ref var t = ref towers[i];
                    t.ForbiddenSoakers = forbidden;
                }
                if (Module.FindComponent<Emblazon>() is { Mechanic: null })
                {
                    Ex4Game8.AssignBloomTowers(Module, towers, forbidden, Ex4Game8.MidTile(_tiles));
                }
            }
        }
    }

    public override void OnEventCast(Actor caster, ActorCastEvent spell)
    {
        base.OnEventCast(caster, spell);
        if (spell.Action.ID == (uint)AID.Emblazon && WorldState.Actors.Find(spell.MainTargetID) is { } target)
        {
            // the rose lands on the tile the marked player stands on
            var offset = target.Position - Arena.Center;
            var angle = Angle.FromDirection(offset);
            var best = 0;
            for (var i = 1; i < 8; ++i)
            {
                if (Math.Abs((FloorTiles.TileAngles[i] - angle).Normalized().Rad) < Math.Abs((FloorTiles.TileAngles[best] - angle).Normalized().Rad))
                {
                    best = i;
                }
            }
            _roseTiles.Add((offset.LengthSq() < 64f ? FloorTiles.DonutSIn : FloorTiles.DonutS, FloorTiles.TileAngles[best]));
        }
    }

    // A rose tile blooms about 1.5 s after Emblazon and can join a tower. Marked players leave the rose tiles as soon as the roses are down,
    // not only once the bloom has redrawn the towers (2.8 s before they go off).
    public override void AddAIHints(int slot, Actor actor, PartyRolesConfig.Assignment assignment, AIHints hints)
    {
        base.AddAIHints(slot, actor, assignment, hints);
        if (slot < 0 || !forbidden[slot] || envccounter >= 4 || Towers.Count == 0 || _roseTiles.Count == 0)
        {
            return;
        }
        var activation = CollectionsMarshal.AsSpan(Towers)[0].Activation;
        for (var i = 0; i < _roseTiles.Count; ++i)
        {
            hints.AddForbiddenZone(_roseTiles[i].shape, Arena.Center, _roseTiles[i].rotation, activation);
        }
    }

    public override void OnMapEffect(byte index, uint state)
    {
        // tower indices:
        // outer ring:
        // 0x14: 180°  → index 0
        // 0x15: 135°  → index 1
        // 0x16: 90°   → index 2
        // 0x17: 45°   → index 3
        // 0x18: 0°    → index 4
        // 0x19: -45°  → index 6
        // 0x1A: -90°  → index 7
        // 0x1B: -135° → index 8
        // inner ring:
        // 0x2D: 180°  → index 0
        // 0x2E: 135°  → index 1
        // 0x2F: 90°   → index 2
        // 0x30: 45°   → index 3
        // 0x31: 0°    → index 4
        // 0x32: -45°  → index 6
        // 0x33: -90°  → index 7
        // 0x34: -135° → index 8
        if (state == 0x00020001u)
        {
            void AddTower(AOEShapeDonutSector shape, byte idx)
            {
                var pos = Arena.Center;
                Towers.Add(new(pos, shape, activation: WorldState.FutureTime(13d), rotation: FloorTiles.TileAngles[index - idx], shapeDistance: shape.Distance(pos, default),
                invertedShapeDistance: shape.InvertedDistance(pos, default)));
            }
            if (index is >= 0x14 and <= 0x1B)
            {
                AddTower(FloorTiles.DonutS, 0x14);
            }
            else if (index is >= 0x2D and <= 0x34)
            {
                AddTower(FloorTiles.DonutSIn, 0x2D);
            }
            // Who soaks is only known once the four rose markers are out: no tower hints before that (they sent a player towards a tower
            // and the marker turned him round two seconds later). Towers that appear after the markers get the forbidden players at once.
            EnableHints = emblazoncounter >= 4;
            if (emblazoncounter >= 4)
            {
                var all = CollectionsMarshal.AsSpan(Towers);
                for (var i = 0; i < all.Length; ++i)
                {
                    all[i].ForbiddenSoakers = forbidden;
                }
            }
        }
        else if (state is 0x00800040u or 0x80000040u && ++envccounter == 4)
        {
            var towers = CollectionsMarshal.AsSpan(Towers);
            var len = towers.Length;
            Span<bool> activeTiles = stackalloc bool[16];
            Span<bool> visited = stackalloc bool[16];
            Span<(int ring, int idx)> stack = stackalloc (int, int)[16];
            var angle = 22.5001f.Degrees(); // small epsilon to prevent wedges not merging correctly due to floating point rounding in some cases
            var pos = Arena.Center;

            for (var i = 0; i < 8; ++i)
            {
                activeTiles[i] = _tiles.InnerActiveTiles[i];
                activeTiles[i + 8] = _tiles.OuterActiveTiles[i];
            }

            for (var t = 0; t < len; ++t)
            {
                var tower = towers[t];
                var tileIndex = (int)((157.5f - tower.Rotation.Deg + 360f) % 360f / 45f);
                List<DonutSegmentV> shapes = [];
                visited.Clear();
                stack.Clear();

                var stackPtr = 0;

                // Try both rings (inner and outer tile with that index)
                for (var ring = 0; ring <= 1; ++ring)
                {
                    var id = ring == 0 ? tileIndex : tileIndex + 8;
                    if (!activeTiles[id])
                    {
                        continue;
                    }

                    stackPtr = 0;
                    stack[stackPtr++] = (ring, tileIndex);

                    while (stackPtr > 0)
                    {
                        var (r, j) = stack[--stackPtr];
                        var tid = r == 0 ? j : j + 8;
                        if (visited[tid])
                        {
                            continue;
                        }
                        if (!activeTiles[tid])
                        {
                            continue;
                        }

                        visited[tid] = true;

                        var shape = r == 0
                            ? new DonutSegmentV(pos, 2f, 8f, FloorTiles.TileAngles[j], angle, 8)
                            : new DonutSegmentV(pos, 8f, 16f, FloorTiles.TileAngles[j], angle, 8);

                        shapes.Add(shape);

                        for (var k = 0; k < 2; ++k)
                        {
                            var n = (j + (k == 0 ? 7 : 1)) & 7;
                            var nid = r == 0 ? n : n + 8;
                            if (!visited[nid] && activeTiles[nid])
                            {
                                stack[stackPtr++] = (r, n);
                            }
                        }

                        var otherRing = 1 - r;
                        var oid = otherRing == 0 ? j : j + 8;
                        if (!visited[oid] && activeTiles[oid])
                        {
                            stack[stackPtr++] = (otherRing, j);
                        }
                    }

                    break; // only flood from one valid ring
                }

                if (shapes.Count > 0)
                {
                    ref var tow = ref towers[t];
                    var shape = new AOEShapeCustom(pos, [.. shapes]);
                    tow.Shape = shape;
                    tow.ShapeDistance = shape.Distance(pos, default);
                    tow.InvertedShapeDistance = shape.InvertedDistance(pos, default);
                }
            }
        }
    }
}
