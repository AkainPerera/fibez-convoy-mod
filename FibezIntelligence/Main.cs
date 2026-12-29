using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;

namespace FibezIntelligenceMod
{
    public partial class FibezIntelligence : Script
    {
        public static long EmergencyRecallTime = 0;
        public static bool _sirensEnabled = false;
        public static MountState CurrentMountState = MountState.Auto;
        public static FormationType CurrentFormation = FormationType.SingleFile;
        public static Dictionary<Vehicle, int> CurrentEscortMode = new Dictionary<Vehicle, int>();

        public static bool _leapfrogActive = false;
        public static long _leapfrogTime = 0;
        public static Vehicle[] _leapfrogVehicles = new Vehicle[2];

        // Settings state (managed by SettingsManager & MenuBuilder)
        public bool FlagStrobes = false;
        public bool IsParadeMode = false;
        public bool SilentMode = false;
        public bool ShowHud = true;
        public bool AutoRescueLowHealth = true;
        public bool AutoRespawn = false;
        public bool GodModeGuards = false;
        public bool GodModeVehicles = false;
        public bool BackupRandomVehicles = false;
        public ROE CurrentROE = ROE.Aggressive;

        public bool AutoDriveEnabled = false;
        public int AutoDriveSpeedIndex = 1;
        public readonly string[] SpeedNames = new string[] {
            "Parade (15 MPH)", "City Cruise (35 MPH)", "Tactical Express (60 MPH)", "Code 3 Pursuit (85+ MPH)"
        };
        public readonly float[] SpeedValues = new float[] { 7.0f, 16.0f, 27.0f, 40.0f };

        public int SpacingIndex = 1;
        public readonly string[] SpacingNames = new string[] {
            "Glued Bumper (9.5m)", "Standard Escort (11m)", "Highway Buffer (15m)", "Adaptive Speed AI"
        };

        public int RotationIndex = 0;
        public readonly string[] RotationNames = new string[] {
            "Disabled", "Single Sweeper", "Dual Sweeper", "Continuous Sweeper"
        };

        public bool AIGuardsEnabled = true;
        public bool AIConvoyDefenseEnabled = true;

        public Dictionary<SquadType, SquadConfig> Configs = new Dictionary<SquadType, SquadConfig>();

        // Runtime entities & tracking
        private List<Soldier> _army = new List<Soldier>();
        private List<Vehicle> _spawnedVehicles = new List<Vehicle>();
        private List<Vehicle> _airSupports = new List<Vehicle>();
        private List<Ped> _airPilots = new List<Ped>();
        private Vehicle _armedAmbulance = null;
        private Ped _ambDriver = null;
        private Vehicle _extractionHeli = null;
        private Ped _extractionPilot = null;
        public static bool IsExtractingValkyrie = false;
        private bool _valkyrieMenuShown = false;
        private long _recallBoostUntil = 0;

        private Dictionary<Vehicle, long> _lastEscortReissue = new Dictionary<Vehicle, long>();
        private Dictionary<Vehicle, long> _stuckSince = new Dictionary<Vehicle, long>();
        private Dictionary<Vehicle, long> _lastRelocateTime = new Dictionary<Vehicle, long>();
        private Dictionary<Vehicle, long> _lastTrafficSweep = new Dictionary<Vehicle, long>();
        private Dictionary<Vehicle, Vector3> _lastSteerCoords = new Dictionary<Vehicle, Vector3>();
        private Dictionary<SquadType, int> _deadPool = new Dictionary<SquadType, int>();

        private long _lastAirSupportReissue = 0;
        private long _lastGunnerCheck = 0;
        private long _lastSirenBlipTick = 0;
        private long _lastThreatCheckTick = 0;
        private long _lastTacticalDefenseTick = 0;
        private long _lastRamCheckTick = 0;
        private long _lastAutoRotationTick = 0;
        private long _lastAutoDriveReissue = 0;
        private long _lastRespawnTime = 0;
        private long _lastThreatNotify = 0;

        private Vehicle _rammingVehicle = null;
        private long _rammingUntil = 0;
        private bool _wanderTaskActive = false;
        private bool _medevacActive = false;
        private bool _empEnabled = false;
        private int _threatLevel = 0;

        private int _playerGroup;
        private int _relGroup;
        private bool _firstTick = true;

        private static readonly Random RNG = new Random();
        private static readonly Queue<string> _pendingPlayerActions = new Queue<string>();
        private static readonly object _actionLock = new object();

        public FibezIntelligence()
        {
            Logger.Log("FibezIntelligence V3 Initializing...");
            Tick += OnTick;
            KeyDown += OnKeyDown;
            Aborted += OnAborted;
        }

        private void OnAborted(object sender, EventArgs e)
        {
            DisbandAll(true);
        }

        private void OnTick(object sender, EventArgs e)
        {
            try
            {
                Ped p = Game.Player != null ? Game.Player.Character : null;
                if (p == null || !p.Exists()) return;

                if (_firstTick)
                {
                    _firstTick = false;
                    _playerGroup = p.RelationshipGroup.Hash;
                    _relGroup = World.AddRelationshipGroup("FIBEZ_CONVOY").Hash;
                    Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _relGroup, _relGroup);
                    Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _relGroup, _playerGroup);
                    Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _playerGroup, _relGroup);

                    SettingsManager.Load(this);
                    BuildUI();
                    Notification.Show("~y~FibezIntelligence V3~w~ loaded. Press ~b~T~w~ for menu.", false);
                }

                _pool.Process();
                TacticalComms.ProcessQueue();

                lock (_actionLock)
                {
                    while (_pendingPlayerActions.Count > 0)
                    {
                        ExecuteTacticalOrder(_pendingPlayerActions.Dequeue());
                    }
                }

