using BossMod.Autorotation;
using Dalamud.Common;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System.IO;
using System.Reflection;
using System.Threading;

[module: SkipLocalsInit]
namespace BossMod;

public sealed class Plugin : IAsyncDalamudPlugin
{
    public static string Name => "BossMod Reborn";

    private readonly IDalamudPluginInterface _dalamud;
    private readonly ICommandManager CommandManager;
    private readonly string _gameVersion = "unknown";

    private RotationDatabase _rotationDB = null!;
    private WorldState _ws = null!;
    private AIHints _hints = null!;
    private BossModuleManager _bossmod = null!;
    private ZoneModuleManager _zonemod = null!;
    private AIHintsBuilder _hintsBuilder = null!;
    private MovementOverride _movementOverride = null!;
    private ActionManagerEx _amex = null!;
    private WorldStateGameSync _wsSync = null!;
    private RotationModuleManager _rotation = null!;
    private AI.AIManager _ai = null!;
    private DestinationLine _destLine = null!;
    private AI.Broadcast _broadcast = null!;
    private IPCProvider _ipc = null!;
    private DTRProvider _dtr = null!;
    private MultiboxManager _mbox = null!;
    private PartyRolesManager _partyRoles = null!;
    private CancelCastTweak _cancelCastTweak = null!;
    private TimeSpan _prevUpdateTime;
    private DateTime _throttleJump;
    private DateTime _throttleInteract;
    private DateTime _portalConfirmUntil; // a yes/no prompt opening before this time belongs to a portal the follower just used
    private DateTime _portalPromptSeen;
    private DateTime _raisePromptSeen; // when the raise prompt of a follower was first seen
    private DateTime _dutyPopSeen;
    private DateTime _throttleFateSync;
    private DateTime _throttleLeaveDuty;
    private WorldOverlayNode? _worldOverlayNode;
    private ContentsFinderIndicator? _contentsFinderIndicator;
    private uint _cachedTerritoryId;
    private bool _cachedIsDeepDungeon;

    // windows
    private ConfigUI _configUI = null!; // TODO: should be a proper window!
    private BossModuleMainWindow _wndBossmod = null!;
    private BossModuleHintsWindow _wndBossmodHints = null!;
    private BossModulePrePullHintsWindow _wndBossmodPrePullHints = null!;
    private ZoneModuleWindow _wndZone = null!;
    private ReplayManagementWindow _wndReplay = null!;
    private UIRotationWindow _wndRotation = null!;
    private MainDebugWindow _wndDebug = null!;
    private RotationSolverRebornModule _rsr = null!;

    public Plugin(IDalamudPluginInterface dalamud, ICommandManager commandManager, ISigScanner sigScanner, IDataManager dataManager)
    {
        _dalamud = dalamud;
        CommandManager = commandManager;

        if (!dalamud.ConfigDirectory.Exists)
        {
            dalamud.ConfigDirectory.Create();
        }
        var type = dalamud.GetType().Assembly;
        var dalamudRoot = type.
                GetType("Dalamud.Service`1", true)!.MakeGenericType(type.GetType("Dalamud.Dalamud", true)!).
                GetMethod("Get")!.Invoke(null, BindingFlags.Default, null, [], null);
        var dalamudStartInfo = dalamudRoot?.GetType().GetProperty("StartInfo", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(dalamudRoot) as DalamudStartInfo;
        _gameVersion = dalamudStartInfo?.GameVersion?.ToString() ?? "unknown";

        InteropGenerator.Runtime.Resolver.GetInstance.Setup(sigScanner.SearchBase, _gameVersion, new(dalamud.ConfigDirectory.FullName + "/cs.json"));
        FFXIVClientStructs.Interop.Generated.Addresses.Register();
        Dx11ArenaRenderer.Initialize(_dalamud.UiBuilder.DeviceHandle);
        dalamud.Create<Service>();
        Service.LogHandlerDebug = msg => Service.Logger.Debug(msg);
        Service.LogHandlerVerbose = msg => Service.Logger.Verbose(msg);
        Service.LuminaGameData = dataManager.GameData;
        Service.WindowSystem = new("bmr");
    }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await Task.Run(InteropGenerator.Runtime.Resolver.GetInstance.Resolve, cancellationToken);

        await Task.Run(() =>
        {
            Service.Config.Initialize();
            Service.Config.LoadFromFile(_dalamud.ConfigFile);

            _rotationDB = new(new(_dalamud.ConfigDirectory.FullName + "/autorot"),
                new(_dalamud.AssemblyLocation.DirectoryName! + "/RebornPresets.json"),
                new(_dalamud.AssemblyLocation.DirectoryName! + "/DefaultRotationPresets.json"));
        }, cancellationToken);

        await Service.Framework.RunOnFrameworkThread(InitOnFrameworkThread);
    }

