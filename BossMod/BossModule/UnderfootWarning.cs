namespace BossMod;

// A danger zone that is hard to make out in the game itself (dark effects on a dark floor: the Vacuum orbs of Enuo).
// A host that draws for the player outlines such a zone while the player stands in it and stops once they have stepped out.
// Put on a component that derives from Components.GenericAOEs.
public interface IUnderfootWarning;

public static class UnderfootWarning
{
    private const int Steps = 40; // points on a full circle

    // closed outlines (world positions) of every marked zone the actor stands in right now
    public static void Collect(BossModule module, int slot, Actor actor, List<WPos[]> outlines)
    {
        var comps = module.Components;
        var count = comps.Count;
        var pos = actor.Position;
        for (var i = 0; i < count; ++i)
        {
            if (comps[i] is not Components.GenericAOEs aoes || aoes is not IUnderfootWarning)
            {
                continue;
            }
            var active = aoes.ActiveAOEs(slot, actor);
            var len = active.Length;
            for (var j = 0; j < len; ++j)
            {
                ref readonly var aoe = ref active[j];
                if (aoe.Check(pos))
                {
                    Outline(aoe.Shape, aoe.Origin, aoe.Rotation, outlines);
                }
            }
        }
    }

    private static void Outline(AOEShape shape, WPos origin, Angle rotation, List<WPos[]> outlines)
    {
        switch (shape)
        {
            case AOEShapeCircle c:
                outlines.Add(Sector(origin, 0f, c.Radius, default, 180f.Degrees()));
                break;
            case AOEShapeDonut d:
                outlines.Add(Sector(origin, 0f, d.OuterRadius, default, 180f.Degrees()));
                outlines.Add(Sector(origin, 0f, d.InnerRadius, default, 180f.Degrees()));
                break;
            case AOEShapeDonutSector s:
                outlines.Add(Sector(origin, s.InnerRadius, s.OuterRadius, rotation + s.DirectionOffset, s.HalfAngle));
                break;
            case AOEShapeCone c:
                outlines.Add(Sector(origin, 0f, c.Radius, rotation + c.DirectionOffset, c.HalfAngle));
                break;
            case AOEShapeRect r:
                var dir = (rotation + r.DirectionOffset).ToDirection();
                var side = dir.OrthoL() * r.HalfWidth;
                var front = origin + dir * r.LengthFront;
                var back = origin - dir * r.LengthBack;
                outlines.Add([front + side, front - side, back - side, back + side, front + side]);
                break;
        }
    }

    // a circle (half angle 180), a pie slice (inner radius 0) or a piece of a ring, closed
    private static WPos[] Sector(WPos origin, float inner, float outer, Angle centre, Angle half)
    {
        var full = half.Rad >= MathF.PI - 0.001f;
        var n = Math.Max(2, (int)MathF.Ceiling(Steps * half.Rad / MathF.PI));
        var points = new List<WPos>(2 * n + 4);
        for (var i = 0; i <= n; ++i)
        {
            points.Add(origin + outer * (centre + half * (2f * i / n - 1f)).ToDirection());
        }
        if (!full)
        {
            if (inner <= 0f)
            {
                points.Add(origin);
            }
            else
            {
                for (var i = n; i >= 0; --i)
                {
                    points.Add(origin + inner * (centre + half * (2f * i / n - 1f)).ToDirection());
                }
            }
            points.Add(points[0]);
        }
        return [.. points];
    }
}
