namespace BossMod;

// Sprint counted into "will I reach the spot in time". Used by the cast rule of the movement lock and of auto-movement:
// a cast is finished when a ready Sprint still gets the player to the spot, and Sprint is pressed as the cast ends.
public static class SprintPlan
{
    public const float SpeedFactor = 1.3f; // Sprint: 30 % faster
    public const float Margin = 0.6f; // seconds kept in hand, because Sprint is only pressed once the cast has ended
    public const float ConsiderBelow = 3.5f; // Sprint is only looked at when walking leaves less time than a long cast takes
    public const float MinDistanceSq = 25f; // the same 5 y as the "sprint to reach a spot" rule

    // Sprint is not running and can be pressed now
    public static bool Ready(WorldState ws, Actor player)
        => player.InCombat && player.FindStatus((uint)ClassShared.SID.Sprint) == null
        && (ActionDefinitions.Instance[ActionDefinitions.IDSprint]?.ReadyIn(ws.Client.Cooldowns, ws.Client.DutyActions) ?? float.MaxValue) <= 0.5f;
}
