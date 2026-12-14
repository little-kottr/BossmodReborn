using BossMod.Pathfinding;
using Dalamud.Common;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using System.Reflection;

namespace BossMod;

// The fight logic without the rest of the plugin: no windows, commands, IPC, AI or autorotation, and nothing is ever executed.
// For a host that bundles this assembly as a library and only wants to know where the movement logic would go, to draw it itself.
// The host calls Update() once a frame and reads Destination / IdleSpot.
public sealed class EmbeddedEngine : IDisposable
{
    private readonly RotationSolverRebornModule _rsr;
    private readonly WorldState _ws;
    private readonly AIHints _hints; // created in the constructor: its static setup reads the config
    private readonly BossModuleManager _bossmod;
    private readonly ZoneModuleManager _zonemod;
    private readonly AIHintsBuilder _hintsBuilder;
    private readonly MovementOverride _movementOverride;
    private readonly ActionManagerEx _amex;
    private readonly WorldStateGameSync _wsSync;
    private readonly NavigationDecision.Context _ctx;
    private readonly PartyRolesConfig _roles;
    private TimeSpan _prevUpdateTime;
    private DateTime _nextBuild;
    private BossModule? _lastModule;
    private DateTime _nextRoleCheck;

    // party slot of the player; the rest of the party is filled in by job
    public PartyRolesConfig.Assignment PreferredRole = PartyRolesConfig.Assignment.Unassigned;

    // markers on other party members (spreads, baits) do not move the spot; on unless the host turns it off
    public bool IgnorePartyAoes { get => _hints.IgnoreAllyZones; set => _hints.IgnoreAllyZones = value; }

    public WPos? Destination { get; private set; } // where the movement logic wants the player right now (mechanic spot or dodge)
    public IReadOnlyList<WPos> Beacons => _hints.Beacons; // the tower or orb that is the player's own right now, for a host to mark
    public IReadOnlyList<WPos> GroundSpots => _hints.GroundSpots; // a spot on the floor that is the player's own, marked where it is
    public WPos? RoleSpot { get; private set; }    // the spot a mechanic gives this slot right now, wherever the player stands
    public bool RoleSpotExact { get; private set; } // it has to be stood on exactly
    public WPos? NextSpot { get; private set; }    // the spot that follows the current one, once the fight has shown it
    public uint FootRingColor => _hints.FootRingColor;   // a ring at the player's feet in a colour with a meaning (0xRRGGBB, 0 = none)
    public WDir FootRingToward => _hints.FootRingToward; // and the way it points on the floor (zero = none)
    public WPos? IdleSpot { get; private set; }    // where the player's slot waits between mechanics, if the fight has a table
    private readonly List<WPos[]> _underfoot = [];
    public IReadOnlyList<WPos[]> UnderfootZones => _underfoot; // closed outlines of the hard-to-see danger zones the player stands in right now
    public string? ActiveModule => _bossmod.ActiveModule?.GetType().Name;
    public string? ActiveState => _bossmod.ActiveModule?.StateMachine.ActiveState?.Name;
    public PartyRolesConfig.Assignment PlayerRole => _roles[_ws.Party.Members[PartyState.PlayerSlot].ContentId];

    // for the host's log: what is loaded, whether the fight has started, how many of the party are present and whether their roles are a valid set
    public string Diagnostics
    {
        get
        {
            var present = 0;
            for (var i = 0; i < PartyState.MaxPartySize; ++i)
            {
                if (_ws.Party[i] != null)
                {
                    ++present;
                }
            }
            var m = _bossmod.ActiveModule;
            return $"zone {_ws.CurrentZone}/{_ws.CurrentCFCID}, modules loaded {_bossmod.LoadedModules.Count}, in fight {(m?.StateMachine.ActivePhase != null ? "yes" : "no")}, party {present}, roles {(_roles.AssignmentsPerSlot(_ws.Party).Length != 0 ? "valid" : "incomplete")}, role spots {_hints.RoleSpots.Count}, zones {_hints.ForbiddenZones.Count}";
        }
    }

