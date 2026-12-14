namespace BossMod;

// special distance function for precise positioning, finer than map resolution
// it's an inverted rect of a size equal to one grid cell, with a special adjustment if starting position is in the same cell, but farther than tolerance

public sealed class SDPrecisePosition : ShapeDistance
{
    private readonly float originX, originZ, dirX, dirZ, normalX, normalZ, cellSize;
    // Half-width of the allowed square. One cell was not enough for a spot on a corner of the pathfinding grid (any cardinal spot at a whole or half yalm from
    // the arena middle): each of the four cells around it then has its centre only half a cell inside, which the pathfinder does not accept, and there was no
    // destination at all. With 1.5 cells those four cells (or the single cell around a cell centre) stay allowed.
    private readonly float half;

    public SDPrecisePosition(WPos Origin, WDir Direction, float CellSize, WPos Starting, float Tolerance = default)
    {
        // Snap origin like your PrecisePosition(...)
        var starting = Starting;
        var origin = Origin;
        cellSize = CellSize;
        half = 1.5f * CellSize;
        var dir = Direction;
        var tolerance = Tolerance;
        var delta = starting - origin;

        var dparr = delta.Dot(dir);
        if (dparr > tolerance && dparr <= cellSize)
        {
            origin -= cellSize * dir;
        }
        else if (dparr < -tolerance && dparr >= -cellSize)
        {
            origin += cellSize * dir;
        }

        var normal = dir.OrthoL();
        var dortho = delta.Dot(normal);
        if (dortho > tolerance && dortho <= cellSize)
        {
            origin -= cellSize * normal;
        }
        else if (dortho < -tolerance && dortho >= -cellSize)
        {
            origin += cellSize * normal;
        }

        originX = origin.X;
        originZ = origin.Z;
        dirX = dir.X;
        dirZ = dir.Z;
        normalX = normal.X;
        normalZ = normal.Z;
    }

    public override float Distance(in WPos p)
    {
        var px = p.X - originX;
        var pz = p.Z - originZ;

        var distParr = px * dirX + pz * dirZ;
        var distOrtho = px * normalX + pz * normalZ;

        var distFront = distParr - half;
        var distBack = -distParr - half;
        var distLeft = distOrtho - half;
        var distRight = -distOrtho - half;

        var maxParr = distFront > distBack ? distFront : distBack;
        var maxOrtho = distLeft > distRight ? distLeft : distRight;

        var regular = maxParr > maxOrtho ? maxParr : maxOrtho;

        return -regular;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool Contains(in WPos p)
    {
        var px = p.X - originX;
        var pz = p.Z - originZ;

        var parr = px * dirX + pz * dirZ;

        if (parr > half || parr < -half)
        {
            return true;
        }
        var ortho = px * normalX + pz * normalZ;
        return ortho > half || ortho < -half;
    }

    // always true since it is a tiny rect
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override bool RowIntersectsShape(WPos rowStart, WDir dx, float width, float cushion = default) => true;
}