    private unsafe void InitOnFrameworkThread()
    {
        //Service.Device = pluginInterface.UiBuilder.Device;
        Service.Condition.ConditionChange += OnConditionChanged;
        MultiboxUnlock.Exec();
        Camera.Instance = new();
        _worldOverlayNode = new();
        Dx11ArenaRenderer.SetWorldOverlayNode(_worldOverlayNode);
        _contentsFinderIndicator = new();

        Service.Config.Modified.Subscribe(() => Task.Run(() => Service.Config.SaveToFile(_dalamud.ConfigFile)));

        CommandManager.AddHandler("/bmr", new CommandInfo(OnCommand) { HelpMessage = "Show boss mod settings UI" });

        ActionDefinitions.Instance.UnlockCheck = QuestUnlocked; // ensure action definitions are initialized and set unlock check functor (we don't really store the quest progress in clientstate, for now at least)

        var qpf = (ulong)FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance()->PerformanceCounterFrequency;
        _rsr = new(_dalamud);
        _ws = new(qpf, _gameVersion);
        _hints = new();
        _cancelCastTweak = new(_ws, _hints);
        _bossmod = new(_ws);
        _zonemod = new(_ws);
        _hintsBuilder = new(_ws, _bossmod, _zonemod, _rsr);
        _movementOverride = new(_dalamud);
        _amex = new(_ws, _hints, _movementOverride, _rsr);
        _wsSync = new(_ws, _amex);
        _rotation = new(_rotationDB, _bossmod, _hints);
        _ai = new(_rotation, _amex, _movementOverride);
        _destLine = new(_ws, _bossmod, _hints);
        _broadcast = new();
        _ipc = new(_bossmod, _hints, _rotation, _amex, _movementOverride, _ai, _hintsBuilder.Obstacles);
        _dtr = new(_rotation, _ai);
        _mbox = new(_rotation, _ws);
        _partyRoles = new(_ws);
        _wndBossmod = new(_bossmod, _zonemod);
        Service.BossModWindow = _wndBossmod;
        _wndBossmodHints = new(_bossmod, _zonemod);
        _wndBossmodPrePullHints = new(_bossmod);
        _wndZone = new(_zonemod);
        var config = Service.Config.Get<ReplayManagementConfig>();
        var defaultReplayDir = new DirectoryInfo(_dalamud.ConfigDirectory.FullName + "/replays");
        var replayDir = string.IsNullOrEmpty(config.ReplayFolder) ? defaultReplayDir.FullName : config.ReplayFolder;
        _wndReplay = new ReplayManagementWindow(_ws, _bossmod, _rotationDB, defaultReplayDir);
        _configUI = new(Service.Config, _ws, new DirectoryInfo(replayDir), _rotationDB);
        _wndRotation = new(_rotation, _amex, () => OpenConfigUI("Autorotation presets"));
        _wndDebug = new(_ws, _rotation, _zonemod, _amex, _movementOverride, _hintsBuilder, _dalamud, _rsr);
        RebornUI.MaterialUI.Start(_dalamud, _ws, _rotationDB, _rotation, _ai, new DirectoryInfo(replayDir));

        _dalamud.UiBuilder.DisableAutomaticUiHide = true;
        _dalamud.UiBuilder.Draw += DrawUI;
        _dalamud.UiBuilder.OpenMainUi += () => OpenConfigUI();
        _dalamud.UiBuilder.OpenConfigUi += () => OpenConfigUI();
    }

