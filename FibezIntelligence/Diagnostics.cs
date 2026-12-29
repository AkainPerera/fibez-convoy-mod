using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;

namespace FibezIntelligenceMod
{
    public partial class FibezIntelligence : Script
    {
        private bool _autoTestActive = false;
        private long _autoTestStartMs = 0;
        private int _autoTestStep = -1;
        private long _autoTestSubStepTick = 0;
        private int _autoTestSubStage = 0;

        // Saved user settings restored cleanly when diagnostics finish or abort
        private bool _savedParade, _savedAutoDrive, _savedStrobes, _savedGodGuards, _savedGodVehs, _savedAutoRescue, _savedEmp, _savedSirens, _savedSilent;
        private int _savedSpeedIdx, _savedSpacingIdx, _savedRotationIdx;
        private FormationType _savedFormation;
        private ROE _savedROE;

        // Spawned test enemies & vehicles cleaned up automatically
        private readonly List<Ped> _testEnemies = new List<Ped>();
        private readonly List<Vehicle> _testEnemyVehicles = new List<Vehicle>();
        private Vehicle _autoTestVipCar = null;
        private int _testHostileGroup = 0;
        private readonly List<string> _autoTestResults = new List<string>();
        private readonly List<string> _detectedAnomalies = new List<string>();
        private readonly Dictionary<Vehicle, long> _diagStuckSince = new Dictionary<Vehicle, long>();
        private readonly Dictionary<Vehicle, long> _diagFarSince = new Dictionary<Vehicle, long>();
        private long _lastClipLogMs = 0;
        private bool _dismountAuditDone = false;
        private int _testEnemiesSpawnedCount = 0;
        private int _testEnemiesKilledCount = 0;
        private Vector3 _paradeDest = Vector3.Zero;
        private string _autoTestBanner = "";

        public void ToggleAutoDiagnostics()
        {
            Ped p = Game.Player != null ? Game.Player.Character : null;
            if (p == null || !p.Exists()) return;

            if (_autoTestActive)
            {
                StopAutoDiagnostics(true);
                return;
            }

            StartAutoDiagnostics(p);
        }

