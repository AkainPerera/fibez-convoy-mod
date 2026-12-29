using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using GTA;
using GTA.Native;
using GTA.Math;
using LemonUI;
using LemonUI.Menus;
using GTA.UI;

namespace FibezConvoyMod
{
    public enum SquadType { Alpha, Bravo, Charlie, Delta }
    public enum ROE { ReturnFireOnly, Aggressive, CrowdControl }
    public enum FormationType { SingleFile, Box, VFormation, Swarm }
    public enum MountState { Auto, ForceDismount, ForceMount }

    public class CustomVehicleData
    {
        public int ModelHash;
        public VehicleColor PrimaryColor;
        public VehicleColor SecondaryColor;
        public VehicleWindowTint WindowTint;
    }

    public class Soldier
    {
        public Ped Entity;
        public SquadType Squad;
        public Blip AttachedBlip;

        public bool AllowedInVipCar = false;
        public bool IsRecalled = true;
        public bool IsDriver = false;
        public bool IsGunner = false;
        public bool IsExtracting = false;
        public bool IsExtractionTeam = false;
        public Vehicle AssignedVehicle = null;
        public VehicleSeat AssignedSeat = VehicleSeat.Any;

        private long _lastReissue = 0;
        private int _stuckTicks = 0;
        public int IgnoreCombatUntil = 0;
        private Vector3 _perimeterOffset = Vector3.Zero;
        private static Random RNG = new Random();
        private static long _lastStuckNotify = 0;