    public async ValueTask DisposeAsync()
    {
        await Service.Framework.RunOnFrameworkThread(() =>
        {
            _dalamud.UiBuilder.Draw -= DrawUI;
            _wndBossmod.Dispose();
            Service.Condition.ConditionChange -= OnConditionChanged;
            Dx11ArenaRenderer.SetWorldOverlayNode(null);
            _worldOverlayNode?.Dispose();
            _worldOverlayNode = null;
            _contentsFinderIndicator?.Dispose();
            _contentsFinderIndicator = null;
            Dx11ArenaRenderer.Shutdown();
            RebornUI.MaterialUI.Stop();
        });
        ReplayVisualization.GaugeVisualizer.Dispose();
        _wndDebug.Dispose();
        _wndRotation.Dispose();
        _wndReplay.Dispose();
        _wndZone.Dispose();
        _wndBossmodPrePullHints.Dispose();
        _wndBossmodHints.Dispose();
        _configUI.Dispose();
        _partyRoles.Dispose();
        _mbox.Dispose();
        _dtr.Dispose();
        _ipc.Dispose();
        _ai.Dispose();
        _rotation.Dispose();
        _wsSync.Dispose();
        _amex.Dispose();
        _movementOverride.Dispose();
        _hintsBuilder.Dispose();
        _zonemod.Dispose();
        _bossmod.Dispose();
        _rsr.Dispose();
        CommandManager.RemoveHandler("/bmr");
        GarbageCollection();
    }

    private void OnCommand(string cmd, string args)
    {
        Service.Log($"OnCommand: {cmd} {args}");
        var split = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (split.Length == 0)
        {
            OpenConfigUI();
            return;
        }

        switch (split[0].ToUpperInvariant())
        {
            case "D":
                _wndDebug.IsOpen = true;
                _wndDebug.BringToFront();
                break;
            case "CFG":
                var output = Service.Config.ConsoleCommand(new ArraySegment<string>(split, 1, split.Length - 1));
                foreach (var msg in output)
                {
                    Service.ChatGui.Print(msg);
                }

                break;
            case "GC":
                GarbageCollection();
                break;
            case "R":
                HandleReplayCommand(split);
                break;
            case "AR":
                ParseAutorotationCommands(split);
                break;
            case "RESETCOLORS":
                ResetColors();
                break;
            case "RESTOREROTATION":
                ToggleRestoreRotation();
                break;
            case "TOGGLEANTICHEAT":
                ToggleAnticheat();
                break;
            case "RADAR":
                ToggleRadar(split);
                break;
        }
    }

    private bool HandleReplayCommand(string[] messageData)
    {
        if (messageData.Length == 1)
        {
            _wndReplay.SetVisible(!_wndReplay.IsOpen);
        }
        else
        {
            switch (messageData[1].ToUpperInvariant())
            {
                case "ON":
                    _wndReplay.StartRecording("", true);
                    break;
                case "OFF":
                    _wndReplay.StopRecording();
                    break;
                default:
                    Service.ChatGui.Print($"[BMR] Unknown replay command: {messageData[1]}");
                    break;
            }
        }
        return false;
    }

    private static void ResetColors()
    {
        var defaultConfig = ColorConfig.DefaultConfig;
        var currentConfig = Service.Config.Get<ColorConfig>();
        var fields = GeneratedConfigMetadata.Get<ColorConfig>().Fields;
        var len = fields.Length;
        for (var i = 0; i < len; ++i)
        {
            var field = fields[i];
            var value = field.Getter(defaultConfig);
            if (value is Color or Color[])
            {
                field.Setter(currentConfig, value);
            }
        }

        currentConfig.Modified.Fire();
        Service.Log("Colors have been reset to default values.");
    }

    private static bool ToggleAnticheat()
    {
        var config = Service.Config.Get<ActionTweaksConfig>();
        config.ActivateAnticheat = !config.ActivateAnticheat;
        config.Modified.Fire();
        Service.Log($"The animation lock anticheat is now {(config.ActivateAnticheat ? "enabled" : "disabled")}");
        return true;
    }

    private static bool ToggleRestoreRotation()
    {
        var config = Service.Config.Get<ActionTweaksConfig>();
        config.RestoreRotation = !config.RestoreRotation;
        config.Modified.Fire();
        Service.Log($"Restore character orientation after action use is now {(config.RestoreRotation ? "enabled" : "disabled")}");
        return true;
    }

    private void OpenConfigUI(string showTab = "")
    {
        if (RebornUI.MaterialUI.OpenSettings(showTab))
            return;
        _configUI.ShowTab(showTab);
        _ = new UISimpleWindow("BossModReborn", _configUI.Draw, true, new(300, 300));
    }