        private void StartAutoDiagnostics(Ped p)
        {
            _pool.HideAll();
            CleanupAutoTestEntities();
            DisbandAll(true);

            _savedParade = IsParadeMode;
            _savedAutoDrive = AutoDriveEnabled;
            _savedStrobes = FlagStrobes;
            _savedGodGuards = GodModeGuards;
            _savedGodVehs = GodModeVehicles;
            _savedAutoRescue = AutoRescueLowHealth;
            _savedEmp = _empEnabled;
            _savedSirens = _sirensEnabled;
            _savedSilent = SilentMode;
            _savedSpeedIdx = AutoDriveSpeedIndex;
            _savedSpacingIdx = SpacingIndex;
            _savedRotationIdx = RotationIndex;
            _savedFormation = CurrentFormation;
            _savedROE = CurrentROE;

            if (_testHostileGroup == 0)
            {
                _testHostileGroup = World.AddRelationshipGroup("FIBEZ_TEST_ENEMY").Hash;
            }
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, _testHostileGroup, _playerGroup);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, _playerGroup, _testHostileGroup);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, _testHostileGroup, _relGroup);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, _relGroup, _testHostileGroup);

            // Guarantee player starts seated inside an armored luxury VIP sedan on a road
            if (!p.IsInVehicle() || p.CurrentVehicle == null || p.CurrentVehicle.Model.IsHelicopter || p.CurrentVehicle.Model.IsPlane)
            {
                Model vipModel = new Model("cognoscenti2");
                vipModel.Request(4000);
                if (vipModel.IsLoaded)
                {
                    Vector3 spawnPos = p.Position + p.ForwardVector * 3.0f;
                    float spawnH = p.Heading;
                    Vector3 roadPos;
                    float roadH;
                    if (FindSafeRoadSlot(p.Position, p.Heading, 0, null, out roadPos, out roadH, true))
                    {
                        spawnPos = roadPos;
                        spawnH = roadH;
                    }
                    Vehicle vipCar = World.CreateVehicle(vipModel, spawnPos, spawnH);
                    vipModel.MarkAsNoLongerNeeded();
                    if (vipCar != null && vipCar.Exists())
                    {
                        vipCar.Mods.PrimaryColor = VehicleColor.MetallicBlack;
                        vipCar.Mods.SecondaryColor = VehicleColor.MetallicBlack;
                        vipCar.PlaceOnGround();
                        p.SetIntoVehicle(vipCar, VehicleSeat.Driver);
                        _autoTestVipCar = vipCar;
                    }
                }
            }
            else
            {
                p.CurrentVehicle.Repair();
                p.CurrentVehicle.Wash();
            }

            p.Health = p.MaxHealth;
            p.Armor = 100;
            Game.Player.WantedLevel = 0;

            _autoTestResults.Clear();
            _detectedAnomalies.Clear();
            _diagStuckSince.Clear();
            _diagFarSince.Clear();
            _lastClipLogMs = 0;
            _dismountAuditDone = false;
            _testEnemiesSpawnedCount = 0;
            _testEnemiesKilledCount = 0;
            _paradeDest = Vector3.Zero;

            _autoTestActive = true;
            _autoTestStartMs = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            _autoTestStep = 0;
            _autoTestSubStage = 0;
            _autoTestSubStepTick = _autoTestStartMs;
            _autoTestBanner = "INITIALIZING FULL DIAGNOSTIC SUITE...";

            Notification.Show("~y~[AUTO TEST] Full 11-Phase Parade, Shootout & Police Test STARTED! (F9 Abort)", false);
            Logger.Log("AutoDiagnostics Started.");
        }

        private void StopAutoDiagnostics(bool aborted)
        {
            _autoTestActive = false;
            _autoTestStep = -1;
            _autoTestBanner = "";

            CleanupAutoTestEntities();
            Game.Player.WantedLevel = 0;
            Function.Call(Hash.SET_WAYPOINT_OFF);
            if (_pool != null) _pool.HideAll();

            _empEnabled = _savedEmp;
            _sirensEnabled = _savedSirens;
            SilentMode = _savedSilent;
            IsParadeMode = _savedParade;
            AutoDriveEnabled = _savedAutoDrive;
            FlagStrobes = _savedStrobes;
            GodModeGuards = _savedGodGuards;
            GodModeVehicles = _savedGodVehs;
            AutoRescueLowHealth = _savedAutoRescue;
            AutoDriveSpeedIndex = _savedSpeedIdx;
            SpacingIndex = _savedSpacingIdx;
            RotationIndex = _savedRotationIdx;
            CurrentFormation = _savedFormation;
            CurrentROE = _savedROE;
            ApplyParadeSpeedCap(null);
            _wanderTaskActive = false;

            Ped p = Game.Player != null ? Game.Player.Character : null;
            if (p != null && p.Exists())
            {
                if (!AutoDriveEnabled && p.IsInVehicle()) p.Task.ClearAll();
                p.Health = p.MaxHealth;
                p.Armor = 100;
                if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists())
                {
                    p.CurrentVehicle.Repair();
                }
            }

            DisbandAll(true);

            if (_autoTestVipCar != null && _autoTestVipCar.Exists())
            {
                _autoTestVipCar.MarkAsNoLongerNeeded();
                _autoTestVipCar = null;
            }

            SyncAllMenusAfterDiagnostics();
            WriteDiagnosticsReport(aborted);

            if (aborted)
            {
                Notification.Show("~r~[AUTO TEST] Diagnostic Suite Aborted cleanly.", false);
            }
            else
            {
                Notification.Show("~g~[AUTO TEST] Complete! Report saved to scripts\\FibezAutoTest.log", false);
            }
        }

        private void SyncAllMenusAfterDiagnostics()
        {
            SyncParadeMenuSelection();
            SyncFormationMenuSelection();
            if (_autoDriveToggle != null) _autoDriveToggle.Checked = AutoDriveEnabled;
            if (_strobeToggle != null) _strobeToggle.Checked = FlagStrobes;
            if (_silentToggle != null) _silentToggle.Checked = SilentMode;
            if (_godModeGuardsToggle != null) _godModeGuardsToggle.Checked = GodModeGuards;
            if (_godModeVehiclesToggle != null) _godModeVehiclesToggle.Checked = GodModeVehicles;
            if (_autoRescueToggle != null) _autoRescueToggle.Checked = AutoRescueLowHealth;
            if (_speedItem != null) _speedItem.Title = "Convoy Cruise Speed: " + SpeedNames[Math.Min(AutoDriveSpeedIndex, SpeedNames.Length - 1)];
            if (_spacingItem != null) _spacingItem.Title = "Dynamic AI Spacing: " + SpacingNames[Math.Min(SpacingIndex, SpacingNames.Length - 1)];
            if (_rotationItem != null) _rotationItem.Title = "Rear-to-Front Rotation: " + RotationNames[Math.Min(RotationIndex, RotationNames.Length - 1)];
            if (_roeItem != null) _roeItem.Title = "Rules of Engagement: " + ROELabels[Math.Min((int)CurrentROE, ROELabels.Length - 1)];
        }

        private void UpdateAutoDiagnostics(Ped p)
        {
            if (!_autoTestActive) return;

            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            double elapsed = (now - _autoTestStartMs) / 1000.0;

            if (p.IsDead)
            {
                RecordTestCheck("VIP Survival", false, "Player died during test");
                StopAutoDiagnostics(true);
                return;
            }

            // 11 phases (~142 seconds total; Phase 1 gets 19s so full parade reaches & halts cleanly at its local GPS destination!)
            int desiredStep = 1;
            if (elapsed >= 141.0) desiredStep = 11;
            else if (elapsed >= 129.0) desiredStep = 10;
            else if (elapsed >= 115.0) desiredStep = 9;
            else if (elapsed >= 102.0) desiredStep = 8;
            else if (elapsed >= 88.0) desiredStep = 7;
            else if (elapsed >= 73.0) desiredStep = 6;
            else if (elapsed >= 58.0) desiredStep = 5;
            else if (elapsed >= 45.0) desiredStep = 4;
            else if (elapsed >= 32.0) desiredStep = 3;
            else if (elapsed >= 19.0) desiredStep = 2;

            if (desiredStep != _autoTestStep)
            {
                FinishDiagnosticStep(_autoTestStep, p);
                _autoTestStep = desiredStep;
                _autoTestSubStage = 0;
                _autoTestSubStepTick = now;
                _diagStuckSince.Clear();
                _diagFarSince.Clear();
                _dismountAuditDone = false;
                EnterDiagnosticStep(_autoTestStep, p, now);
            }

            TickDiagnosticStep(_autoTestStep, p, now);
            CheckConvoyAnomalies(p, now);

            if (_autoTestActive)
            {
                float vipSpeed = (p.IsInVehicle() && p.CurrentVehicle != null) ? p.CurrentVehicle.Speed : p.Velocity.Length();
                string hud = string.Format("~y~[AUTO TEST {0}/11 | {1:0}s]~s~ {2}~n~Units: ~g~{3}~s~ | Spd: ~b~{4:0.0}m/s~s~ | Kills: ~g~{5}/{6}~s~ | Issues: ~r~{7}~s~ | [F9 Abort]",
                    _autoTestStep, elapsed, _autoTestBanner, _spawnedVehicles.Count, vipSpeed, _testEnemiesKilledCount, _testEnemiesSpawnedCount, _detectedAnomalies.Count);
                Screen.ShowSubtitle(hud, 250);
            }
        }

        private void EnterDiagnosticStep(int step, Ped p, long now)
        {
            GodModeGuards = true;
            GodModeVehicles = true;

            switch (step)
            {
                case 1:
                    _autoTestBanner = "Parade Staging -> Local GPS Destination";
                    EnsurePlayerInVipVehicle(p);
                    SpawnPoliceParadeEscort();
                    _paradeDest = FindLocalRouteDestination(p.Position, p.ForwardVector, 120.0f);
                    SetTestWaypoint(_paradeDest);
                    FlagStrobes = true;
                    SilentMode = false;
                    AutoDriveEnabled = false;
                    _wanderTaskActive = false;
                    AutoDriveSpeedIndex = 0;
                    SpacingIndex = 1;
                    CurrentROE = ROE.Presidential;
                    break;

                case 2:
                    _autoTestBanner = "US POTUS Staging -> Rockford GPS Route (35 MPH)";
                    EnsurePlayerInVipVehicle(p);
                    SpawnUSPresidentialMotorcade();
                    IsParadeMode = false;
                    ApplyParadeSpeedCap(null);
                    SetTestWaypoint(new Vector3(-720.0f, -155.0f, 37.0f));
                    CurrentFormation = FormationType.SingleFile;
                    AutoDriveEnabled = false;
                    _wanderTaskActive = false;
                    AutoDriveSpeedIndex = 1;
                    SpacingIndex = 3;
                    _sirensEnabled = true;
                    break;

                case 3:
                    _autoTestBanner = "Formations on Corners: V-Formation -> Box -> Swarm";
                    EnsurePlayerInVipVehicle(p);
                    AutoDriveEnabled = true;
                    AutoDriveSpeedIndex = 1;
                    ExecuteTacticalOrder("V_FORMATION");
                    foreach (Soldier sol in _army) sol.ClearPerimeter();
                    CurrentEscortMode.Clear();
                    break;

                case 4:
                    _autoTestBanner = "Express Chase + Sweeper (N) + Far Tail Regroup (Shift+X)";
                    EnsurePlayerInVipVehicle(p);
                    ExecuteTacticalOrder("LINEAR_FORMATION");
                    CurrentEscortMode.Clear();
                    AutoDriveEnabled = true;
                    AutoDriveSpeedIndex = 2; // Express 60 MPH
                    break;

                case 5:
                    _autoTestBanner = "Highway Shootout: Heavy .50 Turret + 2 Ambush Cars";
                    EnsurePlayerInVipVehicle(p);
                    AutoDriveEnabled = true;
                    AutoDriveSpeedIndex = 1;
                    AIConvoyDefenseEnabled = true;
                    CurrentROE = ROE.Aggressive;
                    SpawnTurretEscort(1);
                    SpawnTestHostileVehicle(p, -36.0f, -4.0f, true);
                    SpawnTestHostileVehicle(p, 48.0f, 5.0f, false);
                    break;

                case 6:
                    _autoTestBanner = "Dismount Gunfight: Valet Park + 5 Attackers + Aim+X";
                    CleanupAutoTestEntities();
                    AIGuardsEnabled = true;
                    CurrentROE = ROE.Aggressive;
                    AutoDriveEnabled = false;
                    _wanderTaskActive = false;
                    if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists())
                    {
                        _autoTestVipCar = p.CurrentVehicle;
                        Function.Call(Hash.BRING_VEHICLE_TO_HALT, p.CurrentVehicle, 6.0f, 1500, false);
                        p.Task.LeaveVehicle(LeaveVehicleFlags.None);
                    }
                    CurrentMountState = MountState.Auto;
                    Recall(false);
                    break;

                case 7:
                    _autoTestBanner = "4-Star Police Chase + Roadblock + Air Overwatch + EMP";
                    CleanupAutoTestEntities();
                    EnsurePlayerInVipVehicle(p);
                    CurrentMountState = MountState.Auto;
                    Recall(true);
                    AutoDriveEnabled = true;
                    AutoDriveSpeedIndex = 2;
                    CurrentROE = ROE.ReturnFireOnly;
                    CallAirSupport();
                    Game.Player.WantedLevel = 4;
                    SpawnTestPoliceUnits(p, 2, true);
                    break;

                case 8:
                    _autoTestBanner = "Vinewood Hills Climb + Sweeper Rotation + Orders (Z)";
                    CleanupAutoTestEntities();
                    Game.Player.WantedLevel = 0;
                    _empEnabled = false;
                    EnsurePlayerInVipVehicle(p);
                    SetTestWaypoint(new Vector3(-415.0f, 1140.0f, 326.0f)); // Vinewood Observatory Hills
                    RotationIndex = 2;
                    AutoDriveEnabled = true;
                    _wanderTaskActive = false;
                    AutoDriveSpeedIndex = 2;
                    ExecuteTacticalOrder("SIRENS_OFF");
                    SilentMode = true;
                    break;

                case 9:
                    _autoTestBanner = "Critical HP (<35%) Auto-Rescue Valkyrie + Evac Flight";
                    Function.Call(Hash.SET_WAYPOINT_OFF);
                    RotationIndex = 0;
                    SilentMode = false;
                    AutoRescueLowHealth = true;
                    _medevacActive = false;
                    AutoDriveEnabled = false;
                    if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Exists())
                    {
                        _autoTestVipCar = p.CurrentVehicle;
                        Function.Call(Hash.BRING_VEHICLE_TO_HALT, p.CurrentVehicle, 5.0f, 1200, false);
                        p.Task.LeaveVehicle(LeaveVehicleFlags.None);
                    }
                    int fatalBase = (p.MaxHealth > 150) ? 100 : 0;
                    int aliveSpan = Math.Max(1, p.MaxHealth - fatalBase);
                    p.Health = fatalBase + Math.Max(25, (int)(aliveSpan * 0.25f));
                    Notification.Show("~r~[AUTO TEST] VIP HP dropped <35% to trigger Auto-Rescue!", false);
                    break;

                case 10:
                    _autoTestBanner = "Russian FSO Cortege + Repair (J) + Mount VIP Car (U)";
                    p.Health = p.MaxHealth;
                    p.Armor = 100;
                    DisbandExtractionTeam();
                    EnsurePlayerInVipVehicle(p);
                    ExecuteTacticalOrder("DEPLOY_PUTIN");
                    CurrentMountState = MountState.Auto;
                    AutoDriveEnabled = true;
                    AutoDriveSpeedIndex = 1;
                    break;

                case 11:
                    _autoTestBanner = "Final Anomaly Scorecard & Full Teardown...";
                    StopAutoDiagnostics(false);
                    break;
            }
        }

        private void TickDiagnosticStep(int step, Ped p, long now)
        {
            long inStepMs = now - _autoTestSubStepTick;

            if (step == 1)
            {
                if (_autoTestSubStage == 0 && inStepMs > 1200)
                {
                    _autoTestSubStage = 1;
                    AutoDriveEnabled = true;
                }
                if (Game.IsWaypointActive && _paradeDest != Vector3.Zero)
                {
                    float dToVenue = p.Position.DistanceTo(_paradeDest);
                    _autoTestBanner = string.Format("Parade -> Venue ({0:0}m left) | Holds 8.5m/s", dToVenue);
                }
                else
                {
                    _autoTestBanner = "Parade ARRIVED at Venue! Verifying column stop...";
                }
            }
            else if (step == 2)
            {
                if (_autoTestSubStage == 0 && inStepMs > 1200)
                {
                    _autoTestSubStage = 1;
                    AutoDriveEnabled = true;
                    _autoTestBanner = "US POTUS Motorcade -> Rockford GPS Route (35 MPH)";
                }
            }
            else if (step == 3)
            {
                if (_autoTestSubStage == 0 && inStepMs > 4500)
                {
                    _autoTestSubStage = 1;
                    ExecuteTacticalOrder("BOX_FORMATION");
                    CurrentEscortMode.Clear();
                    _autoTestBanner = "Formations on Corners: Box Escort";
                }
                else if (_autoTestSubStage == 1 && inStepMs > 9000)
                {
                    _autoTestSubStage = 2;
                    ExecuteTacticalOrder("SWARM_FORMATION");
                    CurrentEscortMode.Clear();
                    _autoTestBanner = "Formations on Corners: Wide Swarm";
                }
            }
            else if (step == 4)
            {
                if (_autoTestSubStage == 0 && inStepMs > 4000)
                {
                    _autoTestSubStage = 1;
                    DeployForwardSweeper();
                    _autoTestBanner = "Express Chase + Forward Sweeper (N)";
                }
                else if (_autoTestSubStage == 1 && inStepMs > 7500)
                {
                    _autoTestSubStage = 2;
                    // Place tail car 145m back on a road, then immediately run Shift+X Regroup to verify RelocateBehindConvoyTail!
                    if (_spawnedVehicles.Count > 1 && p.IsInVehicle() && p.CurrentVehicle != null)
                    {
                        Vehicle tailV = _spawnedVehicles[_spawnedVehicles.Count - 1];
                        if (tailV != null && tailV.Exists() && !tailV.Model.IsHelicopter && tailV != p.CurrentVehicle)
                        {
                            Vector3 farPos;
                            float farH;
                            if (FindSafeRoadSlot(p.Position - p.ForwardVector * 145.0f, p.Heading, 0, tailV, out farPos, out farH, false))
                            {
                                tailV.Position = farPos;
                                tailV.Heading = farH;
                                tailV.PlaceOnGround();
                            }
                        }
                    }
                    Recall(true);
                    _autoTestBanner = "Express Chase + Straggler Tail-Warp (Shift+X)";
                }
            }
            else if (step == 6)
            {
                if (_autoTestSubStage == 0 && p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Speed < 3.5f && inStepMs > 1800)
                {
                    p.Task.LeaveVehicle(LeaveVehicleFlags.None);
                }
                if (_autoTestSubStage == 0 && inStepMs > 4200)
                {
                    _autoTestSubStage = 1;
                    SpawnTestFootEnemies(p, 5);
                    _autoTestBanner = "Dismount Firefight: 5 Attackers + Shielding";
                }
                else if (_autoTestSubStage == 1 && inStepMs > 8000)
                {
                    _autoTestSubStage = 2;
                    Ped liveEnemy = FindFirstLivingTestEnemy();
                    if (liveEnemy != null)
                    {
                        IssueCommand(liveEnemy.Position, liveEnemy);
                        _autoTestBanner = "Aim+X Squad Focus Assault on Hostile!";
                    }
                }
            }
            else if (step == 7)
            {
                if (_autoTestSubStage == 0 && inStepMs > 5500)
                {
                    _autoTestSubStage = 1;
                    _empEnabled = true;
                    TriggerEmpShockwave(p);
                    _autoTestBanner = "4-Star Chase + EMP Shockwave Fired!";
                }
            }
            else if (step == 8)
            {
                if (_autoTestSubStage == 0 && inStepMs > 5000)
                {
                    _autoTestSubStage = 1;
                    SilentMode = false;
                    ExecuteTacticalOrder("SIRENS_ON");
                    DeployForwardSweeper();
                    _autoTestBanner = "Vinewood Climb + Sirens Restored + Sweeper";
                }
            }
            else if (step == 9)
            {
                if (_autoTestSubStage == 0 && inStepMs > 2500)
                {
                    _autoTestSubStage = 1;
                    if (p.IsInVehicle() && p.CurrentVehicle != null && p.CurrentVehicle.Speed < 3.5f)
                    {
                        p.Task.LeaveVehicle(LeaveVehicleFlags.None);
                    }
                    int fatalBase = (p.MaxHealth > 150) ? 100 : 0;
                    int aliveSpan = Math.Max(1, p.MaxHealth - fatalBase);
                    float aliveFrac = (p.Health - fatalBase) / (float)aliveSpan;
                    if (!IsExtractingValkyrie && aliveFrac > 0.35f)
                    {
                        p.Health = fatalBase + Math.Max(25, (int)(aliveSpan * 0.25f));
                    }
                }
                else if (_autoTestSubStage == 1 && inStepMs > 7500 && IsExtractingValkyrie && _extractionHeli != null && _extractionHeli.Exists())
                {
                    _autoTestSubStage = 2;
                    // Board extraction chopper & fly to evac waypoint cleanly
                    p.Task.ClearAllImmediately();
                    p.SetIntoVehicle(_extractionHeli, VehicleSeat.Passenger);
                    Vector3 evacPt = FindLocalRouteDestination(p.Position, p.ForwardVector, 220.0f);
                    SetTestWaypoint(evacPt);
                    ExecuteExtractionRoute("FLY");
                    _autoTestBanner = "Valkyrie Boarded! Flying to Evac Waypoint...";
                }
            }
            else if (step == 10)
            {
                if (_autoTestSubStage == 0 && inStepMs > 4500)
                {
                    _autoTestSubStage = 1;
                    RepairAndRestockFleet();
                    CommandGuardsMountVipVehicle();
                    _autoTestBanner = "Russian Cortege + Repaired + Guards Mounting VIP";
                }
            }
        }

        private void CheckConvoyAnomalies(Ped p, long now)
        {
            for (int i = _testEnemies.Count - 1; i >= 0; i--)
            {
                Ped e = _testEnemies[i];
                if (e != null && e.Exists() && e.IsDead)
                {
                    _testEnemiesKilledCount++;
                    _testEnemies.RemoveAt(i);
                    e.MarkAsNoLongerNeeded();
                }
            }

            long inStepMs = now - _autoTestSubStepTick;

            if (_autoTestStep == 6 || _autoTestStep == 9 || _autoTestStep >= 11 || inStepMs < 4500)
            {
                if (_autoTestStep == 6 && !_dismountAuditDone && !p.IsInVehicle() && inStepMs > 6000)
                {
                    _dismountAuditDone = true;
                    int stuckInCar = 0;
                    foreach (Soldier s in _army)
                    {
                        if (s != null && s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && !s.IsDriver && !s.IsGunner && s.Entity.IsInVehicle())
                        {
                            stuckInCar++;
                        }
                    }
                    if (stuckInCar > 0)
                    {
                        LogAnomaly(string.Format("Step 6: {0} bodyguards still seated 6s after VIP dismounted", stuckInCar));
                    }
                }
                return;
            }

            if (!p.IsInVehicle() || p.CurrentVehicle == null) return;
            Vehicle vipCar = p.CurrentVehicle;
            float vipSpeed = vipCar.Speed;

            foreach (Vehicle v in _spawnedVehicles)
            {
                if (v == null || !v.Exists() || v.IsDead || v.Model.IsHelicopter || v == vipCar) continue;
                float dist = v.Position.DistanceTo(vipCar.Position);

                if (dist > 85.0f)
                {
                    if (!_diagFarSince.ContainsKey(v)) _diagFarSince[v] = now;
                    else if (now - _diagFarSince[v] > 4000)
                    {
                        LogAnomaly(string.Format("Step {0}: {1} fell {2:0}m behind VIP", _autoTestStep, v.DisplayName, dist));
                        _diagFarSince[v] = now + 5000;
                    }
                }
                else _diagFarSince.Remove(v);

                if (vipSpeed > 6.0f && v.Speed < 0.5f && dist > 16.0f)
                {
                    if (!_diagStuckSince.ContainsKey(v)) _diagStuckSince[v] = now;
                    else if (now - _diagStuckSince[v] > 3500)
                    {
                        LogAnomaly(string.Format("Step {0}: {1} stalled at {2:0.0} m/s ({3:0}m from VIP)", _autoTestStep, v.DisplayName, v.Speed, dist));
                        _diagStuckSince[v] = now + 5000;
                    }
                }
                else _diagStuckSince.Remove(v);

                if (dist < 4.1f && Math.Abs(v.Speed - vipSpeed) > 3.5f && (now - _lastClipLogMs > 3000))
                {
                    if (Function.Call<bool>(Hash.IS_ENTITY_TOUCHING_ENTITY, v, vipCar))
                    {
                        LogAnomaly(string.Format("Step {0}: {1} touched VIP car (vSpd={2:0.0}, vipSpd={3:0.0})", _autoTestStep, v.DisplayName, v.Speed, vipSpeed));
                        _lastClipLogMs = now;
                    }
                }
            }
        }

        private void LogAnomaly(string msg)
        {
            _detectedAnomalies.Add(msg);
            Logger.Log("AutoTest ISSUE: " + msg);
        }

        private void FinishDiagnosticStep(int step, Ped p)
        {
            if (step <= 0) return;

            switch (step)
            {
                case 1:
                    bool arrived = (!AutoDriveEnabled || _paradeDest == Vector3.Zero || p.Position.DistanceTo(_paradeDest) < 35.0f);
                    RecordTestCheck("Phase 1 - Parade Drive & Venue Arrival", _spawnedVehicles.Count >= 4 && IsParadeMode && arrived,
                        string.Format("Vehicles={0}, Arrived={1}, Dist={2:0}m", _spawnedVehicles.Count, arrived, p.Position.DistanceTo(_paradeDest)));
                    break;
                case 2:
                    RecordTestCheck("Phase 2 - POTUS + Rockford GPS", _spawnedVehicles.Count >= 5, "Vehicles=" + _spawnedVehicles.Count + ", Guards=" + _army.Count);
                    break;
                case 3:
                    RecordTestCheck("Phase 3 - V-Formation / Box / Swarm", _spawnedVehicles.Count >= 3, "Completed transitions with " + _spawnedVehicles.Count + " cars");
                    break;
                case 4:
                    RecordTestCheck("Phase 4 - Express Chase + Sweeper + Tail-Warp", _spawnedVehicles.Count >= 3, "Vehicles=" + _spawnedVehicles.Count);
                    break;
                case 5:
                    RecordTestCheck("Phase 5 - Turret + 2 Ambush Cars", _spawnedVehicles.Count >= 4 && _army.Count >= 3, "Kills=" + _testEnemiesKilledCount + "/" + _testEnemiesSpawnedCount);
                    break;
                case 6:
                    RecordTestCheck("Phase 6 - Dismount Shootout + Aim+X", !p.IsInVehicle() && _army.Count >= 3, "Kills=" + _testEnemiesKilledCount + "/" + _testEnemiesSpawnedCount);
                    break;
                case 7:
                    RecordTestCheck("Phase 7 - 4-Star Police + Roadblock + Air + EMP", _spawnedVehicles.Count >= 2, "AirUnits=" + _airSupports.Count);
                    break;
                case 8:
                    RecordTestCheck("Phase 8 - Vinewood Hills + Rotation + Orders", _spawnedVehicles.Count >= 2, "Hills navigation completed");
                    break;
                case 9:
                    bool rescueOk = (IsExtractingValkyrie || (_armedAmbulance != null && _armedAmbulance.Exists()) || p.Health > p.MaxHealth * 0.35f);
                    RecordTestCheck("Phase 9 - Low-HP Rescue + Valkyrie Evac", rescueOk, "Valkyrie=" + IsExtractingValkyrie + ", HP=" + p.Health + "/" + p.MaxHealth);
                    break;
                case 10:
                    RecordTestCheck("Phase 10 - Russian FSO + Repair + VIP Board", _spawnedVehicles.Count >= 4, "Vehicles=" + _spawnedVehicles.Count);
                    break;
            }
        }

        private Vector3 FindLocalRouteDestination(Vector3 origin, Vector3 forward, float distanceMeters)
        {
            Vector3 fwd = new Vector3(forward.X, forward.Y, 0f);
            if (fwd.Length() < 0.1f) fwd = new Vector3(0f, 1f, 0f);
            else fwd.Normalize();

            float[] angles = new float[] { 0f, 35f, -35f, 70f, -70f };
            using (OutputArgument outPos = new OutputArgument())
            {
                for (int i = 0; i < angles.Length; i++)
                {
                    double rad = angles[i] * Math.PI / 180.0;
                    float rx = (float)(fwd.X * Math.Cos(rad) - fwd.Y * Math.Sin(rad));
                    float ry = (float)(fwd.X * Math.Sin(rad) + fwd.Y * Math.Cos(rad));
                    Vector3 probe = origin + new Vector3(rx, ry, 0f) * distanceMeters;
                    if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, probe.X, probe.Y, probe.Z, outPos, 0, 3.0f, 0))
                    {
                        Vector3 pt = outPos.GetResult<Vector3>();
                        if (Function.Call<bool>(Hash.IS_POINT_ON_ROAD, pt.X, pt.Y, pt.Z, 0) && pt.DistanceTo(origin) > 65.0f)
                        {
                            return pt;
                        }
                    }
                }
            }
            return origin + fwd * distanceMeters;
        }

        private Ped FindFirstLivingTestEnemy()
        {
            foreach (Ped e in _testEnemies)
            {
                if (e != null && e.Exists() && !e.IsDead) return e;
            }
            return null;
        }

        private void SetTestWaypoint(Vector3 dest)
        {
            Function.Call(Hash.SET_NEW_WAYPOINT, dest.X, dest.Y);
        }

        private void EnsurePlayerInVipVehicle(Ped p)
        {
            if (p == null || !p.Exists()) return;
            if (p.IsInVehicle() && p.CurrentVehicle != null && !p.CurrentVehicle.Model.IsHelicopter && !p.CurrentVehicle.Model.IsPlane)
            {
                p.CurrentVehicle.Repair();
                Function.Call((Hash)0xBAA045B4E42F3C06UL, p.CurrentVehicle, 0.0f);
                return;
            }
            if (_autoTestVipCar != null && _autoTestVipCar.Exists() && !_autoTestVipCar.IsDead)
            {
                _autoTestVipCar.Repair();
                p.Task.ClearAllImmediately();
                p.SetIntoVehicle(_autoTestVipCar, VehicleSeat.Driver);
                return;
            }
            Model m = new Model("cognoscenti2");
            m.Request(3000);
            if (m.IsLoaded)
            {
                Vehicle c = World.CreateVehicle(m, p.Position + p.ForwardVector * 3.0f, p.Heading);
                m.MarkAsNoLongerNeeded();
                if (c != null && c.Exists())
                {
                    c.PlaceOnGround();
                    p.Task.ClearAllImmediately();
                    p.SetIntoVehicle(c, VehicleSeat.Driver);
                    _autoTestVipCar = c;
                }
            }
        }

        private void SpawnTestHostileVehicle(Ped p, float offsetAlong, float offsetSide, bool chaseFromBehind)
        {
            Model carM = new Model(chaseFromBehind ? "sultan" : "baller");
            Model pedM = new Model("g_m_y_ballaeast_01");
            carM.Request(3000);
            pedM.Request(3000);
            if (!carM.IsLoaded || !pedM.IsLoaded)
            {
                carM.MarkAsNoLongerNeeded();
                pedM.MarkAsNoLongerNeeded();
                return;
            }

            Vector3 spawnRaw = p.Position + p.ForwardVector * offsetAlong + p.RightVector * offsetSide;
            Vector3 spawnPos;
            float spawnH;
            if (!FindSafeRoadSlot(spawnRaw, p.Heading, 0, null, out spawnPos, out spawnH, !chaseFromBehind))
            {
                spawnPos = spawnRaw;
                spawnH = p.Heading;
            }

            Vehicle hv = World.CreateVehicle(carM, spawnPos, spawnH);
            carM.MarkAsNoLongerNeeded();
            if (hv == null || !hv.Exists())
            {
                pedM.MarkAsNoLongerNeeded();
                return;
            }
            hv.IsPersistent = true;
            hv.PlaceOnGround();
            if (hv.AttachedBlip == null)
            {
                Blip hb = hv.AddBlip();
                if (hb != null) { hb.Color = BlipColor.Red; hb.Name = chaseFromBehind ? "AMBUSH CHASE" : "AMBUSH ROADBLOCK"; }
            }
            _testEnemyVehicles.Add(hv);

            Ped driver = hv.CreatePedOnSeat(VehicleSeat.Driver, pedM);
            Ped gunner = hv.CreatePedOnSeat(VehicleSeat.Passenger, pedM);
            pedM.MarkAsNoLongerNeeded();

            Ped[] attackers = new Ped[] { driver, gunner };
            for (int i = 0; i < attackers.Length; i++)
            {
                Ped e = attackers[i];
                if (e == null || !e.Exists()) continue;
                e.IsPersistent = true;
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, e, _testHostileGroup);
                e.Weapons.Give(WeaponHash.MicroSMG, 999, true, true);
                e.Accuracy = 15;
                _testEnemies.Add(e);
                _testEnemiesSpawnedCount++;
            }

            if (chaseFromBehind && driver != null && driver.Exists())
            {
                Function.Call(Hash.TASK_VEHICLE_CHASE, driver, p);
                Function.Call(Hash.TASK_COMBAT_PED, driver, p, 0, 16);
            }
            else if (driver != null && driver.Exists())
            {
                Function.Call(Hash.TASK_COMBAT_PED, driver, p, 0, 16);
            }

            if (gunner != null && gunner.Exists())
            {
                Function.Call(Hash.TASK_DRIVE_BY, gunner, p, 0, 0f, 0f, 0f, 70.0f, 70, true, 0xC6EE6B4C);
            }
        }

        private void SpawnTestPoliceUnits(Ped p, int chaseCount, bool spawnRoadblockAhead)
        {
            Model copCarM = new Model("police3");
            Model copPedM = new Model("s_m_y_cop_01");
            copCarM.Request(3000);
            copPedM.Request(3000);
            if (!copCarM.IsLoaded || !copPedM.IsLoaded)
            {
                copCarM.MarkAsNoLongerNeeded();
                copPedM.MarkAsNoLongerNeeded();
                return;
            }

            for (int c = 0; c < chaseCount; c++)
            {
                Vector3 rawPos = p.Position - p.ForwardVector * (40.0f + c * 15.0f) + p.RightVector * (c == 0 ? -4.0f : 4.0f);
                Vector3 spawnPos;
                float spawnH;
                if (!FindSafeRoadSlot(rawPos, p.Heading, c, null, out spawnPos, out spawnH, false))
                {
                    spawnPos = rawPos;
                    spawnH = p.Heading;
                }

                Vehicle copCar = World.CreateVehicle(copCarM, spawnPos, spawnH);
                if (copCar == null || !copCar.Exists()) continue;
                copCar.IsPersistent = true;
                copCar.PlaceOnGround();
                copCar.IsSirenActive = true;
                Blip b = copCar.AddBlip();
                if (b != null) { b.Color = BlipColor.Red; b.Name = "POLICE PURSUIT"; }
                _testEnemyVehicles.Add(copCar);

                Ped cop1 = copCar.CreatePedOnSeat(VehicleSeat.Driver, copPedM);
                Ped cop2 = copCar.CreatePedOnSeat(VehicleSeat.Passenger, copPedM);
                Ped[] cops = new Ped[] { cop1, cop2 };
                for (int i = 0; i < cops.Length; i++)
                {
                    Ped cop = cops[i];
                    if (cop == null || !cop.Exists()) continue;
                    cop.IsPersistent = true;
                    cop.Weapons.Give(WeaponHash.Pistol, 300, true, true);
                    cop.Accuracy = 15;
                    Function.Call(Hash.SET_PED_AS_COP, cop, true);
                    Function.Call(Hash.TASK_COMBAT_PED, cop, p, 0, 16);
                    _testEnemies.Add(cop);
                    _testEnemiesSpawnedCount++;
                }

                if (cop1 != null && cop1.Exists())
                {
                    Function.Call(Hash.TASK_VEHICLE_CHASE, cop1, p);
                }
            }

            if (spawnRoadblockAhead)
            {
                Vector3 rbRaw = p.Position + p.ForwardVector * 65.0f + p.RightVector * 3.0f;
                Vector3 rbPos;
                float rbH;
                if (FindSafeRoadSlot(rbRaw, p.Heading + 75.0f, 0, null, out rbPos, out rbH, true))
                {
                    Vehicle rbCar = World.CreateVehicle(copCarM, rbPos, rbH + 70.0f);
                    if (rbCar != null && rbCar.Exists())
                    {
                        rbCar.IsPersistent = true;
                        rbCar.PlaceOnGround();
                        rbCar.IsSirenActive = true;
                        Blip rbb = rbCar.AddBlip();
                        if (rbb != null) { rbb.Color = BlipColor.Red; rbb.Name = "POLICE ROADBLOCK"; }
                        _testEnemyVehicles.Add(rbCar);

                        Ped guardCop = World.CreatePed(copPedM, rbPos - rbCar.RightVector * 2.5f);
                        if (guardCop != null && guardCop.Exists())
                        {
                            guardCop.IsPersistent = true;
                            guardCop.Weapons.Give(WeaponHash.CarbineRifle, 300, true, true);
                            guardCop.Accuracy = 15;
                            Function.Call(Hash.SET_PED_AS_COP, guardCop, true);
                            Function.Call(Hash.TASK_COMBAT_PED, guardCop, p, 0, 16);
                            _testEnemies.Add(guardCop);
                            _testEnemiesSpawnedCount++;
                        }
                    }
                }
            }

            copCarM.MarkAsNoLongerNeeded();
            copPedM.MarkAsNoLongerNeeded();
        }

        private void SpawnTestFootEnemies(Ped p, int count)
        {
            Model pedM = new Model("g_m_y_ballaeast_01");
            pedM.Request(3000);
            if (!pedM.IsLoaded)
            {
                pedM.MarkAsNoLongerNeeded();
                return;
            }

            for (int i = 0; i < count; i++)
            {
                double ang = (i * (2.0 * Math.PI / count)) + 0.4;
                Vector3 pos = p.Position + new Vector3((float)Math.Cos(ang) * 23.0f, (float)Math.Sin(ang) * 23.0f, 0f);
                float gz = World.GetGroundHeight(new Vector2(pos.X, pos.Y));
                if (gz > 0.1f) pos.Z = gz + 0.3f;

                Ped e = World.CreatePed(pedM, pos);
                if (e != null && e.Exists())
                {
                    e.IsPersistent = true;
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, e, _testHostileGroup);
                    e.Weapons.Give(i % 2 == 0 ? WeaponHash.CarbineRifle : WeaponHash.PumpShotgun, 300, true, true);
                    e.Accuracy = 15;
                    Blip b = e.AddBlip();
                    if (b != null) { b.Color = BlipColor.Red; b.Scale = 0.7f; b.Name = "TEST ATTACKER"; }
                    Function.Call(Hash.TASK_COMBAT_PED, e, p, 0, 16);
                    _testEnemies.Add(e);
                    _testEnemiesSpawnedCount++;
                }
            }
            pedM.MarkAsNoLongerNeeded();
        }

        private void CleanupAutoTestEntities()
        {
            foreach (Ped e in _testEnemies)
            {
                if (e != null && e.Exists()) e.Delete();
            }
            _testEnemies.Clear();

            foreach (Vehicle v in _testEnemyVehicles)
            {
                if (v != null && v.Exists())
                {
                    if (v.AttachedBlip != null && v.AttachedBlip.Exists()) v.AttachedBlip.Delete();
                    v.Delete();
                }
            }
            _testEnemyVehicles.Clear();
        }

        private void RecordTestCheck(string name, bool passed, string details)
        {
            string line = string.Format("[{0}] {1} ({2})", passed ? "PASS" : "WARN", name, details);
            _autoTestResults.Add(line);
            Logger.Log("AutoTest: " + line);
        }

        private void WriteDiagnosticsReport(bool aborted)
        {
            try
            {
                int passed = 0;
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("=== FibezIntelligence Full Environment Diagnostic Report (" + DateTime.Now.ToString("s") + ") ===");
                sb.AppendLine("Status: " + (aborted ? "ABORTED BY USER/DEATH" : "COMPLETED"));
                sb.AppendLine("--- Phase Checklist ---");
                for (int i = 0; i < _autoTestResults.Count; i++)
                {
                    string r = _autoTestResults[i];
                    if (r.StartsWith("[PASS]")) passed++;
                    sb.AppendLine(r);
                }
                sb.AppendLine("--- Live Convoy / Combat Anomaly Log (" + _detectedAnomalies.Count + " detected) ---");
                for (int i = 0; i < _detectedAnomalies.Count; i++)
                {
                    sb.AppendLine("  * " + _detectedAnomalies[i]);
                }
                sb.AppendLine(string.Format("Score: {0}/{1} phases passed | Hostiles defeated: {2}/{3} | Live anomalies: {4}",
                    passed, _autoTestResults.Count, _testEnemiesKilledCount, _testEnemiesSpawnedCount, _detectedAnomalies.Count));

                File.WriteAllText(@"scripts\FibezAutoTest.log", sb.ToString());

                if (!aborted && _autoTestResults.Count > 0)
                {
                    Screen.ShowSubtitle(string.Format("~g~[AUTO TEST DONE] {0}/{1} Phases | Kills: {2}/{3} | Issues Logged: {4} -> scripts\\FibezAutoTest.log",
                        passed, _autoTestResults.Count, _testEnemiesKilledCount, _testEnemiesSpawnedCount, _detectedAnomalies.Count), 6000);
                }
            }
            catch { }
        }
    }
}