        public Soldier(Ped ped, SquadType squad, bool isDriver, bool isGunner, Vehicle veh, VehicleSeat seat = VehicleSeat.Any)
        {
            Entity = ped;
            Squad = squad;
            IsDriver = isDriver;
            IsGunner = isGunner;
            AssignedVehicle = veh;
            AssignedSeat = seat;
            
            Function.Call(Hash.SET_PED_COMBAT_ABILITY, Entity, 2); 
            
            int combatMovement = 2; // Offensive by default
            if (squad == SquadType.Alpha) combatMovement = 1; // Defensive, stays near VIP
            else if (squad == SquadType.Charlie) combatMovement = 3; // Flanking / Suicidal advance (wide swarm)
            Function.Call(Hash.SET_PED_COMBAT_MOVEMENT, Entity, combatMovement); 
            
            Function.Call(Hash.SET_PED_COMBAT_RANGE, Entity, 2); 
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true); 
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, true); 
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 2, true); 
            
            if (isGunner) {
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 3, false); // Never leave vehicle
            } else {
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 3, false); 
            }
            
            Function.Call(Hash.SET_PED_ACCURACY, Entity, 100);

            AttachedBlip = ped.AddBlip();
            AttachedBlip.Scale = 0.75f;
            UpdateBlip();
        }

        public void ClearPerimeter()
        {
            _perimeterOffset = Vector3.Zero;
        }

        public void UpdateBlip()
        {
            if (AttachedBlip != null && AttachedBlip.Exists()) {
                if (Squad == SquadType.Alpha) { AttachedBlip.Color = BlipColor.Blue; AttachedBlip.Name = "Secret Service"; }
                if (Squad == SquadType.Bravo) { AttachedBlip.Color = BlipColor.Green; AttachedBlip.Name = "FIB Strike Team"; }
                if (Squad == SquadType.Charlie) { AttachedBlip.Color = BlipColor.Yellow; AttachedBlip.Name = "Ghost Patrol"; }
                if (Squad == SquadType.Delta) { AttachedBlip.Color = BlipColor.Purple; AttachedBlip.Name = "Heavy Escort"; }
            }
        }

        public void ForceRecall(Ped vip, List<Vehicle> spawnedVehicles, bool isParadeMode)
        {
            IsRecalled = true;
            IsExtracting = false;
            _lastReissue = 0;
            _stuckTicks = 0;
            IgnoreCombatUntil = Game.GameTime + 8000; // Force them to ignore combat for 8 seconds so they can retreat
            if (Entity != null && Entity.Exists() && !Entity.IsDead) 
            {
                Entity.Task.ClearAll(); // Clear combat tasks for EVERYONE
                if (Entity.IsInVehicle() && Entity.CurrentVehicle.Driver == Entity) 
                {
                    Vehicle v = Entity.CurrentVehicle;
                    Entity target = (Entity)vip.CurrentVehicle ?? vip;
                    
                    int rank = spawnedVehicles.IndexOf(v);
                    if (rank == -1) rank = 0;
                    
                    
                    float staggerDist = 15.0f + (rank * 20.0f); // Space them out by 20m each to prevent spawning on top of each other
                    
                    Entity followTarget = target;
                    // Everyone tracks the VIP directly, to avoid chain-reaction crashes
                    
                    float currentDist = v.Position.DistanceTo(target.Position);
                    
                    
                    // Note: Task.ClearAll() is now called at the start of ForceRecall for everyone.
                    
                    // Unstick logic without teleporting
                    float warpThreshold = 120.0f + (rank * 10.0f);
                    if (currentDist > warpThreshold) {
                        v.EnginePowerMultiplier = 3.0f;
                        Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, Entity, v, target.Position.X, target.Position.Y, target.Position.Z, 40.0f, 0, v.Model.Hash, 1074528293, 10.0f, true);
                    }
                }
                // (ClearAll for passengers is now handled at the top)
            }
        }

        public void UpdateFSM(Ped vip, List<Vehicle> spawnedVehicles, int playerGroup, bool isParadeMode, ROE roe)
        {
            if (Entity == null || !Entity.Exists() || Entity.IsDead) return;
            if (vip == null || !vip.Exists() || vip.IsDead) return;

            if (IsExtracting) {
                if (!vip.IsInVehicle()) {
                    Entity.BlockPermanentEvents = true;
                    if (AssignedVehicle != null && AssignedVehicle.Exists() && !Entity.IsInVehicle()) {
                        long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                        if (now - _lastReissue > 3000) {
                            Entity.Task.EnterVehicle(AssignedVehicle, VehicleSeat.Any, -1, 2.0f, EnterVehicleFlags.None);
                            _lastReissue = now;
                        }
                    }
                    return;
                } else {
                    IsExtracting = false;
                }
            }

            bool vipInAircraft = vip.IsInVehicle() && (vip.CurrentVehicle.Model.IsHelicopter || vip.CurrentVehicle.Model.IsPlane);
            
            bool vipIsOnFoot = !vip.IsInVehicle();
            if (FibezConvoy.CurrentMountState == MountState.ForceDismount) vipIsOnFoot = true;
            else if (FibezConvoy.CurrentMountState == MountState.ForceMount) vipIsOnFoot = false;
            
            // Handle Rules of Engagement
            bool driverFarAway = IsDriver && Entity.IsInVehicle() && Entity.CurrentVehicle.Position.DistanceTo(vip.Position) > 40.0f;
            bool retreating = Game.GameTime < IgnoreCombatUntil;
            
            if (roe == ROE.ReturnFireOnly) {
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, false);
                Entity.BlockPermanentEvents = driverFarAway || retreating;
            } else if (roe == ROE.Aggressive) {
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, true);
                Entity.BlockPermanentEvents = driverFarAway || retreating;
            } else if (roe == ROE.CrowdControl) {
                if (!Entity.Weapons.HasWeapon(WeaponHash.StunGun)) {
                    Entity.Weapons.Give(WeaponHash.StunGun, 9999, true, true);
                } else {
                    Entity.Weapons.Select(WeaponHash.StunGun);
                }
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, true);
                Entity.BlockPermanentEvents = driverFarAway || retreating;
            }

            if (IsRecalled) 
            {
                if (vipIsOnFoot) 
                {
                    if (IsGunner || (Entity.IsInVehicle() && Entity.CurrentVehicle.Model.IsHelicopter)) {
                        // Gunners and Helicopter crew stay in the vehicle no matter what
                        return;
                    }
                    if (Entity.IsInVehicle()) {
                        long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                        // If we are far away, the driver drives to the VIP. 
                        // BUT if the user explicitly pressed 'L' (ForceDismount), we still want the cars to drive close (45m) before they bail!
                        bool isForceDismount = FibezConvoy.CurrentMountState == MountState.ForceDismount;
                        
                        int myRank = spawnedVehicles != null ? spawnedVehicles.IndexOf(Entity.CurrentVehicle) : 0;
                        if (myRank == -1) myRank = 0;
                        float myStopRadius = 12.0f + (myRank * 8.0f); // Stagger distances: 12m, 20m, 28m...
                        
                        bool isClose = Entity.CurrentVehicle.Position.DistanceTo(vip.Position) < (isForceDismount ? 45.0f : myStopRadius + 2.0f);
                        bool isParkedNearby = Entity.CurrentVehicle.Position.DistanceTo(vip.Position) < 45.0f && Entity.CurrentVehicle.Speed < 1.0f;
                        
                        if (Entity.CurrentVehicle != null && !isClose && !isParkedNearby) {
                            if (IsDriver) {
                                if (Entity.CurrentVehicle.Speed < 2.0f && Entity.CurrentVehicle.Position.DistanceTo(vip.Position) > 60.0f) {
                                    _stuckTicks++;
                                    int stuckThreshold = Entity.CurrentVehicle.IsOnScreen ? 800 : 300; 
                                    if (_stuckTicks > stuckThreshold) {
                                        float outOfSightDist = 40.0f + (myRank * 10.0f);
                                        ForceWarp(vip, outOfSightDist, outOfSightDist, -1, false, myRank);
                                        _stuckTicks = 0;
                                        return;
                                    }
                                } else {
                                    _stuckTicks = 0;
                                }

                                if (now - _lastReissue > 2000) {
                                    Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, Entity, Entity.CurrentVehicle, vip.Position.X, vip.Position.Y, vip.Position.Z, 30.0f, 0, Entity.CurrentVehicle.Model.Hash, 2883621, myStopRadius, true);
                                    _lastReissue = now;
                                    FibezConvoy.CurrentEscortMode.Remove(Entity.CurrentVehicle); // CRITICAL: Force native escort reissue when player gets back in a car!
                                }
                            }
                        } else {
                            if (Entity.CurrentVehicle != null && Entity.CurrentVehicle.Speed > 0.2f) {
                                // Brake smoothly before getting out so we don't slide and crash!
                                if (IsDriver && (now - _lastReissue > 500)) {
                                    Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, Entity, Entity.CurrentVehicle, 1, 1000);
                                    _lastReissue = now;
                                }
                                return; 
                            }
                            
                            // THROTTLE REQUIRED: If you spam LeaveVehicle every frame, the AI freezes and never gets out!
                            // INCREASED THROTTLE: External side-rail passengers take longer to climb down. Give them 3.5s!
                            if (now - _lastReissue > 3500) {
                                Entity.Task.LeaveVehicle(LeaveVehicleFlags.None);
                                _lastReissue = now;
                            }
                        }
                    } else {
                        long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                        
                        // IF IN COMBAT, DO NOT REISSUE MOVEMENT TASKS! LET THEM FIGHT!
                        if (Entity.IsInCombat || vip.IsInCombat) {
                            float currentDist = Entity.Position.DistanceTo(vip.Position);
                            if (Squad == SquadType.Alpha && currentDist > 25.0f && now - _lastReissue > 3000) {
                                Entity.Task.ClearAll();
                                Function.Call(Hash.TASK_GO_TO_ENTITY, Entity, vip, -1, 5.0f, 2.0f, 1073741824, 0);
                                _lastReissue = now;
                                return;
                            }
                            
                            if (!Entity.IsInCombat && vip.IsInCombat) {
                                // Provide cover fire!
                                Entity.Task.FightAgainstHatedTargets(150.0f);
                            }
                            _lastReissue = now + 1000; // Suspend logic for 1 second
                            return;
                        }

                        if (now - _lastReissue > 3000) {
                            bool isSwarm = FibezConvoy.CurrentFormation == FormationType.Swarm || FibezConvoy.IsExtractingValkyrie;
                            
                            if (IsDriver && AssignedVehicle != null && AssignedVehicle.Exists() && !AssignedVehicle.IsDead) {
                                // Drivers guard their assigned vehicles!
                                if (_perimeterOffset == Vector3.Zero) {
                                    // Professional vehicle guarding spots: Drivers stand at the front-left fender.
                                    _perimeterOffset = new Vector3(-1.5f, 2.5f, 0); 
                                }
                                
                                Vector3 targetPos = AssignedVehicle.Position + AssignedVehicle.RightVector * _perimeterOffset.X + AssignedVehicle.ForwardVector * _perimeterOffset.Y;
                                
                                if (Entity.Position.DistanceTo(targetPos) > 3.0f) {
                                    Entity.Task.RunTo(targetPos);
                                    if (Entity.Velocity.Length() < 0.2f) _stuckTicks++;
                                    else _stuckTicks = 0;

                                    if (_stuckTicks > 150) {
                                        Entity.Task.ClearAll(); // Safely reset pathfinding instead of risking a physics crash by teleporting into the car
                                        _stuckTicks = 0;
                                    }
                                } else {
                                    Entity.Task.GuardCurrentPosition();
                                    Entity.Task.TurnTo(vip, 2000);
                                    _stuckTicks = 0;
                                }
                            } else {
                                // Passengers form perimeter around VIP
                                // Professional structured formation based on seat assignments:
                                if (_perimeterOffset == Vector3.Zero) {
                                    float angle = 0;

                                    if (AssignedVehicle != null && spawnedVehicles.Contains(AssignedVehicle)) {
                                        float baseAngle = 0;
                                        if (AssignedSeat == VehicleSeat.Passenger) baseAngle = 0f; // 12 o'clock
                                        else if (AssignedSeat == VehicleSeat.LeftRear) baseAngle = (float)Math.PI * 1.5f; // 9 o'clock
                                        else if (AssignedSeat == VehicleSeat.RightRear) baseAngle = (float)Math.PI / 2f; // 3 o'clock
                                        else baseAngle = (float)Math.PI; // 6 o'clock

                                        int myRank = spawnedVehicles.IndexOf(AssignedVehicle);
                                        angle = baseAngle + (myRank * 0.4f); // Stagger by vehicle so they don't overlap
                                    } else {
                                        // On-foot guards with no vehicle form a random 360-degree perimeter
                                        angle = (float)(RNG.NextDouble() * Math.PI * 2);
                                    }

                                    float minRadius = 3.0f;
                                    float maxRadius = 6.0f;
                                    
                                    if (isSwarm) {
                                        // Wide Swarm coverage! Secure the whole area!
                                        if (Squad == SquadType.Alpha) { minRadius = 8f; maxRadius = 12f; }
                                        else if (Squad == SquadType.Bravo) { minRadius = 15f; maxRadius = 22f; }
                                        else { minRadius = 25f; maxRadius = 35f; }
                                    } else {
                                        // Linear Mode - Close Range Guarding!
                                        if (Squad == SquadType.Alpha) { minRadius = 3f; maxRadius = 5f; }
                                        else if (Squad == SquadType.Bravo) { minRadius = 5f; maxRadius = 8f; }
                                        else { minRadius = 8f; maxRadius = 12f; }
                                    }
                                    
                                    float radius = minRadius + (float)(RNG.NextDouble() * (maxRadius - minRadius)); 
                                    _perimeterOffset = new Vector3((float)Math.Cos(angle) * radius, (float)Math.Sin(angle) * radius, 0);
                                }
                                
                                Vector3 centerPos = vip.Position;
                                Vector3 targetPos = centerPos + _perimeterOffset;
                                
                                if (Entity.Position.DistanceTo(vip.Position) > 60.0f) {
                                    // Teleport fallback for on-foot guards so they aren't lost forever
                                    Vector3 safePos = vip.Position - vip.ForwardVector * 6.0f;
                                    Entity.Position = safePos;
                                    Entity.Task.ClearAll();
                                    _stuckTicks = 0;
                                } else if (Entity.Position.DistanceTo(vip.Position) > 40.0f) {
                                    Entity.Task.RunTo(targetPos);
                                    if (now - _lastStuckNotify > 10000) {
                                        Notification.Show("~b~[RADIO] Guard: VIP is too far! We're falling behind!", false);
                                        _lastStuckNotify = now;
                                    }
                                    _stuckTicks = 0;
                                } else if (Entity.Position.DistanceTo(targetPos) > 3.0f) {
                                    Entity.Task.RunTo(targetPos);
                                    if (Entity.Velocity.Length() < 0.2f) _stuckTicks++;
                                    else _stuckTicks = 0;

                                    if (_stuckTicks > 150) {
                                        // Safely reset their AI instead of forcefully teleporting them which can cause engine crashes
                                        Entity.Task.ClearAll(); 
                                        _stuckTicks = 0;
                                    }
                                } else {
                                    Entity.Task.GuardCurrentPosition();
                                    Entity.Task.TurnTo(vip, 2000);
                                    _stuckTicks = 0;
                                }
                            }
                            _lastReissue = now;
                        }
                    }
                } 
                else 
                {
                    _perimeterOffset = Vector3.Zero;
                    
                    if (Entity.IsInVehicle()) 
                    {
                        Vehicle v = Entity.CurrentVehicle;
                        if (v.Driver == Entity) 
                        {
                            Entity target = (Entity)vip.CurrentVehicle;
                            if (target == null) return;

                            int rank = spawnedVehicles.IndexOf(v);
                            if (rank == -1) rank = 0;

                            Entity followTarget = target;
                            if (FibezConvoy.CurrentFormation == FormationType.SingleFile && rank > 0 && spawnedVehicles[rank - 1] != null && spawnedVehicles[rank - 1].Exists() && spawnedVehicles[rank - 1].IsAlive) {
                                followTarget = spawnedVehicles[rank - 1];
                            }

                            float distToVip = v.Position.DistanceTo(target.Position);
                            float dist = v.Position.DistanceTo(followTarget.Position);

                            int escortFlag = -1;
                            if (v.Model.Hash == Game.GenerateHash("policeb")) escortFlag = 1; 
                            
                            // -1 = Rear (Single File)
                            
                            bool isStopped = followTarget.Speed < 0.5f;
                            float assignedDist = isStopped ? 4.0f : (followTarget.Speed > 15.0f ? 9.0f : 6.0f);
                            if (escortFlag == 1 && FibezConvoy.CurrentFormation == FormationType.SingleFile) assignedDist = 4.0f;
                            
                            if (FibezConvoy.CurrentFormation == FormationType.Swarm || FibezConvoy.CurrentFormation == FormationType.Box || FibezConvoy.CurrentFormation == FormationType.VFormation) {
                                assignedDist = isStopped ? 15.0f : (15.0f + (rank * 8.0f));
                            }

                            if (distToVip > 50.0f || IsDriver) {
                                Entity.BlockPermanentEvents = true; 
                            } else {
                                if (roe == ROE.Aggressive || roe == ROE.CrowdControl) Entity.BlockPermanentEvents = false;
                            }

                            Entity warpTarget = target;
                            if (spawnedVehicles != null && spawnedVehicles.Count > 0) {
                                for (int i = spawnedVehicles.Count - 1; i >= 0; i--) {
                                    Vehicle lastV = spawnedVehicles[i];
                                    if (lastV != null && lastV.Exists() && lastV != v) {
                                        warpTarget = lastV;
                                        break;
                                    }
                                }
                            }

                            // Teleport them out of sight to catch up (User request)
                            if (distToVip > 250.0f) {
                                float outOfSightDist = 130.0f + (rank * 10.0f);
                                ForceWarp(vip, outOfSightDist, outOfSightDist, escortFlag, isParadeMode, rank);
                                return;
                            }

                            // (Engine multipliers moved to UpdateNativeEscort to run per-frame)
                            bool targetMovingFast = followTarget.Speed > 4.0f;
                            // Aggressive unstuck logic: Reverse out of traffic jams, or wake up braindead AI
                            if (v.Speed < 1.0f && dist > 15.0f) {
                                _stuckTicks++;
                                
                                int stuckThreshold = v.IsOnScreen ? 800 : 300; 
                                if (_stuckTicks > stuckThreshold * 2) {
                                    // If still stuck after trying to reverse, just teleport it to prevent holding everyone up!
                                    float outOfSightDist = 80.0f + (rank * 10.0f);
                                    ForceWarp(vip, outOfSightDist, outOfSightDist, escortFlag, isParadeMode, rank);
                                    _stuckTicks = 0;
                                }
                            } else { _stuckTicks = 0; }

                            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                            // Reissue time kept tracked, but driving task relies 100% on Breadcrumb AI in OnTick
                        } 
                        else 
                        {
                            // Passenger logic to ensure they shoot from inside the vehicle
                            if (roe == ROE.Aggressive || roe == ROE.CrowdControl) {
                                if (!IsGunner && !v.Model.IsHelicopter) {
                                    Entity.BlockPermanentEvents = false;
                                }
                            }
                        }
                    }
                    else 
                    {
                        // Get into a vehicle
                        Vehicle targetV = null;
                        
                        if (IsGunner) {
                            targetV = AssignedVehicle;
                        } else {
                            // Only target VIP's vehicle if explicitly allowed via hotkey!
                            if (vip.CurrentVehicle != null && AllowedInVipCar && Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, vip.CurrentVehicle)) {
                                targetV = vip.CurrentVehicle;
                            } else {
                                targetV = AssignedVehicle;
                                if (targetV == null || !targetV.Exists() || !Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, targetV)) {
                                    targetV = GetNearestVehicle(spawnedVehicles);
                                    if (targetV == null) {
                                        targetV = AllowedInVipCar ? vip.CurrentVehicle : null;
                                    }
                                }
                            }
                        }

                        if (targetV != null && targetV.Exists() && Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, targetV)) {
                            VehicleSeat seatToUse = (targetV == AssignedVehicle) ? AssignedSeat : VehicleSeat.Any;
                            if (IsGunner) seatToUse = AssignedSeat;
                            
                            if (Entity.Position.DistanceTo(targetV.Position) > 60.0f) {
                                Entity.Task.RunTo(targetV.Position);
                                _stuckTicks = 0;
                            } else if (targetV.Speed < 8.0f) {
                                long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                                if (now - _lastReissue > 2500) {
                                    _stuckTicks++;
                                    if (_stuckTicks > 4) {
                                        // If pathfinding failed 4 times (10s), warp them into the vehicle
                                        VehicleSeat safeSeat = seatToUse;
                                        if (safeSeat == VehicleSeat.Any) {
                                            for (int i = -1; i < targetV.PassengerCapacity; i++) {
                                                if (targetV.IsSeatFree((VehicleSeat)i)) { safeSeat = (VehicleSeat)i; break; }
                                            }
                                        }
                                        if (safeSeat != VehicleSeat.Any) Entity.SetIntoVehicle(targetV, safeSeat);
                                        _stuckTicks = 0;
                                        _lastReissue = now;
                                        return;
                                    }
                                    
                                    Entity.BlockPermanentEvents = false; // Ensure they aren't frozen
                                    Entity.Task.ClearAll(); // CRITICAL: Must clear their foot tasks
                                    Entity.Task.EnterVehicle(targetV, seatToUse, -1, 2.0f, EnterVehicleFlags.None);
                                    _lastReissue = now;
                                }
                            } else {
                                // If the car is moving too fast for them to enter safely, they should chase it on foot!
                                long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                                if (now - _lastReissue > 1000) {
                                    Entity.Task.RunTo(targetV.Position);
                                    if (Entity.Position.DistanceTo(targetV.Position) > 40.0f && now - _lastStuckNotify > 10000) {
                                        Notification.Show("~b~[RADIO] Guard: Vehicle is moving too fast! Slow down so we can mount up!", false);
                                        _lastStuckNotify = now;
                                    }
                                    _lastReissue = now;
                                }
                            }
                        } else {
                            // If they are on foot and have NO vehicle to enter, but VIP is in a vehicle,
                            // they should try to run after the VIP's vehicle on foot to guard it!
                            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                            if (now - _lastReissue > 2500) {
                                if (Entity.Position.DistanceTo(vip.Position) > 40.0f) {
                                    Entity.Task.RunTo(vip.Position);
                                    if (now - _lastStuckNotify > 10000) {
                                        Notification.Show("~b~[RADIO] Guard: We're on foot and the VIP is driving away! Hold up!", false);
                                        _lastStuckNotify = now;
                                    }
                                } else if (Entity.Position.DistanceTo(vip.Position) > 10.0f) {
                                    Entity.Task.RunTo(vip.Position);
                                } else {
                                    Entity.Task.GuardCurrentPosition();
                                    Entity.Task.TurnTo(vip, 2000);
                                }
                                _lastReissue = now;
                            }
                        }
                    }
                }
            }
            else
            {
                Function.Call(Hash.REMOVE_PED_FROM_GROUP, Entity);
            }
        }

        public void ForceWarp(Entity target, float offsetDist, float escortDist, int escortFlag, bool isParadeMode, int rank = 0)
        {
            Vehicle v = Entity.CurrentVehicle;
            if (v == null) return;
            
            if (target is Vehicle && (((Vehicle)target).Model.IsHelicopter || ((Vehicle)target).Model.IsPlane)) {
                // If the player is in an aircraft, warp the convoy to a road on the ground, safely staggered behind the aircraft!
                // Using offsetDist guarantees they don't spawn on top of each other and explode!
                Vector3 searchPos = target.Position - target.ForwardVector * (100.0f + offsetDist);
                OutputArgument outNode = new OutputArgument();
                
                if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, searchPos.X, searchPos.Y, searchPos.Z, outNode, 1, 300.0f, 0)) {
                    Vector3 nodePos = outNode.GetResult<Vector3>();
                    Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, v, nodePos.X, nodePos.Y, nodePos.Z, false, false, false);
                    v.PlaceOnGround();
                    v.IsVisible = true;
                    v.IsCollisionEnabled = true;
                    foreach(var ped in v.Occupants) { ped.IsVisible = true; }
                    Entity.Task.ClearAll();
                } else {
                    // No road found, drag them under the map so they don't despawn.
                    Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, v, target.Position.X, target.Position.Y, -50f, false, false, false);
                    v.IsVisible = false;
                    v.IsCollisionEnabled = false;
                    v.Velocity = Vector3.Zero;
                    v.RotationVelocity = Vector3.Zero;
                    foreach(var ped in v.Occupants) { ped.IsVisible = false; }
                }
                return;
            }
            
            if (!v.IsVisible) {
                v.IsVisible = true;
                v.IsCollisionEnabled = true;
                foreach(var ped in v.Occupants) { ped.IsVisible = true; }
            }
            
            Vector3 tpPos;
            float targetHeading = target.Heading;
            float safeSpawnDist = FibezConvoy._totalTravelDist - escortDist;
            
            if (FibezConvoy.Trail.Count > 0) {
                float extraDistNeeded = 0;
                if (safeSpawnDist < 0) {
                    extraDistNeeded = Math.Abs(safeSpawnDist);
                    safeSpawnDist = 0; // Use oldest crumb if trail isn't long enough
                }
                
                FibezConvoy.Breadcrumb spawnCrumb = FibezConvoy.Trail[0];
                for (int i = FibezConvoy.Trail.Count - 1; i >= 0; i--) {
                    if (FibezConvoy.Trail[i].TravelDist <= safeSpawnDist) {
                        spawnCrumb = FibezConvoy.Trail[i];
                        break;
                    }
                }
                tpPos = spawnCrumb.Position;
                targetHeading = spawnCrumb.Heading;
                
                if (extraDistNeeded > 0) {
                    // Accurately project backwards from the start of the trail to maintain staggered spacing
                    tpPos -= spawnCrumb.ForwardVector * extraDistNeeded;
                }
                
                // Absolute safety offset just in case they literally share the exact same 0-crumb mathematically
                if (safeSpawnDist == 0 && extraDistNeeded == 0) {
                    float dir = escortFlag % 2 == 0 ? 1.0f : -1.0f;
                    tpPos += target.RightVector * (5.0f * dir);
                }
            } else {
                // Absolute fallback if no trail exists (e.g. player hasn't moved an inch)
                // Spawn them safely in a line BEHIND the player using the offsetDist!
                float dir = escortFlag == 1 ? 1.0f : -1.0f;
                tpPos = target.Position - target.ForwardVector * offsetDist + target.RightVector * (5.0f * dir);
            }

            bool usedFallbackNode = false;

            // ALWAYS snap them to a valid road node so they don't spawn inside buildings, on roofs, or off cliffs!
            OutputArgument finalNode = new OutputArgument();
            bool foundNode = false;
            
            // Scan multiple nodes to avoid spawning under a bridge!
            for (int nth = 1; nth < 10; nth++) {
                if (Function.Call<bool>(Hash.GET_NTH_CLOSEST_VEHICLE_NODE, tpPos.X, tpPos.Y, tpPos.Z, nth, finalNode, 1, 100.0f, 0)) {
                    Vector3 candidate = finalNode.GetResult<Vector3>();
                    // Reject nodes that are extremely far up or down UNLESS we have to
                    if (Math.Abs(candidate.Z - tpPos.Z) < 15.0f || FibezConvoy.Trail.Count == 0 || safeSpawnDist > 500.0f) {
                        tpPos = candidate;
                        usedFallbackNode = true;
                        foundNode = true;
                        break;
                    }
                }
            }
            
            // Absolute fallback if no safe node found (e.g. they teleported where there are no roads)
            if (!foundNode && Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, tpPos.X, tpPos.Y, tpPos.Z, finalNode, 1, 300.0f, 0)) {
                tpPos = finalNode.GetResult<Vector3>();
                usedFallbackNode = true;
            }
            // Guarantee we don't teleport on top of another vehicle!
            Vector3 originalTpPos = tpPos;
            bool occupied = true;
            int pushBackAttempts = 0;
            while (occupied && pushBackAttempts < 15) {
                occupied = false;
                Vehicle[] nearVehs = World.GetNearbyVehicles(tpPos, 8.0f);
                foreach (Vehicle nearV in nearVehs) {
                    if (nearV != null && nearV.Exists() && nearV != v) {
                        occupied = true;
                        break;
                    }
                }
                if (occupied) {
                    pushBackAttempts++;
                    OutputArgument fn = new OutputArgument();
                    if (Function.Call<bool>(Hash.GET_NTH_CLOSEST_VEHICLE_NODE, originalTpPos.X, originalTpPos.Y, originalTpPos.Z, pushBackAttempts, fn, 1, 100.0f, 0)) {
                        tpPos = fn.GetResult<Vector3>();
                    } else {
                        tpPos = originalTpPos - target.ForwardVector * (10.0f * pushBackAttempts); 
                    }
                }
            }

            Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, v, tpPos.X, tpPos.Y, tpPos.Z, false, false, false);
            v.Heading = targetHeading;
            v.RotationVelocity = Vector3.Zero; // Prevent tumbling!
            v.PlaceOnGround();
            Vehicle tv = null;
            if (target is Vehicle) {
                tv = (Vehicle)target;
            } else if (target is Ped && ((Ped)target).IsInVehicle()) {
                tv = ((Ped)target).CurrentVehicle;
            }
            
            if (tv != null) {
                // VERY IMPORTANT: If we used a fallback node, they might be facing oncoming traffic or a wall!
                // Launching them at 75% speed would instantly cause a head-on collision and explosion.
                // We must set speed to 0 so they can safely orient themselves.
                if (usedFallbackNode) {
                    v.Velocity = Vector3.Zero;
                    v.Speed = 0.0f;
                } else {
                    float safeSpeed = tv.Speed * 0.75f;
                    v.Velocity = v.ForwardVector * safeSpeed;
                    v.Speed = safeSpeed;
                }
            }
            Entity.Task.ClearAll();
        }

        private Vehicle GetNearestVehicle(List<Vehicle> list)
        {
            Vehicle nearest = null;
            float minDist = float.MaxValue;
            foreach (var v in list) {
                if (v != null && v.Exists() && Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, v)) {
                    float d = Entity.Position.DistanceToSquared(v.Position);
                    if (d < minDist) { minDist = d; nearest = v; }
                }
            }
            return nearest;
        }
    }

    public class SquadConfig
    {
        public string Model;
        public string Weapon;
        public string Vehicle;
        public CustomVehicleData CustomTemplate = null;
    }

    public class FibezConvoy : Script
    {
        private static Ped _lastValidPlayer = null;
        public static Ped TruePlayerBody() {
            Ped raw = Game.Player.Character;
            if (raw == null || !raw.Exists()) return raw;
            if (!raw.IsVisible || !raw.IsCollisionEnabled) {
                if (_lastValidPlayer != null && _lastValidPlayer.Exists()) {
                    return _lastValidPlayer;
                }
            }
            _lastValidPlayer = raw;
            return raw;
        }

        public class Breadcrumb
        {
            public Vector3 Position;
            public float Speed;
            public Vector3 ForwardVector;
            public float TravelDist; // cumulative distance from start
            public float Heading;
        }
        public static List<Breadcrumb> Trail = new List<Breadcrumb>();
        public static long EmergencyRecallTime = 0;
        public static float _totalTravelDist = 0f;
        public static bool _sirensEnabled = false;
        private Dictionary<Vehicle, long> _lastEscortReissue = new Dictionary<Vehicle, long>();
        public static Dictionary<Vehicle, int> CurrentEscortMode = new Dictionary<Vehicle, int>();
        private Dictionary<Vehicle, int> _stuckTimers = new Dictionary<Vehicle, int>();
        private long _lastAirSupportReissue = 0;
        private long _lastGunnerCheck = 0;

        public static MountState CurrentMountState = MountState.Auto;
        public static FormationType CurrentFormation = FormationType.SingleFile;
        private List<Soldier> _army = new List<Soldier>();
        private List<Vehicle> _spawnedVehicles = new List<Vehicle>();
        private bool _leapfrogActive = false;
        private long _leapfrogTime = 0;
        
        private List<Vehicle> _airSupports = new List<Vehicle>();
        private List<Ped> _airPilots = new List<Ped>();
        
        // Valkyrie Extraction System
        private Vehicle _extractionHeli;
        private Ped _extractionPilot;
        private List<Vehicle> _escortHelis = new List<Vehicle>();
        private List<Ped> _extraPilots = new List<Ped>();
        private NativeMenu _extractionMenu;
        public static bool IsExtractingValkyrie = false;
        private bool _valkyrieMenuShown = false;
        private long _lastTrafficClearTick = 0;
        private long _playerStoppedTick = 0;
        
        private int _playerGroup;
        private int _relGroup;

        private bool _isParadeMode = false;
        private bool _silentMode = false;
        private ROE _currentROE = ROE.Aggressive;
        
        private bool _motorcadeStashed = false;
        private bool _pendingStashMotorcade = false;
        private Vector3 _extractionWaypoint = Vector3.Zero;
        private bool _medevacActive = false;
        private bool _autoRespawn = false;
        private bool _godModeGuards = false;
        private bool _godModeVehicles = false;
        private bool _empEnabled = false;
        private bool _empWasEnabledBeforeExtraction = false;
        private long _empPendingActivationTime = 0;
        
        private Dictionary<SquadType, int> _deadPool = new Dictionary<SquadType, int>();
        private long _lastRespawnTime = 0;
        
        private bool _flagStrobes = false;

        private int _threatLevel = 0;
        private long _lastThreatNotify = 0;
        private long _lastRadioChatter = 0;

        private Vehicle _presLimo = null;
        private List<Ped> _pressPool = new List<Ped>();
        private Vehicle _armedAmbulance = null;
        private Ped _ambDriver = null;

        private ObjectPool _pool;
        private NativeMenu _mainMenu;

        private NativeCheckboxItem _paradeToggle;
        private NativeCheckboxItem _silentToggle;
        private NativeCheckboxItem _respawnToggle;
        private NativeCheckboxItem _godModeGuardsToggle;
        private NativeCheckboxItem _godModeVehiclesToggle;
        private NativeCheckboxItem _strobeToggle;
        private NativeCheckboxItem _backupRandomToggle;
        private bool _backupRandomVehicles = false;

        private Dictionary<SquadType, SquadConfig> _configs = new Dictionary<SquadType, SquadConfig>();
        private static Random RNG = new Random();
        private Dictionary<Vehicle, int> _ropingHelis = new Dictionary<Vehicle, int>();
        private bool _firstTick = true;

        public FibezConvoy()
        {
            Tick += OnTick;
            KeyDown += OnKeyDown;
            Aborted += OnAborted;
        }

        private void LoadSettings()
        {
            try {
                ScriptSettings cfg = ScriptSettings.Load("scripts\\FibezConvoy.ini");
                _flagStrobes = cfg.GetValue<bool>("Settings", "Strobes", false);
                _isParadeMode = cfg.GetValue<bool>("Settings", "ParadeMode", false);
                _silentMode = cfg.GetValue<bool>("Settings", "SilentMode", false);
                _autoRespawn = cfg.GetValue<bool>("Settings", "AutoRespawn", false);
                _godModeGuards = cfg.GetValue<bool>("Settings", "GodModeGuards", false);
                _godModeVehicles = cfg.GetValue<bool>("Settings", "GodModeVehicles", false);
                
                string[] peds = new string[] { "s_m_m_fiboffice_01", "s_m_y_swat_01", "s_m_y_blackops_01", "s_m_m_marine_01", "u_m_y_juggernaut_01", "s_m_y_cop_01" };
                string[] weps = new string[] { "CarbineRifle", "SpecialCarbine", "CombatMG", "PumpShotgun", "MicroSMG", "SniperRifle", "Pistol" };
                string[] vehicleNames = new string[] { "FBI2", "FBI", "POLICE", "POLICE2", "POLICE3", "PRANGER", "INSURGENT3", "COGNOSCENTI2", "KURUMA2", "SCHAFTER5", "XLS2", "POLICEB" };

                foreach (SquadType sq in Enum.GetValues(typeof(SquadType))) {
                    if (!_configs.ContainsKey(sq)) _configs[sq] = new SquadConfig { Model = peds[0], Weapon = weps[0], Vehicle = vehicleNames[0] };
                    _configs[sq].Model = cfg.GetValue<string>("Squads", sq.ToString() + "_Model", _configs[sq].Model);
                    _configs[sq].Weapon = cfg.GetValue<string>("Squads", sq.ToString() + "_Weapon", _configs[sq].Weapon);
                    _configs[sq].Vehicle = cfg.GetValue<string>("Squads", sq.ToString() + "_Vehicle", _configs[sq].Vehicle);
                }
            } catch { }
        }

        private void SaveSettings()
        {
            try {
                ScriptSettings cfg = ScriptSettings.Load("scripts\\FibezConvoy.ini");
                cfg.SetValue<bool>("Settings", "Strobes", _flagStrobes);
                cfg.SetValue<bool>("Settings", "ParadeMode", _isParadeMode);
                cfg.SetValue<bool>("Settings", "SilentMode", _silentMode);
                cfg.SetValue<bool>("Settings", "AutoRespawn", _autoRespawn);
                cfg.SetValue<bool>("Settings", "GodModeGuards", _godModeGuards);
                cfg.SetValue<bool>("Settings", "GodModeVehicles", _godModeVehicles);
                
                foreach (SquadType sq in Enum.GetValues(typeof(SquadType))) {
                    if (_configs.ContainsKey(sq)) {
                        cfg.SetValue<string>("Squads", sq.ToString() + "_Model", _configs[sq].Model);
                        cfg.SetValue<string>("Squads", sq.ToString() + "_Weapon", _configs[sq].Weapon);
                        cfg.SetValue<string>("Squads", sq.ToString() + "_Vehicle", _configs[sq].Vehicle);
                    }
                }

                cfg.Save();
                Notification.Show("~g~Settings Saved to FibezConvoy.ini!", false);
            } catch { }
        }

        private void BuildUI()
        {
            _pool = new ObjectPool();
            _mainMenu = new NativeMenu("FIBEZ CONVOY", "~b~AUTHOR: AKAINPLAYZ");
            _pool.Add(_mainMenu);

            string[] peds = new string[] { "s_m_m_fiboffice_01", "s_m_y_swat_01", "s_m_y_blackops_01", "s_m_m_marine_01", "u_m_y_juggernaut_01", "s_m_y_cop_01" };
            string[] weps = new string[] { "CarbineRifle", "SpecialCarbine", "CombatMG", "PumpShotgun", "MicroSMG", "SniperRifle", "Pistol" };
            string[] vehicleNames = new string[] { "FBI2", "FBI", "POLICE", "POLICE2", "POLICE3", "PRANGER", "INSURGENT3", "COGNOSCENTI2", "KURUMA2", "SCHAFTER5", "XLS2", "POLICEB" };

            NativeMenu operationsMenu = new NativeMenu("FIBEZ CONVOY", "~o~DEPLOYMENT OPERATIONS");
            _pool.Add(operationsMenu);
            var opsBtn = _mainMenu.AddSubMenu(operationsMenu);
            opsBtn.Description = "Open to deploy full convoys, motorcades, and heavy escorts.";

            var spawnConvoyBtn = new NativeItem("~g~Deploy Full Motorcade (Uses Alpha)", "Spawns 3 armored SUVs beautifully spaced out behind you using Alpha Squad Config.");
            spawnConvoyBtn.Activated += (sender, e) => SpawnFullConvoy(3);
            operationsMenu.Add(spawnConvoyBtn);

            var spawnExtendedConvoyBtn = new NativeItem("~g~Deploy Massive Motorcade (Uses Alpha)", "Spawns 5 armored SUVs scaled safely apart.");
            spawnExtendedConvoyBtn.Activated += (sender, e) => SpawnFullConvoy(5);
            operationsMenu.Add(spawnExtendedConvoyBtn);
            
            var spawnMixedBtn = new NativeItem("~y~Deploy Mixed Motorcade (Alpha + Delta)", "Spawns a random mix of 6 vehicles (SUVs + Insurgent Turrets).");
            spawnMixedBtn.Activated += (sender, e) => SpawnMixedConvoy(6);
            operationsMenu.Add(spawnMixedBtn);
            
            var spawnCustomConvoyBtn = new NativeItem("~g~Deploy Custom Size Motorcade", "Specify the exact amount of SUVs to deploy.");
            spawnCustomConvoyBtn.Activated += (sender, e) => {
                string input = Game.GetUserInput(WindowTitle.EnterMessage20, "", 3);
                int amt = 3;
                if (int.TryParse(input, out amt)) SpawnFullConvoy(amt);
            };
            operationsMenu.Add(spawnCustomConvoyBtn);

            var spawnOutridersBtn = new NativeItem("~b~Deploy Police Outriders (Front)", "Spawns 2 police motorcycles perfectly staggered to lead your motorcade.");
            spawnOutridersBtn.Activated += (sender, e) => SpawnOutriders();
            operationsMenu.Add(spawnOutridersBtn);
            
            var spawnBoxBtn = new NativeItem("~p~Deploy Box Formation", "Spawns 4 SUVs surrounding you in a high-threat diamond/box escort.");
            spawnBoxBtn.Activated += (sender, e) => SpawnBoxFormation();
            operationsMenu.Add(spawnBoxBtn);
            
            var spawnTurretBtn = new NativeItem("~o~Deploy Heavy Turret Escort (1 Insurgent)", "Spawns an Insurgent Pick-Up Custom with a manned .50 cal gunner that stays on the roof.");
            spawnTurretBtn.Activated += (sender, e) => SpawnTurretEscort(1);
            operationsMenu.Add(spawnTurretBtn);

            var spawnDualTurretBtn = new NativeItem("~o~Deploy Heavy Turret Escort (2 Insurgents)", "Spawns 2 Insurgent Pick-Up Customs with manned .50 cal gunners.");
            spawnDualTurretBtn.Activated += (sender, e) => SpawnTurretEscort(2);
            operationsMenu.Add(spawnDualTurretBtn);
            
            var valkyrieBtn = new NativeItem("~y~Call Valkyrie Extraction", "Spawns a massive air extraction with 4 Valkyries and armored perimeter guards.");
            valkyrieBtn.Activated += (sender, e) => CallValkyrieExtraction();
            operationsMenu.Add(valkyrieBtn);

            _extractionMenu = new NativeMenu("FLIGHT DIRECTOR", "~b~SELECT EXTRACTION MODE");
            _pool.Add(_extractionMenu);

            var slowBtn = new NativeItem("~g~Scenic Route (Slow)", "Pilot flies normally to the waypoint.");
            slowBtn.Activated += (sender, e) => ExecuteExtractionRoute("SLOW");
            _extractionMenu.Add(slowBtn);

            var fastBtn = new NativeItem("~o~Evasive Route (Fast)", "Max throttle to the destination.");
            fastBtn.Activated += (sender, e) => ExecuteExtractionRoute("FAST");
            _extractionMenu.Add(fastBtn);

            var driveBtn = new NativeItem("~b~Take Controls (Drive)", "The pilot steps out, allowing you to fly.");
            driveBtn.Activated += (sender, e) => ExecuteExtractionRoute("DRIVE");
            _extractionMenu.Add(driveBtn);

            var tpBtn = new NativeItem("~p~Tactical Insertion (Teleport)", "Fade-to-black and instantly arrive at the waypoint.");
            tpBtn.Activated += (sender, e) => ExecuteExtractionRoute("TP");
            _extractionMenu.Add(tpBtn);

            NativeMenu settingsMenu = new NativeMenu("FIBEZ CONVOY", "~y~CONVOY SETTINGS");
            _pool.Add(settingsMenu);
            var setBtn = _mainMenu.AddSubMenu(settingsMenu);
            setBtn.Description = "Configure global settings, AI behavior, and lighting.";

            _strobeToggle = new NativeCheckboxItem("Flag & Strobe System", "Attaches flags and creates a synchronized flashing light pattern across the convoy.", _flagStrobes);
            settingsMenu.Add(_strobeToggle);

            _paradeToggle = new NativeCheckboxItem("Parade Mode (Slow Speed)", "Forces the motorcade to drive at elegant parade speeds (15mph).", _isParadeMode);
            settingsMenu.Add(_paradeToggle);

            _silentToggle = new NativeCheckboxItem("Silent Mode (No Sirens/Horns)", "If ON, emergency vehicle sirens and horns are permanently muted (lights still flash).", _silentMode);
            settingsMenu.Add(_silentToggle);

            _respawnToggle = new NativeCheckboxItem("Auto-Respawn Guards", "If enabled, dead bodyguards will automatically be replaced with fresh reinforcements teleporting in.", _autoRespawn);
            settingsMenu.Add(_respawnToggle);

            _godModeGuardsToggle = new NativeCheckboxItem("God Mode (Guards)", "Makes all bodyguards completely invincible.", _godModeGuards);
            settingsMenu.Add(_godModeGuardsToggle);

            _godModeVehiclesToggle = new NativeCheckboxItem("God Mode (Vehicles)", "Makes all motorcade vehicles indestructible.", _godModeVehicles);
            settingsMenu.Add(_godModeVehiclesToggle);

            _backupRandomToggle = new NativeCheckboxItem("Use Default Backup Vehicles", "If ON, backups will arrive in default random armored cars (Insurgents, Kurumas). If OFF, backups will spawn in exact copies of your configured fleet.", _backupRandomVehicles);
            settingsMenu.Add(_backupRandomToggle);

            var saveConfigItem = new NativeItem("Save Current Settings", "Saves the current toggle configurations to FibezConvoy.ini.");
            saveConfigItem.Activated += (sender, e) => SaveSettings();
            settingsMenu.Add(saveConfigItem);

            var globalVehItem = new NativeItem("Global Motorcade Vehicle: Alpha Default", "Type a custom addon name to change the primary vehicle used for Deploy Full Motorcade.");
            globalVehItem.Activated += (sender, e) => {
                string input = Game.GetUserInput(WindowTitle.EnterMessage20, "", 20);
                if (!string.IsNullOrWhiteSpace(input)) {
                    Model testM = new Model(input);
                    if (testM.IsValid) {
                        _configs[SquadType.Alpha].Vehicle = input;
                        globalVehItem.Title = "Global Motorcade Vehicle: " + input;
                        Notification.Show("~g~Global motorcade vehicle set to " + input, false);
                    } else {
                        Notification.Show("~r~Invalid addon car model: " + input, false);
                    }
                }
            };
            settingsMenu.Add(globalVehItem);

            var saveVehItem = new NativeItem("Save Current Car to Motorcade", "Sit inside any customized car and press this to clone its paint and mods for the convoy.");
            saveVehItem.Activated += (sender, e) => {
                Ped p = FibezConvoy.TruePlayerBody();
                if (p.IsInVehicle()) {
                    Vehicle v = p.CurrentVehicle;
                    CustomVehicleData data = new CustomVehicleData();
                    data.ModelHash = v.Model.Hash;
                    data.PrimaryColor = v.Mods.PrimaryColor;
                    data.SecondaryColor = v.Mods.SecondaryColor;
                    data.WindowTint = v.Mods.WindowTint;
                    _configs[SquadType.Alpha].CustomTemplate = data;
                    _configs[SquadType.Alpha].Vehicle = v.DisplayName;
                    Notification.Show("~g~Successfully saved custom " + v.DisplayName + " template to motorcade!", false);
                } else {
                    Notification.Show("~r~You must be sitting inside a vehicle to save it.", false);
                }
            };
            settingsMenu.Add(saveVehItem);

            foreach (SquadType sq in Enum.GetValues(typeof(SquadType)))
            {
                if (!_configs.ContainsKey(sq)) _configs[sq] = new SquadConfig { Model = peds[0], Weapon = weps[0], Vehicle = vehicleNames[0] };

                string sqName = sq == SquadType.Alpha ? "Secret Service (Blue)" : 
                                sq == SquadType.Bravo ? "FIB Strike Team (Green)" : 
                                sq == SquadType.Charlie ? "Ghost Patrol (Yellow)" : "Heavy Escort (Purple)";
                
                NativeMenu squadMenu = new NativeMenu("SQUAD CONFIG", "~b~" + sqName.ToUpper());
                _pool.Add(squadMenu);
                var sqBtn = _mainMenu.AddSubMenu(squadMenu);
                sqBtn.Description = "Configure the skins, weapons, and vehicles for this specific squad.";

                int pedIndex = 0;
                var pedItem = new NativeItem("Default Model: " + peds[pedIndex], "Press ENTER to cycle through preset guard skins.");
                pedItem.Activated += (sender, e) => {
                    pedIndex = (pedIndex + 1) % peds.Length;
                    pedItem.Title = "Default Model: " + peds[pedIndex];
                    _configs[sq].Model = peds[pedIndex];
                };

                int wepIndex = 0;
                var wepItem = new NativeItem("Default Weapon: " + weps[wepIndex], "Press ENTER to cycle through preset weapons.");
                wepItem.Activated += (sender, e) => {
                    wepIndex = (wepIndex + 1) % weps.Length;
                    wepItem.Title = "Default Weapon: " + weps[wepIndex];
                    _configs[sq].Weapon = weps[wepIndex];
                };

                int vehIndex = 0;
                var vehItem = new NativeItem("Default Vehicle: " + vehicleNames[vehIndex], "Press ENTER to cycle through preset vehicles.");
                vehItem.Activated += (sender, e) => {
                    vehIndex = (vehIndex + 1) % vehicleNames.Length;
                    vehItem.Title = "Default Vehicle: " + vehicleNames[vehIndex];
                    _configs[sq].Vehicle = vehicleNames[vehIndex];
                };

                var customVehItem = new NativeItem("Type Custom Add-on Vehicle", "Press ENTER to manually type the spawn name of an addon car.");
                customVehItem.Activated += (sender, e) => {
                    string input = Game.GetUserInput(WindowTitle.EnterMessage20, "", 20);
                    if (!string.IsNullOrWhiteSpace(input)) {
                        Model testM = new Model(input);
                        if (testM.IsValid) {
                            _configs[sq].Vehicle = input;
                            vehItem.Title = "Default Vehicle: " + input;
                            Notification.Show("~g~Squad vehicle set to " + input, false);
                        } else {
                            Notification.Show("~r~Invalid addon car model: " + input, false);
                        }
                    }
                };

                squadMenu.Add(pedItem);
                squadMenu.Add(wepItem);
                squadMenu.Add(vehItem);
                squadMenu.Add(customVehItem);

                var spawnSoldier = new NativeItem("Deploy Agents", "Specify how many units to deploy to this squad on foot.");
                spawnSoldier.Activated += (s, e) => {
                    string input = Game.GetUserInput(WindowTitle.EnterMessage20, "1", 2);
                    int amount;
                    if (int.TryParse(input, out amount) && amount > 0) {
                        for (int i = 0; i < amount; i++) SpawnSoldier(sq, true, false);
                    }
                };
                squadMenu.Add(spawnSoldier);

                var spawnVeh = new NativeItem("Deploy Squad Vehicle", "Specify how many empty vehicles to spawn for this squad.");
                spawnVeh.Activated += (s, e) => {
                    string input = Game.GetUserInput(WindowTitle.EnterMessage20, "1", 2);
                    int amount;
                    if (int.TryParse(input, out amount) && amount > 0) {
                        for (int i = 0; i < amount; i++) {
                            Vector3 sPos = FibezConvoy.TruePlayerBody().Position + FibezConvoy.TruePlayerBody().ForwardVector * (-30.0f - (i * 15.0f));
                            Vehicle v = SpawnVehicleAtCoords(_configs[sq].Vehicle, sPos, FibezConvoy.TruePlayerBody().Heading, true, _configs[sq].CustomTemplate);
                            if (v != null) _spawnedVehicles.Add(v);
                        }
                    }
                };
                squadMenu.Add(spawnVeh);

                var mountVipBtn = new NativeItem("Mount VIP Vehicle", "Commands agents from this squad to enter your current vehicle.");
                mountVipBtn.Activated += (s, e) => {
                    Ped p = FibezConvoy.TruePlayerBody();
                    if (p.IsInVehicle()) {
                        Vehicle v = p.CurrentVehicle;
                        int maxSeats = v.PassengerCapacity;
                        int usedSeats = 0;
                        for (int i = 0; i < maxSeats; i++) {
                            if (!v.IsSeatFree((VehicleSeat)i)) usedSeats++;
                        }
                        int freeSeats = maxSeats - usedSeats;
                        
                        if (freeSeats > 0) {
                            List<Soldier> candidates = new List<Soldier>();
                            foreach (Soldier sol in _army) {
                                if (sol.Squad == sq && sol.Entity != null && sol.Entity.Exists() && !sol.Entity.IsDead && !sol.IsDriver && !sol.IsGunner) {
                                    if (!sol.Entity.IsInVehicle(v)) {
                                        candidates.Add(sol);
                                    }
                                }
                            }
                            
                            candidates.Sort((a, b) => a.Entity.Position.DistanceToSquared(p.Position).CompareTo(b.Entity.Position.DistanceToSquared(p.Position)));
                            
                            int count = Math.Min(freeSeats, candidates.Count);
                            for (int i = 0; i < count; i++) {
                                candidates[i].AllowedInVipCar = true;
                            }
                            
                            for (int i = count; i < candidates.Count; i++) {
                                candidates[i].AllowedInVipCar = false;
                            }
                            
                            Notification.Show(string.Format("~g~Commanding {0} guards to mount up with VIP.", count), false);
                        } else {
                            Notification.Show("~r~VIP vehicle is full.", false);
                        }
                    } else {
                        Notification.Show("~r~You must be in a vehicle to command guards to enter it.", false);
                    }
                };
                squadMenu.Add(mountVipBtn);

                var delBtn = new NativeItem("~r~Disband Squad", "Remove all troops in this squad.");
                delBtn.Activated += (s, e) => {
                    int count = 0;
                    for (int i = _army.Count - 1; i >= 0; i--) {
                        if (_army[i].Squad == sq) {
                            if (_army[i].Entity.Exists()) _army[i].Entity.Delete();
                            _army.RemoveAt(i);
                            count++;
                        }
                    }
                    Notification.Show(string.Format("Removed {0} agents from {1}.", count, sqName), false);
                };
                squadMenu.Add(delBtn);
            }

            var limoBtn = new NativeItem("~w~Spawn Presidential Limo", "Spawns a Cognoscenti stretch limo with 2 flanking escort SUVs.");
            limoBtn.Activated += (sender, e) => SpawnPresidentialLimo();
            _mainMenu.Add(limoBtn);

            var ambBtn = new NativeItem("~r~Deploy Armored Ambulance", "Spawns an ambulance trailing the motorcade. Automatically medevacs you at low health.");
            ambBtn.Activated += (sender, e) => SpawnArmoredAmbulance();
            _mainMenu.Add(ambBtn);

            var airBtn = new NativeItem("~y~Call Air Overwatch", "Spawns a heavily armored Valkyrie gunship to provide aerial protection and fire on threats.");
            airBtn.Activated += (sender, e) => CallAirSupport();
            _mainMenu.Add(airBtn);

            var disbandExtBtn = new NativeItem("~o~Disband Extraction Team", "Dismisses the extraction LZ team and aborts any active flights.");
            disbandExtBtn.Activated += (sender, e) => {
                if (IsExtractingValkyrie) {
                    Notification.Show("~o~Extraction operation aborted manually.", false);
                }
                DisbandExtractionTeam();
            };
            _mainMenu.Add(disbandExtBtn);

            var disbandBtn = new NativeItem("~r~Disband Entire Operation", "Deletes all active squads, convoys, and vehicles instantly.");
            disbandBtn.Activated += (sender, e) => DisbandAll();
            _mainMenu.Add(disbandBtn);
        }

        private Vector3 GetMotorcadeTailPosition(float defaultOffset)
        {
            Ped p = FibezConvoy.TruePlayerBody();
            Vector3 tailPos = p.Position + p.ForwardVector * defaultOffset;
            if (_spawnedVehicles.Count > 0) {
                for (int i = _spawnedVehicles.Count - 1; i >= 0; i--) {
                    Vehicle v = _spawnedVehicles[i];
                    if (v != null && v.Exists() && !v.Model.IsHelicopter) {
                        return v.Position - v.ForwardVector * 12.0f;
                    }
                }
            }
            return tailPos;
        }

        private void SpawnFullConvoy(int amount)
        {
            Ped p = FibezConvoy.TruePlayerBody();
            SquadConfig config = _configs[SquadType.Alpha];
            for (int i = 0; i < amount; i++) {
                Vector3 spawnPos = GetMotorcadeTailPosition(-12.0f);
                float spawnHeading = p.Heading;
                if (_spawnedVehicles.Count > 0) {
                    Vehicle lastV = _spawnedVehicles[_spawnedVehicles.Count - 1];
                    if (lastV != null && lastV.Exists()) spawnHeading = lastV.Heading;
                }
                Vehicle v = SpawnVehicleAtCoords(config.Vehicle, spawnPos, spawnHeading, true, config.CustomTemplate);
                if (v != null) {
                    for (int seat = -1; seat <= 10; seat++) {
                        if (seat == -1 || v.IsSeatFree((VehicleSeat)seat)) {
                            WeaponHash wHash = WeaponHash.SpecialCarbine;
                            Enum.TryParse(config.Weapon, out wHash);
                            SpawnSoldierToVehicle(SquadType.Alpha, v, (VehicleSeat)seat, config.Model, wHash);
                        }
                    }
                }
            }
            Notification.Show("~g~FibezConvoy: Motorcade Deployed.", false);
        }

        private void SpawnMixedConvoy(int amount)
        {
            Ped p = FibezConvoy.TruePlayerBody();
            SquadConfig alphaConfig = _configs[SquadType.Alpha];
            SquadConfig deltaConfig = _configs[SquadType.Delta];
            
            for (int i = 0; i < amount; i++) {
                Vector3 spawnPos = GetMotorcadeTailPosition(-15.0f);
                float spawnHeading = p.Heading;
                if (_spawnedVehicles.Count > 0) {
                    Vehicle lastV = _spawnedVehicles[_spawnedVehicles.Count - 1];
                    if (lastV != null && lastV.Exists()) spawnHeading = lastV.Heading;
                }
                
                // Randomize between Alpha (SUV) and Delta (Insurgent)
                bool isInsurgent = RNG.Next(0, 100) > 60; // 40% chance for insurgent
                SquadType sq = isInsurgent ? SquadType.Delta : SquadType.Alpha;
                SquadConfig cfg = isInsurgent ? deltaConfig : alphaConfig;
                string vModel = isInsurgent ? "insurgent3" : cfg.Vehicle;
                CustomVehicleData template = isInsurgent ? null : alphaConfig.CustomTemplate;

                Vehicle v = SpawnVehicleAtCoords(vModel, spawnPos, spawnHeading, true, template);
                if (v != null) {
                    WeaponHash wHash = WeaponHash.SpecialCarbine;
                    Enum.TryParse(cfg.Weapon, out wHash);
                    
                    SpawnSoldierToVehicle(sq, v, VehicleSeat.Driver, cfg.Model, wHash);
                    SpawnSoldierToVehicle(sq, v, VehicleSeat.Passenger, cfg.Model, wHash);
                    if (isInsurgent) {
                        for (int sIdx = 1; sIdx <= 10; sIdx++) {
                            VehicleSeat s = (VehicleSeat)sIdx;
                            if (v.IsSeatFree(s)) {
                                SpawnSoldierToVehicle(sq, v, s, cfg.Model, wHash);
                            }
                        }
                    } else {
                        SpawnSoldierToVehicle(sq, v, VehicleSeat.LeftRear, cfg.Model, wHash);
                        SpawnSoldierToVehicle(sq, v, VehicleSeat.RightRear, cfg.Model, wHash);
                    }
                }
            }
            Notification.Show("~y~FibezConvoy: Mixed Motorcade Deployed.", false);
        }

        private void SpawnOutriders()
        {
            Ped p = FibezConvoy.TruePlayerBody();
            SquadConfig config = _configs[SquadType.Charlie];
            int existingVehicles = _spawnedVehicles.Count;
            for (int i = 0; i < 2; i++) {
                int rank = existingVehicles + i;
                Vector3 spawnPos = p.Position + p.ForwardVector * (15.0f + (rank * 5.0f)) + p.RightVector * (i == 0 ? -4.5f : 4.5f);
                Vehicle v = SpawnVehicleAtCoords("POLICEB", spawnPos, p.Heading, true, null);
                if (v != null) {
                    WeaponHash wHash = WeaponHash.Pistol;
                    Enum.TryParse(config.Weapon, out wHash);
                    Ped g = SpawnSoldierToVehicle(SquadType.Charlie, v, VehicleSeat.Driver, config.Model, wHash);
                    if (g != null) {
                        Function.Call(Hash.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE, g, 1);
                        Function.Call(Hash.SET_DRIVER_ABILITY, g, 1.0f);
                        Function.Call(Hash.SET_DRIVER_AGGRESSIVENESS, g, 1.0f);
                    }
                }
            }
            Notification.Show("~b~Police Vanguard Outriders Deployed.", false);
        }

        private void SpawnBoxFormation()
        {
            Ped p = FibezConvoy.TruePlayerBody();
            SquadConfig config = _configs[SquadType.Alpha];
            
            WeaponHash wHash = WeaponHash.SpecialCarbine;
            Enum.TryParse(config.Weapon, out wHash);

            Action<Vector3> spawnPosSquad = (pos) => {
                Vehicle v = SpawnVehicleAtCoords(config.Vehicle, pos, p.Heading, true, config.CustomTemplate);
                if (v != null) {
                    for (int seat = -1; seat <= 10; seat++) {
                        if (seat == -1 || v.IsSeatFree((VehicleSeat)seat)) {
                            SpawnSoldierToVehicle(SquadType.Alpha, v, (VehicleSeat)seat, config.Model, wHash);
                        }
                    }
                }
            };

            spawnPosSquad(p.Position + p.ForwardVector * 20.0f);
            spawnPosSquad(p.Position + p.ForwardVector * -20.0f);
            spawnPosSquad(p.Position + p.RightVector * -12.0f);
            spawnPosSquad(p.Position + p.RightVector * 12.0f);

            Notification.Show("~p~High-Threat Box Formation Deployed.", false);
        }
        
        private void SpawnTurretEscort(int amount)
        {
            Ped p = FibezConvoy.TruePlayerBody();
            SquadConfig config = _configs[SquadType.Delta];
            WeaponHash wHash = WeaponHash.CombatMG;
            Enum.TryParse(config.Weapon, out wHash);

            int existingVehicles = _spawnedVehicles.Count;
            for (int i = 0; i < amount; i++) {
                int rank = existingVehicles + i;
                Vector3 spawnPos = p.Position + p.ForwardVector * (-12.0f - (rank * 10.0f));
                string turretModel = config.Vehicle;
                if (turretModel.ToLower() == "insurgent") turretModel = "insurgent3"; // Force turret model!
                Vehicle v = SpawnVehicleAtCoords(turretModel, spawnPos, p.Heading, true, config.CustomTemplate);
                if (v != null) {
                    SpawnSoldierToVehicle(SquadType.Delta, v, VehicleSeat.Driver, config.Model, wHash);
                    
                    // Loop through all passenger seats (0 to 10) to completely pack the Insurgent with soldiers!
                    for (int sIdx = 0; sIdx <= 10; sIdx++) {
                        VehicleSeat seat = (VehicleSeat)sIdx;
                        if (v.IsSeatFree(seat)) {
                            SpawnSoldierToVehicle(SquadType.Delta, v, seat, config.Model, wHash);
                        }
                    }
                }
            }
            Notification.Show("~o~Heavy Turret Escort Deployed.", false);
        }

        private Ped SpawnSoldierToVehicle(SquadType targetSquad, Vehicle v, VehicleSeat seat, string modelName, WeaponHash wep)
        {
            if (seat != VehicleSeat.Driver) {
                int r = RNG.Next(0, 4);
                if (r == 0) targetSquad = SquadType.Alpha;
                else if (r == 1) targetSquad = SquadType.Bravo;
                else if (r == 2) targetSquad = SquadType.Charlie;
                else if (r == 3) targetSquad = SquadType.Delta;
            }
            
            Model m = new Model(modelName); m.Request(5000);
            Ped g = v.CreatePedOnSeat(seat, m);
            if (g != null)
            {
                // Do not forcefully equip personal weapons right away. 
                // If they are in a turret, they need empty hands to grab the turret handles!
                // If they are on a side rail, they will automatically draw their weapon when they enter combat anyway.
                g.Weapons.Give(wep, 9999, false, true);
                g.Weapons.Give(WeaponHash.MicroSMG, 9999, false, true);
                g.Weapons.Give(WeaponHash.APPistol, 9999, false, true);
                g.Armor = 100; g.Accuracy = 100;
                g.IsPersistent = true;
                g.BlockPermanentEvents = true; // Prevents them from dropping tasks when hearing gunshots or horns!
                Function.Call(Hash.SET_PED_KEEP_TASK, g, true); // Forces GTA to keep the task in memory even if it fails briefly
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, g, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, g, false, false);
                
                // Identify True Gunners vs Side Rail Passengers
                // The insurgent3 (Insurgent Pick-Up Custom) has side rails on ExtraSeat1-4, and the Turret on ExtraSeat5!
                bool isGunner = false;
                if (v.Model.Hash == Game.GenerateHash("insurgent3") || v.Model.Hash == Game.GenerateHash("insurgent2")) {
                    isGunner = seat == VehicleSeat.ExtraSeat5;
                } else if (v.Model.Hash == Game.GenerateHash("halftrack")) {
                    isGunner = seat == VehicleSeat.ExtraSeat1 || seat == VehicleSeat.ExtraSeat2;
                } else if (v.Model.Hash == Game.GenerateHash("technical") || v.Model.Hash == Game.GenerateHash("technical2") || v.Model.Hash == Game.GenerateHash("technical3")) {
                    isGunner = seat == VehicleSeat.ExtraSeat1;
                } else if (v.Model.Hash == Game.GenerateHash("menacer") || v.Model.Hash == Game.GenerateHash("caracara") || v.Model.Hash == Game.GenerateHash("barrage")) {
                    isGunner = seat >= VehicleSeat.ExtraSeat1; // All these have multiple turrets/guns
                } else {
                    // For custom addon vehicles: If the vehicle natively has weapons, assume ExtraSeat1 and above are turrets!
                    // But explicitly ignore FBI2 and Granger, as their ExtraSeats are just external side-rails (not turrets).
                    if (v.Model.Hash == Game.GenerateHash("fbi2") || v.Model.Hash == Game.GenerateHash("granger")) {
                        isGunner = false;
                    } else if (Function.Call<bool>(Hash.DOES_VEHICLE_HAVE_WEAPONS, v)) {
                        isGunner = seat >= VehicleSeat.ExtraSeat1;
                    } else {
                        // Default fallback
                        isGunner = seat >= VehicleSeat.ExtraSeat5; 
                    }
                }

                if (isGunner) {
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 3, false); // Don't leave vehicle
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 292, true); // Prevent abandoning vehicle
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 5, true);  // Can fight armed peds
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 46, true); // Always fight
                    
                    g.Accuracy = 100;
                    Function.Call(Hash.SET_PED_COMBAT_ABILITY, g, 2); // 2 = Professional Combat AI (Extreme Accuracy)
                    // Lower shoot rate (from 1000 to 200) naturally forces the AI to shoot in bursts without crashing the engine!
                    Function.Call(Hash.SET_PED_SHOOT_RATE, g, 200);
                    Function.Call(Hash.SET_PED_SEEING_RANGE, g, 1500.0f);
                    g.Task.FightAgainstHatedTargets(1500.0f);
                } else {
                    Function.Call(Hash.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE, g, 1);
                    // Allow inside passengers to aggressively perform drive-by shootings
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 2, true); 
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 5, true);  
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 46, true); 
                }
                
                Soldier sol = new Soldier(g, targetSquad, seat == VehicleSeat.Driver, isGunner, v, seat);
                sol.IsRecalled = true; 
                _army.Add(sol);
                
                // CRITICAL FIX: Make sure drivers are perfect so they don't understeer into buildings!
                if (seat == VehicleSeat.Driver) {
                    Function.Call(Hash.SET_DRIVER_ABILITY, g, 1.0f);
                    Function.Call(Hash.SET_DRIVER_AGGRESSIVENESS, g, 1.0f);
                }
            }
            return g;
        }

        private void SpawnPresidentialLimo()
        {
            Ped p = FibezConvoy.TruePlayerBody();
            Model lm = new Model("cognoscenti2"); lm.Request(5000);
            _presLimo = World.CreateVehicle(lm, p.Position + p.ForwardVector * 8f, p.Heading);
            if (_presLimo != null) {
                _presLimo.PlaceOnGround();
                _presLimo.Mods.PrimaryColor = VehicleColor.MetallicBlack;
                _presLimo.IsSirenActive = false;
                _presLimo.CanTiresBurst = false;
                _presLimo.EnginePowerMultiplier = 15f;
                Blip lb = _presLimo.AddBlip(); lb.Sprite = BlipSprite.PersonalVehicleCar; lb.Color = BlipColor.White; lb.Name = "Presidential Limo";
                _spawnedVehicles.Add(_presLimo);

                SquadConfig config = _configs[SquadType.Alpha];
                WeaponHash wHash = WeaponHash.SpecialCarbine;
                Enum.TryParse(config.Weapon, out wHash);

                Vehicle vL = SpawnVehicleAtCoords(config.Vehicle, p.Position + p.ForwardVector * -15f + p.RightVector * -6f, p.Heading, true, config.CustomTemplate);
                Vehicle vR = SpawnVehicleAtCoords(config.Vehicle, p.Position + p.ForwardVector * -15f + p.RightVector *  6f, p.Heading, true, config.CustomTemplate);
                
                if (vL != null) {
                    for (int s2 = -1; s2 < 3; s2++) {
                        Ped g = SpawnSoldierToVehicle(SquadType.Alpha, vL, (VehicleSeat)s2, config.Model, wHash);
                        if (g != null && s2 == -1) {
                            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 3, false);
                            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 2, true);
                        }
                    }
                }
                if (vR != null) {
                    for (int s2 = -1; s2 < 3; s2++) {
                        Ped g = SpawnSoldierToVehicle(SquadType.Alpha, vR, (VehicleSeat)s2, config.Model, wHash);
                        if (g != null && s2 == -1) {
                            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 3, false);
                            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 2, true);
                        }
                    }
                }
                Notification.Show("~w~Presidential Limo deployed. Get in!", false);
            }
        }

        private void SpawnArmoredAmbulance()
        {
            Ped p = FibezConvoy.TruePlayerBody();
            Model am = new Model("ambulance"); am.Request(5000);
            _armedAmbulance = SpawnVehicleAtCoords("ambulance", p.Position + p.ForwardVector * -35f, p.Heading, true, null);
            if (_armedAmbulance != null) {
                _armedAmbulance.Mods.PrimaryColor = VehicleColor.MetallicBlack;
                _armedAmbulance.IsSirenActive = true;
                _armedAmbulance.CanTiresBurst = false;
                _spawnedVehicles.Add(_armedAmbulance);
                Model dm = new Model(PedHash.Paramedic01SMM); dm.Request(5000);
                _ambDriver = _armedAmbulance.CreatePedOnSeat(VehicleSeat.Driver, dm);
                if (_ambDriver != null) {
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, _ambDriver, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, _ambDriver, false, false);
                    _ambDriver.BlockPermanentEvents = true;
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, _ambDriver, 3, false);
                    Entity target = (Entity)p.CurrentVehicle ?? p;
                    Function.Call(Hash.TASK_VEHICLE_ESCORT, _ambDriver, _armedAmbulance, target, -1, 20.0f, 1074528293, 30.0f, -1, 30.0f);
                }
                Notification.Show("~r~Armored Ambulance trailing motorcade.", false);
            }
        }

        private void UpdateAirSupport()
        {
            Ped p = FibezConvoy.TruePlayerBody();
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;

            // Prevent Valkyrie explosive cannon from blowing up the player!
            if (now - _lastGunnerCheck > 500) {
                _lastGunnerCheck = now;
                bool dangerClose = false;
                bool anyAlive = false;
                Ped[] nearPeds = World.GetNearbyPeds(p.Position, 250.0f);
                
                List<Ped> enemies = new List<Ped>();
                List<Ped> friendlies = new List<Ped>();
                foreach (Ped e in nearPeds) {
                    if (e != null && e.Exists() && e.IsAlive && e != p) {
                        int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p, e);
                        if (rel >= 4) { 
                            enemies.Add(e);
                        } else if (rel <= 2) {
                            friendlies.Add(e);
                        }
                    }
                }
                
                if (enemies.Count > 0) {
                    anyAlive = true;
                    foreach (Ped enemy in enemies) {
                        if (enemy.Position.DistanceTo(p.Position) < 25.0f) {
                            dangerClose = true;
                            break;
                        }
                        foreach (Ped friendly in friendlies) {
                            if (enemy.Position.DistanceTo(friendly.Position) < 20.0f) {
                                dangerClose = true;
                                break;
                            }
                        }
                        if (dangerClose) break;
                    }
                }
                
                Action<Vehicle> restrictGunner = (heli) => {
                    if (heli != null && heli.Exists()) {
                        Ped frontGunner = heli.GetPedOnSeat(VehicleSeat.Passenger);
                        if (frontGunner != null && frontGunner.Exists() && frontGunner.IsAlive) {
                            if (!anyAlive) {
                                Function.Call(Hash.SET_PED_SHOOT_RATE, frontGunner, 0); // Immediately stop shooting if no enemies are alive
                            } else if (dangerClose) {
                                // Suspend firing immediately without clearing tasks
                                Function.Call(Hash.SET_PED_SHOOT_RATE, frontGunner, 0);
                                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, frontGunner, 46, false);
                            } else {
                                // Resume firing but VERY SLOW and ACCURATE so they don't spam explosive rounds!
                                frontGunner.Accuracy = 100; 
                                Function.Call(Hash.SET_PED_SHOOT_RATE, frontGunner, 20); // Very low fire rate
                                frontGunner.FiringPattern = FiringPattern.SingleShot;
                                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, frontGunner, 46, true);
                            }
                        }
                        
                        // Force side miniguns to ALWAYS shoot rapidly and accurately!
                        Action<Ped> boostMinigun = (g) => {
                            if (g != null && g.Exists() && g.IsAlive) {
                                if (!anyAlive) {
                                    Function.Call(Hash.SET_PED_SHOOT_RATE, g, 0); // Stop shooting dead bodies
                                } else {
                                    g.Accuracy = 100;
                                    Function.Call(Hash.SET_PED_SHOOT_RATE, g, 1000); // Max fire rate
                                    g.FiringPattern = FiringPattern.FullAuto;
                                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 46, true);
                                }
                            }
                        };
                        boostMinigun(heli.GetPedOnSeat(VehicleSeat.LeftRear));
                        boostMinigun(heli.GetPedOnSeat(VehicleSeat.RightRear));
                    }
                };
                
                foreach (var heli in _airSupports) restrictGunner(heli);
                foreach (var heli in _escortHelis) restrictGunner(heli);
                if (_extractionHeli != null && _extractionHeli.Exists()) restrictGunner(_extractionHeli);
            }
            if (now - _lastAirSupportReissue > 5000) {
                Entity target = (p.IsInVehicle()) ? (Entity)p.CurrentVehicle : (Entity)p;
                
                for (int i = _airSupports.Count - 1; i >= 0; i--) {
                    Vehicle v = _airSupports[i];
                    if (v != null && v.Exists() && v.IsDead && v.AttachedBlip != null && v.AttachedBlip.Exists()) {
                        v.AttachedBlip.Delete();
                    }
                    if (v == null || !v.Exists() || v.IsDead || _airPilots[i] == null || !_airPilots[i].Exists() || _airPilots[i].IsDead) {
                        _airSupports.RemoveAt(i);
                        _airPilots.RemoveAt(i);
                        continue;
                    }
                    float staggerX = (i % 2 == 0) ? -15.0f * i : 15.0f * i;
                    float staggerY = -25.0f - (i * 15.0f);
                    float height = 30.0f + (i * 10.0f);
                    
                    Vehicle enemyHeli = GetClosestEnemyHeli(p, _airSupports[i]);
                    if (enemyHeli != null) {
                        // Dogfight tactic: Stay with the player, but fly 50m higher to give gunners a top-down angle on the enemy heli!
                        Function.Call(Hash.TASK_HELI_CHASE, _airPilots[i], target, staggerX, staggerY, height + 50.0f);
                    } else {
                        Function.Call(Hash.TASK_HELI_CHASE, _airPilots[i], target, staggerX, staggerY, height);
                    }
                }
                
                for (int i = _escortHelis.Count - 1; i >= 0; i--) {
                    Vehicle eh = _escortHelis[i];
                    if (eh != null && eh.Exists() && eh.IsDead && eh.AttachedBlip != null && eh.AttachedBlip.Exists()) {
                        eh.AttachedBlip.Delete();
                    }
                    if (eh == null || !eh.Exists() || eh.IsDead) {
                        _escortHelis.RemoveAt(i);
                        continue;
                    }
                    if (eh.Driver != null && eh.Driver.Exists()) {
                        float height = 40.0f + (i * 20.0f);
                        float staggerY = -25.0f - (i * 20.0f);
                        
                        eh.EnginePowerMultiplier = 2.0f; // Give extra power
                        
                        Vehicle enemyHeli = GetClosestEnemyHeli(p, eh);
                        if (enemyHeli != null) {
                            // Dogfight tactic: Stay with the player, but fly 50m higher!
                            Function.Call(Hash.TASK_HELI_CHASE, eh.Driver, target, 0.0f, staggerY, height + 50.0f);
                        } else if (eh.Position.DistanceTo(target.Position) > 150.0f) {
                            // Aggressively catch up using high-speed direct flight
                            Function.Call(Hash.TASK_HELI_MISSION, eh.Driver, eh, 0, 0, target.Position.X, target.Position.Y, target.Position.Z + height, 4, 80.0f, 20.0f, -1.0f, -1, -1, -1, 32);
                        } else {
                            // Settle into a nice formation chase
                            Function.Call(Hash.TASK_HELI_CHASE, eh.Driver, target, 0.0f, staggerY, height);
                        }
                    }
                }
                _lastAirSupportReissue = now;
            }
        }

        private Vehicle GetClosestEnemyHeli(Ped player, Vehicle myHeli)
        {
            Vehicle enemyHeli = null;
            float closestDist = 800.0f;
            foreach (Vehicle v in World.GetAllVehicles()) {
                if (v != null && v.Exists() && v.IsAlive && v.Model.IsHelicopter && v != myHeli && v != player.CurrentVehicle) {
                    if (v.Driver != null && v.Driver.Exists() && v.Driver.IsAlive) {
                        if (v.Driver.RelationshipGroup == _relGroup) continue;

                        int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, v.Driver, player);
                        if (rel == 4 || rel == 5 || v.Driver.IsInCombatAgainst(player)) {
                            float dist = v.Position.DistanceTo(player.Position);
                            if (dist < closestDist) {
                                closestDist = dist;
                                enemyHeli = v;
                            }
                        }
                    }
                }
            }
            return enemyHeli;
        }

        private void UpdateNativeEscort()
        {
            Ped p = FibezConvoy.TruePlayerBody();
            
            // Ghost Motorcade System
            if (_pendingStashMotorcade) {
                if (p.IsInVehicle() && _spawnedVehicles.Count > 0) {
                    if (p.Position.DistanceTo(_spawnedVehicles[0].Position) > 60.0f) {
                        StashMotorcade();
                        _pendingStashMotorcade = false;
                    }
                }
            }

            if (_motorcadeStashed && IsExtractingValkyrie) {
                Vector2 pPos2D = new Vector2(p.Position.X, p.Position.Y);
                Vector2 wp2D = new Vector2(_extractionWaypoint.X, _extractionWaypoint.Y);
                if (pPos2D.DistanceTo(wp2D) < 150.0f) {
                    DeployMotorcade(_extractionWaypoint);
                }
            }
            
            if (_motorcadeStashed || _pendingStashMotorcade) return; // Suspend native escort CPU logic while stashed!
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;

            if (!p.IsInVehicle()) {
                // Valet Mode: If player is on foot and vehicles are left behind, drive them to the player and park nearby!
                for (int i = 0; i < _spawnedVehicles.Count; i++) {
                    Vehicle v = _spawnedVehicles[i];
                    if (v == null || !v.Exists() || v.IsDead || v.Driver == null || !v.Driver.Exists() || v.Driver.IsDead) continue;
                    
                    if (!_lastEscortReissue.ContainsKey(v)) _lastEscortReissue[v] = 0;
                    
                    float distToPlayer = v.Position.DistanceTo(p.Position);
                    
                    // If they are more than 40 meters away, drive to the player and park within a 20-30 meter radius!
                    if (distToPlayer > 40.0f && now - _lastEscortReissue[v] > 3000) {
                        float stopRadius = 20.0f + (i * 5.0f); // 20m, 25m, 30m...
                        Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, v.Driver, v, p.Position.X, p.Position.Y, p.Position.Z, 20.0f, 0, v.Model.Hash, 2883621, stopRadius, true);
                        _lastEscortReissue[v] = now;
                        FibezConvoy.CurrentEscortMode.Remove(v); // Reset escort mode so they re-engage properly later
                    }
                }
                return;
            }
            
            Vehicle leader = p.CurrentVehicle;
            
            if (leader.Speed < 0.2f) {
                if (_playerStoppedTick == 0) _playerStoppedTick = now;
            } else {
                _playerStoppedTick = 0;
            }
            
            if (leader.Model.IsHelicopter || leader.Model.IsPlane) {
                // Helicopter Evacuation AI: Drive natively to the Waypoint (Landing Zone) or underneath the helicopter
                for (int i = 0; i < _spawnedVehicles.Count; i++) {
                    Vehicle v = _spawnedVehicles[i];
                    if (v == null || !v.Exists() || v.IsDead || v.Driver == null || !v.Driver.Exists() || v.Driver.IsDead) continue;
                    
                    if (!_lastEscortReissue.ContainsKey(v)) _lastEscortReissue[v] = 0;
                    
                    if (now - _lastEscortReissue[v] > 2000) {
                        Vector3 targetPos = leader.Position;
                        if (Game.IsWaypointActive) targetPos = World.WaypointPosition;
                        
                        Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, v.Driver, v, targetPos.X, targetPos.Y, targetPos.Z, 30.0f, 0, v.Model.Hash, 2883621, 15.0f, true);
                        _lastEscortReissue[v] = now;
                        FibezConvoy.CurrentEscortMode.Remove(v); // CRITICAL: Force native escort reissue if player switches from helicopter back to car!
                    }
                }
                return;
            }
            
            // Dynamic Motorcade Reordering: If a vehicle teleports or overtakes significantly, swap their rank!
            // We disable this during Leapfrog/Tactical Roadblock, otherwise the roadblock vehicles will be "passed" and try to drive backward!
            if (!(_leapfrogActive && (now - _leapfrogTime < 15000))) {
                // We use a simple bubble sort pass because the list is small and we want hysteresis.
                for (int i = 0; i < _spawnedVehicles.Count - 1; i++) {
                    Vehicle vA = _spawnedVehicles[i];
                    Vehicle vB = _spawnedVehicles[i + 1];
                    if (vA != null && vA.Exists() && vB != null && vB.Exists()) {
                        float distA = vA.Position.DistanceTo(p.Position);
                        float distB = vB.Position.DistanceTo(p.Position);
                        
                        // If the vehicle BEHIND is actually 20+ meters CLOSER to the VIP, swap them!
                        // The 20m threshold prevents rapid swapping when driving side-by-side.
                        if (distB < distA - 20.0f) {
                            _spawnedVehicles[i] = vB;
                            _spawnedVehicles[i + 1] = vA;
                            
                            // Force them to clear tasks and get a new follow target
                            if (vA.Driver != null && vA.Driver.Exists()) {
                                vA.Driver.Task.ClearAll();
                                FibezConvoy.CurrentEscortMode.Remove(vA);
                            }
                            if (vB.Driver != null && vB.Driver.Exists()) {
                                vB.Driver.Task.ClearAll();
                                FibezConvoy.CurrentEscortMode.Remove(vB);
                            }
                        }
                    }
                }
            }
            
            for (int i = 0; i < _spawnedVehicles.Count; i++) {
                Vehicle v = _spawnedVehicles[i];
                if (v == null || !v.Exists() || v.IsDead || v.Driver == null || !v.Driver.Exists() || v.Driver.IsDead) continue;
                
                if (v == leader || v.Driver == p) continue; // If the player takes over a motorcade vehicle, treat IT as the new VIP car!
                
                if (FibezConvoy.CurrentMountState == MountState.ForceDismount) continue; // Stops reissuing driving tasks so Soldiers can dismount
                
                // Protect Leapfrog / Tactical Roadblock tasks from being cancelled!
                if (_leapfrogActive && (now - _leapfrogTime < 15000) && i < 2) {
                    v.MaxSpeed = 500.0f; // Unlock physical speed cap so they can actually sprint!
                    continue;
                }

                if (!_lastEscortReissue.ContainsKey(v)) _lastEscortReissue[v] = 0;
                
                bool waitingForGuards = false;
                foreach (Soldier s in _army) {
                    if (s.AssignedVehicle == v && s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && !s.IsDriver) {
                        if (!s.Entity.IsInVehicle(v)) {
                            waitingForGuards = true;
                            break;
                        }
                    }
                }

                if (waitingForGuards) {
                    if (now - _lastEscortReissue[v] > 1000) {
                        v.MaxSpeed = 0.0f;
                        v.Driver.Task.ClearAll(); 
                        _lastEscortReissue[v] = now;
                        FibezConvoy.CurrentEscortMode.Remove(v);
                    }
                    continue; 
                }
                
                // Use the leader's speed instead of followTarget's speed. 
                // This completely eliminates the "slinky effect" because ALL vehicles accelerate the exact millisecond the VIP accelerates!
                float targetSpeed = leader.Speed;

                // Daisy-chaining creates the perfect visual line! 
                Vehicle followTarget = i == 0 ? leader : _spawnedVehicles[i - 1];
                float dynamicFollowDist = 6.0f + (targetSpeed * 0.2f); // Tighter distance behind the car in front
                int escortMode = -1; // -1 works beautifully with daisy-chaining!

                if (FibezConvoy.CurrentFormation == FormationType.Swarm) {
                    if (_playerStoppedTick > 0 && (now - _playerStoppedTick) > 8000) {
                        // Stopped for 8 seconds: Form a protective U-shape around the player, leaving the front wide open!
                        Vector3 parkPos = leader.Position;
                        if (i == 0) parkPos = leader.Position - leader.RightVector * 5.0f; // Left side
                        else if (i == 1) parkPos = leader.Position + leader.RightVector * 5.0f; // Right side
                        else if (i == 2) parkPos = leader.Position - leader.ForwardVector * 7.0f - leader.RightVector * 4.0f; // Rear Left
                        else if (i == 3) parkPos = leader.Position - leader.ForwardVector * 7.0f + leader.RightVector * 4.0f; // Rear Right
                        else parkPos = leader.Position - leader.ForwardVector * (10.0f + i * 2.0f); // Rest fill behind
                        
                        if (now - _lastEscortReissue[v] > 2000) {
                            v.MaxSpeed = 15.0f;
                            Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, v.Driver, v, parkPos.X, parkPos.Y, parkPos.Z, 10.0f, 0, v.Model.Hash, 2883621, 2.0f, true);
                            _lastEscortReissue[v] = now;
                        }
                        continue; // Skip the rest of the loop so TASK_VEHICLE_ESCORT is not called!
                    } else {
                        // Moving or recently stopped: Take up the full road in rows of 2!
                        followTarget = leader;
                        escortMode = (i % 2 == 0) ? 4 : 5; // 4 = Rear Left, 5 = Rear Right
                        int row = i / 2; // Vehicles 0,1 are row 0. Vehicles 2,3 are row 1.
                        dynamicFollowDist = 8.0f + (row * 8.0f) + (targetSpeed * 0.1f);
                    }
                }

                float distToFollow = v.Position.DistanceTo(followTarget.Position);
                float distToLeader = v.Position.DistanceTo(leader.Position);
                
                // 1076369421 is Maniac mode: Aggressively rams civilian traffic and overtakes ruthlessly!
                // Added 512 (Allow wrong way) and 4096 (Allow offroad) so they never refuse to follow!
                int drivingStyle = 1076369421 | 512 | 4096;

                if (_isParadeMode) {
                    drivingStyle = 2883621 | 512 | 4096; // Fast/Avoid: Perfect combination of smooth dodging and ignoring traffic laws
                }
                
                float escortSpeed = targetSpeed > 5.0f ? targetSpeed * 2.0f + 20.0f : 30.0f; 
                
                // HIGH SPEED CATCH-UP LOGIC
                float expectedLeaderDist = 8.0f + (i * 7.0f);
                float engineBoost = 1.0f;

                if (distToLeader > expectedLeaderDist + 50.0f && !_isParadeMode) {
                    escortSpeed = targetSpeed * 4.0f + 50.0f; 
                    drivingStyle = 1076369421 | 512 | 4096; // Maniac
                    engineBoost = 15.0f; // INSANE engine boost so heavy SUVs can catch supercars!
                } else if (distToLeader > expectedLeaderDist + 20.0f && !_isParadeMode) {
                    escortSpeed = targetSpeed * 3.0f + 40.0f; 
                    drivingStyle = 1076369421 | 512 | 4096; // Maniac
                    engineBoost = 8.0f; // Very high engine boost
                } else {
                    engineBoost = 4.0f; // Higher baseline to prevent them from dropping back initially
                }
                
                // TIGHT FORMATION & BRAKING SYSTEM:
                if (distToFollow < 40.0f) {
                    // Do NOT strip engine multipliers here! This allows the entire convoy to stick together as a tight block at high speeds.
                    // The MaxSpeed limit later in the code perfectly handles anti-ramming natively.
                    if (_isParadeMode) drivingStyle = 2883621 | 512 | 4096; // Only use polite driving in parade mode!
                    else drivingStyle = 1076369421 | 512 | 4096; // Keep Maniac style (overtake traffic) when in standard convoy mode!
                }
                
                // Once the convoy has successfully caught up to the VIP, return to snappy physics for smooth cruising
                if (distToLeader < expectedLeaderDist + 15.0f) {
                    engineBoost = 2.0f; // Base 2.0x boost keeps heavy armored SUVs snappy without being uncontrollable
                }
                
                v.EnginePowerMultiplier = engineBoost;
                v.EngineTorqueMultiplier = engineBoost;
                
                // TRICK CIVILIAN AI INTO PULLING OVER:
                if (!v.Model.IsHelicopter) {
                    v.IsSirenActive = _sirensEnabled;
                    
                    // ACTIVE BULLDOZER mode removed to prevent civilians from going crazy and blocking the convoy
                }

                if (escortSpeed > 300.0f) escortSpeed = 300.0f; // Unlock speed limit
                
                float maxPhysSpeed = 300.0f;

                // Parade Mode: Hard cap their speed and smoothly match target speed!
                if (_isParadeMode) {
                    if (distToFollow > 40.0f) {
                        escortSpeed = 30.0f;
                    } else if (distToFollow > 20.0f) {
                        escortSpeed = 15.0f;
                    } else if (distToFollow > 10.0f) {
                        escortSpeed = targetSpeed + 3.0f;
                        if (escortSpeed < 3.0f) escortSpeed = 3.0f;
                    } else {
                        escortSpeed = targetSpeed;
                    }
                    maxPhysSpeed = escortSpeed;
                } else {
                    // Normal Mode Anti-Ramming: Physically cap their velocity when getting dangerously close!
                    float dynamicFollowDist2 = 8.0f + ((i / 2) * 8.0f) + (targetSpeed * 0.1f);
                    if (distToFollow < dynamicFollowDist2 + 40.0f) {
                        float excessDist = distToFollow - dynamicFollowDist2;
                        if (excessDist < 0) excessDist = 0;
                        
                        // By scaling based on excess distance with a curve of 1.2f, 
                        // they start braking smoothly from far away without crawling too slowly!
                        float speedCap = followTarget.Speed + (excessDist * 1.2f); 
                        if (speedCap < 0.1f) speedCap = 0.1f;
                        if (speedCap < maxPhysSpeed) maxPhysSpeed = speedCap;
                    }
                }
                
                v.MaxSpeed = maxPhysSpeed; 

                bool needsReissue = false;

                // Reissue if we haven't assigned an escort task yet
                if (!FibezConvoy.CurrentEscortMode.ContainsKey(v)) {
                    needsReissue = true;
                }
                
                // Aggressive memory persistence: Reissue if they dropped the task (driving slowly) OR if they are falling too far behind!
                if (v.Speed < 2.0f && distToFollow > dynamicFollowDist + 10.0f) {
                    if (now - _lastEscortReissue[v] > 3000) {
                        needsReissue = true;
                    }
                }
                

                if (needsReissue) {
                    // UNSTICK LOGIC: If they are physically trapped (e.g. against a truck) and cannot move, make them reverse!
                    // Aggressive reverse logic removed due to conflict

                    // Only clear tasks if they are completely deadlocked for a long time to prevent stuttering at high speeds
                    // DO NOT call ClearAll() just because they dropped below 2.0f, as they might just be maneuvering around a car!
                    // We only call ClearAll() if they are completely stuck for over 10 seconds.
                    if (v.Speed < 1.0f && now - _lastEscortReissue[v] > 10000) {
                        v.Driver.Task.ClearAll(); 
                    }
                    
                    // Consistently use TASK_VEHICLE_ESCORT so they don't stop-and-go when chasing from far away!
                    Function.Call(Hash.TASK_VEHICLE_ESCORT, v.Driver, v, followTarget, escortMode, escortSpeed, drivingStyle, dynamicFollowDist, -1, 30.0f);
                    
                    _lastEscortReissue[v] = now;
                    FibezConvoy.CurrentEscortMode[v] = escortMode;
                }
            }
        }

        private void UpdateDynamicSirensAndStrobes()
        {
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            bool tickTock = (now / 400) % 2 == 0; // Wave pattern

            foreach (var v in _spawnedVehicles) {
                if (v == null || !v.Exists()) continue;
                
                // Strobe system
                if (_flagStrobes) {
                    v.IsLeftIndicatorLightOn = tickTock;
                    v.IsRightIndicatorLightOn = !tickTock;
                    v.AreHighBeamsOn = tickTock;
                    // Add flag prop dynamically if not exist (Advanced)
                    // Memory constraints mean we keep this to lights for now.
                } else {
                    v.IsLeftIndicatorLightOn = false;
                    v.IsRightIndicatorLightOn = false;
                }

                // Dynamic Siren Switching
                Function.Call(Hash.SET_VEHICLE_HAS_MUTED_SIRENS, v, _silentMode);
                if (v.IsSirenActive) {
                    if (v.Speed > 18f) {
                        // Highway cruising, standard siren
                        if (!_silentMode && RNG.Next(0, 100) > 95) {
                            Function.Call(Hash.BLIP_SIREN, v); // Play a random police siren blip!
                        }
                    } else if (v.Speed > 1f && v.Speed <= 18f) {
                        // Intersection clearing, switch tones
                        if (!_silentMode) {
                            if (RNG.Next(0, 100) > 85) {
                                Function.Call(Hash.BLIP_SIREN, v); // Sync random police tones
                            }
                        }
                    }
                } 
                // Removed the civilian honking code here!
            }
        }

        private void TacticalAction()
        {
            Ped p = FibezConvoy.TruePlayerBody();
            if (!p.IsInVehicle()) {
                // On Foot: Extract
                FibezConvoy.CurrentMountState = MountState.Auto;
                int ordered = 0;
                
                bool hasThreat = Game.Player.WantedLevel > 0 || p.IsInCombat;
                Vehicle rearVehicle = null;
                if (_spawnedVehicles.Count > 0) {
                    for (int i = _spawnedVehicles.Count - 1; i >= 0; i--) {
                        var v = _spawnedVehicles[i];
                        if (v == null || !v.Exists() || v.IsDead) {
                            if (v != null && v.Exists()) v.MarkAsNoLongerNeeded();
                            _spawnedVehicles.RemoveAt(i);
                        }
                    }
                    if (_spawnedVehicles.Count > 0) rearVehicle = _spawnedVehicles[_spawnedVehicles.Count - 1];
                }

                foreach(var s in _army) {
                    if (s.Entity.Exists() && !s.Entity.IsDead) {
                        s.IsRecalled = true; 
                        if (!s.IsGunner) s.Entity.Task.ClearAll();
                        
                        if (hasThreat && rearVehicle != null && s.AssignedVehicle == rearVehicle) {
                            s.IsExtracting = false;
                            s.Entity.BlockPermanentEvents = false;
                            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, s.Entity, 46, true);
                            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, s.Entity, 5, true);
                        } else {
                            s.IsExtracting = true;
                            s.Entity.BlockPermanentEvents = true; 
                            
                            if (!s.Entity.IsInVehicle()) {
                                Vehicle myV = s.AssignedVehicle;
                                if (myV != null && myV.Exists() && Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, myV)) {
                                    s.Entity.Task.EnterVehicle(myV, s.AssignedSeat, -1, 3.0f, EnterVehicleFlags.None);
                                }
                            }
                        }
                        ordered++;
                    }
                }
                if (hasThreat && rearVehicle != null && _spawnedVehicles.Count > 1) {
                    Notification.Show("~r~[TACTICAL EXTRACT] Rear Guard providing cover!", false);
                } else {
                    Notification.Show("~r~[TACTICAL EXTRACT] All units mounting up!", false);
                }
            } else {
                // In Vehicle: Leapfrog / Block
                List<Vehicle> guards = new List<Vehicle>();
                foreach(var v in _spawnedVehicles) {
                    if (v != null && v.Exists() && v != p.CurrentVehicle && v.Driver != null && v.Driver.Exists()) {
                        guards.Add(v);
                    }
                }

                if (guards.Count > 0) {
                    _leapfrogActive = true;
                    _leapfrogTime = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                    Notification.Show("~b~[LEAPFROG] Tactical Roadblock deployed!", false);
                    for (int i = 0; i < Math.Min(2, guards.Count); i++) {
                        Vehicle lead = guards[i];
                        lead.Driver.Task.ClearAll();
                        
                        // Fan out side-by-side to block both lanes ahead, instead of single file
                        float offsetSide = (i == 0) ? -5.0f : 5.0f;
                        Vector3 targetInt = p.Position + p.ForwardVector * 35.0f + p.RightVector * offsetSide;
                        
                        // Use 2883621 (Aggressive Police Chase style) to ignore lanes and force their way to the block point
                        Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, lead.Driver, lead, targetInt.X, targetInt.Y, targetInt.Z, 80.0f, 0, lead.Model.Hash, 2883621, 3.0f, true);
                    }
                }
            }
        }

        private void UpdateThreatLevel()
        {
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            Ped p = FibezConvoy.TruePlayerBody();
            int stars = Game.Player.WantedLevel;
            int newThreat = 0;
            if (stars > 0) newThreat = 1;
            
            if (_threatLevel != newThreat) {
                _threatLevel = newThreat;
                if (_threatLevel == 1) {
                    Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, _relGroup, Game.GenerateHash("COP"));
                    Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 5, Game.GenerateHash("COP"), _relGroup);
                } else {
                    Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 3, _relGroup, Game.GenerateHash("COP"));
                    Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 3, Game.GenerateHash("COP"), _relGroup);
                }
                string[] labels = {"~g~THREAT CLEAR","~y~THREAT: ELEVATED","~o~THREAT: HIGH","~r~THREAT: CRITICAL"};
                if (now - _lastThreatNotify > 5000) {
                    Notification.Show(labels[_threatLevel], false);
                    _lastThreatNotify = now;
                }
            }
        }

        private void UpdateRadioChatter()
        {
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            if (_threatLevel > 0 && now - _lastRadioChatter > 15000) {
                _lastRadioChatter = now;
                string[] chatter = {"~b~[RADIO] Fibez-1 is moving. Stay sharp.","~b~[RADIO] Eyes open. Hostile contacts possible.","~b~[RADIO] VIP secure. All units report in."};
                Notification.Show(chatter[RNG.Next(chatter.Length)], false);
            }
        }

        private void DrawHUD()
        {
            int alpha = 0; int bravo = 0; int charlie = 0; int delta = 0;
            foreach (var s in _army) {
                if (s.Entity == null || !s.Entity.Exists() || s.Entity.IsDead) continue;
                if (s.Squad == SquadType.Alpha)  alpha++;
                if (s.Squad == SquadType.Bravo)  bravo++;
                if (s.Squad == SquadType.Charlie) charlie++;
                if (s.Squad == SquadType.Delta)  delta++;
            }
            string[] tc = { "~g~", "~y~", "~o~", "~r~" };
            string line = string.Format(
                "~b~SVC~w~:{0} ~g~FIB~w~:{1} ~y~GHO~w~:{2} ~p~HVY~w~:{3} {4}X~w~",
                alpha, bravo, charlie, delta, tc[Math.Min(_threatLevel, 3)]);
            var te = new GTA.UI.TextElement(line, new System.Drawing.PointF(1267f, 694f), 0.22f);
            te.Color = System.Drawing.Color.FromArgb(200, 255, 255, 255);
            te.Font = GTA.UI.Font.ChaletLondon;
            te.Alignment = GTA.UI.Alignment.Right;
            te.Shadow = true;
            te.Draw();
        }

        private void CallAirSupport()
        {
            if (_airSupports.Count >= 5) {
                Notification.Show("~r~Maximum Air Support Capacity Reached (5).", false);
                return;
            }
            
            Model heliModel = new Model(VehicleHash.Valkyrie); heliModel.Request(5000);
            Ped p = FibezConvoy.TruePlayerBody();
            
            float offsetHeight = 150.0f + (_airSupports.Count * 25.0f);
            Vector3 spawnOffset = -p.ForwardVector * 150.0f + p.RightVector * ((RNG.NextDouble() > 0.5) ? 100f : -100f);
            Vehicle newAirSupport = World.CreateVehicle(heliModel, p.Position + spawnOffset + new Vector3(0, 0, offsetHeight), p.Heading);
            if (newAirSupport != null) {
                newAirSupport.IsPersistent = true;
                Model pilotModel = new Model(PedHash.Pilot01SMM); pilotModel.Request(5000);
                Ped newPilot = newAirSupport.CreatePedOnSeat(VehicleSeat.Driver, pilotModel);
                newPilot.IsPersistent = true;
                newPilot.BlockPermanentEvents = true;
                
                newAirSupport.IsEngineRunning = true;
                Function.Call(Hash.SET_HELI_BLADES_FULL_SPEED, newAirSupport);
                Function.Call(Hash.SET_PED_KEEP_TASK, newPilot, true);
                
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, newPilot, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, newPilot, false, false);
                
                Function.Call(Hash.SET_PED_COMBAT_ABILITY, newPilot, 2); 
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, newPilot, 46, true); 

                Model guardModel = new Model("u_m_y_juggernaut_01"); guardModel.Request(5000);
                Action<VehicleSeat> spawnGunner = (s) => {
                    Ped guard = newAirSupport.CreatePedOnSeat(s, guardModel);
                    if (guard != null) {
                        guard.IsPersistent = true;
                        guard.Armor = 100; guard.MaxHealth = 500; guard.Health = 500;
                        Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, guard, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, guard, false, false);
                        
                        // Gunners MUST have a weapon equipped to trigger GTA's combat AI, even for mounted vehicle weapons
                        guard.Weapons.Give(WeaponHash.CombatMG, 9999, true, true);
                        
                        // Stop them from infinitely firing at dead cars and causing massive screen shake!
                        guard.Accuracy = 80;
                        Function.Call(Hash.SET_PED_SHOOT_RATE, guard, 500);
                        guard.FiringPattern = FiringPattern.BurstFire;
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 3, false); 
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 292, true); 
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 5, true);  
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 46, true); 
                        Function.Call(Hash.SET_PED_COMBAT_ABILITY, guard, 2); // Professional shooter
                        
                        // Ensure they don't flee and actively scan for targets out to 1.5km
                        guard.BlockPermanentEvents = false;
                        Function.Call(Hash.SET_PED_SEEING_RANGE, guard, 1500.0f);
                        guard.Task.FightAgainstHatedTargets(1500.0f);
                        Soldier sol = new Soldier(guard, SquadType.Delta, false, true, newAirSupport, s);
                        sol.IsRecalled = false;
                        _army.Add(sol);
                    }
                };
                
                Script.Yield(); // CRITICAL: Yield the script so the engine can initialize the vehicle seats before filling them!
                spawnGunner(VehicleSeat.Passenger);
                spawnGunner(VehicleSeat.RightRear);
                spawnGunner(VehicleSeat.LeftRear);

                Blip b = newAirSupport.AddBlip(); b.Sprite = BlipSprite.Helicopter; b.Color = BlipColor.Yellow;
                _airSupports.Add(newAirSupport);
                _airPilots.Add(newPilot);
                Notification.Show("~y~Valkyrie Air Support inbound.", false);
            }
        }

        private void SpawnSoldier(SquadType targetSquad, bool outOfSight = false, bool useHeliDrop = false)
        {
            SquadConfig config = _configs[targetSquad];
            Model m = new Model(config.Model);
            m.Request(5000);

            Ped p = FibezConvoy.TruePlayerBody();
            Vector3 spawnPos = p.Position + p.ForwardVector * -2.0f;
            
            if (outOfSight) {
                OutputArgument outNode = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, p.Position.X, p.Position.Y, p.Position.Z, outNode, 1, 3.0f, 0)) {
                    Vector3 node = outNode.GetResult<Vector3>();
                    spawnPos = node - p.ForwardVector * 40.0f; 
                    if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, spawnPos.X, spawnPos.Y, spawnPos.Z, outNode, 1, 3.0f, 0)) {
                        spawnPos = outNode.GetResult<Vector3>();
                    }
                }
            }

            Ped g = null;
            if (useHeliDrop) {
                Model heliModel = new Model(VehicleHash.Maverick); heliModel.Request(5000);
                Vehicle heli = World.CreateVehicle(heliModel, p.Position + new Vector3(0, 0, 200.0f), p.Heading);
                if (heli != null) {
                    heli.IsEngineRunning = true;
                    heli.Speed = 30.0f;
                    Model pilotModel = new Model(PedHash.Pilot01SMM); pilotModel.Request(5000);
                    Ped pilot = heli.CreatePedOnSeat(VehicleSeat.Driver, pilotModel);
                    pilot.BlockPermanentEvents = true;
                    pilot.Task.FleeFrom(p);
                    heli.MarkAsNoLongerNeeded();
                    pilot.MarkAsNoLongerNeeded();
                }
                g = World.CreatePed(m, p.Position + new Vector3(0, 0, 195.0f), p.Heading);
                if (g != null) {
                    g.Weapons.Give(WeaponHash.Parachute, 1, true, true);
                    Function.Call(Hash.TASK_PARACHUTE_TO_TARGET, g, p.Position.X, p.Position.Y, p.Position.Z);
                }
            }

            if (g == null) {
                g = World.CreatePed(m, spawnPos, p.Heading);
            }

            if (g != null)
            {
                WeaponHash wHash = WeaponHash.SpecialCarbine;
                Enum.TryParse(config.Weapon, out wHash);
                g.Weapons.Give(wHash, 9999, true, true);
                g.Armor = 100; g.Accuracy = 100;
                g.IsPersistent = true;
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, g, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, g, false, false);
                
                Soldier sol = new Soldier(g, targetSquad, false, false, null);
                sol.IsRecalled = true; 
                _army.Add(sol);
                
                string sName = targetSquad == SquadType.Alpha ? "~b~Secret Service" : targetSquad == SquadType.Bravo ? "~g~FIB Strike Team" : targetSquad == SquadType.Charlie ? "~y~Ghost Patrol" : "~p~Heavy Escort";
                Notification.Show(string.Format("Deployed to {0}.", sName), false);
            }
        }

        private Vehicle SpawnVehicle(string model, float offset, bool useNode)
        {
            Ped p = FibezConvoy.TruePlayerBody();
            Vector3 spawnPos = p.Position + p.ForwardVector * offset;
            float spawnHeading = p.Heading;

            // If we already have vehicles, spawn the new one safely behind the LAST vehicle in the convoy!
            // This prevents Delta squad from spawning on top of Alpha squad.
            if (_spawnedVehicles.Count > 0) {
                Vehicle lastV = _spawnedVehicles[_spawnedVehicles.Count - 1];
                if (lastV != null && lastV.Exists()) {
                    spawnPos = lastV.Position - lastV.ForwardVector * 12.0f;
                    spawnHeading = lastV.Heading;
                }
            }
            
            return SpawnVehicleAtCoords(model, spawnPos, spawnHeading, useNode, null);
        }

        private Vehicle SpawnVehicleAtCoords(string model, Vector3 rawPos, float heading, bool useNode, CustomVehicleData customData)
        {
            Model m;
            if (customData != null) m = new Model(customData.ModelHash);
            else m = new Model(model);
            
            if (!m.IsValid) {
                Notification.Show("~r~Cannot spawn: Model '" + model + "' is invalid or missing.", false);
                return null;
            }
            
            m.Request(10000);
            if (!m.IsLoaded) {
                Notification.Show("~r~Cannot spawn: Model '" + model + "' failed to load in time.", false);
                return null;
            }
            
            Vector3 finalPos = rawPos;
            if (useNode) {
                OutputArgument outNode = new OutputArgument();
                bool foundSafeNode = false;
                
                // Scan the nearest 20 road nodes to find a safe, distinct spot on the road behind the player!
                for (int nth = 1; nth < 20; nth++) {
                    if (Function.Call<bool>(Hash.GET_NTH_CLOSEST_VEHICLE_NODE, rawPos.X, rawPos.Y, rawPos.Z, nth, outNode, 1, 3.0f, 0)) {
                        Vector3 candidatePos = outNode.GetResult<Vector3>();
                        
                        // 1. Is this node safely behind the player?
                        Vector3 dirToNode = (candidatePos - FibezConvoy.TruePlayerBody().Position);
                        dirToNode.Normalize();
                        float dot = Vector3.Dot(FibezConvoy.TruePlayerBody().ForwardVector, dirToNode);
                        
                        // dot < -0.2f means it's strictly behind the player's forward vision
                        if (dot < -0.2f || nth > 10) { 
                            // 2. Is this node free of overlapping vehicles?
                            bool occupied = false;
                            foreach(var other in _spawnedVehicles) {
                                if (other != null && other.Exists() && other.Position.DistanceTo(candidatePos) < 9.0f) {
                                    occupied = true;
                                    break;
                                }
                            }
                            
                            if (!occupied) {
                                finalPos = candidatePos;
                                foundSafeNode = true;
                                break;
                            }
                        }
                    }
                }
                
                if (!foundSafeNode) {
                    // Fallback to strict rear-line push, but guarantee we snap it to the closest node we can find
                    Vector3 fallbackPos = FibezConvoy.TruePlayerBody().Position - FibezConvoy.TruePlayerBody().ForwardVector * (15.0f * (_spawnedVehicles.Count + 1));
                    finalPos = fallbackPos;
                    for (int nth = 1; nth < 10; nth++) {
                        if (Function.Call<bool>(Hash.GET_NTH_CLOSEST_VEHICLE_NODE, fallbackPos.X, fallbackPos.Y, fallbackPos.Z, nth, outNode, 1, 100.0f, 0)) {
                            Vector3 candidate = outNode.GetResult<Vector3>();
                            bool occ = false;
                            foreach(var other in _spawnedVehicles) {
                                if (other != null && other.Exists() && other.Position.DistanceTo(candidate) < 9.0f) {
                                    occ = true; break;
                                }
                            }
                            if (!occ) {
                                finalPos = candidate;
                                break;
                            }
                        }
                    }
                }
            }

            Vehicle v = World.CreateVehicle(m, finalPos, heading);
            if (v != null) {
                v.IsPersistent = true;
                v.PlaceOnGround();
                
                if (customData != null) {
                    v.Mods.PrimaryColor = customData.PrimaryColor;
                    v.Mods.SecondaryColor = customData.SecondaryColor;
                    v.Mods.WindowTint = customData.WindowTint;
                } else {
                    v.Mods.PrimaryColor = VehicleColor.MetallicBlack;
                }
                
                v.IsSirenActive = true;
                v.EnginePowerMultiplier = 1.5f; 
                v.EngineTorqueMultiplier = 1.2f;
                v.CanTiresBurst = false;
                

                
                Ped p = FibezConvoy.TruePlayerBody();
                // Collision ghosting removed so cars can push each other properly instead of overlapping!

                v.IsPersistent = true;
                _spawnedVehicles.Add(v);
                Script.Yield(); // CRITICAL: Wait for the GTA engine to fully load the extra seats (like the turret) so the spawner doesn't skip them!
            }
            return v;
        }

        private void DisbandAll(bool isAborting = false)
        {
            try {
                if (_pool != null) _pool.HideAll();
                foreach(var s in _army) {
                    if (s.AttachedBlip != null && s.AttachedBlip.Exists()) s.AttachedBlip.Delete();
                    if (s.Entity != null && s.Entity.Exists()) s.Entity.Delete();
                }
                _army.Clear();
                foreach(var v in _spawnedVehicles) {
                    if (v != null && v.Exists()) {
                        if (v.AttachedBlip != null && v.AttachedBlip.Exists()) v.AttachedBlip.Delete();
                        v.Delete();
                    }
                }
                _spawnedVehicles.Clear();
                foreach(var pp in _pressPool) if (pp != null && pp.Exists()) pp.Delete();
                _pressPool.Clear();
                foreach (var a in _airSupports) {
                    if (a != null && a.Exists()) {
                        if (a.AttachedBlip != null && a.AttachedBlip.Exists()) a.AttachedBlip.Delete();
                        a.Delete();
                    }
                }
                _airSupports.Clear();
                foreach (var pl in _airPilots) {
                    if (pl != null && pl.Exists()) pl.Delete();
                }
                _airPilots.Clear();
                if (_ambDriver != null && _ambDriver.Exists()) _ambDriver.Delete();
                
                // Clean up Valkyrie Extraction Entities
                if (_extractionPilot != null && _extractionPilot.Exists()) _extractionPilot.Delete();
                if (_extractionHeli != null && _extractionHeli.Exists()) {
                    if (_extractionHeli.AttachedBlip != null && _extractionHeli.AttachedBlip.Exists()) _extractionHeli.AttachedBlip.Delete();
                    _extractionHeli.Delete();
                }
                foreach (var eh in _escortHelis) {
                    if (eh != null && eh.Exists()) eh.Delete();
                }
                _escortHelis.Clear();
                
                foreach (var p in _extraPilots) {
                    if (p != null && p.Exists()) p.Delete();
                }
                _extraPilots.Clear();
            } catch { }
            
            _medevacActive = false;
            if (!isAborting) {
                Notification.Show("Fibez Operation Disbanded.", false);
            }
        }

        private void IssueCommand(Vector3 targetPos, Entity targetEntity)
        {
            int ordered = 0;
            foreach(var s in _army) {
                if (s.Entity.Exists() && !s.Entity.IsDead) {
                    s.IsRecalled = false; 
                    Function.Call(Hash.REMOVE_PED_FROM_GROUP, s.Entity); 
                    
                    if (s.IsGunner) {
                        // Ensure gunners keep firing and don't receive manual movement/combat tasks that break their turret!
                        s.Entity.Task.FightAgainstHatedTargets(1500.0f);
                        continue;
                    }
                    
                    s.Entity.Task.ClearAll();
                    s.IgnoreCombatUntil = 0;
                    s.Entity.BlockPermanentEvents = false;
                    
                    if (targetEntity != null) {
                        if (targetEntity is Vehicle) {
                            Vehicle tv = (Vehicle)targetEntity;
                            if (tv.Driver != null && tv.Driver.Exists() && !tv.Driver.IsPlayer && !tv.Driver.IsDead) {
                                Function.Call(Hash.TASK_COMBAT_PED, s.Entity, tv.Driver, 0, 16);
                            } else {
                                if (s.Entity.IsInVehicle() && s.Entity.CurrentVehicle == tv) {
                                    // Already in the target vehicle
                                } else {
                                    s.Entity.Task.EnterVehicle(tv, VehicleSeat.Any, -1, 2.0f, EnterVehicleFlags.None);
                                }
                            }
                        } else if (targetEntity is Ped) {
                            Function.Call(Hash.TASK_COMBAT_PED, s.Entity, (Ped)targetEntity, 0, 16);
                        }
                    } else {
                        if (s.Entity.IsInVehicle()) {
                            if (s.Entity.CurrentVehicle.Driver == s.Entity) {
                                Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, s.Entity, s.Entity.CurrentVehicle, targetPos.X, targetPos.Y, targetPos.Z, 40.0f, 0, s.Entity.CurrentVehicle.Model.Hash, 1074528293, 2.0f, true);
                            } else if (!s.IsGunner) {
                                // Non-gunner passengers can get out, but wait, IssueCommand tells them to go to a coord.
                                // If they are not driver, they shouldn't do anything because the driver drives them.
                            }
                        } else {
                            s.Entity.Task.RunTo(targetPos, false, 50000);
                        }
                    }
                    ordered++;
                }
            }
            if (ordered > 0) {
                if (targetEntity is Vehicle) {
                    Vehicle tv = (Vehicle)targetEntity;
                    if (tv.Driver != null && tv.Driver.Exists() && !tv.Driver.IsPlayer && !tv.Driver.IsDead) {
                        Notification.Show("~r~All Squads Assaulting Target Vehicle!", false);
                    } else {
                        Notification.Show("~y~All Squads mounting vehicle.", false);
                    }
                }
                else if (targetEntity is Ped) Notification.Show("~r~All Squads Assaulting Target!", false);
                else Notification.Show("~y~All Squads Moving to Coordinates.", false);
            }
        }

        private void Recall(bool showNotification = true)
        {
            if (_motorcadeStashed || _pendingStashMotorcade) return;

            Ped p = FibezConvoy.TruePlayerBody();
            EmergencyRecallTime = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            _lastEscortReissue.Clear(); 
            FibezConvoy.CurrentEscortMode.Clear(); // CRITICAL: This forces UpdateNativeEscort to give them a new driving task!
            
            foreach (var s in _army) {
                s.ForceRecall(p, _spawnedVehicles, _isParadeMode);
                s.IsExtracting = false;
                
                if (p.IsInVehicle() && s.Entity.IsInVehicle()) {
                    Vehicle v = s.Entity.CurrentVehicle;
                    if (v != null) {
                        v.MaxSpeed = 500.0f;
                        if (s.Entity == v.Driver) {
                            s.Entity.Task.ClearAll(); // Act as a true reset button when X is pressed
                        }
                    }
                } else if (!p.IsInVehicle() && !s.Entity.IsInVehicle()) {
                    if (s.Entity.Position.DistanceTo(p.Position) < 3.0f) {
                        s.Entity.Task.ClearAll();
                    } else {
                        s.Entity.Task.RunTo(p.Position, false, 20000);
                    }
                }
            }
            if (showNotification) {
                if (p.IsInVehicle()) {
                    Notification.Show("~r~[EMERGENCY REGROUP] Motorcade forcefully catching up!", false);
                } else {
                    Notification.Show("~r~[EMERGENCY REGROUP] Calling guards to the VIP!", false);
                }
            }
        }

        private void OnKeyDown(object sender, System.Windows.Forms.KeyEventArgs e)
        {
            // Do not trigger hotkeys if the game is paused or if a text input box (like Menyoo) is active.
            // External menus disable game controls (like walking) while you type to prevent your character from moving.
            if (Game.IsPaused || !Function.Call<bool>(Hash.IS_CONTROL_ENABLED, 0, (int)GTA.Control.MoveUpOnly)) return;

            if (e.KeyCode == System.Windows.Forms.Keys.T) {
                if (_pool.AreAnyVisible) _pool.HideAll();
                else _mainMenu.Visible = true;
            }

            if (e.KeyCode == System.Windows.Forms.Keys.B) {
                _empEnabled = !_empEnabled;
                Notification.Show(string.Format("~p~EMP Exclusion Zone: {0}", _empEnabled ? "ENABLED" : "DISABLED"), false);
            }

            if (e.KeyCode == System.Windows.Forms.Keys.Y) {
                _sirensEnabled = !_sirensEnabled;
                Notification.Show(string.Format("~b~Motorcade Sirens: {0}", _sirensEnabled ? "ON" : "OFF"), false);
                
                // Sync player's own vehicle if they are driving one!
                Ped playerPed = FibezConvoy.TruePlayerBody();
                if (playerPed.IsInVehicle()) {
                    Vehicle playerVeh = playerPed.CurrentVehicle;
                    if (playerVeh != null && playerVeh.Exists() && playerVeh.HasSiren) {
                        playerVeh.IsSirenActive = _sirensEnabled;
                    }
                }

                foreach (Vehicle v in _spawnedVehicles) {
                    if (v != null && v.Exists() && !v.Model.IsHelicopter) {
                        if (v.HasSiren) {
                            v.IsSirenActive = _sirensEnabled;
                            Function.Call(Hash.SET_VEHICLE_HAS_MUTED_SIRENS, v, false); // Make sure they play sound!
                        } else {
                            v.IsSirenActive = false; // Prevent normal vehicles from honking their horns continuously!
                        }
                    }
                }
            }

            if (e.KeyCode == System.Windows.Forms.Keys.X) {
                Ped p = FibezConvoy.TruePlayerBody();
                if (Game.IsControlPressed(GTA.Control.Aim)) {
                    RaycastResult ray = World.Raycast(GameplayCamera.Position, GameplayCamera.Position + GameplayCamera.Direction * 300.0f, IntersectFlags.Everything, p);
                    if (ray.DidHit) {
                        Entity hit = ray.HitEntity;
                        if (hit != null && (hit is Ped || hit is Vehicle) && hit != p) {
                            IssueCommand(ray.HitPosition, hit);
                        }
                    }
                } else if (e.Shift) {
                    Recall(true);
                }
            }

            if (e.KeyCode == System.Windows.Forms.Keys.B) {
                Ped p = FibezConvoy.TruePlayerBody();
                if (p.IsInVehicle()) {
                    Vehicle[] nearby = World.GetNearbyVehicles(p.Position, 60.0f);
                    int cleared = 0;
                    foreach (Vehicle v in nearby) {
                        if (v != null && v.Exists() && !_spawnedVehicles.Contains(v) && v != p.CurrentVehicle) {
                            v.EngineHealth = -4000;
                            v.IsEngineRunning = false;
                            v.Speed = 0;
                            cleared++;
                        }
                    }
                    Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, "core");
                    Function.Call(Hash.USE_PARTICLE_FX_ASSET, "core");
                    Function.Call(Hash.START_PARTICLE_FX_NON_LOOPED_AT_COORD, "exp_grd_emp", p.Position.X, p.Position.Y, p.Position.Z, 0f, 0f, 0f, 10f, false, false, false);
                    Notification.Show("~b~EMP Deployed. " + cleared + " civilian vehicles disabled.", false);
                }
            }

            if (e.KeyCode == System.Windows.Forms.Keys.N) {
                if (FibezConvoy.TruePlayerBody().IsInVehicle()) {
                    TacticalAction(); // In Vehicle: Leapfrog
                }
            }

            if (e.KeyCode == System.Windows.Forms.Keys.I) {
                Ped p = FibezConvoy.TruePlayerBody();
                if (_extractionHeli != null && _extractionHeli.Exists() && !_extractionHeli.IsDead) {
                    if (IsExtractingValkyrie) {
                        IsExtractingValkyrie = false;
                        Notification.Show("~y~Extraction aborted. Valkyrie providing Air Support.", false);
                        if (!_airSupports.Contains(_extractionHeli)) {
                            _airSupports.Add(_extractionHeli);
                            _airPilots.Add(_extractionPilot);
                        }
                        // Clear the landing task
                        _extractionPilot.Task.ClearAll();
                    } else {
                        IsExtractingValkyrie = true;
                        Notification.Show("~g~Valkyrie ordered to land and extract VIP.", false);
                        if (_airSupports.Contains(_extractionHeli)) {
                            int idx = _airSupports.IndexOf(_extractionHeli);
                            _airSupports.RemoveAt(idx);
                            _airPilots.RemoveAt(idx);
                        }
                        // Send landing command
                        CallValkyrieExtraction();
                    }
                } else {
                    CallValkyrieExtraction();
                }
            }



            if (e.KeyCode == System.Windows.Forms.Keys.H) {
                if (_extractionHeli != null && _extractionHeli.Exists() && !_extractionHeli.IsDead && _extractionPilot != null && _extractionPilot.Exists() && !_extractionPilot.IsDead) {
                    Notification.Show("~y~Pilot: Copy that! Executing vertical touchdown!", false);
                    Vector3 heliPos = _extractionHeli.Position;
                    OutputArgument outZ = new OutputArgument();
                    float groundZ = heliPos.Z - 100.0f;
                    if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, heliPos.X, heliPos.Y, 1000.0f, outZ, false, false)) {
                        groundZ = outZ.GetResult<float>();
                    }
                    Function.Call(Hash.TASK_HELI_MISSION, _extractionPilot, _extractionHeli, 0, 0, heliPos.X, heliPos.Y, groundZ, 9, 30.0f, 5.0f, -1.0f, -1, -1, -1, 32);
                }
            }

            if (e.KeyCode == System.Windows.Forms.Keys.U) {
                Ped p = FibezConvoy.TruePlayerBody();
                if (p.IsInVehicle()) {
                    Vehicle v = p.CurrentVehicle;
                    int maxSeats = v.PassengerCapacity;
                    int usedSeats = 0;
                    for (int i = 0; i < maxSeats; i++) {
                        if (!v.IsSeatFree((VehicleSeat)i)) usedSeats++;
                    }
                    int freeSeats = maxSeats - usedSeats;
                    
                    if (freeSeats > 0) {
                        List<Soldier> candidates = new List<Soldier>();
                        foreach (Soldier s in _army) {
                            if (s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && !s.IsDriver && !s.IsGunner) {
                                if (!s.Entity.IsInVehicle(v)) {
                                    candidates.Add(s);
                                }
                            }
                        }
                        
                        candidates.Sort((a, b) => a.Entity.Position.DistanceToSquared(p.Position).CompareTo(b.Entity.Position.DistanceToSquared(p.Position)));
                        
                        int count = Math.Min(freeSeats, candidates.Count);
                        for (int i = 0; i < count; i++) {
                            candidates[i].AllowedInVipCar = true;
                        }
                        
                        for (int i = count; i < candidates.Count; i++) {
                            candidates[i].AllowedInVipCar = false;
                        }
                        
                        Notification.Show(string.Format("~g~Commanding {0} guards to mount up with VIP.", count), false);
                    } else {
                        Notification.Show("~r~VIP vehicle is full.", false);
                    }
                } else {
                    Notification.Show("~r~You must be in a vehicle to command guards to enter it.", false);
                }
            }

            if (e.KeyCode == System.Windows.Forms.Keys.J) {
                foreach (var v in _spawnedVehicles) {
                    if (v != null && v.Exists()) {
                        v.Repair();
                        v.Wash();
                    }
                }
                foreach (var s in _army) {
                    if (s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead) {
                        s.Entity.Health = s.Entity.MaxHealth;
                        s.Entity.Armor = 100;
                    }
                }
                Notification.Show("~g~Motorcade Repaired and Restocked.", false);
            }


            if (e.KeyCode == System.Windows.Forms.Keys.K) {
                // Strictly toggle between Tight (SingleFile/Linear) and Wide (Swarm)
                if (FibezConvoy.CurrentFormation == FormationType.Swarm) {
                    FibezConvoy.CurrentFormation = FormationType.SingleFile;
                    Notification.Show("[FORMATION] ~g~Linear Formation Active!", false);
                } else {
                    FibezConvoy.CurrentFormation = FormationType.Swarm;
                    Notification.Show("[FORMATION] ~y~Wide Swarm Active!", false);
                }
                foreach (var sol in _army) {
                    sol.ClearPerimeter();
                }
                if (FibezConvoy.TruePlayerBody().IsInVehicle()) {
                    FibezConvoy.CurrentEscortMode.Clear(); // Smoothly re-trigger escort tasks so they fan out immediately without warping!
                }
            }



            if (e.KeyCode == System.Windows.Forms.Keys.L) {
                Ped p = FibezConvoy.TruePlayerBody();
                if (p.IsInVehicle()) {
                    if (FibezConvoy.CurrentMountState != MountState.ForceDismount) {
                        FibezConvoy.CurrentMountState = MountState.ForceDismount;
                        Notification.Show("~y~[TACTICAL DISMOUNT] Guards ordered out!", false);
                    } else {
                        FibezConvoy.CurrentMountState = MountState.Auto;
                        Notification.Show("~g~[MOUNT UP] Motorcade Moving!", false);
                    }
                } else {
                    if (FibezConvoy.CurrentMountState != MountState.ForceMount) {
                        FibezConvoy.CurrentMountState = MountState.ForceMount;
                        Notification.Show("~g~[MOUNT UP] Guards ordered into vehicles!", false);
                    } else {
                        FibezConvoy.CurrentMountState = MountState.Auto;
                        Notification.Show("~y~[TACTICAL DISMOUNT] Guards forming perimeter!", false);
                    }
                }
                
                // CRITICAL: We MUST call Recall() here whether mounting or dismounting.
                // Recall() sets IsRecalled = true, which forces UpdateFSM to process the vipIsOnFoot logic!
                Recall(false); 
            }
        }

        private void SpawnReinforcementsBatched(SquadType sq, int amount)
        {
            Ped p = FibezConvoy.TruePlayerBody();
            SquadConfig config = _configs[sq];
            Model m = new Model(config.Model); m.Request(5000); 

            int remaining = amount;
            int offsetVehicles = 0; // Prevent vehicles from spawning inside each other!
            
            while (remaining > 0) {
                bool doHeliDrop = false; // Disabled per user request (was RNG.NextDouble() > 0.5)

                if (doHeliDrop && p.Position.Z > 20.0f && !Function.Call<bool>(Hash.IS_INTERIOR_SCENE)) {
                    // Fast-Rope Helicopter Drop
                    Model heliModel = RNG.NextDouble() > 0.5 ? new Model(VehicleHash.Valkyrie) : new Model(VehicleHash.Annihilator); 
                    heliModel.Request(5000);
                    
                    Vector3 heliSpawnPos = p.Position;
                    OutputArgument outNodeHeli = new OutputArgument();
                    if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, p.Position.X, p.Position.Y, p.Position.Z, outNodeHeli, 1, 100.0f, 0)) {
                        heliSpawnPos = outNodeHeli.GetResult<Vector3>();
                    }
                    heliSpawnPos.Z += 75.0f + (offsetVehicles * 20.0f); // High enough to clear buildings safely
                    
                    Vehicle heli = World.CreateVehicle(heliModel, heliSpawnPos, p.Heading);
                    offsetVehicles++;
                    if (heli != null) {
                        heli.IsEngineRunning = true; heli.Speed = 0.0f;
                        Function.Call(Hash.SET_HELI_BLADES_FULL_SPEED, heli);
                        Model pilotModel = new Model(PedHash.Pilot01SMM); pilotModel.Request(5000);
                        Ped pilot = heli.CreatePedOnSeat(VehicleSeat.Driver, pilotModel);
                        pilot.IsPersistent = true;
                        pilot.BlockPermanentEvents = true; 
                        
                        Function.Call(Hash.TASK_HELI_MISSION, pilot, heli, 0, 0, heli.Position.X, heli.Position.Y, heli.Position.Z, 4, 30.0f, 20.0f, -1.0f, -1, -1, -1, 32);
                        _ropingHelis[heli] = Game.GameTime + 8000;
                        
                        // Restrict seats to prevent soldiers from spawning in weapon turrets and falling to their deaths!
                        List<VehicleSeat> safeSeats = new List<VehicleSeat> { VehicleSeat.RightRear, VehicleSeat.LeftRear };
                        if (heliModel.Hash == (int)VehicleHash.Annihilator) {
                            safeSeats.Add(VehicleSeat.ExtraSeat1);
                            safeSeats.Add(VehicleSeat.ExtraSeat2);
                        }
                        int spawnedThisHeli = 0;
                        foreach (VehicleSeat seat in safeSeats) {
                            if (remaining <= 0) break;
                            if (heli.IsSeatFree(seat)) {
                                Ped g = heli.CreatePedOnSeat(seat, m);
                                if (g != null) {
                                    Function.Call(Hash.TASK_RAPPEL_FROM_HELI, g, 10.0f);
                                    SetupReinforcementPed(g, sq, config);
                                    remaining--;
                                    spawnedThisHeli++;
                                }
                            }
                        }
                        if (spawnedThisHeli == 0) remaining--; // Fallback to avoid infinite loop
                    } else {
                        remaining--; // Fallback
                    }
                } else {
                Vehicle lastV = null;
                if (_spawnedVehicles.Count > 0) {
                    lastV = _spawnedVehicles[_spawnedVehicles.Count - 1];
                }
                
                // Spawn reinforcements out of sight on a nearby road rather than dropping them on top of the player
                Vector3 referencePos = lastV != null && lastV.Exists() ? lastV.Position : p.Position;
                Vector3 backwardVector = lastV != null && lastV.Exists() ? -lastV.ForwardVector : -p.ForwardVector;
                
                // Spawn about 150 units behind
                Vector3 idealSpawnPos = referencePos + backwardVector * (150.0f + (offsetVehicles * 25.0f));
                
                Vector3 spawnPos = idealSpawnPos;
                float spawnHeading = lastV != null && lastV.Exists() ? lastV.Heading : p.Heading;
                Vector3 spawnVelocity = Vector3.Zero; // Let them accelerate naturally from far away
                
                OutputArgument outNode = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, idealSpawnPos.X, idealSpawnPos.Y, idealSpawnPos.Z, outNode, 1, 150.0f, 0)) {
                    // Snap completely to the road node so they don't spawn inside buildings
                    spawnPos = outNode.GetResult<Vector3>();
                }

                string vModelToSpawn = config.Vehicle;
                if (_backupRandomVehicles) {
                    string[] backupModels = { "insurgent", "insurgent3", "kuruma2", "schafter5", "xls2", "mesa3" };
                    vModelToSpawn = backupModels[RNG.Next(backupModels.Length)];
                }
                
                Vehicle reinVeh = SpawnVehicleAtCoords(vModelToSpawn, spawnPos, spawnHeading, true, _backupRandomVehicles ? null : config.CustomTemplate);
                offsetVehicles++;
                if (reinVeh != null) {
                    _spawnedVehicles.Add(reinVeh); // CRITICAL: Let UpdateNativeEscort manage its speed and behavior!
                    reinVeh.IsEngineRunning = true;
                    if (spawnVelocity.Length() > 2.0f) {
                        reinVeh.Velocity = spawnVelocity; // Sync speed instantly so they don't cause a pile-up!
                    }
                    
                    // Max Upgrade Vehicle
                    Function.Call(Hash.SET_VEHICLE_MOD_KIT, reinVeh, 0);
                    Function.Call(Hash.SET_VEHICLE_MOD, reinVeh, 16, 4, false); // Armor
                    Function.Call(Hash.SET_VEHICLE_MOD, reinVeh, 11, 3, false); // Engine
                    Function.Call(Hash.SET_VEHICLE_MOD, reinVeh, 12, 2, false); // Brakes
                    Function.Call(Hash.SET_VEHICLE_MOD, reinVeh, 13, 2, false); // Transmission
                    reinVeh.CanTiresBurst = false;
                    
                    Ped driver = reinVeh.CreatePedOnSeat(VehicleSeat.Driver, m);
                    if (driver != null) {
                        driver.Armor = 100; driver.MaxHealth = 500; driver.Health = 500;
                        driver.IsPersistent = true;
                        driver.BlockPermanentEvents = true;
                        Function.Call(Hash.SET_PED_KEEP_TASK, driver, true);
                        Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, driver, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, driver, false, false);
                        Soldier dSol = new Soldier(driver, sq, true, false, reinVeh, VehicleSeat.Driver);
                        dSol.IsRecalled = true; _army.Add(dSol);
                        remaining--; // Driver counts!
                    }
                    
                    // Fill passenger seats
                    int spawnedThisVeh = 0;
                    for (int seatIndex = 0; seatIndex < reinVeh.PassengerCapacity; seatIndex++) {
                        if (remaining <= 0) break; // CRITICAL: Stop spawning if we reached the required amount!
                        VehicleSeat seat = (VehicleSeat)seatIndex;
                        if (seat != VehicleSeat.Driver && reinVeh.IsSeatFree(seat)) {
                            Ped g = reinVeh.CreatePedOnSeat(seat, m);
                            if (g != null) {
                                SetupReinforcementPed(g, sq, config);
                                remaining--;
                                spawnedThisVeh++;
                            }
                        }
                    }
                    if (spawnedThisVeh == 0) remaining--; // Fallback
                } else {
                    // Fallback completely
                    Ped g = World.CreatePed(m, spawnPos, p.Heading);
                    if (g != null) {
                        SetupReinforcementPed(g, sq, config);
                    }
                    remaining--;
                }
                } // Closing brace for if(doHeliDrop)'s else block
            }
            
            Notification.Show(string.Format("~g~Fibez Reinforcement: {0} Units Deployed.", amount), false);
        }

        private void SetupReinforcementPed(Ped g, SquadType sq, SquadConfig config)
        {
            WeaponHash wHash = WeaponHash.SpecialCarbine;
            Enum.TryParse(config.Weapon, out wHash);
            g.Weapons.Give(wHash, 9999, true, true);
            g.Armor = 100; g.Accuracy = 100;
            g.IsPersistent = true;
            g.BlockPermanentEvents = true;
            Function.Call(Hash.SET_PED_KEEP_TASK, g, true);
            Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, g, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, g, false, false);
            
            Vehicle vAssigned = g.CurrentVehicle;
            Soldier sol = new Soldier(g, sq, false, false, vAssigned, vAssigned != null ? VehicleSeat.Passenger : VehicleSeat.Any);
            sol.IsRecalled = true;
            _army.Add(sol);
        }

        private void DeployCountermeasures()
        {
            Ped p = FibezConvoy.TruePlayerBody();

            Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, "core");
            Function.Call(Hash.REQUEST_WEAPON_ASSET, (int)WeaponHash.Flare, 31, 0);

            if (p.IsInVehicle()) {
                Vehicle v = p.CurrentVehicle;
                for (int i = 0; i < 3; i++) {
                    Function.Call(Hash.SHOOT_SINGLE_BULLET_BETWEEN_COORDS, 
                        v.Position.X, v.Position.Y, v.Position.Z + 1f, 
                        v.Position.X + RNG.Next(-10, 10), v.Position.Y + RNG.Next(-10, 10), v.Position.Z + 20f, 
                        250, true, (int)WeaponHash.Flare, p, true, false, 100.0f);
                }

                foreach (var veh in _spawnedVehicles) {
                    if (veh != null && veh.Exists() && veh != p.CurrentVehicle) {
                        Function.Call(Hash.USE_PARTICLE_FX_ASSET, "core");
                        Function.Call(Hash.START_PARTICLE_FX_NON_LOOPED_ON_ENTITY, "exp_grd_bzgas_smoke", veh, 0f, 0f, 0f, 0f, 0f, 0f, 3f, false, false, false);
                    }
                }
                Notification.Show("~y~Countermeasures Deployed!", false);
            } else {
                Function.Call(Hash.USE_PARTICLE_FX_ASSET, "core");
                Function.Call(Hash.START_PARTICLE_FX_NON_LOOPED_AT_COORD, "exp_grd_bzgas_smoke", p.Position.X, p.Position.Y, p.Position.Z, 0f, 0f, 0f, 5f, false, false, false);
                SpawnReinforcementsBatched(SquadType.Alpha, 1);
                Notification.Show("~y~Smoke Screen Deployed! Backup Incoming!", false);
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (Game.Player == null || FibezConvoy.TruePlayerBody() == null || !FibezConvoy.TruePlayerBody().Exists()) return; // CRITICAL: Prevent natives from running before the game has loaded or if player is invalid!
            
            if (_firstTick)
            {
                _firstTick = false;
                _playerGroup = FibezConvoy.TruePlayerBody().RelationshipGroup.Hash;
                _relGroup = World.AddRelationshipGroup("FIBEZ_CONVOY").Hash;
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _relGroup, _relGroup);
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _relGroup, _playerGroup);
                Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, 1, _playerGroup, _relGroup);

                LoadSettings();
                BuildUI();

                Notification.Show("~y~FibezConvoy by AkainPlayz~w~ loaded. Press ~b~T~w~ for menu.", false);
            }

            _pool.Process();

            if (_strobeToggle != null) _flagStrobes = _strobeToggle.Checked;
            
            if (_paradeToggle != null) {
                bool newParade = _paradeToggle.Checked;
                if (_isParadeMode && !newParade && FibezConvoy.TruePlayerBody().IsInVehicle()) {
                    FibezConvoy.TruePlayerBody().CurrentVehicle.MaxSpeed = 500.0f;
                }
                _isParadeMode = newParade;
            }
            if (_silentToggle != null) _silentMode = _silentToggle.Checked;

            if (_respawnToggle != null) _autoRespawn = _respawnToggle.Checked;
            if (_godModeGuardsToggle != null) _godModeGuards = _godModeGuardsToggle.Checked;
            if (_godModeVehiclesToggle != null) _godModeVehicles = _godModeVehiclesToggle.Checked;
            if (_backupRandomToggle != null) _backupRandomVehicles = _backupRandomToggle.Checked;

            var keys = new List<Vehicle>(_ropingHelis.Keys);
            foreach (var h in keys) {
                if (Game.GameTime > _ropingHelis[h]) {
                    if (h.Driver != null && h.Driver.Exists()) h.Driver.Task.FleeFrom(FibezConvoy.TruePlayerBody());
                    h.MarkAsNoLongerNeeded();
                    if (h.Driver != null && h.Driver.Exists()) h.Driver.MarkAsNoLongerNeeded();
                    _ropingHelis.Remove(h);
                }
            }

            for (int i = _army.Count - 1; i >= 0; i--) {
                var s = _army[i];
                if (s.Entity == null || !s.Entity.Exists() || s.Entity.IsDead) {
                    if (s.AttachedBlip != null && s.AttachedBlip.Exists()) s.AttachedBlip.Delete();
                    if (_autoRespawn && s.Entity != null && s.Entity.IsDead) {
                        if (!_deadPool.ContainsKey(s.Squad)) _deadPool[s.Squad] = 0;
                        _deadPool[s.Squad]++;
                    }
                    if (s.Entity != null && s.Entity.Exists()) s.Entity.MarkAsNoLongerNeeded();
                    _army.RemoveAt(i);
                } else {
                    if (s.Entity.Weapons.Current.Hash == WeaponHash.Parachute) {
                        Function.Call(Hash.SET_ENTITY_INVINCIBLE, s.Entity, true); // God Mode while parachuting
                    } else {
                        Function.Call(Hash.SET_ENTITY_INVINCIBLE, s.Entity, _godModeGuards);
                    }
                }
            }

            if (_autoRespawn) {
                long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                if (now - _lastRespawnTime > 15000) {
                    foreach (var kvp in new Dictionary<SquadType, int>(_deadPool)) {
                        if (kvp.Value >= 4) {
                            // Only spawn reinforcements in full vehicle batches (4 at a time)
                            int vehiclesToSpawn = kvp.Value / 4;
                            int soldiersToSpawn = vehiclesToSpawn * 4;
                            SpawnReinforcementsBatched(kvp.Key, soldiersToSpawn);
                            _deadPool[kvp.Key] -= soldiersToSpawn;
                        }
                    }
                    _lastRespawnTime = now;
                }
            }
            
            for (int i = _spawnedVehicles.Count - 1; i >= 0; i--) {
                var v = _spawnedVehicles[i];
                if (v == null || !v.Exists() || v.IsDead) {
                    if (v != null && v.Exists()) v.MarkAsNoLongerNeeded();
                    _spawnedVehicles.RemoveAt(i);
                } else {
                    Function.Call(Hash.SET_ENTITY_INVINCIBLE, v, _godModeVehicles);
                    
                    // Passenger Promotion: If assigned driver is dead, make a surviving passenger take the wheel!
                    if (v != _extractionHeli) {
                        bool hasLivingDriver = false;
                        foreach (var sol in _army) {
                            if (sol.IsDriver && sol.AssignedVehicle == v && sol.Entity != null && sol.Entity.Exists() && sol.Entity.IsAlive) {
                                hasLivingDriver = true;
                                break;
                            }
                        }

                        if (!hasLivingDriver) {
                            bool seatFree = v.IsSeatFree(VehicleSeat.Driver);
                            if (!seatFree) {
                                Ped deadPed = v.GetPedOnSeat(VehicleSeat.Driver);
                                if (deadPed != null && deadPed.Exists()) deadPed.Delete(); // Delete corpse to prevent physics crashes
                            }
                            
                            Soldier chosenPromo = null;
                            foreach (var sol in _army) {
                                if (sol.Entity != null && sol.Entity.Exists() && !sol.Entity.IsDead && sol.Entity.IsInVehicle() && sol.Entity.CurrentVehicle == v) {
                                    if (!sol.IsGunner) {
                                        chosenPromo = sol;
                                        break;
                                    }
                                }
                            }
                            
                            if (chosenPromo != null) {
                                Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, chosenPromo.Entity);
                                chosenPromo.Entity.SetIntoVehicle(v, VehicleSeat.Driver);
                                chosenPromo.IsDriver = true;
                            }
                        }
                    }
                }
            }

            Ped p = FibezConvoy.TruePlayerBody();
            
            if (CurrentMountState == MountState.ForceDismount && p.IsInVehicle()) {
                if (p.CurrentVehicle != null && p.CurrentVehicle.Speed > 15.0f) {
                    CurrentMountState = MountState.ForceMount;
                    Notification.Show("~y~[MOUNT UP] VIP is leaving! Motorcade Moving!", false);
                    Recall();
                }
            }

            if (p.IsInVehicle()) {
                Vehicle v = p.CurrentVehicle;
                
                // Protect the VIP's vehicle from getting instantly destroyed by friendly fire or explosions
                if (_army.Count > 0 && v.Exists()) {
                    v.IsExplosionProof = true;
                    // Prevent engine from dying completely from stray bullets
                    if (v.EngineHealth < 500f && v.EngineHealth > 0f) {
                        v.EngineHealth = 500f;
                    }
                }
                
                if (Trail.Count == 0) {
                    Trail.Add(new Breadcrumb { Position = v.Position, Speed = v.Speed, ForwardVector = v.ForwardVector, TravelDist = 0f, Heading = v.Heading });
                    _totalTravelDist = 0f;
                } else {
                    var lastB = Trail[Trail.Count - 1];
                    float d = v.Position.DistanceTo(lastB.Position);
                    if (d > 2.0f) {
                        if (d > 100.0f) { 
                            // Player teleported! Clear the trail so we don't glitch out!
                            Trail.Clear();
                            _totalTravelDist = 0f;
                            Trail.Add(new Breadcrumb { Position = v.Position, Speed = v.Speed, ForwardVector = v.ForwardVector, TravelDist = 0f, Heading = v.Heading });
                        } else {
                            _totalTravelDist += d;
                            Trail.Add(new Breadcrumb { Position = v.Position, Speed = v.Speed, ForwardVector = v.ForwardVector, TravelDist = _totalTravelDist, Heading = v.Heading });
                            if (Trail.Count > 300) {
                                Trail.RemoveAt(0); // keep trail memory bounded
                            }
                        }
                    }
                }
            } else {
                Trail.Clear();
                _totalTravelDist = 0f;
            }

            UpdateNativeEscort();
            UpdateDynamicSirensAndStrobes();
            UpdateThreatLevel();
            UpdateRadioChatter();
            DrawHUD();
            
            long nowTicks = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            
            // Check for pending EMP activation from Extraction
            if (_empPendingActivationTime > 0 && nowTicks > _empPendingActivationTime) {
                _empPendingActivationTime = 0;
                _empEnabled = true;
                Notification.Show("~p~EMP Exclusion Zone auto-activated.", false);
            }
            
            // EMP Exclusion Zone - Global Toggle
            if (_empEnabled && nowTicks - _lastTrafficClearTick > 1000) {
                _lastTrafficClearTick = nowTicks;
                Vehicle[] incomingVehicles = World.GetNearbyVehicles(p.Position, 120.0f); // 120 meter radius
                int disabledCount = 0;
                foreach (Vehicle v in incomingVehicles) {
                    bool isFriendly = false;
                    if (v == p.CurrentVehicle) isFriendly = true;
                    if (_spawnedVehicles.Contains(v)) isFriendly = true;
                    if (_extractionHeli != null && v == _extractionHeli) isFriendly = true;
                    if (v.Model.IsHelicopter) isFriendly = true; // All helis safe
                    
                    if (v.Driver != null && v.Driver.Exists() && v.Driver.IsPlayer == false) {
                        int rel = Function.Call<int>(Hash.GET_PED_RELATIONSHIP_GROUP_HASH, v.Driver);
                        if (rel == _relGroup) isFriendly = true;
                    }

                    if (v != null && v.Exists() && !isFriendly) {
                        if (v.Driver != null && v.Driver.Exists() && !v.Driver.IsPlayer && v.IsEngineRunning) {
                            // Instantly kill the engine without causing a fire/explosion
                            v.EngineHealth = 0;
                            v.IsEngineRunning = false; v.EngineHealth = -4000f;
                            v.IsEngineRunning = false;
                            Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, "core");
                            Function.Call(Hash.USE_PARTICLE_FX_ASSET, "core");
                            Function.Call(Hash.START_PARTICLE_FX_NON_LOOPED_AT_COORD, "exp_grd_emp", v.Position.X, v.Position.Y, v.Position.Z, 0f, 0f, 0f, 1.5f, false, false, false);
                            v.MarkAsNoLongerNeeded();
                            v.Driver.MarkAsNoLongerNeeded();
                            disabledCount++;
                        }
                    }
                }
            }

            // Valkyrie Extraction Menu Logic
            if (IsExtractingValkyrie) {

                if (_extractionHeli == null) {
                    Notification.Show("~r~Airspace full! Extraction failed to spawn.", false);
                    IsExtractingValkyrie = false;
                } else if (!_extractionHeli.Exists() || _extractionHeli.IsDead) {
                    if (_extractionHeli.AttachedBlip != null && _extractionHeli.AttachedBlip.Exists()) {
                        _extractionHeli.AttachedBlip.Delete();
                    }
                    if (_extractionHeli.Model.IsHelicopter) {
                        Notification.Show("~y~Valkyrie Down! Dispatching Armored Ground Extraction!", false);
                        SpawnGroundExtractionVehicle();
                    } else {
                        Notification.Show("~r~Extraction Vehicle Destroyed! You are on your own!", false);
                        IsExtractingValkyrie = false;
                        foreach (var s in _army) { s.IsExtracting = false; }
                    }
                } else if (p.IsInVehicle() && p.CurrentVehicle == _extractionHeli) {
                    if (!_valkyrieMenuShown) {
                        _pool.HideAll();
                        _extractionMenu.Visible = true;
                        _valkyrieMenuShown = true;
                    }
                } else {
                    _valkyrieMenuShown = false; // Reset if they exit
                    
                    if (!p.IsDead && p.Position.DistanceTo(_extractionHeli.Position) > 400.0f) {
                        // Player respawned at hospital! Teleport extraction vehicle closer and reissue landing command.
                        Vector3 tpPos = p.Position - p.ForwardVector * 50.0f;
                        tpPos.Z += (_extractionHeli.Model.IsHelicopter) ? 100.0f : 0.0f;
                        _extractionHeli.Position = tpPos;
                        
                        Vector3 landPos = p.Position + p.ForwardVector * 15.0f;
                        OutputArgument outNode = new OutputArgument();
                        Vector3 bestLandPos = landPos;
                        if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, landPos.X, landPos.Y, landPos.Z, outNode, 1, 100.0f, 0)) {
                            bestLandPos = outNode.GetResult<Vector3>();
                        }
                        if (_extractionHeli.Model.IsHelicopter) {
                            Function.Call(Hash.TASK_HELI_MISSION, _extractionPilot, _extractionHeli, 0, 0, bestLandPos.X, bestLandPos.Y, bestLandPos.Z, 9, 30.0f, 20.0f, -1.0f, -1, -1, -1, 32);
                        } else {
                            Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, _extractionPilot, _extractionHeli, bestLandPos.X, bestLandPos.Y, bestLandPos.Z, 30.0f, 0, _extractionHeli.Model.Hash, 2883621, 10.0f, true);
                        }
                    }

                    if (p.Position.DistanceTo(_extractionHeli.Position) < 8.0f) {
                        GTA.UI.Screen.ShowHelpText("Press ~INPUT_CONTEXT~ to board the Extraction Chopper.");
                        if (Game.IsControlJustPressed(GTA.Control.Context) || Game.IsKeyPressed(System.Windows.Forms.Keys.E)) {
                            p.Task.ClearAllImmediately();
                            p.SetIntoVehicle(_extractionHeli, VehicleSeat.Passenger);
                        }
                    }
                }
            }
            
            if (_isParadeMode && p.IsInVehicle()) {
                p.CurrentVehicle.MaxSpeed = 7.0f; 
            }

            UpdateAirSupport();

            if (_medevacActive == false && p.Health < (p.MaxHealth * 0.65f) && !p.IsDead) {
                _medevacActive = true;
                CallValkyrieExtraction();
                if (_armedAmbulance == null || !_armedAmbulance.Exists()) {
                    SpawnArmoredAmbulance();
                }
            }

            // Ambulance automatically treats VIP when nearby!
            if (_armedAmbulance != null && _armedAmbulance.Exists() && _ambDriver != null && !_ambDriver.IsDead) {
                if (p.Position.DistanceTo(_armedAmbulance.Position) < 15.0f && p.Health < (p.MaxHealth * 0.95f) && !p.IsDead) {
                    p.Health = p.MaxHealth;
                    p.Armor = 100;
                    Notification.Show("~g~[MEDICAL] Treated by Motorcade Paramedics!", false);
                }
            }

            foreach(var s in _army) {
                if ((_motorcadeStashed || _pendingStashMotorcade) && !s.IsExtractionTeam) continue;
                s.UpdateFSM(p, _spawnedVehicles, _playerGroup, _isParadeMode, _currentROE);
            }
        }

        private void CallValkyrieExtraction()
        {
            Ped p = FibezConvoy.TruePlayerBody();
            IsExtractingValkyrie = true;
            
            _empWasEnabledBeforeExtraction = _empEnabled;
            // Delay EMP activation by 8 seconds so civilian vehicles can peacefully drive away
            _empPendingActivationTime = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond + 8000;
            Notification.Show("~b~Evacuating civilians. EMP will engage in 8 seconds.", false);

            // GTA Engine Limit Fix: Evacuate civilian vehicles to free up memory slots so the motorcade doesn't vanish!
            int civiliansEvacuated = 0;
            Vehicle[] nearbyVehicles = World.GetNearbyVehicles(p.Position, 150.0f);
            foreach (Vehicle v in nearbyVehicles) {
                if (v != null && v.Exists() && v != p.CurrentVehicle && !_spawnedVehicles.Contains(v) && !v.Model.IsHelicopter) {
                    if (v.Driver != null && v.Driver.Exists() && !v.Driver.IsPlayer) {
                        v.Driver.Task.ClearAll();
                        // Peacefully drive away at normal city speeds!
                        Function.Call(Hash.TASK_VEHICLE_DRIVE_WANDER, v.Driver, v, 15.0f, 786603);
                        v.MarkAsNoLongerNeeded();
                        v.Driver.MarkAsNoLongerNeeded();
                        civiliansEvacuated++;
                    } else if (v.Driver == null) {
                        // If it's just an empty parked car, safely delete it to free up memory for the extraction fleet
                        if (v.Position.DistanceTo(p.Position) > 20.0f) {
                            v.Delete();
                        }
                    }
                }
            }
            
            if (civiliansEvacuated > 0) {
                Notification.Show("~b~Guards: THIS IS A SECURE ZONE! ALL CIVILIANS EVACUATE IMMEDIATELY!", false);
            }
            
            Notification.Show("~y~VALKYRIE EXTRACTION AUTHORIZED. FLEET INBOUND.", false);
            
            Model heliModel = new Model(VehicleHash.Valkyrie); heliModel.Request(5000);
            Model pilotModel = new Model(PedHash.Pilot01SMM); pilotModel.Request(5000);
            Model guardModel = new Model("u_m_y_juggernaut_01"); guardModel.Request(5000);
            
            Action<Vehicle, VehicleSeat> spawnGunner = (heli, s) => {
                Ped guard = heli.CreatePedOnSeat(s, guardModel);
                if (guard != null) {
                    guard.IsPersistent = true;
                    guard.Armor = 100; guard.MaxHealth = 500; guard.Health = 500;
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, guard, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, guard, false, false);
                    Function.Call(Hash.SET_PED_COMBAT_RANGE, guard, 2);
                    
                    // Gunners MUST have a weapon equipped to trigger GTA's combat AI, even for mounted vehicle weapons
                    guard.Weapons.Give(WeaponHash.CombatMG, 9999, true, true);
                    
                    // Force them to stay in the chopper and use the mounted guns!
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 3, false); // Don't leave vehicle
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 292, true); // Prevent abandoning vehicle
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 5, true);  // Can fight armed peds
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 46, true); // Always fight
                    
                    // Balance the gunners: Front explosive cannon (Passenger) is nerfed so it doesn't blow up friendlies, side miniguns go full auto!
                    if (s == VehicleSeat.Passenger) {
                        guard.Accuracy = 10;
                        Function.Call(Hash.SET_PED_SHOOT_RATE, guard, 50);
                        guard.FiringPattern = FiringPattern.SingleShot;
                    } else {
                        guard.Accuracy = 80;
                        Function.Call(Hash.SET_PED_SHOOT_RATE, guard, 1000);
                        guard.FiringPattern = FiringPattern.FullAuto;
                    }
                    Function.Call(Hash.SET_PED_SEEING_RANGE, guard, 1500.0f);
                    guard.Task.FightAgainstHatedTargets(1500.0f);
                    
                    Soldier sol = new Soldier(guard, SquadType.Delta, false, true, heli, s);
                    sol.IsRecalled = false;
                    _army.Add(sol);
                }
            };
            
            // 1. Spawn Main Extraction Valkyrie or use the existing one!
            if (_extractionHeli == null || !_extractionHeli.Exists() || _extractionHeli.IsDead) {
                Vector3 spawnOffset = -p.ForwardVector * 100.0f + p.RightVector * ((RNG.NextDouble() > 0.5) ? 100f : -100f);
                Vector3 spawnPos = p.Position + spawnOffset + new Vector3(0, 0, 300.0f);
                _extractionHeli = World.CreateVehicle(heliModel, spawnPos, p.Heading - 180.0f);
            }
            
            if (_extractionHeli != null) {
                _extractionHeli.IsPersistent = true;
                
                Script.Yield(); // CRITICAL: Prevent game crash
                
                if (_extractionPilot == null || !_extractionPilot.Exists()) {
                    _extractionPilot = _extractionHeli.CreatePedOnSeat(VehicleSeat.Driver, pilotModel);
                    _extractionPilot.IsPersistent = true;
                    _extractionPilot.BlockPermanentEvents = true;
                    
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, _extractionPilot, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, _extractionPilot, false, false);
                    Function.Call(Hash.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE, _extractionPilot, 1);
                    
                    // Give the player the front passenger seat, populate the rear miniguns
                    spawnGunner(_extractionHeli, VehicleSeat.RightRear);
                    spawnGunner(_extractionHeli, VehicleSeat.LeftRear);
                }
                
                _extractionHeli.IsEngineRunning = true;
                Function.Call(Hash.SET_HELI_BLADES_FULL_SPEED, _extractionHeli);
                Function.Call(Hash.SET_PED_KEEP_TASK, _extractionPilot, true);
                
                // CRITICAL: Remove from Air Support so it doesn't get conflicting orders and spin endlessly!
                if (_airSupports.Contains(_extractionHeli)) {
                    int idx = _airSupports.IndexOf(_extractionHeli);
                    _airSupports.RemoveAt(idx);
                    _airPilots.RemoveAt(idx);
                }
                
                foreach (Soldier s in _army) {
                    if (s.AssignedVehicle == _extractionHeli) s.IsExtractionTeam = true;
                }
                // Custom Flat-Ground Scanner Algorithm
                Vector3 searchCenter = p.Position + p.ForwardVector * 15.0f;
                Vector3 bestLandPos = searchCenter;
                bool foundFlat = false;
                
                // 1. Strongly prioritize finding the exact closest vehicle node (road) within 80 meters to ensure we land on the street!
                OutputArgument roadNode = new OutputArgument();
                OutputArgument outZ = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, searchCenter.X, searchCenter.Y, searchCenter.Z, roadNode, 1, 80.0f, 0)) {
                    Vector3 nodePos = roadNode.GetResult<Vector3>();
                    if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, nodePos.X, nodePos.Y, 1000.0f, outZ, false, false)) {
                        nodePos.Z = outZ.GetResult<float>();
                    }
                    bestLandPos = nodePos;
                    foundFlat = true;
                }
                
                // 2. Wilderness Fallback: If no road is within 80 meters, scan the dirt for a flat surface!
                if (!foundFlat) {
                    if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, searchCenter.X, searchCenter.Y, 1000.0f, outZ, false, false)) {
                        searchCenter.Z = outZ.GetResult<float>();
                        float z1 = searchCenter.Z, z2 = searchCenter.Z, z3 = searchCenter.Z, z4 = searchCenter.Z;
                        if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, searchCenter.X + 5f, searchCenter.Y, 1000.0f, outZ, false, false)) z1 = outZ.GetResult<float>();
                        if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, searchCenter.X - 5f, searchCenter.Y, 1000.0f, outZ, false, false)) z2 = outZ.GetResult<float>();
                        if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, searchCenter.X, searchCenter.Y + 5f, 1000.0f, outZ, false, false)) z3 = outZ.GetResult<float>();
                        if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, searchCenter.X, searchCenter.Y - 5f, 1000.0f, outZ, false, false)) z4 = outZ.GetResult<float>();
                        
                        float maxDiff = Math.Max(Math.Max(Math.Abs(searchCenter.Z - z1), Math.Abs(searchCenter.Z - z2)), Math.Max(Math.Abs(searchCenter.Z - z3), Math.Abs(searchCenter.Z - z4)));
                        if (maxDiff < 2.5f) {
                            bestLandPos = searchCenter;
                            foundFlat = true;
                        }
                    }
                }
                
                if (!foundFlat) {
                    for (int attempts = 0; attempts < 15; attempts++) {
                        Vector3 testPos = searchCenter + new Vector3((float)RNG.NextDouble() * 60f - 30f, (float)RNG.NextDouble() * 60f - 30f, 0f);
                        
                        if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, testPos.X, testPos.Y, 1000.0f, outZ, false, false)) {
                            testPos.Z = outZ.GetResult<float>();
                            
                            float z1 = testPos.Z, z2 = testPos.Z, z3 = testPos.Z, z4 = testPos.Z;
                            if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, testPos.X + 5f, testPos.Y, 1000.0f, outZ, false, false)) z1 = outZ.GetResult<float>();
                            if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, testPos.X - 5f, testPos.Y, 1000.0f, outZ, false, false)) z2 = outZ.GetResult<float>();
                            if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, testPos.X, testPos.Y + 5f, 1000.0f, outZ, false, false)) z3 = outZ.GetResult<float>();
                            if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, testPos.X, testPos.Y - 5f, 1000.0f, outZ, false, false)) z4 = outZ.GetResult<float>();
                            
                            // Strictly 2.5 meters difference (prevents landing on sheer cliffs)
                            float maxDiff = Math.Max(Math.Max(Math.Abs(testPos.Z - z1), Math.Abs(testPos.Z - z2)), Math.Max(Math.Abs(testPos.Z - z3), Math.Abs(testPos.Z - z4)));
                            
                            if (maxDiff < 2.5f) {
                                bestLandPos = testPos;
                                foundFlat = true;
                                break;
                            }
                        }
                    }
                }
                
                // Secure the LZ! Shut down roads in a 30m radius to stop traffic
                Function.Call(Hash.SET_ROADS_IN_AREA, bestLandPos.X - 30f, bestLandPos.Y - 30f, bestLandPos.Z - 30f, bestLandPos.X + 30f, bestLandPos.Y + 30f, bestLandPos.Z + 30f, false, false);
                
                // Make any civilian vehicles already in the LZ panic and flee to clear the way!
                Vehicle[] nearby = World.GetNearbyVehicles(bestLandPos, 40.0f);
                foreach (Vehicle cv in nearby) {
                    if (cv != null && cv.Exists() && cv.Driver != null && cv.Driver.Exists() && !_spawnedVehicles.Contains(cv) && cv != p.CurrentVehicle) {
                        cv.Driver.Task.FleeFrom(bestLandPos);
                        cv.Speed = 30.0f; // Slam on the gas
                        cv.EnginePowerMultiplier = 2.0f;
                    }
                }
                
                // Mode 9 = Land and turn engine off
                Function.Call(Hash.TASK_HELI_MISSION, _extractionPilot, _extractionHeli, 0, 0, bestLandPos.X, bestLandPos.Y, bestLandPos.Z, 9, 30.0f, 20.0f, -1.0f, -1, -1, -1, 32);
                Blip b = _extractionHeli.AddBlip(); b.Sprite = BlipSprite.Helicopter; b.Color = BlipColor.Yellow; b.Name = "Extraction Valkyrie";
            }

            // 2. Spawn 3 Escort Valkyries (Pure Air Support)
            for (int i = 0; i < 3; i++) {
                float offsetX = (i == 0) ? -60f : (i == 1) ? 60f : 0f;
                float offsetY = (i == 2) ? -60f : 40f;
                float height = 300.0f + (i * 40f); // staggered height high up above skyscrapers
                
                Vector3 spawnOffsetAir = -p.ForwardVector * 100.0f + p.RightVector * ((RNG.NextDouble() > 0.5) ? 100f : -100f);
                Vector3 spawnPosAir = p.Position + spawnOffsetAir + p.RightVector * offsetX + p.ForwardVector * offsetY + new Vector3(0, 0, height);
                
                Vehicle escortHeli = World.CreateVehicle(heliModel, spawnPosAir, p.Heading - 180.0f);
                if (escortHeli != null) {
                    escortHeli.IsPersistent = true;
                    Ped escortPilot = escortHeli.CreatePedOnSeat(VehicleSeat.Driver, pilotModel);
                    escortPilot.IsPersistent = true;
                    escortPilot.BlockPermanentEvents = true;
                    
                    // CRITICAL: Engine commands must be applied AFTER the pilot is seated!
                    escortHeli.IsEngineRunning = true;
                    Function.Call(Hash.SET_HELI_BLADES_FULL_SPEED, escortHeli);
                    Function.Call(Hash.SET_PED_KEEP_TASK, escortPilot, true);
                    
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, escortPilot, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, escortPilot, false, false);
                    _extraPilots.Add(escortPilot);
                    
                    Script.Yield(); // CRITICAL: Prevent game crash from spawning too many entities at once!
                    
                    // Chase Player immediately from safely behind
                    Entity target = (p.IsInVehicle()) ? (Entity)p.CurrentVehicle : (Entity)p;
                    float followHeight = 40.0f + (i * 20.0f);
                    float staggerY = -25.0f - (i * 20.0f);
                    Function.Call(Hash.TASK_HELI_CHASE, escortPilot, target, 0.0f, staggerY, followHeight);
                    _escortHelis.Add(escortHeli);
                    
                    // Add full gunner crew to escort helis
                    spawnGunner(escortHeli, VehicleSeat.Passenger);
                    spawnGunner(escortHeli, VehicleSeat.RightRear);
                    spawnGunner(escortHeli, VehicleSeat.LeftRear);
                }
            }

            // 3. Ground Support (Re-enabled to act as heavily armed LZ security)
            SpawnGroundExtractionSupport(250f);
            SpawnGroundExtractionSupport(300f);
            
            foreach (var s in _army) {
                if (s.Entity.Exists()) {
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, s.Entity, 5, true); 
                }
            }
        }

        private void SpawnGroundExtractionSupport(float distOffset)
        {
            Ped p = FibezConvoy.TruePlayerBody();
            Model vehModel = new Model("insurgent3"); vehModel.Request(5000);
            Model guardModel = new Model("u_m_y_juggernaut_01"); guardModel.Request(5000);
            
            // Spawn staggered far behind, out of sight!
            Vector3 spawnPos = p.Position - p.ForwardVector * distOffset + p.RightVector * ((RNG.NextDouble() > 0.5) ? 20f : -20f);
            OutputArgument outNode = new OutputArgument();
            
            // Use a tight search radius (50m) so it doesn't accidentally snap to a road next to the player
            if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, spawnPos.X, spawnPos.Y, spawnPos.Z, outNode, 1, 50.0f, 0)) {
                spawnPos = outNode.GetResult<Vector3>();
            } else {
                // If no road exists far away, just spawn them off-road on the dirt
                OutputArgument outZ = new OutputArgument();
                if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, spawnPos.X, spawnPos.Y, 1000.0f, outZ, false, false)) {
                    spawnPos.Z = outZ.GetResult<float>();
                }
            }

            Vehicle insurgent = World.CreateVehicle(vehModel, spawnPos, p.Heading);
            if (insurgent != null) {
                insurgent.IsEngineRunning = true;
                _spawnedVehicles.Add(insurgent);
                
                // Driver
                Ped driver = insurgent.CreatePedOnSeat(VehicleSeat.Driver, guardModel);
                if (driver != null) {
                    driver.Armor = 100; driver.MaxHealth = 500; driver.Health = 500;
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, driver, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, driver, false, false);
                    Function.Call(Hash.SET_DRIVER_ABILITY, driver, 1.0f);
                    Function.Call(Hash.SET_DRIVER_AGGRESSIVENESS, driver, 1.0f);
                    Soldier sol = new Soldier(driver, SquadType.Delta, true, false, insurgent, VehicleSeat.Driver);
                    sol.IsExtractionTeam = true;
                    sol.IsRecalled = false; _army.Add(sol);
                }
                
                // Turret Gunner (Top Minigun on insurgent3 is ExtraSeat5, NOT ExtraSeat1!)
                Ped gunner = insurgent.CreatePedOnSeat(VehicleSeat.ExtraSeat5, guardModel);
                if (gunner != null) {
                    gunner.Armor = 100; gunner.MaxHealth = 500; gunner.Health = 500;
                    gunner.Weapons.Give(WeaponHash.CombatMG, 9999, true, true);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, gunner, 3, false); // Don't leave vehicle
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, gunner, 292, true); 
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, gunner, 5, true);  
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, gunner, 46, true); 
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, gunner, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, gunner, false, false);
                    gunner.Task.FightAgainstHatedTargets(150.0f);
                    Soldier gSol = new Soldier(gunner, SquadType.Delta, false, true, insurgent, VehicleSeat.ExtraSeat5);
                    gSol.IsExtractionTeam = true;
                    gSol.IsRecalled = false; _army.Add(gSol);
                }
                
                // Extra Gunners (Guarantees Turret is manned)
                for (int sIdx = 3; sIdx <= 6; sIdx++) {
                    VehicleSeat vSeat = (VehicleSeat)sIdx;
                    if (insurgent.IsSeatFree(vSeat)) {
                        Ped extraGunner = insurgent.CreatePedOnSeat(vSeat, guardModel);
                        if (extraGunner != null) {
                            extraGunner.Armor = 100; extraGunner.MaxHealth = 500; extraGunner.Health = 500;
                            Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, extraGunner, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, extraGunner, false, false);
                            Function.Call(Hash.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE, extraGunner, 1);
                            Soldier pSol = new Soldier(extraGunner, SquadType.Delta, false, false, insurgent, vSeat);
                            pSol.IsExtractionTeam = true;
                            pSol.IsRecalled = false; _army.Add(pSol);
                        }
                    }
                }
                
                // Rear Passenger
                Ped rearPass = insurgent.CreatePedOnSeat(VehicleSeat.LeftRear, guardModel);
                if (rearPass != null) {
                    rearPass.Armor = 100; rearPass.MaxHealth = 500; rearPass.Health = 500;
                    rearPass.Weapons.Give(WeaponHash.CombatMG, 9999, true, true);
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, rearPass, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, rearPass, false, false);
                    Soldier sol = new Soldier(rearPass, SquadType.Delta, false, false, insurgent, VehicleSeat.LeftRear);
                    sol.IsRecalled = false; _army.Add(sol);
                }
            }
        }

        private void DisbandExtractionTeam()
        {
            if (_motorcadeStashed || _pendingStashMotorcade) {
                DeployMotorcade(FibezConvoy.TruePlayerBody().Position);
            }
            _pendingStashMotorcade = false;
            IsExtractingValkyrie = false;
            if (_pool != null) _pool.HideAll();
            
            for (int i = _army.Count - 1; i >= 0; i--) {
                Soldier s = _army[i];
                if (s.IsExtractionTeam) {
                    if (s.AssignedVehicle != null && s.AssignedVehicle.Exists()) {
                        s.AssignedVehicle.MarkAsNoLongerNeeded();
                        _spawnedVehicles.Remove(s.AssignedVehicle);
                    }
                    if (s.Entity != null && s.Entity.Exists()) {
                        s.Entity.BlockPermanentEvents = false;
                        s.Entity.Task.ClearAll();
                        s.Entity.MarkAsNoLongerNeeded();
                    }
                    _army.RemoveAt(i);
                }
            }
        }

        private void SpawnGroundExtractionVehicle()
        {
            Ped p = FibezConvoy.TruePlayerBody();
            Model vehModel = new Model("kuruma2"); vehModel.Request(5000);
            Model pilotModel = new Model(PedHash.Pilot01SMM); pilotModel.Request(5000);
            
            Vector3 searchPos = p.Position + p.ForwardVector * 150.0f;
            Vector3 spawnPos = searchPos;
            OutputArgument outNode = new OutputArgument();
            if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, searchPos.X, searchPos.Y, searchPos.Z, outNode, 1, 100.0f, 0)) {
                spawnPos = outNode.GetResult<Vector3>();
            }

            _extractionHeli = World.CreateVehicle(vehModel, spawnPos, p.Heading);
            if (_extractionHeli != null) {
                _extractionHeli.IsPersistent = true;
                _extractionHeli.IsEngineRunning = true;
                
                _extractionPilot = _extractionHeli.CreatePedOnSeat(VehicleSeat.Driver, pilotModel);
                _extractionPilot.IsPersistent = true;
                _extractionPilot.BlockPermanentEvents = true;
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, _extractionPilot, _relGroup); Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, _extractionPilot, false, false);
                
                Blip b = _extractionHeli.AddBlip(); 
                b.Sprite = BlipSprite.PersonalVehicleCar; 
                b.Color = BlipColor.Yellow; 
                b.Name = "Armored Ground Extraction";
                
                // Track player using escort instead of static coordinate
                Function.Call(Hash.TASK_VEHICLE_ESCORT, _extractionPilot, _extractionHeli, p, -1, 40.0f, 2883621, 15.0f, -1, 30.0f);
            }
        }

        private void ExecuteExtractionRoute(string mode)
        {
            if (_extractionHeli == null || !_extractionHeli.Exists() || _extractionPilot == null) return;
            
            if (mode == "DRIVE") {
                _pool.HideAll();
                Notification.Show("~b~Pilot: You have the controls, boss!", false);
                
                Function.Call(Hash.SET_VEHICLE_EXCLUSIVE_DRIVER, _extractionHeli, 0); // Unlock driver seat
                _extractionPilot.Task.LeaveVehicle();
                _extractionPilot.MarkAsNoLongerNeeded();
                
                FibezConvoy.TruePlayerBody().SetIntoVehicle(_extractionHeli, VehicleSeat.Driver);
                
                DisbandExtractionTeam();
                return;
            }
            
            if (!Function.Call<bool>(Hash.IS_WAYPOINT_ACTIVE)) {
                Notification.Show("~y~Pilot: Give us a waypoint, boss!", false);
                return; 
            }
            
            _pool.HideAll();
            
            Vector3 wp = Function.Call<Vector3>(Hash.GET_BLIP_INFO_ID_COORD, Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, 8));
            if (wp == Vector3.Zero) {
                Notification.Show("~r~Waypoint lost!", false);
                return;
            }

            // Fetch actual ground Z so we don't fly into the side of a mountain
            OutputArgument outZ = new OutputArgument();
            if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, wp.X, wp.Y, 1000.0f, outZ, false, false)) {
                wp.Z = outZ.GetResult<float>();
            } else if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, wp.X, wp.Y, 3000.0f, outZ, false, false)) {
                wp.Z = outZ.GetResult<float>();
            }

            if (mode == "SLOW" || mode == "FAST") {
                _pendingStashMotorcade = true;
                _extractionWaypoint = wp;
                
                // Instantly hide blips so the player knows the motorcade has been deactivated for extraction
                foreach (Vehicle v in _spawnedVehicles) {
                    if (v != null && v.Exists() && v.AttachedBlip != null && v.AttachedBlip.Exists()) {
                        v.AttachedBlip.Alpha = 0;
                    }
                }
                foreach (Soldier s in _army) {
                    if (!s.IsExtractionTeam && s.Entity != null && s.Entity.Exists() && s.Entity.AttachedBlip != null && s.Entity.AttachedBlip.Exists()) {
                        s.Entity.AttachedBlip.Alpha = 0;
                    }
                }
            }

            if (mode == "SLOW") {
                if (_extractionHeli.Model.IsHelicopter) {
                    Notification.Show("~g~Pilot: Scenic route confirmed. Finding a safe LZ.", false);
                    Function.Call(Hash.TASK_HELI_MISSION, _extractionPilot, _extractionHeli, 0, 0, wp.X, wp.Y, wp.Z, 9, 50.0f, 20.0f, -1.0f, -1, -1, -1, 32);
                } else {
                    Notification.Show("~g~Driver: Copy that. Taking the scenic route.", false);
                    Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, _extractionPilot, _extractionHeli, wp.X, wp.Y, wp.Z, 30.0f, 0, _extractionHeli.Model.Hash, 2883621, 15.0f, true);
                }
            } 
            else if (mode == "FAST") {
                if (_extractionHeli.Model.IsHelicopter) {
                    Notification.Show("~o~Pilot: Evasive maneuvers. We will land hot at the LZ!", false);
                    Function.Call(Hash.TASK_HELI_MISSION, _extractionPilot, _extractionHeli, 0, 0, wp.X, wp.Y, wp.Z, 9, 70.0f, 20.0f, -1.0f, -1, -1, -1, 32);
                } else {
                    Notification.Show("~o~Driver: Gun it! Evasive driving to destination!", false);
                    Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, _extractionPilot, _extractionHeli, wp.X, wp.Y, wp.Z, 50.0f, 0, _extractionHeli.Model.Hash, 786603, 15.0f, true);
                }
            }
            else if (mode == "TP") {
                StashMotorcade();
                _extractionWaypoint = wp;
                Notification.Show("~p~Pilot: Tactical Insertion engaged. Fading out.", false);
                Function.Call(Hash.DO_SCREEN_FADE_OUT, 1500);
                
                // Need a delayed task to teleport after fade.
                Script.Wait(1600);
                
                // Teleport heli high above the waypoint
                Vector3 tpPos = wp + new Vector3(0, 0, 150.0f);
                _extractionHeli.Position = tpPos;
                
                foreach (var escort in _escortHelis) {
                    if (escort != null && escort.Exists()) escort.Position = tpPos + new Vector3((float)RNG.NextDouble() * 50f - 25f, (float)RNG.NextDouble() * 50f - 25f, (float)RNG.NextDouble() * 30f);
                }
                
                Function.Call(Hash.DO_SCREEN_FADE_IN, 1500);
                if (_extractionHeli.Model.IsHelicopter) {
                    Function.Call(Hash.TASK_HELI_MISSION, _extractionPilot, _extractionHeli, 0, 0, wp.X, wp.Y, wp.Z, 9, 30.0f, 20.0f, -1.0f, -1, -1, -1, 32);
                }
                DeployMotorcade(wp);
                Notification.Show("~g~Pilot: We have arrived.", false);
            }
        }

        private void StashMotorcade()
        {
            _motorcadeStashed = true;
            foreach (Vehicle v in _spawnedVehicles) {
                if (v == null || !v.Exists()) continue;
                
                // Keep the extraction team active and visible!
                bool isExtractionVeh = false;
                if (_extractionHeli != null && v == _extractionHeli) isExtractionVeh = true;
                if (v.Model.IsHelicopter) isExtractionVeh = true; 
                
                if (isExtractionVeh) continue;

                // Hide motorcade
                v.IsVisible = false;
                v.IsCollisionEnabled = false;
                v.IsPositionFrozen = true;
                v.IsEngineRunning = false;
                if (v.AttachedBlip != null) v.AttachedBlip.Alpha = 0;
                
                // Hide occupants
                foreach (Ped p in v.Occupants) {
                    p.IsVisible = false;
                    p.Task.ClearAll(); // Stop driving AI
                }
            }
            
            // Hide troops that might be outside the vehicles
            foreach (Soldier s in _army) {
                if (s == null || s.Entity == null || !s.Entity.Exists() || s.IsExtractionTeam) continue;
                s.Entity.IsVisible = false;
                s.Entity.IsCollisionEnabled = false;
                s.Entity.IsPositionFrozen = true;
                s.Entity.Task.ClearAllImmediately();
            }
        }

        private void DeployMotorcade(Vector3 targetPos)
        {
            if (!_motorcadeStashed) return;
            _motorcadeStashed = false;
            
            // Find valid node near target and its heading
            OutputArgument outNode = new OutputArgument();
            OutputArgument outHeading = new OutputArgument();
            Vector3 baseNode = targetPos;
            float roadHeading = FibezConvoy.TruePlayerBody().Heading;
            
            // Generate a position ~100m away to spawn them out of sight so they dynamically drive into the LZ!
            float randAngle = (float)RNG.NextDouble() * (float)Math.PI * 2.0f;
            Vector3 offsetPos = targetPos + new Vector3((float)Math.Cos(randAngle) * 100.0f, (float)Math.Sin(randAngle) * 100.0f, 0);
            
            float groundZ = World.GetGroundHeight(new Vector2(offsetPos.X, offsetPos.Y));
            if (groundZ > 0.1f) offsetPos.Z = groundZ;
            
            if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING, offsetPos.X, offsetPos.Y, offsetPos.Z, outNode, outHeading, 1, 3.0f, 0)) {
                baseNode = outNode.GetResult<Vector3>();
                roadHeading = outHeading.GetResult<float>();
            } else if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING, targetPos.X, targetPos.Y, targetPos.Z, outNode, outHeading, 1, 3.0f, 0)) {
                baseNode = outNode.GetResult<Vector3>();
                roadHeading = outHeading.GetResult<float>();
            }

            float rad = (roadHeading) * (float)(Math.PI / 180.0f);
            Vector3 forwardVec = new Vector3(-(float)Math.Sin(rad), (float)Math.Cos(rad), 0);

            int spawnIndex = 0;
            foreach (Vehicle v in _spawnedVehicles) {
                if (v == null || !v.Exists()) continue;
                if (v.IsVisible) continue; // Skip already visible ones (extraction team)
                
                // Stagger them behind the landing zone along the road perfectly
                Vector3 spawnPos = baseNode + (forwardVec * -12.0f * spawnIndex);
                float carGroundZ = World.GetGroundHeight(new Vector2(spawnPos.X, spawnPos.Y));
                if (carGroundZ > 0.1f) spawnPos.Z = carGroundZ;
                
                v.Position = spawnPos;
                v.Heading = roadHeading;
                v.IsVisible = true;
                v.IsCollisionEnabled = true;
                v.IsPositionFrozen = false;
                v.IsEngineRunning = true;
                v.PlaceOnGround();
                
                if (v.AttachedBlip != null) v.AttachedBlip.Alpha = 255;
                
                foreach (Ped p in v.Occupants) {
                    p.IsVisible = true;
                }
                spawnIndex++;
            }

            // Restore all troops
            foreach (Soldier s in _army) {
                if (s == null || s.Entity == null || !s.Entity.Exists() || s.IsExtractionTeam) continue;
                s.Entity.IsVisible = true;
                s.Entity.IsCollisionEnabled = true;
                s.Entity.IsPositionFrozen = false;
                
                // Put them in their assigned vehicle
                if (s.AssignedVehicle != null && s.AssignedVehicle.Exists() && _spawnedVehicles.Contains(s.AssignedVehicle)) {
                    if (s.IsDriver && s.AssignedVehicle.IsSeatFree(VehicleSeat.Driver)) s.Entity.SetIntoVehicle(s.AssignedVehicle, VehicleSeat.Driver);
                    else if (s.AssignedVehicle.IsSeatFree(VehicleSeat.Any)) {
                        for (int i = -1; i < s.AssignedVehicle.PassengerCapacity; i++) {
                            if (s.AssignedVehicle.IsSeatFree((VehicleSeat)i)) {
                                s.Entity.SetIntoVehicle(s.AssignedVehicle, (VehicleSeat)i);
                                break;
                            }
                        }
                    }
                    else s.Entity.Position = baseNode;
                } else {
                    s.Entity.Position = baseNode;
                }
            }
            
            // Revert Extraction and EMP state
            IsExtractingValkyrie = false;
            _empEnabled = _empWasEnabledBeforeExtraction;
            if (!_empEnabled) Notification.Show("~p~EMP Exclusion Zone deactivated.", false);
            
            // Transition Extraction Helicopter to Air Support Mode!
            if (_extractionHeli != null && _extractionHeli.Exists() && !_extractionHeli.IsDead) {
                if (!_airSupports.Contains(_extractionHeli)) {
                    _airSupports.Add(_extractionHeli);
                    _airPilots.Add(_extractionPilot);
                }
                foreach (Soldier s in _army) {
                    if (s.IsExtractionTeam && s.AssignedVehicle == _extractionHeli) {
                        s.IsExtractionTeam = false; // They are now regular soldiers providing air support!
                    }
                }
                if (_extractionPilot != null && _extractionPilot.Exists()) {
                    _extractionPilot.Task.ClearAll(); // Clear landing tasks so they begin chasing the player in the sky
                }
                Notification.Show("~g~Extraction Complete. Valkyrie providing Air Support.", false);
            }
            
            FibezConvoy.CurrentEscortMode.Clear(); // Force immediate escort assignment!
            _lastEscortReissue.Clear();
            
            Notification.Show("~g~Motorcade converging on Landing Zone.", false);
        }

        private void OnAborted(object sender, EventArgs e) { DisbandAll(true); }
    }
}