    private void DrawUI()
    {
        var tsStart = DateTime.Now;
        var moveImminent = _movementOverride.IsMoveRequested() && (!_amex.PreventMovingWhileCasting || _movementOverride.IsForceUnblocked() || _movementOverride.SafetyRelease);

        _dtr.Update();
        Camera.Instance?.Update();
        _wsSync.Update(_prevUpdateTime);
        _partyRoles.Update();
        _bossmod.Update();
        _zonemod.ActiveModule?.Update();
        _hintsBuilder.Update(_hints, PartyState.PlayerSlot, moveImminent);
        _amex.QueueManualActions();
        _rotation.Update(_amex.AnimationLockDelayEstimate, _movementOverride.IsMoving(), Service.Condition[ConditionFlag.DutyRecorderPlayback]);
        _ai.Update();
        _destLine.Update();
        _movementOverride.SafetyRelease = _destLine.MustMoveNow;
        _broadcast.Update();
        _amex.FinishActionGather();

        var uiHidden = Service.GameGui.GameUiHidden || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.WatchingCutscene78] || Service.Condition[ConditionFlag.WatchingCutscene];
        UpdateScreenRiskBorder(uiHidden);
        if (!uiHidden)
        {
            Service.WindowSystem?.Draw();
        }

        ExecuteHints();

