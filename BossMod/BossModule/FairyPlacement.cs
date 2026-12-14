namespace BossMod;

// Scholar: the fairy is ordered to the middle of the arena (pet action "Place") so its heals reach the whole party:
// 3 seconds into a countdown, when the fight starts, when the arena moves or changes shape, when the boss comes back after being away,
// and when a different pet takes the fairy's place mid-fight (Seraph and back). If the middle is not part of the floor, the nearest
// point of the floor to it is used. The arena comes from the fight's module, so without a module nothing is done.
public sealed class FairyPlacement(WorldState ws, BossModuleManager bmm)
{
    public static bool Enabled = true;

    private const double CountdownDelay = 3d;  // seconds into the countdown
    private const float Close = 1.5f;          // the fairy counts as placed within this distance of the spot
    private const double PushFor = 0.3d;       // the order is offered to the action queue this long per try
    private const double CheckAfter = 1.8d;    // then the fairy gets this long to arrive before the next try
    private const int MaxTries = 4;
    private const double BossAwayFor = 2d;     // no targetable enemy for this long, then one again = the boss is back

    private bool _hadCountdown, _wasInCombat, _hadTarget, _pending;
    private DateTime _countdownDue, _noTargetSince, _pushUntil, _checkAt, _spotAt;
    private WPos _spot;
    private bool _haveSpot;
    private ulong _petID;
    private int _tries;
    private string _why = "";

    private void Trigger(string why)
    {
        if (_pending)
            return; // already on its way there
        _pending = true;
        _tries = 0;
        _pushUntil = _checkAt = default;
        _why = why;
    }

    public void Update(AIHints hints, Actor player)
    {
        if (!Enabled || player.Class != Class.SCH || player.IsDead)
        {
            _pending = false;
            _hadCountdown = _wasInCombat = false;
            _countdownDue = default;
            return;
        }
        var now = ws.CurrentTime;

        var countdown = ws.Client.CountdownRemaining != null;
        if (countdown && !_hadCountdown)
            _countdownDue = now.AddSeconds(CountdownDelay);
        _hadCountdown = countdown;
        if (_countdownDue != default && now >= _countdownDue)
        {
            _countdownDue = default;
            Trigger("3 s into the countdown");
        }

        if (player.InCombat && !_wasInCombat)
            Trigger("the fight started");
        _wasInCombat = player.InCombat;

        var pet = ws.Client.ActivePet;
        if (player.InCombat && pet.InstanceID != 0 && _petID != 0 && pet.InstanceID != _petID)
            Trigger("a different pet is out");
        _petID = pet.InstanceID;

        var module = FindModule(player);
        if (module == null)
            return;

        // the spot is worked out twice a second; if it moves (new stage, or the middle is no longer floor) the fairy follows
        if (now >= _spotAt)
        {
            _spotAt = now.AddSeconds(0.5d);
            var s = Spot(module);
            if (_haveSpot && player.InCombat && (s - _spot).LengthSq() > 1f)
                Trigger("the arena changed");
            (_spot, _haveSpot) = (s, true);
        }

        var anyTarget = false;
        foreach (var e in hints.PotentialTargets)
        {
            if (e.Actor.IsTargetable && !e.Actor.IsDead)
            {
                anyTarget = true;
                break;
            }
        }
        if (player.InCombat)
        {
            if (!anyTarget && _hadTarget)
                _noTargetSince = now;
            else if (anyTarget && !_hadTarget && _noTargetSince != default && (now - _noTargetSince).TotalSeconds >= BossAwayFor)
                Trigger("the boss is back");
        }
        else
        {
            _noTargetSince = default;
        }
        _hadTarget = anyTarget;

        if (!_pending || pet.InstanceID == 0 || ws.Actors.Find(pet.InstanceID) is not { } fairy)
            return;

        var spot = _spot;
        if (pet.Order == 3 && (fairy.Position - spot).LengthSq() <= Close * Close)
        {
            _pending = false; // placed and there
            return;
        }
        if (now < _pushUntil)
        {
            hints.ActionsToExecute.Push(new ActionID(ActionType.PetAction, 3u), null, ActionQueue.Priority.VeryHigh, targetPos: spot.ToVec3(player.PosRot.Y));
            return;
        }
        if (now < _checkAt)
            return;
        if (_tries >= MaxTries)
        {
            _pending = false;
            return;
        }
        ++_tries;
        _pushUntil = now.AddSeconds(PushFor);
        _checkAt = now.AddSeconds(PushFor + CheckAfter);
        if (_tries == 1)
            Service.Log($"[Fairy] place at {spot.X:f1}, {spot.Z:f1} ({_why}; fairy at {fairy.Position.X:f1}, {fairy.Position.Z:f1}, order {pet.Order})");
        hints.ActionsToExecute.Push(new ActionID(ActionType.PetAction, 3u), null, ActionQueue.Priority.VeryHigh, targetPos: spot.ToVec3(player.PosRot.Y));
    }

    // the fight being fought, or before the pull the loaded module whose boss is nearest (within 60 yalms)
    private BossModule? FindModule(Actor player)
    {
        if (bmm.ActiveModule is { } active)
            return active;
        BossModule? best = null;
        var bestSq = 3600f;
        foreach (var m in bmm.LoadedModules)
        {
            var d = (m.PrimaryActor.Position - player.Position).LengthSq();
            if (d < bestSq)
                (best, bestSq) = (m, d);
        }
        return best;
    }

    // the middle of the arena, or the nearest point of the floor to it (rings of 1 yalm, 16 directions each)
    private static WPos Spot(BossModule module)
    {
        var center = module.Arena.Center;
        if (module.Arena.InBounds(center))
            return center;
        for (var r = 1f; r <= 30f; r += 1f)
        {
            for (var i = 0; i < 16; ++i)
            {
                var p = center + r * (i * 22.5f).Degrees().ToDirection();
                if (module.Arena.InBounds(p))
                    return p;
            }
        }
        return center;
    }
}