                TacticalDirective aiDir;
                while (TacticalComms.TryDequeueDirective(out aiDir))
                {
                    ApplyTacticalDirective(aiDir);
                }

                CleanupEntities(p);
                ProcessAutoRespawn();

                Vehicle paradeTarget = (IsParadeMode && _spawnedVehicles.Count > 0 && p.IsInVehicle() && p.CurrentVehicle != null &&
                                        !p.CurrentVehicle.Model.IsHelicopter && !p.CurrentVehicle.Model.IsPlane)
                    ? p.CurrentVehicle
                    : null;
                ApplyParadeSpeedCap(paradeTarget);

                UpdateThreatLevel(p);
                UpdateAutoDiagnostics(p);
                UpdateEscort();
                UpdateAutoDrive();
                UpdateConvoyRotation();
                UpdateAIGuardsTactics(p);
                UpdateAIConvoyDefense(p);
                UpdateDynamicSirensAndStrobes();
                UpdateAirSupport();
                UpdateExtractionRescue(p);
                ProcessEmpZone(p);
                ProcessMedevac(p);
                TacticalComms.UpdateTelemetry(p, p.CurrentVehicle, _spawnedVehicles, _threatLevel);

#if PREMIUM
                UpdatePremiumFeatures();
#endif

                foreach (Soldier s in _army)
                {
                    s.UpdateFSM(p, _spawnedVehicles, _playerGroup, IsParadeMode, CurrentROE);
                }