        Camera.Instance?.DrawWorldPrimitives();
        _prevUpdateTime = DateTime.Now - tsStart;
    }

    private void UpdateScreenRiskBorder(bool uiHidden)
    {
        var config = BossModuleManager.Config;
        var module = _bossmod.ActiveModule;
        var pc = _ws.Party[PartyState.PlayerSlot];
        var enabled = config.ShowScreenRiskBorder && !uiHidden && module != null && pc != null && !pc.IsDead;
        var haveRisks = enabled && config.ScreenRiskBorderIntensity > 0f && module!.HasRiskHintsForPlayer(PartyState.PlayerSlot, pc!);

        Camera.Instance?.UpdateScreenRiskBorder(enabled, haveRisks, Colors.Enemy, config.ScreenRiskBorderIntensity);
    }

    private unsafe bool QuestUnlocked(uint link)
    {
        if (link == 0)
        {
            return true;
        }
        var territoryId = FFXIVClientStructs.FFXIV.Client.Game.GameMain.Instance()->CurrentTerritoryTypeId;
        if (territoryId != _cachedTerritoryId)
        {
            _cachedTerritoryId = territoryId;
            _cachedIsDeepDungeon = Service.LuminaRow<Lumina.Excel.Sheets.TerritoryType>(territoryId)?.TerritoryIntendedUse.RowId == 31u;
        }
        return _cachedIsDeepDungeon || UIState.Instance()->IsUnlockLinkUnlockedOrQuestCompleted(link);
    }

    private unsafe void ExecuteHints()
    {
        _movementOverride.DesiredDirection = _hints.ForcedMovement;
        _movementOverride.MisdirectionThreshold = _hints.MisdirectionThreshold;
        _movementOverride.DesiredSpinDirection = _hints.SpinDirection;

        var targetSystem = FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem.Instance();
        SetTarget(_hints.ForcedTarget, &targetSystem->Target);
        SetTarget(_hints.ForcedFocusTarget, &targetSystem->FocusTarget);

        foreach (var s in _hints.StatusesToCancel)
        {
            var res = FFXIVClientStructs.FFXIV.Client.Game.StatusManager.ExecuteStatusOff(s.statusId, s.sourceId != default ? (uint)s.sourceId : 0xE0000000);
            Service.Log($"[ExecHints] Canceling status {s.statusId} from {s.sourceId:X} -> {res}");
        }

        if (AI.AIManager.Instance?.Beh != null || Autorotation.MiscAI.NormalMovement.Instance != null) // only jump or interact if AI is being used
        {
            if (_hints.WantJump && _ws.CurrentTime > _throttleJump)
            {
                //Service.Log($"[ExecHints] Jumping...");
                FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance()->UseAction(FFXIVClientStructs.FFXIV.Client.Game.ActionType.GeneralAction, 2);
                _throttleJump = _ws.FutureTime(0.1d);
            }
            if (CheckInteractRange(_ws.Party.Player(), _hints.InteractWithTarget))
            {
                // many eventobj interactions "immediately" start some cast animation (delayed by server roundtrip), and if we keep trying to move toward the target after sending the interact request, it will be canceled and force us to start over
                _movementOverride.DesiredDirection = default;

                if (_amex.EffectiveAnimationLock == 0 && _ws.CurrentTime >= _throttleInteract)
                {
                    FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem.Instance()->InteractWithObject(GetActorObject(_hints.InteractWithTarget), false);
                    _throttleInteract = _ws.FutureTime(1.1d);
                    if (AI.AIManager.Instance?.Beh?.PursuingPortal == true)
                    {
                        _portalConfirmUntil = _ws.FutureTime(5d);
                    }
                }
            }
            ConfirmPortalPrompt();
        }
        AnswerFollowerPrompts();

        if (_ws.Party.Player()?.CastInfo != null)
        {
            if (_cancelCastTweak.ShouldCancel(_ws.CurrentTime, _hints.ForceCancelCastMechanic))
            {
                Service.Log($"[CancelCast] Canceling cast due to ShouldCancel, {_hints.ForceCancelCastMechanic}");
                UIState.Instance()->Hotbar.CancelCast();
            }

            //if (_cancelCastTweak.ShouldCancel(_ws.CurrentTime, _hints.ForceCancelCastOther))
            //{
            //    UIState.Instance()->Hotbar.CancelCast();
            //}
        }

        if (_hints.ShouldLeaveDuty && _ws.CurrentTime >= _throttleLeaveDuty)
        {
            EventFramework.LeaveCurrentContent(false);
            _throttleLeaveDuty = _ws.FutureTime(1d);
        }

        HandleFateSync();
    }

    private unsafe void SetTarget(Actor? target, FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject** targetPtr)
    {
        if (target == null || !target.IsTargetable)
        {
            return;
        }

        var obj = GetActorObject(target);

        // 50 in-game units is the maximum distance before nameplates stop rendering (making the mob effectively untargetable)
        // targeting a mob that isn't visible is bad UX
        if (_ws.Party.Player() is { } player)
        {
            var distSq = (player.PosRot.XYZ() - target.PosRot.XYZ()).LengthSquared();
            if (distSq < 2500f)
            {
                *targetPtr = obj;
            }
        }
    }

    // A portal used while following someone through it may ask "use this?". Answer yes, but only for a prompt that opens
    // right after this character's own use of the portal, and after a short pause instead of on the same frame.
    private unsafe void ConfirmPortalPrompt()
    {
        if (_ws.CurrentTime > _portalConfirmUntil)
        {
            _portalPromptSeen = default;
            return;
        }

        var unitManager = FFXIVClientStructs.FFXIV.Client.UI.RaptureAtkUnitManager.Instance();
        var addon = unitManager != null ? unitManager->GetAddonByName("SelectYesno") : null;
        if (addon == null || !addon->IsVisible || !Service.Config.Get<AI.AIConfig>().FollowThroughPortalsConfirm)
        {
            _portalPromptSeen = default;
            return;
        }

        if (_portalPromptSeen == default)
        {
            _portalPromptSeen = _ws.CurrentTime;
            _portalConfirmUntil = _ws.FutureTime(5d); // the prompt is up: keep the window open until it is answered
            _throttleInteract = _ws.FutureTime(3d);   // and don't use the portal again underneath it
            return;
        }

        if ((_ws.CurrentTime - _portalPromptSeen).TotalSeconds < 0.6d)
        {
            return;
        }

        var yes = new FFXIVClientStructs.FFXIV.Component.GUI.AtkValue { Type = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Int, Int = 0 };
        addon->FireCallback(1, &yes, true);
        Service.Log("[ExecHints] Answered yes to a portal prompt");
        _portalConfirmUntil = default;
        _portalPromptSeen = default;
    }

    // A follower - a character whose follow slot is another party member, i.e. the one that runs unattended on the second machine - takes a
    // raise and the duty pop by itself. The raise only while the status Raise is on the dead player and the prompt names a party member
    // (the other yes/no prompt of a dead player, return to the start, names nobody), and only once the spot is safe: inside the arena and
    // clear of every forbidden zone that is active or due within 8 s. After 40 s it is taken anyway, the offer does not last.
    private unsafe void AnswerFollowerPrompts()
    {
        var cfg = Service.Config.Get<AI.AIConfig>();
        if (cfg.FollowSlot == PartyState.PlayerSlot)
        {
            _raisePromptSeen = _dutyPopSeen = default;
            return;
        }
        var unitManager = FFXIVClientStructs.FFXIV.Client.UI.RaptureAtkUnitManager.Instance();
        if (unitManager == null)
        {
            return;
        }

        var duty = cfg.FollowerAcceptDuty ? unitManager->GetAddonByName("ContentsFinderConfirm") : null;
        if (duty != null && duty->IsVisible)
        {
            if (_dutyPopSeen == default)
            {
                _dutyPopSeen = _ws.CurrentTime;
            }
            else if ((_ws.CurrentTime - _dutyPopSeen).TotalSeconds >= 1.5d)
            {
                var commence = new FFXIVClientStructs.FFXIV.Component.GUI.AtkValue { Type = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Int, Int = 8 };
                duty->FireCallback(1, &commence, true);
                Service.Log("[AI] follower: accepted the duty pop");
                _dutyPopSeen = _ws.FutureTime(5d); // not again for a while
            }
        }
        else if (_dutyPopSeen <= _ws.CurrentTime)
        {
            _dutyPopSeen = default;
        }

        var player = _ws.Party.Player();
        var prompt = cfg.FollowerAcceptRaise && player is { IsDead: true } && player.FindStatus(148u) != null ? unitManager->GetAddonByName("SelectYesno") : null;
        if (prompt == null || !prompt->IsVisible || player == null)
        {
            _raisePromptSeen = default;
            return;
        }
        var text = ((FFXIVClientStructs.FFXIV.Client.UI.AddonSelectYesno*)prompt)->PromptText->NodeText.ToString();
        var namesMember = false;
        foreach (var m in _ws.Party.WithoutSlot(true, true, true))
        {
            if (m != player && m.Name.Length > 2 && text.Contains(m.Name, StringComparison.Ordinal))
            {
                namesMember = true;
                break;
            }
        }
        if (!namesMember)
        {
            return;
        }
        if (_raisePromptSeen == default)
        {
            _raisePromptSeen = _ws.CurrentTime;
            return;
        }
        var waited = (_ws.CurrentTime - _raisePromptSeen).TotalSeconds;
        if (waited < 1d)
        {
            return;
        }
        if (waited < 40d && !RaiseSpotSafe(player))
        {
            return;
        }
        var yes = new FFXIVClientStructs.FFXIV.Component.GUI.AtkValue { Type = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.Int, Int = 0 };
        prompt->FireCallback(1, &yes, true);
        Service.Log($"[AI] follower: accepted the raise after {waited:f1} s at {player.Position}");
        _raisePromptSeen = default;
    }

    private bool RaiseSpotSafe(Actor player)
    {
        var pos = player.Position;
        if (_bossmod.ActiveModule is { } module && module.StateMachine.ActiveState != null && !module.Arena.Bounds.Contains(pos - module.Arena.Center))
        {
            return false;
        }
        var soon = _ws.FutureTime(8d);
        var zones = _hints.ForbiddenZones;
        for (var i = 0; i < zones.Count; ++i)
        {
            if (zones[i].activation <= soon && zones[i].shapeDistance.Distance(pos) <= 0.5f)
            {
                return false;
            }
        }
        return true;
    }

    private unsafe bool CheckInteractRange(Actor? player, Actor? target)
    {
        var playerObj = GetActorObject(player);
        var targetObj = GetActorObject(target);
        if (playerObj == null || targetObj == null)
        {
            return false;
        }

        // treasure chests have no client-side interact range check at all; just assume they use the standard "small" range, seems to be accurate from testing
        return targetObj->ObjectKind is FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind.Treasure
            ? player?.DistanceToHitbox(target) <= 2.09f
            : EventFramework.Instance()->CheckInteractRange(playerObj, targetObj, 1, false);
    }

    private unsafe void HandleFateSync()
    {
        var fm = FateManager.Instance();
        var fate = fm->CurrentFate;
        if (fate == null)
        {
            return;
        }

        var shouldDoSomething = _hints.WantFateSync switch
        {
            AIHints.FateSync.Enable => !fm->IsSyncedToFate(fate),
            AIHints.FateSync.Disable => fm->IsSyncedToFate(fate),
            _ => false
        };

        if (shouldDoSomething && _ws.CurrentTime >= _throttleFateSync)
        {
            fm->LevelSync();
            _throttleFateSync = _ws.FutureTime(0.5f);
        }
    }

    private unsafe FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* GetActorObject(Actor? actor)
    {
        if (actor == null)
        {
            return null;
        }

        var obj = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObjectManager.Instance()->Objects.IndexSorted[actor.SpawnIndex].Value;
        if (obj == null)
        {
            return null;
        }

        if (obj->EntityId != actor.InstanceID)
        {
            Service.Log($"[ExecHints] Unexpected actor: expected {actor.InstanceID:X} at #{actor.SpawnIndex}, but found {obj->EntityId:X}");
        }

        return obj;
    }

    private void ParseAutorotationCommands(string[] cmd)
    {
        switch (cmd.Length > 1 ? cmd[1].ToUpperInvariant() : "")
        {
            case "CLEAR":
                Service.Log($"Console: clearing autorotation preset '{_rotation.Preset?.Name ?? "<n/a>"}'");
                _rotation.Preset = null;
                break;
            case "DISABLE":
                Service.Log($"Console: force-disabling from preset '{_rotation.Preset?.Name ?? "<n/a>"}'");
                _rotation.Preset = RotationModuleManager.ForceDisable;
                break;
            case "SET":
                if (cmd.Length <= 2)
                {
                    Service.Log("Specify an autorotation preset name.");
                }
                else
                {
                    ParseAutorotationSetCommand(cmd[1..], false);
                }

                break;
            case "TOGGLE":
                ParseAutorotationSetCommand(cmd.Length > 2 ? cmd[1..] : [""], true);
                break;
            case "UI":
                _wndRotation.SetVisible(!_wndRotation.IsOpen);
                break;
        }
    }

    private void ParseAutorotationSetCommand(string[] presetName, bool toggle)
    {
        if (presetName.Length < 2)
        {
            Service.Log("No valid preset name provided.");
            return;
        }

        var userInput = string.Join(" ", presetName, 1, presetName.Length - 1).Trim();
        if (userInput == "null" || string.IsNullOrWhiteSpace(userInput))
        {
            _rotation.Preset = null;
            Service.Log("Disabled AI autorotation preset.");
            return;
        }
        var normalizedInput = userInput.ToUpperInvariant();
        Preset? preset = null;
        foreach (var p in _rotation.Database.Presets.AllPresets)
        {
            if (p.Name.Trim().Equals(normalizedInput, StringComparison.OrdinalIgnoreCase))
            {
                preset = p;
                break;
            }
        }
        preset ??= RotationModuleManager.ForceDisable;
        if (preset != null)
        {
            var newPreset = toggle && _rotation.Preset == preset ? null : preset;
            Service.Log($"Console: {(toggle ? "toggle" : "set")} changes preset from '{_rotation.Preset?.Name ?? "<n/a>"}' to '{newPreset?.Name ?? "<n/a>"}'");
            _rotation.Preset = newPreset;
        }
        else
        {
            Service.ChatGui.PrintError($"Failed to find preset '{presetName}'");
        }
    }

    private static void OnConditionChanged(ConditionFlag flag, bool value)
    {
        Service.Log($"Condition change: {flag}={value}");
    }

    public static void GarbageCollection()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static bool ToggleRadar(string[] messageData)
    {
        // Use existing config. Having two streams open to one config causes problems.
        var config = MiniArena.Config;

        if (messageData.Length == 1)
            config.EnableRadar = !config.EnableRadar;
        else
        {
            switch (messageData[1].ToUpperInvariant())
            {
                case "ON":
                    config.EnableRadar = true;
                    break;
                case "OFF":
                    config.EnableRadar = false;
                    break;
                case "RESET":
                    Service.BossModWindow?.RecenterWindow();
                    break;
                default:
                    Service.ChatGui.Print($"[BMR] Unknown radar command: {messageData[1]}");
                    return false;
            }
        }

        config.Modified.Fire();
        Service.Log($"Radar is now {(config.EnableRadar ? "enabled" : "disabled")}");
        return true;
    }
}