    public unsafe EmbeddedEngine(IDalamudPluginInterface dalamud, IDataManager dataManager)
    {
        var type = dalamud.GetType().Assembly;
        var dalamudRoot = type.GetType("Dalamud.Service`1", true)!.MakeGenericType(type.GetType("Dalamud.Dalamud", true)!).GetMethod("Get")!.Invoke(null, BindingFlags.Default, null, [], null);
        var startInfo = dalamudRoot?.GetType().GetProperty("StartInfo", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(dalamudRoot) as DalamudStartInfo;
        var gameVersion = startInfo?.GameVersion?.ToString() ?? "unknown";

        dalamud.Create<Service>();
        Service.LogHandlerDebug = static _ => { };
        Service.LogHandlerVerbose = static _ => { };
        Service.LuminaGameData = dataManager.GameData;
        Service.Config.Initialize(); // defaults only: the Japanese strategy options are on by default, nothing is read from or written to disk

        // nothing in here may act on the game: every tweak that changes input, targets or actions is switched off
        var tweaks = Service.Config.Get<ActionTweaksConfig>();
        tweaks.RedirectAttacksToLastEnemy = false;
        tweaks.PreventMovingWhileCasting = false;
        tweaks.PyreticThreshold = 0f;
        tweaks.DashSafety = false;
        tweaks.DashSafetyExtra = false;
        tweaks.AutoDismount = false;
        tweaks.PreventForbiddenTargets = false;
        tweaks.ActivateAnticheat = false;
        tweaks.GazeStopActions = false;
        var facing = Service.Config.Get<SmartRotationConfig>(); // turning the character away from a gaze is the game plugin's job, not a host's
        facing.Enabled = false;
        facing.AvoidGazes = false;
        _roles = Service.Config.Get<PartyRolesConfig>();
        _ = ActionDefinitions.Instance;

        var qpf = (ulong)FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance()->PerformanceCounterFrequency;
        try
        {
            _hints = new() { IgnoreAllyZones = true };
            _ctx = new();
            _rsr = new(dalamud);
            _ws = new(qpf, gameVersion);
            _bossmod = new(_ws);
            _zonemod = new(_ws);
            _hintsBuilder = new(_ws, _bossmod, _zonemod, _rsr);
            _movementOverride = new(dalamud);
            _amex = new(_ws, _hints, _movementOverride, _rsr);
            _wsSync = new(_ws, _amex);
        }
        catch
        {
            Dispose(); // a half-built engine must not leave hooks in the game
            throw;
        }
    }

    public void Dispose()
    {
        // null checks: also called for an engine that failed half-way through its constructor
        _wsSync?.Dispose();
        _amex?.Dispose();
        _movementOverride?.Dispose();
        _hintsBuilder?.Dispose();
        (_zonemod as IDisposable)?.Dispose();
        _bossmod?.Dispose();
        _rsr?.Dispose();
    }

    // A waiting spot is only worth showing while nothing else has a say. The tables are averages of where players stood, so in a mechanic
    // where they step in and out (Widening / Narrowing Witch Hunt: 8.5 and 12.4 from the middle) the average sits between the two and is
    // wrong half the time. Drop it when a mechanic has given this slot a spot of its own, and when it lies in something that goes off
    // within the next 10 seconds.
    private WPos? UsableIdleSpot()
    {
        if (_hints.IdleSpot is not { } spot || _hints.RoleSpots.Count != 0)
        {
            return null;
        }
        var soon = _ws.CurrentTime.AddSeconds(10d);
        foreach (var (shape, activation, _) in _hints.ForbiddenZones)
        {
            if (activation <= soon && shape.Distance(spot) <= 0f)
            {
                return null;
            }
        }
        return spot;
    }

    public void AssignRoles()
    {
        _roles.PreferredAutoAssignedRole = PreferredRole;
        _roles.AutoAssignRoles(_ws.Party);
    }

    public void Update()
    {
        var start = DateTime.Now;
        _wsSync.Update(_prevUpdateTime);
        _bossmod.Update();
        _zonemod.ActiveModule?.Update();
        var module = _bossmod.ActiveModule;
        if (module != _lastModule)
        {
            _lastModule = module;
            if (module != null)
            {
                AssignRoles();
            }
        }
        else if (module != null && _ws.CurrentTime >= _nextRoleCheck)
        {
            // the fight loads on entering the duty, before everyone has loaded in: with anyone missing the set of roles is invalid and
            // every role-based spot and marker is skipped without a sign of it. Keep checking, and assign again until the set is valid
            _nextRoleCheck = _ws.CurrentTime.AddSeconds(2d);
            if (_roles.AssignmentsPerSlot(_ws.Party).Length == 0)
            {
                AssignRoles();
            }
        }
        _hintsBuilder.Update(_hints, PartyState.PlayerSlot, false);
        IdleSpot = UsableIdleSpot();
        NextSpot = _hints.NextSpot;
        RoleSpot = _hints.RoleSpots.Count != 0 ? _hints.RoleSpots[0].spot : null;
        RoleSpotExact = _hints.RoleSpotExact;
        var player = _ws.Party.Player();
        _underfoot.Clear();
        if (module?.StateMachine.ActiveState != null && player != null && !player.IsDeadOrDestroyed)
        {
            UnderfootWarning.Collect(module, PartyState.PlayerSlot, player, _underfoot);
        }
        // inside a fight module: role spots, stacks, spreads and dodges. Outside one the hints only hold what the generic logic
        // recognises as dangerous right now (casts of trash and of bosses without a module): then the nearest safe spot is the answer
        var inFight = module?.StateMachine.ActiveState != null;
        var dodging = !inFight && _hints.ForbiddenZones.Count != 0;
        if (player == null || player.IsDeadOrDestroyed || !(inFight || dodging))
        {
            Destination = null;
            _nextBuild = default;
        }
        else if (_ws.CurrentTime >= _nextBuild)
        {
            _nextBuild = _ws.CurrentTime.AddSeconds(0.2d);
            try
            {
                var dest = NavigationDecision.Build(_ctx, _ws.CurrentTime, _hints, player, _ws.Client.MoveSpeed).Destination;
                Destination = dest is { } d && (d - player.Position).LengthSq() >= 1f ? dest : null; // already there: nothing to show
            }
            catch (Exception)
            {
                Destination = null;
            }
        }
        _prevUpdateTime = DateTime.Now - start;
    }
}