                if (ShowHud && (_army.Count > 0 || _spawnedVehicles.Count > 0))
                {
                    DrawHUD();
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "OnTick");
            }
        }

        private void CleanupEntities(Ped p)
        {
            for (int i = _army.Count - 1; i >= 0; i--)
            {
                Soldier s = _army[i];
                if (s.Entity == null || !s.Entity.Exists() || s.Entity.IsDead)
                {
                    if (s.AttachedBlip != null && s.AttachedBlip.Exists()) s.AttachedBlip.Delete();
                    if (AutoRespawn && s.Entity != null && s.Entity.IsDead)
                    {
                        if (!_deadPool.ContainsKey(s.Squad)) _deadPool[s.Squad] = 0;
                        _deadPool[s.Squad]++;
                    }
                    if (s.Entity != null && s.Entity.Exists()) s.Entity.MarkAsNoLongerNeeded();
                    _army.RemoveAt(i);
                }
                else
                {
                    bool parachuting = s.Entity.Weapons.Current.Hash == WeaponHash.Parachute;
                    Function.Call(Hash.SET_ENTITY_INVINCIBLE, s.Entity, parachuting || GodModeGuards);
                }
            }

            for (int i = _spawnedVehicles.Count - 1; i >= 0; i--)
            {
                Vehicle v = _spawnedVehicles[i];
                if (v == null || !v.Exists() || v.IsDead)
                {
                    if (v != null && v.Exists()) v.MarkAsNoLongerNeeded();
                    _spawnedVehicles.RemoveAt(i);
                    continue;
                }

                Function.Call(Hash.SET_ENTITY_INVINCIBLE, v, GodModeVehicles);

                if (v.Model.IsHelicopter) continue;

                // Promote living passenger to driver if original driver died
                bool hasLivingDriver = false;
                foreach (Soldier sol in _army)
                {
                    if (sol.IsDriver && sol.AssignedVehicle == v && sol.Entity != null && sol.Entity.Exists() && sol.Entity.IsAlive)
                    {
                        hasLivingDriver = true;
                        break;
                    }
                }

                if (!hasLivingDriver)
                {
                    if (!v.IsSeatFree(VehicleSeat.Driver))
                    {
                        Ped deadDriver = v.GetPedOnSeat(VehicleSeat.Driver);
                        if (deadDriver != null && deadDriver.Exists()) deadDriver.Delete();
                    }

                    Soldier chosen = null;
                    foreach (Soldier sol in _army)
                    {
                        if (sol.AssignedVehicle == v && !sol.IsGunner && sol.Entity != null && sol.Entity.Exists() && sol.Entity.IsAlive)
                        {
                            chosen = sol;
                            break;
                        }
                    }

                    if (chosen != null)
                    {
                        Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, chosen.Entity);
                        chosen.Entity.SetIntoVehicle(v, VehicleSeat.Driver);
                        chosen.IsDriver = true;
                    }
                }
            }

            if (_army.Count > 0 && p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists())
            {
                Vehicle vipVeh = p.CurrentVehicle;
                vipVeh.IsExplosionProof = true;
                if (vipVeh.EngineHealth < 500f && vipVeh.EngineHealth > 0f)
                {
                    vipVeh.EngineHealth = 500f;
                }
                Function.Call(Hash.SET_PED_CAN_BE_DRAGGED_OUT, p, false);
            }
            else if (p.Exists())
            {
                Function.Call(Hash.SET_PED_CAN_BE_DRAGGED_OUT, p, true);
            }
        }

        private void ProcessAutoRespawn()
        {
            if (!AutoRespawn) return;
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            if (now - _lastRespawnTime <= 15000) return;

            foreach (KeyValuePair<SquadType, int> kvp in new Dictionary<SquadType, int>(_deadPool))
            {
                if (kvp.Value >= 4)
                {
                    int unitsToSpawn = (kvp.Value / 4) * 4;
                    SpawnReinforcementsBatched(kvp.Key, unitsToSpawn);
                    _deadPool[kvp.Key] -= unitsToSpawn;
                }
            }
            _lastRespawnTime = now;
        }

        private void ProcessEmpZone(Ped p)
        {
            if (!_empEnabled || !p.IsInVehicle()) return;
            Vehicle[] nearVehs = World.GetNearbyVehicles(p.Position, 35.0f);
            for (int i = 0; i < nearVehs.Length; i++)
            {
                Vehicle v = nearVehs[i];
                if (v == null || !v.Exists() || _spawnedVehicles.Contains(v) || v == p.CurrentVehicle || v.Model.IsHelicopter) continue;
                if (v.Driver != null && v.Driver.Exists() && !v.Driver.IsPlayer && v.EngineHealth > 0f)
                {
                    v.EngineHealth = -4000f;
                    v.IsEngineRunning = false;
                    v.Speed = 0f;
                }
            }
        }

        private void ProcessMedevac(Ped p)
        {
            int fatalBase = (p.MaxHealth > 150) ? 100 : 0;
            int aliveMax = Math.Max(1, p.MaxHealth - fatalBase);
            float aliveFrac = (p.Health - fatalBase) / (float)aliveMax;

            if (aliveFrac >= 0.85f && !IsExtractingValkyrie)
            {
                _medevacActive = false;
            }

            if (!_medevacActive && AutoRescueLowHealth && aliveFrac < 0.35f && aliveFrac > 0.0f && !p.IsDead && (_army.Count > 0 || _spawnedVehicles.Count > 0))
            {
                _medevacActive = true;
                CallValkyrieExtraction();
            }

            if (_armedAmbulance != null && _armedAmbulance.Exists() && _ambDriver != null && _ambDriver.Exists() && !_ambDriver.IsDead)
            {
                if (p.Position.DistanceTo(_armedAmbulance.Position) < 15.0f && aliveFrac < 0.95f && !p.IsDead)
                {
                    p.Health = p.MaxHealth;
                    p.Armor = 100;
                    Notification.Show("~g~[MEDICAL] Treated by Motorcade Paramedics!", false);
                }
            }
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (Game.IsPaused || !Function.Call<bool>(Hash.IS_CONTROL_ENABLED, 0, (int)GTA.Control.MoveUpOnly)) return;

            Ped p = Game.Player != null ? Game.Player.Character : null;
            if (p == null || !p.Exists()) return;

            if (e.KeyCode == Keys.T)
            {
                if (_pool.AreAnyVisible) _pool.HideAll();
                else _mainMenu.Visible = true;
            }
            else if (e.KeyCode == Keys.B)
            {
                if (e.Shift) TriggerEmpShockwave(p);
                else
                {
                    _empEnabled = !_empEnabled;
                    Notification.Show(string.Format("~p~EMP Exclusion Zone: {0}", _empEnabled ? "ENABLED" : "DISABLED"), false);
                }
            }
            else if (e.KeyCode == Keys.Y)
            {
                ToggleSirens(p);
            }
            else if (e.KeyCode == Keys.X)
            {
                if (Game.IsControlPressed(GTA.Control.Aim))
                {
                    RaycastResult ray = World.Raycast(GameplayCamera.Position, GameplayCamera.Position + GameplayCamera.Direction * 300.0f, IntersectFlags.Everything, p);
                    if (ray.DidHit)
                    {
                        Entity hit = ray.HitEntity;
                        if (hit != null && (hit is Ped || hit is Vehicle) && hit != p)
                        {
                            IssueCommand(ray.HitPosition, hit);
                        }
                    }
                }
                else if (e.Shift)
                {
                    Recall(true);
                }
            }
            else if (e.KeyCode == Keys.Z)
            {
                PromptPlainEnglishOrder();
            }
            else if (e.KeyCode == Keys.N)
            {
                if (p.IsInVehicle()) DeployForwardSweeper();
            }
            else if (e.KeyCode == Keys.I)
            {
                CallAirSupport();
            }
            else if (e.KeyCode == Keys.U)
            {
                CommandGuardsMountVipVehicle();
            }
            else if (e.KeyCode == Keys.J)
            {
                RepairAndRestockFleet();
            }
            else if (e.KeyCode == Keys.K)
            {
                if (CurrentFormation == FormationType.Swarm)
                {
                    CurrentFormation = FormationType.SingleFile;
                    Notification.Show("[FORMATION] ~g~Single File Active!", false);
                }
                else
                {
                    CurrentFormation = FormationType.Swarm;
                    Notification.Show("[FORMATION] ~y~Wide Swarm Active!", false);
                }
                SyncFormationMenuSelection();
                foreach (Soldier sol in _army) sol.ClearPerimeter();
                if (p.IsInVehicle()) CurrentEscortMode.Clear();
            }
            else if (e.KeyCode == Keys.F9)
            {
                ToggleAutoDiagnostics();
            }
            else if (e.KeyCode == Keys.L)
            {
                if (p.IsInVehicle())
                {
                    CurrentMountState = (CurrentMountState != MountState.ForceDismount) ? MountState.ForceDismount : MountState.Auto;
                    Notification.Show(CurrentMountState == MountState.ForceDismount ? "~y~[DISMOUNT] Guards ordered out!" : "~g~[MOUNT UP] Motorcade Moving!", false);
                }
                else
                {
                    CurrentMountState = (CurrentMountState != MountState.ForceMount) ? MountState.ForceMount : MountState.Auto;
                    Notification.Show(CurrentMountState == MountState.ForceMount ? "~g~[MOUNT UP] Guards boarding vehicles!" : "~y~[PERIMETER] Guards forming ring!", false);
                }
                Recall(false);
            }
        }

        private void PromptPlainEnglishOrder()
        {
            string input = Game.GetUserInput(WindowTitle.EnterMessage60, "", 60);
            if (!string.IsNullOrWhiteSpace(input))
            {
                TacticalComms.ProcessPlayerOrder(input, (action, speech) => {
                    lock (_actionLock)
                    {
                        _pendingPlayerActions.Enqueue(action);
                    }
                });
            }
        }

        private void ToggleSirens(Ped p)
        {
            _sirensEnabled = !_sirensEnabled;
            Notification.Show(string.Format("~b~Motorcade Sirens: {0}", _sirensEnabled ? "ON" : "OFF"), false);

            if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists() && p.CurrentVehicle.HasSiren)
            {
                p.CurrentVehicle.IsSirenActive = _sirensEnabled;
            }

            foreach (Vehicle v in _spawnedVehicles)
            {
                if (v == null || !v.Exists() || v.Model.IsHelicopter) continue;
                if (v.HasSiren)
                {
                    v.IsSirenActive = _sirensEnabled;
                    Function.Call(Hash.SET_VEHICLE_HAS_MUTED_SIRENS, v, SilentMode);
                }
                else
                {
                    v.IsSirenActive = false;
                }
            }
        }

        private void TriggerEmpShockwave(Ped p)
        {
            if (!p.IsInVehicle()) return;
            Vehicle[] nearby = World.GetNearbyVehicles(p.Position, 60.0f);
            int cleared = 0;
            for (int i = 0; i < nearby.Length; i++)
            {
                Vehicle v = nearby[i];
                if (v != null && v.Exists() && !_spawnedVehicles.Contains(v) && v != p.CurrentVehicle && !v.Model.IsHelicopter)
                {
                    v.EngineHealth = -4000f;
                    v.IsEngineRunning = false;
                    v.Speed = 0f;
                    cleared++;
                }
            }
            Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, "core");
            Function.Call(Hash.USE_PARTICLE_FX_ASSET, "core");
            Function.Call(Hash.START_PARTICLE_FX_NON_LOOPED_AT_COORD, "exp_grd_emp", p.Position.X, p.Position.Y, p.Position.Z, 0f, 0f, 0f, 10f, false, false, false);
            Notification.Show("~b~EMP Shockwave Deployed. " + cleared + " civilian vehicles disabled.", false);
        }

        private void CommandGuardsMountVipVehicle()
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.IsInVehicle() || p.CurrentVehicle == null)
            {
                Notification.Show("~r~You must be inside a vehicle first.", false);
                return;
            }

            Vehicle v = p.CurrentVehicle;
            int freeSeats = 0;
            for (int i = 0; i < v.PassengerCapacity; i++)
            {
                if (v.IsSeatFree((VehicleSeat)i)) freeSeats++;
            }

            if (freeSeats <= 0)
            {
                Notification.Show("~r~VIP vehicle is full.", false);
                return;
            }

            List<Soldier> candidates = new List<Soldier>();
            foreach (Soldier s in _army)
            {
                if (s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && !s.IsDriver && !s.IsGunner && !s.Entity.IsInVehicle(v))
                {
                    candidates.Add(s);
                }
            }

            candidates.Sort((a, b) => a.Entity.Position.DistanceToSquared(p.Position).CompareTo(b.Entity.Position.DistanceToSquared(p.Position)));

            int count = Math.Min(freeSeats, candidates.Count);
            for (int i = 0; i < count; i++) candidates[i].AllowedInVipCar = true;
            for (int i = count; i < candidates.Count; i++) candidates[i].AllowedInVipCar = false;

            Notification.Show(string.Format("~g~Commanding {0} closest guard(s) to board VIP vehicle.", count), false);
        }

        private void RepairAndRestockFleet()
        {
            foreach (Vehicle v in _spawnedVehicles)
            {
                if (v != null && v.Exists()) { v.Repair(); v.Wash(); }
            }
            foreach (Soldier s in _army)
            {
                if (s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead)
                {
                    s.Entity.Health = s.Entity.MaxHealth;
                    s.Entity.Armor = 100;
                }
            }
            Notification.Show("~g~Motorcade Repaired and Restocked.", false);
        }

        private void ExecuteTacticalOrder(string act)
        {
            if (string.IsNullOrEmpty(act)) return;
            Ped p = Game.Player.Character;

            switch (act)
            {
                case "BOX_FORMATION":
                    CurrentFormation = FormationType.Box;
                    SyncFormationMenuSelection();
                    Notification.Show("~b~[CONVOY ORDER] ~w~Box Formation Locked.", false);
                    break;
                case "V_FORMATION":
                    CurrentFormation = FormationType.VFormation;
                    SyncFormationMenuSelection();
                    Notification.Show("~b~[CONVOY ORDER] ~w~V-Formation Locked.", false);
                    break;
                case "SWARM_FORMATION":
                    CurrentFormation = FormationType.Swarm;
                    SyncFormationMenuSelection();
                    Notification.Show("~b~[CONVOY ORDER] ~w~Wide Swarm Locked.", false);
                    break;
                case "LINEAR_FORMATION":
                    CurrentFormation = FormationType.SingleFile;
                    SyncFormationMenuSelection();
                    Notification.Show("~b~[CONVOY ORDER] ~w~Single File Column Locked.", false);
                    break;
                case "SWEEPER":
                    DeployForwardSweeper();
                    break;
                case "SIRENS_ON":
                    _sirensEnabled = true;
                    UpdateDynamicSirensAndStrobes();
                    break;
                case "SIRENS_OFF":
                    _sirensEnabled = false;
                    UpdateDynamicSirensAndStrobes();
                    break;
                case "DISMOUNT":
                    CurrentMountState = MountState.ForceDismount;
                    Notification.Show("~b~[CONVOY ORDER] ~r~Security Detail Dismounting!", false);
                    break;
                case "MOUNT":
                    CurrentMountState = MountState.Auto;
                    Recall(false);
                    Notification.Show("~b~[CONVOY ORDER] ~g~Security Detail Mounting Up!", false);
                    break;
                case "AIR_OVERWATCH":
                    CallAirSupport();
                    break;
                case "EMERGENCY_RESCUE":
                    CallValkyrieExtraction();
                    break;
                case "DEPLOY_POTUS":
                    SpawnUSPresidentialMotorcade();
                    break;
                case "DEPLOY_PUTIN":
                    SpawnRussianCortege();
                    break;
                case "REPAIR_FLEET":
                    RepairAndRestockFleet();
                    break;
                case "PARADE_ON":
                    IsParadeMode = true;
                    SyncParadeMenuSelection();
                    Notification.Show("~g~[CONVOY ORDER] Parade Pace Active.", false);
                    break;
                case "PARADE_OFF":
                    IsParadeMode = false;
                    SyncParadeMenuSelection();
                    ApplyParadeSpeedCap(null);
                    Notification.Show("~o~[CONVOY ORDER] Tactical Speed Restored.", false);
                    break;
                case "AUTODRIVE_ON":
                    AutoDriveEnabled = true;
                    _wanderTaskActive = false;
                    if (_autoDriveToggle != null) _autoDriveToggle.Checked = true;
                    Notification.Show("~g~[CONVOY ORDER] Chauffeur Auto-Drive Engaged.", false);
                    break;
                case "AUTODRIVE_OFF":
                    AutoDriveEnabled = false;
                    _wanderTaskActive = false;
                    if (_autoDriveToggle != null) _autoDriveToggle.Checked = false;
                    if (p != null && p.Exists()) p.Task.ClearAll();
                    Notification.Show("~y~[CONVOY ORDER] Chauffeur Auto-Drive Disengaged.", false);
                    break;
                case "DISBAND":
                    DisbandAll();
                    break;
            }
        }

        private void ApplyTacticalDirective(TacticalDirective d)
        {
            if (d == null) return;
            Ped p = Game.Player.Character;
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;

            if (AIConvoyDefenseEnabled)
            {
                if (d.ConvoyFormation == "BOX") CurrentFormation = FormationType.Box;
                else if (d.ConvoyFormation == "SWARM") CurrentFormation = FormationType.Swarm;
                else if (d.ConvoyFormation == "SINGLE_FILE") CurrentFormation = FormationType.SingleFile;
                SyncFormationMenuSelection();

                if (d.ConvoyAction == "ROLLING_SHIELD")
                {
                    _sirensEnabled = true;
                    UpdateDynamicSirensAndStrobes();
                }
                else if (d.ConvoyAction == "RAM_HOSTILE" && p != null && p.IsInVehicle() && _spawnedVehicles.Count > 1 && now > _rammingUntil)
                {
                    Vehicle hv = FindNearestHostileVehicle(p, 90.0f);
                    if (hv != null)
                    {
                        Vehicle rammer = _spawnedVehicles[_spawnedVehicles.Count - 1];
                        if (rammer != null && rammer.Exists() && !rammer.IsDead && rammer.Driver != null && rammer.Driver.Exists())
                        {
                            _rammingVehicle = rammer;
                            _rammingUntil = now + 4500;
                            rammer.EnginePowerMultiplier = 4.0f;
                            Function.Call(Hash.TASK_VEHICLE_MISSION, rammer.Driver, rammer, hv, 7, 70.0f, 1076369421, 4.0f, 10);
                        }
                    }
                }
            }

            if (AIGuardsEnabled && !string.IsNullOrEmpty(d.GuardPosture) && d.GuardPosture != "STANDARD")
            {
                if (d.GuardPosture == "HUMAN_SHIELD" && p != null && !p.IsInVehicle())
                {
                    int idx = 0;
                    foreach (Soldier s in _army)
                    {
                        if (s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && !s.Entity.IsInVehicle() && s.Squad == SquadType.Alpha && idx < 2)
                        {
                            s.Entity.Task.RunTo(p.Position + p.ForwardVector * (2.2f + idx * 1.2f));
                            idx++;
                        }
                    }
                }
                else if (d.GuardPosture == "FLANK" && p != null && !p.IsInVehicle())
                {
                    foreach (Soldier s in _army)
                    {
                        if (s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && !s.Entity.IsInVehicle() && (s.Squad == SquadType.Bravo || s.Squad == SquadType.Charlie))
                        {
                            Vector3 flankOffset = (s.Squad == SquadType.Bravo ? -p.RightVector : p.RightVector) * 7.5f;
                            s.Entity.Task.RunTo(p.Position + flankOffset);
                        }
                    }
                }
                else if (d.GuardPosture == "SEEK_COVER" && p != null && !p.IsInVehicle())
                {
                    foreach (Soldier s in _army)
                    {
                        if (s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && !s.Entity.IsInVehicle())
                        {
                            Function.Call(Hash.SET_PED_COMBAT_MOVEMENT, s.Entity, 1);
                        }
                    }
                }
                else if (d.GuardPosture == "EVAC_VIP")
                {
                    CurrentMountState = MountState.Auto;
                    Recall(false);
                }
            }
        }

        private void UpdateThreatLevel(Ped p)
        {
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            if (now - _lastThreatCheckTick < 500) return;
            _lastThreatCheckTick = now;

            int stars = Game.Player.WantedLevel;
            int hostileCount = 0;
            bool hostileShooting = false;

            Ped[] nearPeds = World.GetNearbyPeds(p.Position, 75.0f);
            for (int i = 0; i < nearPeds.Length; i++)
            {
                Ped e = nearPeds[i];
                if (e == null || !e.Exists() || e.IsDead || e == p) continue;
                int relGrp = Function.Call<int>(Hash.GET_PED_RELATIONSHIP_GROUP_HASH, e);
                if (relGrp == _relGroup) continue;
                if (e.IsInCombatAgainst(p))
                {
                    hostileCount++;
                    if (e.IsShooting) hostileShooting = true;
                }
            }

            int oldLevel = _threatLevel;
            if (stars >= 4 || hostileCount >= 5 || (hostileCount >= 2 && p.Health < p.MaxHealth * 0.5f)) _threatLevel = 3;
            else if (stars >= 2 || hostileCount >= 2 || hostileShooting || p.IsInCombat) _threatLevel = 2;
            else if (stars == 1 || hostileCount == 1) _threatLevel = 1;
            else _threatLevel = 0;

            if (_threatLevel > oldLevel && _threatLevel >= 2 && (now - _lastThreatNotify > 15000))
            {
                _lastThreatNotify = now;
                Notification.Show("~r~[THREAT ALERT] Condition Red! Convoy Combat Readiness Elevated!", false);
            }
        }

        private void UpdateAIGuardsTactics(Ped p)
        {
            if (!AIGuardsEnabled || _threatLevel == 0 || p.IsInVehicle()) return;
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            if (now - _lastTacticalDefenseTick < 2500) return;
            _lastTacticalDefenseTick = now;

            Ped nearestHostile = null;
            float closestDist = 120.0f;
            Ped[] nearbyPeds = World.GetNearbyPeds(p.Position, 80.0f);
            for (int i = 0; i < nearbyPeds.Length; i++)
            {
                Ped enemy = nearbyPeds[i];
                if (enemy == null || !enemy.Exists() || enemy.IsDead || enemy == p) continue;
                if (enemy.IsInCombatAgainst(p) || enemy.IsShooting || enemy.IsAiming)
                {
                    float d = enemy.Position.DistanceTo(p.Position);
                    if (d < closestDist)
                    {
                        closestDist = d;
                        nearestHostile = enemy;
                    }
                }
            }

            if (nearestHostile == null) return;

            int shieldCount = 0;
            foreach (Soldier s in _army)
            {
                if (s.Entity == null || !s.Entity.Exists() || s.Entity.IsDead || s.Entity.IsInVehicle()) continue;
                if (s.Squad == SquadType.Alpha && shieldCount < 2)
                {
                    Vector3 dirToHostile = (nearestHostile.Position - p.Position).Normalized;
                    s.Entity.Task.GoTo(p.Position + dirToHostile * (2.0f + shieldCount * 1.5f));
                    s.Entity.Task.FightAgainst(nearestHostile, 10000);
                    shieldCount++;
                }
                else if (s.Squad == SquadType.Bravo || s.Squad == SquadType.Charlie)
                {
                    s.Entity.Task.RunTo(nearestHostile.Position - nearestHostile.RightVector * 8.0f);
                    s.Entity.Task.FightAgainst(nearestHostile, 10000);
                }
            }
        }

        private void UpdateAIConvoyDefense(Ped p)
        {
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            if (_rammingVehicle != null && (now >= _rammingUntil || !_rammingVehicle.Exists() || _rammingVehicle.IsDead))
            {
                _rammingVehicle = null;
            }
            if (!AIConvoyDefenseEnabled || _threatLevel == 0 || !p.IsInVehicle()) return;
            if (now - _lastRamCheckTick < 3500) return;
            _lastRamCheckTick = now;

            Vehicle hostileVeh = FindNearestHostileVehicle(p, 90.0f);
            if (hostileVeh != null && _spawnedVehicles.Count > 1)
            {
                Vehicle rammer = _spawnedVehicles[_spawnedVehicles.Count - 1];
                if (rammer != null && rammer.Exists() && !rammer.IsDead && !rammer.Model.IsHelicopter && rammer != p.CurrentVehicle && rammer.Driver != null && rammer.Driver.Exists())
                {
                    _rammingVehicle = rammer;
                    _rammingUntil = now + 4500;
                    rammer.MaxSpeed = 80.0f;
                    rammer.EnginePowerMultiplier = 4.0f;
                    Function.Call(Hash.TASK_VEHICLE_MISSION, rammer.Driver, rammer, hostileVeh, 7, 65.0f, 1076369421, 4.0f, 10.0f, true);
                }
            }
        }

        private Vehicle FindNearestHostileVehicle(Ped p, float radius)
        {
            Vehicle hostileVeh = null;
            float bestDist = radius * radius;
            Vehicle[] nearbyVehs = World.GetNearbyVehicles(p.Position, radius);
            for (int i = 0; i < nearbyVehs.Length; i++)
            {
                Vehicle hv = nearbyVehs[i];
                if (hv == null || !hv.Exists() || hv.IsDead || hv == p.CurrentVehicle || _spawnedVehicles.Contains(hv)) continue;
                Ped driver = hv.Driver;
                if (driver != null && driver.Exists() && !driver.IsDead && (driver.IsInCombatAgainst(p) || driver.IsShooting))
                {
                    float d = hv.Position.DistanceToSquared(p.Position);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        hostileVeh = hv;
                    }
                }
            }
            return hostileVeh;
        }

        private void SpawnSoldier(SquadType targetSquad, bool outOfSight)
        {
            SquadConfig config = Configs[targetSquad];
            Ped p = Game.Player.Character;
            Model m = new Model(config.Model);
            m.Request(5000);
            if (!m.IsLoaded) m = new Model(PedHash.FibOffice01SMM);

            Vector3 spawnPos = p.Position + p.ForwardVector * (outOfSight ? -12.0f : -4.0f) + p.RightVector * (RNG.Next(-4, 4));
            Ped g = World.CreatePed(m, spawnPos);
            m.MarkAsNoLongerNeeded();
            if (g == null) return;

            WeaponHash wHash = WeaponHash.SpecialCarbine;
            Enum.TryParse(config.Weapon, out wHash);
            g.Weapons.Give(wHash, 9999, true, true);
            g.Weapons.Give(WeaponHash.MicroSMG, 9999, false, true);
            g.Weapons.Give(WeaponHash.APPistol, 9999, false, true);
            g.Armor = 100;
            g.Accuracy = 100;
            g.IsPersistent = true;
            g.BlockPermanentEvents = true;
            Function.Call(Hash.SET_PED_KEEP_TASK, g, true);
            Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, g, _relGroup);
            Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, g, false, false);

            Soldier sol = new Soldier(g, targetSquad, false, false, null, VehicleSeat.Any);
            sol.IsRecalled = true;
            _army.Add(sol);
            Notification.Show("~g~Agent Deployed to " + targetSquad.ToString() + ".", false);
        }

        private void SpawnReinforcementsBatched(SquadType sq, int amount)
        {
            Ped p = Game.Player.Character;
            SquadConfig config = Configs[sq];
            Model m = new Model(config.Model);
            m.Request(5000);

            int remaining = amount;
            int offsetIdx = 0;
            string[] backupFleet = new string[] { "FBI2", "PRANGER", "INSURGENT3", "BALLER5", "XLS2", "GRANGER2" };

            while (remaining > 0)
            {
                string modelName = BackupRandomVehicles ? backupFleet[RNG.Next(backupFleet.Length)] : config.Vehicle;
                Vector3 rawSpawn = p.Position - p.ForwardVector * (65.0f + offsetIdx * 14.0f);
                Vehicle v = SpawnVehicleAtCoords(modelName, rawSpawn, p.Heading, true, BackupRandomVehicles ? null : config.CustomTemplate);
                if (v != null)
                {
                    WeaponHash wHash = WeaponHash.SpecialCarbine;
                    Enum.TryParse(config.Weapon, out wHash);
                    int toFill = Math.Min(remaining, Math.Max(2, v.PassengerCapacity));
                    for (int seat = -1; seat < toFill - 1; seat++)
                    {
                        SpawnSoldierToVehicle(sq, v, (VehicleSeat)seat, config.Model, wHash);
                        remaining--;
                        if (remaining <= 0) break;
                    }
                    KickstartConvoyRoll(v, p);
                    offsetIdx++;
                }
                else
                {
                    break;
                }
            }
            m.MarkAsNoLongerNeeded();
            Notification.Show(string.Format("~g~Reinforcements: {0} unit(s) en route.", amount - remaining), false);
        }

        private void IssueCommand(Vector3 targetPos, Entity targetEntity)
        {
            int ordered = 0;
            foreach (Soldier s in _army)
            {
                if (s.Entity == null || !s.Entity.Exists() || s.Entity.IsDead) continue;
                s.IsRecalled = false;
                Function.Call(Hash.REMOVE_PED_FROM_GROUP, s.Entity);

                if (s.IsGunner)
                {
                    s.Entity.Task.FightAgainstHatedTargets(1500.0f);
                    ordered++;
                    continue;
                }

                s.Entity.Task.ClearAll();
                s.IgnoreCombatUntil = 0;
                s.Entity.BlockPermanentEvents = false;

                if (targetEntity is Vehicle)
                {
                    Vehicle tv = (Vehicle)targetEntity;
                    if (tv.Driver != null && tv.Driver.Exists() && !tv.Driver.IsPlayer && !tv.Driver.IsDead)
                    {
                        Function.Call(Hash.TASK_COMBAT_PED, s.Entity, tv.Driver, 0, 16);
                    }
                    else if (!s.Entity.IsInVehicle(tv))
                    {
                        s.Entity.Task.EnterVehicle(tv, VehicleSeat.Any, -1, 2.0f, EnterVehicleFlags.None);
                    }
                }
                else if (targetEntity is Ped)
                {
                    Function.Call(Hash.TASK_COMBAT_PED, s.Entity, (Ped)targetEntity, 0, 16);
                }
                else if (s.Entity.IsInVehicle() && s.Entity.CurrentVehicle.Driver == s.Entity)
                {
                    Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, s.Entity, s.Entity.CurrentVehicle, targetPos.X, targetPos.Y, targetPos.Z, 40.0f, 0, s.Entity.CurrentVehicle.Model.Hash, 262179, 3.0f, true);
                }
                else if (!s.Entity.IsInVehicle())
                {
                    s.Entity.Task.RunTo(targetPos, false, 50000);
                }
                ordered++;
            }

            if (ordered > 0)
            {
                if (targetEntity is Vehicle)
                {
                    Vehicle tv = (Vehicle)targetEntity;
                    bool hostile = (tv.Driver != null && tv.Driver.Exists() && !tv.Driver.IsPlayer && !tv.Driver.IsDead);
                    Notification.Show(hostile ? "~r~All Squads Assaulting Target Vehicle!" : "~y~All Squads mounting vehicle.", false);
                }
                else if (targetEntity is Ped)
                {
                    Notification.Show("~r~All Squads Assaulting Target!", false);
                }
                else
                {
                    Notification.Show("~y~All Squads Moving to Coordinates.", false);
                }
            }
        }

        private void Recall(bool showNotification = true)
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists()) return;

            EmergencyRecallTime = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            _recallBoostUntil = EmergencyRecallTime + 8000;
            _lastEscortReissue.Clear();
            _stuckSince.Clear();
            CurrentEscortMode.Clear();
            _lastEscortTarget.Clear();
            _isHoldingLine.Clear();
            _leapfrogActive = false;
            _leapfrogVehicles = new Vehicle[2];

            Entity vipTarget = (p.IsInVehicle() && p.CurrentVehicle != null) ? (Entity)p.CurrentVehicle : p;
            float relocThreshold = p.IsInVehicle() ? 115.0f : 80.0f;

            for (int i = 0; i < _spawnedVehicles.Count; i++)
            {
                Vehicle v = _spawnedVehicles[i];
                if (v == null || !v.Exists() || v.IsDead || v == p.CurrentVehicle || v.Driver == null || !v.Driver.Exists()) continue;
                v.MaxSpeed = 72.0f;
                v.EnginePowerMultiplier = 2.2f;
                float dist = v.Position.DistanceTo(vipTarget.Position);
                if (dist > relocThreshold)
                {
                    RelocateBehindConvoyTail(v, vipTarget, i);
                }
                else if (dist > 22.0f || v.Speed < 2.0f)
                {
                    v.Driver.Task.ClearAll();
                }
            }

            foreach (Soldier s in _army)
            {
                s.ForceRecall(p, _spawnedVehicles, IsParadeMode);
                s.IsExtracting = false;
                if (p.IsInVehicle() && s.Entity.IsInVehicle() && s.Entity.CurrentVehicle != null)
                {
                    s.Entity.CurrentVehicle.MaxSpeed = 72.0f;
                }
                else if (!p.IsInVehicle() && !s.Entity.IsInVehicle())
                {
                    if (s.Entity.Position.DistanceTo(p.Position) < 3.0f) s.Entity.Task.ClearAll();
                    else s.Entity.Task.RunTo(p.Position, false, 20000);
                }
            }

            if (showNotification)
            {
                Notification.Show(p.IsInVehicle() ? "~r~[REGROUP] Convoy boosting to catch up (far units warped to tail)!" : "~r~[REGROUP] Calling guards to the VIP!", false);
            }
        }

        private void DisbandAll(bool isAborting = false)
        {
            try
            {
                foreach (Soldier s in _army)
                {
                    if (s.AttachedBlip != null && s.AttachedBlip.Exists()) s.AttachedBlip.Delete();
                    if (s.Entity != null && s.Entity.Exists()) s.Entity.Delete();
                }
                _army.Clear();

                foreach (Vehicle v in _spawnedVehicles)
                {
                    if (v != null && v.Exists())
                    {
                        if (v.AttachedBlip != null && v.AttachedBlip.Exists()) v.AttachedBlip.Delete();
                        v.Delete();
                    }
                }
                _spawnedVehicles.Clear();

                foreach (Vehicle h in _airSupports) { if (h != null && h.Exists()) h.Delete(); }
                foreach (Ped pi in _airPilots) { if (pi != null && pi.Exists()) pi.Delete(); }
                _airSupports.Clear();
                _airPilots.Clear();

                if (_armedAmbulance != null && _armedAmbulance.Exists()) _armedAmbulance.Delete();
                if (_ambDriver != null && _ambDriver.Exists()) _ambDriver.Delete();
                _armedAmbulance = null;
                _ambDriver = null;

                if (_extractionHeli != null && _extractionHeli.Exists()) _extractionHeli.Delete();
                if (_extractionPilot != null && _extractionPilot.Exists()) _extractionPilot.Delete();
                _extractionHeli = null;
                _extractionPilot = null;
                IsExtractingValkyrie = false;
                _valkyrieMenuShown = false;

                _deadPool.Clear();
                _lastEscortReissue.Clear();
                _lastSteerCoords.Clear();
                _lastTrafficSweep.Clear();
                _stuckSince.Clear();
                _lastRelocateTime.Clear();
                _lastEscortTarget.Clear();
                _isHoldingLine.Clear();
                CurrentEscortMode.Clear();
                _vehicleRoles.Clear();
                _motionStates.Clear();
                ApplyParadeSpeedCap(null);
                _leapfrogActive = false;
                _leapfrogVehicles = new Vehicle[2];
                _rammingVehicle = null;
                _rammingUntil = 0;
                _recallBoostUntil = 0;
                _medevacActive = false;
                TacticalComms.ResetTelemetry();
                Ped p = Game.Player != null ? Game.Player.Character : null;
                if (p != null && p.Exists())
                {
                    Function.Call(Hash.SET_PED_CAN_BE_DRAGGED_OUT, p, true);
                }
            }
            catch { }

            if (!isAborting)
            {
                Notification.Show("Fibez Operation Disbanded.", false);
            }
        }

        private void DrawHUD()
        {
            int alpha = 0, bravo = 0, charlie = 0, delta = 0;
            foreach (Soldier s in _army)
            {
                if (s.Entity == null || !s.Entity.Exists() || s.Entity.IsDead) continue;
                if (s.Squad == SquadType.Alpha) alpha++;
                else if (s.Squad == SquadType.Bravo) bravo++;
                else if (s.Squad == SquadType.Charlie) charlie++;
                else if (s.Squad == SquadType.Delta) delta++;
            }

            string[] tc = { "~g~", "~y~", "~o~", "~r~" };
            string modeTag = IsParadeMode ? "~g~PARADE" : ("~b~" + FormationLabels[Math.Min((int)CurrentFormation, 3)].ToUpper());
            string line = string.Format(
                "{0}~w~ | VEH:{1} | ~b~A~w~:{2} ~g~B~w~:{3} ~y~C~w~:{4} ~p~D~w~:{5} | {6}THREAT:{7}~w~",
                modeTag, _spawnedVehicles.Count, alpha, bravo, charlie, delta, tc[Math.Min(_threatLevel, 3)], _threatLevel);

            TextElement te = new TextElement(line, new PointF(1267f, 694f), 0.22f);
            te.Color = Color.FromArgb(210, 255, 255, 255);
            te.Font = GTA.UI.Font.ChaletLondon;
            te.Alignment = Alignment.Right;
            te.Shadow = true;
            te.Draw();
        }
    }
}
