using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;

namespace FibezIntelligenceMod
{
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
        public Vehicle AssignedVehicle = null;
        public VehicleSeat AssignedSeat = VehicleSeat.Any;

        private long _lastReissue = 0;
        private int _stuckTicks = 0;
        private long _lastWarpTimeMs = 0;
        public int IgnoreCombatUntil = 0;
        private Vector3 _perimeterOffset = Vector3.Zero;
        private static readonly Random RNG = new Random();
        private static long _lastStuckNotify = 0;
        private string _lastLogState = "";

        private void LogStateChange(string state)
        {
            if (_lastLogState != state)
            {
                Logger.Log(string.Format("Soldier [Squad: {0}] -> {1}", Squad.ToString(), state));
                _lastLogState = state;
            }
        }

        public Soldier(Ped ped, SquadType squad, bool isDriver, bool isGunner, Vehicle veh, VehicleSeat seat = VehicleSeat.Any)
        {
            Entity = ped;
            Squad = squad;
            IsDriver = isDriver;
            IsGunner = isGunner;
            AssignedVehicle = veh;
            AssignedSeat = seat;

            Function.Call(Hash.SET_PED_COMBAT_ABILITY, Entity, 2);

            int combatMovement = 2; // Offensive
            if (squad == SquadType.Alpha) combatMovement = 1; // Defensive close-protection
            else if (squad == SquadType.Charlie) combatMovement = 3; // Aggressive flanking
            Function.Call(Hash.SET_PED_COMBAT_MOVEMENT, Entity, combatMovement);

            Function.Call(Hash.SET_PED_COMBAT_RANGE, Entity, 2);
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, true);
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 2, true);
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 3, !isGunner);
            Function.Call(Hash.SET_PED_ACCURACY, Entity, 100);

            AttachedBlip = ped.AddBlip();
            AttachedBlip.Scale = 0.72f;
            UpdateBlip();
        }

        public void ClearPerimeter()
        {
            _perimeterOffset = Vector3.Zero;
        }

        public void UpdateBlip()
        {
            if (AttachedBlip == null || !AttachedBlip.Exists()) return;
            switch (Squad)
            {
                case SquadType.Alpha:
                    AttachedBlip.Color = BlipColor.Blue;
                    AttachedBlip.Name = "Secret Service";
                    break;
                case SquadType.Bravo:
                    AttachedBlip.Color = BlipColor.Green;
                    AttachedBlip.Name = "FIB Strike Team";
                    break;
                case SquadType.Charlie:
                    AttachedBlip.Color = BlipColor.Yellow;
                    AttachedBlip.Name = "Ghost Patrol";
                    break;
                case SquadType.Delta:
                    AttachedBlip.Color = BlipColor.Purple;
                    AttachedBlip.Name = "Heavy Escort";
                    break;
            }
        }

        public void ForceRecall(Ped vip, List<Vehicle> spawnedVehicles, bool isParadeMode)
        {
            IsRecalled = true;
            IsExtracting = false;
            _lastReissue = 0;
            _stuckTicks = 0;
            IgnoreCombatUntil = Game.GameTime + 6000;

            if (Entity != null && Entity.Exists() && !Entity.IsDead)
            {
                if (!IsGunner && !(Entity.IsInVehicle() && Entity.CurrentVehicle != null && Entity.CurrentVehicle.Driver == Entity))
                {
                    Entity.Task.ClearAll();
                }
            }
        }

        public void UpdateFSM(Ped vip, List<Vehicle> spawnedVehicles, int playerGroup, bool isParadeMode, ROE roe)
        {
            if (Entity == null || !Entity.Exists() || Entity.IsDead) return;
            if (vip == null || !vip.Exists() || vip.IsDead) return;

            bool vipInAircraft = vip.IsInVehicle() && vip.CurrentVehicle != null && (vip.CurrentVehicle.Model.IsHelicopter || vip.CurrentVehicle.Model.IsPlane);

            if (IsExtracting)
            {
                if (!vip.IsInVehicle())
                {
                    Entity.BlockPermanentEvents = true;
                    if (AssignedVehicle != null && AssignedVehicle.Exists() && !Entity.IsInVehicle())
                    {
                        long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                        if (now - _lastReissue > 3000)
                        {
                            Entity.Task.EnterVehicle(AssignedVehicle, VehicleSeat.Any, -1, 2.0f, EnterVehicleFlags.None);
                            _lastReissue = now;
                        }
                    }
                    return;
                }
                IsExtracting = false;
            }

            bool vipIsOnFoot = !vip.IsInVehicle();
            if (FibezIntelligence.CurrentMountState == MountState.ForceDismount) vipIsOnFoot = true;
            else if (FibezIntelligence.CurrentMountState == MountState.ForceMount) vipIsOnFoot = false;

            ApplyROE(vip, roe);

            if (!IsRecalled)
            {
                Function.Call(Hash.REMOVE_PED_FROM_GROUP, Entity);
                return;
            }

            if (vipIsOnFoot)
            {
                UpdateOnFootPerimeter(vip, spawnedVehicles, playerGroup);
            }
            else
            {
                UpdateVehicleDuty(vip, spawnedVehicles, isParadeMode, vipInAircraft, roe);
            }
        }

        private void ApplyROE(Ped vip, ROE roe)
        {
            bool driverInTransit = IsDriver && Entity.IsInVehicle() && Entity.CurrentVehicle != null &&
                                   (Entity.CurrentVehicle.Position.DistanceTo(vip.Position) > 35.0f || Entity.CurrentVehicle.Speed > 2.5f);
            bool retreating = Game.GameTime < IgnoreCombatUntil;

            // Keep passengers inside moving/stopped escort cars unless VIP dismounted or ForceDismount is active
            bool vipInVehicleNow = vip.IsInVehicle() && FibezIntelligence.CurrentMountState != MountState.ForceDismount;
            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 3, !IsGunner && !vipInVehicleNow);

            switch (roe)
            {
                case ROE.ReturnFireOnly:
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, false);
                    Entity.BlockPermanentEvents = driverInTransit || retreating;
                    break;

                case ROE.CrowdControl:
                    if (!Entity.Weapons.HasWeapon(WeaponHash.StunGun))
                    {
                        Entity.Weapons.Give(WeaponHash.StunGun, 9999, true, true);
                    }
                    else if (Entity.Weapons.Current.Hash != WeaponHash.StunGun && !IsGunner)
                    {
                        Entity.Weapons.Select(WeaponHash.StunGun);
                    }
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, true);
                    Entity.BlockPermanentEvents = driverInTransit || retreating;
                    break;

                case ROE.Transporter:
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, !IsDriver);
                    Entity.BlockPermanentEvents = IsDriver || driverInTransit || retreating;
                    break;

                case ROE.Presidential:
                case ROE.Executive:
                    Entity.Accuracy = 100;
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, true);
                    Entity.BlockPermanentEvents = driverInTransit || retreating;
                    break;

                case ROE.Gangster:
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, true);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 2, true);
                    Entity.BlockPermanentEvents = IsDriver && retreating;
                    break;

                default: // Aggressive
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 46, true);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, Entity, 5, true);
                    Entity.BlockPermanentEvents = driverInTransit || retreating;
                    break;
            }
        }

        private void UpdateOnFootPerimeter(Ped vip, List<Vehicle> spawnedVehicles, int playerGroup)
        {
            if (IsGunner || (Entity.IsInVehicle() && Entity.CurrentVehicle != null && Entity.CurrentVehicle.Model.IsHelicopter))
            {
                return;
            }

            if (Entity.IsInVehicle())
            {
                long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                Vehicle curV = Entity.CurrentVehicle;
                bool isForceDismount = FibezIntelligence.CurrentMountState == MountState.ForceDismount;
                int myRank = spawnedVehicles != null ? spawnedVehicles.IndexOf(curV) : 0;
                if (myRank < 0) myRank = 0;

                float distToVip = curV.Position.DistanceTo(vip.Position);
                bool readyToBail = (distToVip <= (isForceDismount ? 52.0f : 48.0f) && curV.Speed < 3.5f) ||
                                   (vip.IsInCombat && distToVip <= 58.0f && curV.Speed < 4.5f);

                if (!readyToBail)
                {
                    if (IsDriver && curV.Speed < 1.8f && distToVip > 70.0f)
                    {
                        _stuckTicks++;
                        int stuckThreshold = curV.IsOnScreen ? 500 : 200;
                        if (_stuckTicks > stuckThreshold)
                        {
                            ForceWarp(vip, 30.0f + (myRank * 9.0f), myRank, spawnedVehicles);
                            _stuckTicks = 0;
                        }
                    }
                    else
                    {
                        _stuckTicks = 0;
                    }
                    return;
                }

                if (now - _lastReissue > 1200)
                {
                    LogStateChange("Dismount - Exiting vehicle near VIP");
                    Entity.Task.LeaveVehicle(LeaveVehicleFlags.None);
                    _lastReissue = now;
                }
                return;
            }

            // Guard is already on foot
            long nowMs = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            if (Entity.IsInCombat || vip.IsInCombat)
            {
                float currentDist = Entity.Position.DistanceTo(vip.Position);
                float maxCombatSpread = (Squad == SquadType.Alpha) ? 14.0f : 26.0f;
                if (currentDist > maxCombatSpread && nowMs - _lastReissue > 1800)
                {
                    Entity.Task.ClearAll();
                    Function.Call(Hash.TASK_GO_TO_ENTITY, Entity, vip, -1, 5.0f, 2.0f, 1073741824, 0);
                    _lastReissue = nowMs;
                    return;
                }

                if (!Entity.IsInCombat && vip.IsInCombat)
                {
                    Entity.Task.FightAgainstHatedTargets(150.0f);
                }
                _lastReissue = nowMs + 600;
                return;
            }

            if (nowMs - _lastReissue <= 1200) return;

            bool isSwarm = FibezIntelligence.CurrentFormation == FormationType.Swarm;

            if (IsDriver && AssignedVehicle != null && AssignedVehicle.Exists() && !AssignedVehicle.IsDead &&
                AssignedVehicle.Position.DistanceTo(vip.Position) <= 32.0f)
            {
                if (_perimeterOffset == Vector3.Zero)
                {
                    _perimeterOffset = new Vector3(-1.5f, 2.5f, 0f);
                }

                Vector3 guardPos = AssignedVehicle.Position + AssignedVehicle.RightVector * _perimeterOffset.X + AssignedVehicle.ForwardVector * _perimeterOffset.Y;
                if (Entity.Position.DistanceTo(guardPos) > 3.0f)
                {
                    Entity.Task.RunTo(guardPos);
                }
                else
                {
                    Entity.Task.GuardCurrentPosition();
                    Entity.Task.TurnTo(vip, 2000);
                }
                _lastReissue = nowMs;
                return;
            }

            if (_perimeterOffset == Vector3.Zero)
            {
                float angle;
                if (AssignedVehicle != null && spawnedVehicles.Contains(AssignedVehicle))
                {
                    float baseAngle = 0f;
                    if (AssignedSeat == VehicleSeat.Passenger) baseAngle = 0f;
                    else if (AssignedSeat == VehicleSeat.LeftRear) baseAngle = (float)(Math.PI * 1.5);
                    else if (AssignedSeat == VehicleSeat.RightRear) baseAngle = (float)(Math.PI * 0.5);
                    else baseAngle = (float)Math.PI;

                    int myRank = spawnedVehicles.IndexOf(AssignedVehicle);
                    angle = baseAngle + (myRank * 0.4f);
                }
                else
                {
                    angle = (float)(RNG.NextDouble() * Math.PI * 2.0);
                }

                float minRadius = isSwarm ? (Squad == SquadType.Alpha ? 6f : Squad == SquadType.Bravo ? 12f : 18f)
                                          : (Squad == SquadType.Alpha ? 2.5f : Squad == SquadType.Bravo ? 4.5f : 6.5f);
                float maxRadius = isSwarm ? (Squad == SquadType.Alpha ? 10f : Squad == SquadType.Bravo ? 18f : 26f)
                                          : (Squad == SquadType.Alpha ? 4.5f : Squad == SquadType.Bravo ? 7.5f : 9.5f);

                float radius = minRadius + (float)(RNG.NextDouble() * (maxRadius - minRadius));
                _perimeterOffset = new Vector3((float)Math.Cos(angle) * radius, (float)Math.Sin(angle) * radius, 0f);
            }

            Vector3 targetPos = vip.Position + _perimeterOffset;
            float distToVipFoot = Entity.Position.DistanceTo(vip.Position);

            if (distToVipFoot > 95.0f)
            {
                Entity.Position = targetPos;
                Entity.Task.ClearAll();
                _stuckTicks = 0;
            }
            else if (distToVipFoot > 30.0f)
            {
                Entity.Task.RunTo(targetPos);
                if (vip.Velocity.Length() > 2.5f && distToVipFoot > 90.0f && nowMs - _lastStuckNotify > 30000)
                {
                    Notification.Show("~b~[RADIO] Guard: VIP is too far! We're falling behind!", false);
                    _lastStuckNotify = nowMs;
                }
                _stuckTicks = 0;
            }
            else if (Entity.Position.DistanceTo(targetPos) > 2.8f)
            {
                Entity.Task.RunTo(targetPos);
            }
            else
            {
                Entity.Task.GuardCurrentPosition();
                Entity.Task.TurnTo(vip, 2000);
            }
            _lastReissue = nowMs;
        }

        private void UpdateVehicleDuty(Ped vip, List<Vehicle> spawnedVehicles, bool isParadeMode, bool vipInAircraft, ROE roe)
        {
            _perimeterOffset = Vector3.Zero;

            if (Entity.IsInVehicle())
            {
                Vehicle v = Entity.CurrentVehicle;
                if (v == null || !v.Exists()) return;

                if (v.Driver == Entity)
                {
                    Entity target = (Entity)vip.CurrentVehicle ?? vip;
                    int rank = spawnedVehicles.IndexOf(v);
                    if (rank < 0) rank = 0;

                    float distToVip = v.Position.DistanceTo(target.Position);
                    if (distToVip > 45.0f || IsDriver)
                    {
                        Entity.BlockPermanentEvents = true;
                    }

                    long nowMs = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                    float outOfSightDist = 70.0f + (rank * 12.0f);
                    float tpLimit = (!v.IsOnScreen && target.Speed > 15.0f)
                        ? Math.Max(125.0f, outOfSightDist + 55.0f)
                        : Math.Max(165.0f, outOfSightDist + 85.0f);

                    if (!vipInAircraft && distToVip > tpLimit && (nowMs - _lastWarpTimeMs > 8500))
                    {
                        _lastWarpTimeMs = nowMs;
                        ForceWarp(vip, outOfSightDist, rank, spawnedVehicles);
                    }
                }
                else if (!IsGunner && !v.Model.IsHelicopter)
                {
                    if (roe == ROE.Aggressive || roe == ROE.CrowdControl || roe == ROE.Gangster)
                    {
                        Entity.BlockPermanentEvents = false;
                    }
                }
                return;
            }

            // On foot while VIP is in vehicle -> board assigned or nearest free convoy vehicle
            if (isParadeMode && AssignedVehicle != null && AssignedVehicle.Exists() && Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, AssignedVehicle))
            {
                // Always try AssignedVehicle cleanly during Parade
            }

            Vehicle targetV = null;
            if (IsGunner)
            {
                targetV = AssignedVehicle;
            }
            else if (vip.CurrentVehicle != null && AllowedInVipCar && Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, vip.CurrentVehicle))
            {
                targetV = vip.CurrentVehicle;
            }
            else
            {
                targetV = AssignedVehicle;
                if (targetV == null || !targetV.Exists() || !Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, targetV))
                {
                    targetV = GetNearestVehicle(spawnedVehicles);
                    if (targetV == null && AllowedInVipCar)
                    {
                        targetV = vip.CurrentVehicle;
                    }
                }
            }

            long nowTick = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            if (targetV == null || !targetV.Exists() || !Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, targetV))
            {
                if (nowTick - _lastReissue > 2500)
                {
                    float distVip = Entity.Position.DistanceTo(vip.Position);
                    if (distVip > 12.0f) Entity.Task.RunTo(vip.Position);
                    else
                    {
                        Entity.Task.GuardCurrentPosition();
                        Entity.Task.TurnTo(vip, 2000);
                    }
                    _lastReissue = nowTick;
                }
                return;
            }

            VehicleSeat seatToUse = (targetV == AssignedVehicle || IsGunner) ? AssignedSeat : VehicleSeat.Any;
            float distToTargetV = Entity.Position.DistanceTo(targetV.Position);
            bool vipMovingFast = (vip.IsInVehicle() && vip.CurrentVehicle != null && vip.CurrentVehicle.Speed > 6.0f);

            if ((targetV.Speed >= 5.5f && distToTargetV > 28.0f) || (vipMovingFast && distToTargetV > 32.0f))
            {
                if (nowTick - _lastReissue > 1000)
                {
                    _stuckTicks++;
                    if (_stuckTicks >= 2 || distToTargetV > 65.0f)
                    {
                        VehicleSeat safeSeat = FindFreeSeat(targetV, seatToUse);
                        if (safeSeat != VehicleSeat.Any)
                        {
                            Entity.SetIntoVehicle(targetV, safeSeat);
                            _stuckTicks = 0;
                            _lastReissue = nowTick;
                            return;
                        }
                    }
                    Entity.Task.RunTo(targetV.Position);
                    _lastReissue = nowTick;
                }
            }
            else if (distToTargetV > 60.0f)
            {
                if (nowTick - _lastReissue > 1500)
                {
                    Entity.Task.RunTo(targetV.Position);
                    _stuckTicks = 0;
                    _lastReissue = nowTick;
                }
            }
            else if (targetV.Speed < 8.0f)
            {
                if (nowTick - _lastReissue > 2400)
                {
                    _stuckTicks++;
                    if (_stuckTicks > 4)
                    {
                        VehicleSeat safeSeat = FindFreeSeat(targetV, seatToUse);
                        if (safeSeat != VehicleSeat.Any)
                        {
                            Entity.SetIntoVehicle(targetV, safeSeat);
                            _stuckTicks = 0;
                            _lastReissue = nowTick;
                            return;
                        }
                    }
                    Entity.BlockPermanentEvents = false;
                    Entity.Task.ClearAll();
                    Entity.Task.EnterVehicle(targetV, seatToUse, -1, 2.0f, EnterVehicleFlags.None);
                    _lastReissue = nowTick;
                }
            }
            else if (nowTick - _lastReissue > 1000)
            {
                Entity.Task.RunTo(targetV.Position);
                _lastReissue = nowTick;
            }
        }

        private VehicleSeat FindFreeSeat(Vehicle veh, VehicleSeat preferred)
        {
            if (preferred != VehicleSeat.Any && veh.IsSeatFree(preferred)) return preferred;
            for (int i = 0; i < veh.PassengerCapacity; i++)
            {
                if (veh.IsSeatFree((VehicleSeat)i)) return (VehicleSeat)i;
            }
            if (veh.IsSeatFree(VehicleSeat.Driver)) return VehicleSeat.Driver;
            return VehicleSeat.Any;
        }

        public void ForceWarp(Ped vip, float rearDist, int rank, List<Vehicle> spawnedVehicles = null)
        {
            Vehicle v = Entity.CurrentVehicle;
            if (v == null || !v.Exists() || vip == null || !vip.Exists()) return;

            Entity target = (Entity)vip.CurrentVehicle ?? vip;
            float baseRearDist = Math.Max(42.0f, rearDist) + (rank * 13.0f);
            float targetHeading = target.Heading;

            Vector3 targetFwd2D = new Vector3(target.ForwardVector.X, target.ForwardVector.Y, 0f);
            if (targetFwd2D.Length() > 0.01f) targetFwd2D = targetFwd2D.Normalized;

            // Find the current last active vehicle in the parade so far stragglers rejoin cleanly at the tail
            Entity tailRef = target;
            float tailDistFromVip = 0f;
            if (spawnedVehicles != null)
            {
                for (int i = 0; i < spawnedVehicles.Count; i++)
                {
                    Vehicle sv = spawnedVehicles[i];
                    if (sv == null || !sv.Exists() || sv.IsDead || sv == v || sv == vip.CurrentVehicle || sv.Model.IsHelicopter) continue;
                    float dVip = sv.Position.DistanceTo(target.Position);
                    if (dVip < 115.0f)
                    {
                        Vector3 toSv2D = new Vector3(sv.Position.X - target.Position.X, sv.Position.Y - target.Position.Y, 0f);
                        if (toSv2D.Length() > 5.0f && (targetFwd2D.Length() < 0.5f || Vector3.Dot(toSv2D.Normalized, targetFwd2D) < -0.15f))
                        {
                            if (dVip > tailDistFromVip)
                            {
                                tailDistFromVip = dVip;
                                tailRef = sv;
                            }
                        }
                    }
                }
            }

            Vector3 tpPos = (tailRef != target)
                ? (tailRef.Position - tailRef.ForwardVector * 14.0f)
                : (target.Position - target.ForwardVector * baseRearDist);
            OutputArgument finalNode = new OutputArgument();
            OutputArgument finalHeading = new OutputArgument();
            bool foundNode = false;

            int[] nodeTypes = new int[] { 0, 1 };
            for (int ntIdx = 0; ntIdx < nodeTypes.Length && !foundNode; ntIdx++)
            {
                for (int stepBack = 0; stepBack < 6 && !foundNode; stepBack++)
                {
                    Vector3 probePos = (tailRef != target)
                        ? (tailRef.Position - tailRef.ForwardVector * (14.0f + stepBack * 12.0f))
                        : (target.Position - target.ForwardVector * (baseRearDist + stepBack * 12.0f));
                    if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING, probePos.X, probePos.Y, probePos.Z, finalNode, finalHeading, nodeTypes[ntIdx], 3.0f, 0))
                    {
                        Vector3 candidate = finalNode.GetResult<Vector3>();
                        if (Math.Abs(candidate.Z - target.Position.Z) >= 18.0f) continue;
                        if (!Function.Call<bool>(Hash.IS_POINT_ON_ROAD, candidate.X, candidate.Y, candidate.Z, 0)) continue;

                        Vector3 toCand2D = new Vector3(candidate.X - target.Position.X, candidate.Y - target.Position.Y, 0f);
                        float dist2D = toCand2D.Length();
                        if (dist2D < 22.0f) continue;
                        if (targetFwd2D.Length() > 0.5f && Vector3.Dot(toCand2D / dist2D, targetFwd2D) > -0.45f) continue;

                        tpPos = candidate;
                        float roadH = finalHeading.GetResult<float>();
                        float hDiff = Math.Abs(((roadH - target.Heading + 540f) % 360f) - 180f);
                        if (hDiff > 90f) roadH = (roadH + 180f) % 360f;
                        targetHeading = roadH;
                        foundNode = true;
                    }
                }
            }

            Vector3 originalTpPos = tpPos;
            bool occupied = true;
            int pushBackAttempts = 0;
            while (occupied && pushBackAttempts < 12)
            {
                occupied = false;
                Vehicle[] nearVehs = World.GetNearbyVehicles(tpPos, 8.5f);
                foreach (Vehicle nearV in nearVehs)
                {
                    if (nearV != null && nearV.Exists() && nearV != v)
                    {
                        occupied = true;
                        break;
                    }
                }
                if (occupied)
                {
                    pushBackAttempts++;
                    Vector3 backProbe = originalTpPos - target.ForwardVector * (12.0f * pushBackAttempts);
                    if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING, backProbe.X, backProbe.Y, backProbe.Z, finalNode, finalHeading, 0, 3.0f, 0))
                    {
                        Vector3 cand = finalNode.GetResult<Vector3>();
                        Vector3 toCand2D = new Vector3(cand.X - target.Position.X, cand.Y - target.Position.Y, 0f);
                        float d2D = toCand2D.Length();
                        if (d2D >= 22.0f && (targetFwd2D.Length() < 0.5f || Vector3.Dot(toCand2D / d2D, targetFwd2D) <= -0.40f))
                        {
                            tpPos = cand;
                            float roadH = finalHeading.GetResult<float>();
                            float hDiff = Math.Abs(((roadH - target.Heading + 540f) % 360f) - 180f);
                            if (hDiff > 90f) roadH = (roadH + 180f) % 360f;
                            targetHeading = roadH;
                            continue;
                        }
                    }
                    tpPos = backProbe;
                }
            }

            Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, v, tpPos.X, tpPos.Y, tpPos.Z, false, false, false);
            v.Heading = targetHeading;
            v.RotationVelocity = Vector3.Zero;
            v.PlaceOnGround();
            Function.Call(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, v);
            v.MaxSpeed = 55.0f;

            Vehicle tv = target as Vehicle;
            if (tv != null)
            {
                if (!foundNode)
                {
                    v.Velocity = Vector3.Zero;
                    v.Speed = 0.0f;
                }
                else
                {
                    float safeSpeed = Math.Min(tv.Speed * 0.75f, 20.0f);
                    v.Velocity = v.ForwardVector * safeSpeed;
                    v.Speed = safeSpeed;
                }
            }

            Entity.Task.ClearAll();
            FibezIntelligence.CurrentEscortMode.Remove(v);
        }

        private Vehicle GetNearestVehicle(List<Vehicle> list)
        {
            Vehicle nearest = null;
            float minDist = float.MaxValue;
            foreach (Vehicle v in list)
            {
                if (v != null && v.Exists() && !v.IsDead && Function.Call<bool>(Hash.ARE_ANY_VEHICLE_SEATS_FREE, v))
                {
                    float d = Entity.Position.DistanceToSquared(v.Position);
                    if (d < minDist) { minDist = d; nearest = v; }
                }
            }
            return nearest;
        }
    }
}
