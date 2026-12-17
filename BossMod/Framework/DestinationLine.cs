using BossMod.Pathfinding;

namespace BossMod;

// Draws a line in the 3D world from the player to the spot the movement logic wants during a boss fight.
// It runs the same pathfinder the AI uses on the hints gathered this frame, so it also works while AI movement is off.
// The same result tells the movement lock (prevent movement while casting) when a mechanic cannot wait for the cast to end.
public sealed class DestinationLine(WorldState ws, BossModuleManager bossmod, AIHints hints)
{
    private readonly BossModuleConfig _config = Service.Config.Get<BossModuleConfig>();
    private readonly Components.IdleSpotsConfig _idleConfig = Service.Config.Get<Components.IdleSpotsConfig>();
    private readonly ActionTweaksConfig _tweaks = Service.Config.Get<ActionTweaksConfig>();
    private readonly NavigationDecision.Context _ctx = new();
    private WPos? _destination;
    private float _leeway = float.MaxValue;
    private readonly NavigationDecision.Context _sprintCtx = new();
    private float _sprintLeeway = float.MinValue; // leeway of the same walk at Sprint speed, while Sprint is ready and walking is short of time
    private DateTime _sprintUntil; // Sprint is pressed for the player until then
    private DateTime _builtAt;
    private DateTime _nextBuild;

    // true while the player is casting and has to start moving before the cast would end to reach safety in time
    public bool MustMoveNow { get; private set; }

    public void Update()
    {
        MustMoveNow = false;
        var player = ws.Party.Player();
        if (player != null && !player.IsDeadOrDestroyed && ws.CurrentTime < _sprintUntil && SprintPlan.Ready(ws, player))
        {
            // the cast was finished on the strength of Sprint: press it as soon as the cast lets it through
            hints.ActionsToExecute.Push(ActionDefinitions.IDSprint, player, ActionQueue.Priority.High);
        }
        var draw = _config.ShowDestinationLine && bossmod.ActiveModule?.StateMachine.ActiveState != null;
        var castRemaining = player?.CastInfo?.RemainingTime ?? 0f;
        var guard = _tweaks.PreventMovingWhileCasting && _tweaks.PreventMovingSafetyRelease && castRemaining > 0f && hints.ForbiddenZones.Count != 0;
        if (player == null || player.IsDeadOrDestroyed || !draw && !guard)
        {
            _destination = null;
            _leeway = float.MaxValue;
            _sprintLeeway = float.MinValue;
            _nextBuild = default;
            return;
        }

        if (ws.CurrentTime >= _nextBuild)
        {
            // pathfinding costs a millisecond or two, five times a second is plenty
            _nextBuild = ws.CurrentTime.AddSeconds(0.2d);
            _builtAt = ws.CurrentTime;
            try
            {
                var decision = NavigationDecision.Build(_ctx, ws.CurrentTime, hints, player, ws.Client.MoveSpeed);
                _destination = decision.Destination;
                _leeway = decision.LeewaySeconds;
                _sprintLeeway = float.MinValue;
                if (guard && _destination is { } walkDest && _leeway < SprintPlan.ConsiderBelow && (walkDest - player.Position).LengthSq() > SprintPlan.MinDistanceSq && SprintPlan.Ready(ws, player))
                {
                    var sprint = NavigationDecision.Build(_sprintCtx, ws.CurrentTime, hints, player, ws.Client.MoveSpeed * SprintPlan.SpeedFactor);
                    if (sprint.Destination != null)
                    {
                        _sprintLeeway = sprint.LeewaySeconds - SprintPlan.Margin;
                    }
                }
            }
            catch (Exception)
            {
                _destination = null;
                _leeway = float.MaxValue;
                _sprintLeeway = float.MinValue;
            }
        }

        var from = player.Position;
        var haveDest = _destination is { } target && (target - from).LengthSq() >= 1f;
        if (guard && haveDest)
        {
            // same rule as the AI: the walk cannot wait for the slidecast window of this cast
            var age = (float)(ws.CurrentTime - _builtAt).TotalSeconds;
            var late = _leeway - age <= castRemaining - 0.5f;
            if (late && _sprintLeeway - age > castRemaining - 0.5f)
            {
                // walking would be late, Sprint is ready and still makes it: finish the cast, then sprint
                late = false;
                _sprintUntil = ws.CurrentTime.AddSeconds(castRemaining + 1.5d);
            }
            MustMoveNow = late;
        }

        if (!draw || Camera.Instance is not { } camera)
        {
            return;
        }

        var y = player.PosRot.Y;
        if (haveDest)
        {
            var dest = _destination!.Value;
            var end = new Vector3(dest.X, y, dest.Z);
            camera.DrawWorldLine(new(from.X, y, from.Z), end, Colors.Safe, 2f);
            camera.DrawWorldCircle(end, 0.6f, Colors.Safe, 2f);
            return;
        }

        // nothing to resolve right now: point at the idle position between mechanics, thinner and fainter, and never into a danger zone
        if (!_idleConfig.Enabled || !_idleConfig.Line || hints.IdleSpot is not { } idle || (idle - from).LengthSq() < 4f)
        {
            return;
        }
        var zones = hints.ForbiddenZones;
        for (var i = 0; i < zones.Count; ++i)
        {
            if (zones[i].shapeDistance.Distance(idle) <= 0f)
            {
                return;
            }
        }
        var faint = (Colors.Safe & 0x00FFFFFFu) | 0x90000000u;
        var idleEnd = new Vector3(idle.X, y, idle.Z);
        camera.DrawWorldLine(new(from.X, y, from.Z), idleEnd, faint, 1f);
        camera.DrawWorldCircle(idleEnd, 0.6f, faint, 1.5f);
    }
}
