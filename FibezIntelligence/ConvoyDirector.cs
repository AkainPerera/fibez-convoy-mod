using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;

namespace FibezIntelligenceMod
{
    public partial class FibezIntelligence : Script
    {
        private sealed class ConvoyMotionState
        {
            public long NextTrafficCheck = 0;
            public float TrafficSpeedLimit = 85.0f;
            public long NextLaneCheck = 0;
            public long ColumnFallbackUntil = 0;
            public long LastBrakeAction = 0;
            public long CruiseTime = 0;
            public float CruiseCommand = 0f;
            public bool Joining = false;
            public float HalfLength = 2.5f;
            public float HalfWidth = 1.0f;
            public bool DimsCached = false;
        }

        private Dictionary<Vehicle, Entity> _lastEscortTarget = new Dictionary<Vehicle, Entity>();
        private Dictionary<Vehicle, bool> _isHoldingLine = new Dictionary<Vehicle, bool>();
        private Dictionary<Vehicle, VehicleRole> _vehicleRoles = new Dictionary<Vehicle, VehicleRole>();
        private Dictionary<Vehicle, ConvoyMotionState> _motionStates = new Dictionary<Vehicle, ConvoyMotionState>();
        private Vehicle _paradeLimitedVehicle = null;

        private ConvoyMotionState GetMotionState(Vehicle v)
        {
            ConvoyMotionState st;
            if (!_motionStates.TryGetValue(v, out st))
            {
                st = new ConvoyMotionState();
                try
                {
                    using (OutputArgument outMin = new OutputArgument())
                    using (OutputArgument outMax = new OutputArgument())
                    {
                        Function.Call(Hash.GET_MODEL_DIMENSIONS, v.Model.Hash, outMin, outMax);
                        Vector3 mn = outMin.GetResult<Vector3>();
                        Vector3 mx = outMax.GetResult<Vector3>();
                        st.HalfLength = Math.Max(1.0f, Math.Min(8.0f, (mx.Y - mn.Y) * 0.5f));
                        st.HalfWidth = Math.Max(0.4f, Math.Min(2.5f, (mx.X - mn.X) * 0.5f));
                        st.DimsCached = true;
                    }
                }
                catch { }
                _motionStates[v] = st;
            }
            return st;
        }

        private void ApplyParadeSpeedCap(Vehicle target)
        {
            if (_paradeLimitedVehicle == target) return;
            const Hash setMaxSpeedHash = (Hash)0xBAA045B4E42F3C06UL;
            if (_paradeLimitedVehicle != null && _paradeLimitedVehicle.Exists())
            {
                Function.Call(setMaxSpeedHash, _paradeLimitedVehicle, 0.0f);
            }
            _paradeLimitedVehicle = target;
            if (_paradeLimitedVehicle != null && _paradeLimitedVehicle.Exists())
            {
                Function.Call(setMaxSpeedHash, _paradeLimitedVehicle, 8.5f);
            }
        }

        public void SetVehicleRole(Vehicle veh, VehicleRole role)
        {
            if (veh == null || !veh.Exists()) return;
            _vehicleRoles[veh] = role;
        }

        public VehicleRole GetVehicleRole(Vehicle veh)
        {
            if (veh != null && _vehicleRoles.ContainsKey(veh))
            {
                return _vehicleRoles[veh];
            }
            return VehicleRole.Standard;
        }

        private bool IsVehicleInActiveManeuver(Vehicle v, long now)
        {
            if (v == null) return false;
            if (_leapfrogActive && (now - _leapfrogTime < 7500) && _leapfrogVehicles != null)
            {
                for (int i = 0; i < _leapfrogVehicles.Length; i++)
                {
                    if (_leapfrogVehicles[i] == v) return true;
                }
            }
            if (_rammingVehicle == v && now < _rammingUntil)
            {
                return true;
            }
            return false;
        }

        private void ClearTaskTrackingForVehicle(Vehicle v)
        {
            if (v == null) return;
            CurrentEscortMode.Remove(v);
            _lastEscortTarget.Remove(v);
            _isHoldingLine.Remove(v);
            ConvoyMotionState st;
            if (_motionStates.TryGetValue(v, out st))
            {
                st.Joining = false;
                st.CruiseCommand = 0f;
                st.CruiseTime = 0;
            }
        }

        private bool IsWaitingForGuards(Vehicle v)
        {
            if (v == null || !v.Exists()) return false;
            Ped p = Game.Player.Character;
            if (p != null && p.Exists())
            {
                Entity leader = (Entity)p.CurrentVehicle ?? p;
                if (leader.Speed >= 3.0f || v.Position.DistanceTo(leader.Position) > 22.0f)
                {
                    return false;
                }
            }
            foreach (Soldier s in _army)
            {
                if (s != null && s.AssignedVehicle == v && s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && !s.IsDriver && !s.IsGunner)
                {
                    if (!s.Entity.IsInVehicle(v) && s.Entity.Position.DistanceTo(v.Position) <= 18.0f)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void UpdateEscort()
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists()) return;
            Entity leader = (Entity)p.CurrentVehicle ?? p;

            float leaderSpeed = leader.Speed;
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;

            if (_leapfrogActive && _leapfrogVehicles != null)
            {
                bool shouldRelease = (now - _leapfrogTime >= 7500);
                if (!shouldRelease && (now - _leapfrogTime > 2200) && p.CurrentVehicle != null)
                {
                    for (int i = 0; i < _leapfrogVehicles.Length; i++)
                    {
                        Vehicle lv = _leapfrogVehicles[i];
                        if (lv != null && lv.Exists() && lv.Position.DistanceTo(leader.Position) < 20.0f)
                        {
                            shouldRelease = true;
                            break;
                        }
                    }
                }
                if (shouldRelease)
                {
                    _leapfrogActive = false;
                    _leapfrogVehicles = new Vehicle[2];
                }
            }

            bool vipOffRoad = !Function.Call<bool>(Hash.IS_POINT_ON_ROAD, leader.Position.X, leader.Position.Y, leader.Position.Z, leader);

            int activeConvoyIndex = 0;
            Vehicle actualVehicleAhead = null;
            Vehicle leadVanguardCar = null;
            Vehicle[] flankWings = new Vehicle[2];

            foreach (Vehicle v in _spawnedVehicles)
            {
                if (v == null || !v.Exists() || v.IsDead || v.Model.IsHelicopter || p.CurrentVehicle == v) continue;
                if (v.Driver == null || !v.Driver.Exists() || v.Driver.IsDead || !v.Driver.IsAlive) continue;

                ConvoyMotionState st = GetMotionState(v);
                if (!_lastEscortReissue.ContainsKey(v)) _lastEscortReissue[v] = 0;

                if (IsVehicleInActiveManeuver(v, now))
                {
                    v.MaxSpeed = 48.0f;
                    v.EnginePowerMultiplier = 1.35f;
                    v.EngineTorqueMultiplier = 1.05f;
                    ClearTaskTrackingForVehicle(v);
                    ClearCivilianTrafficAhead(v, now);
                    actualVehicleAhead = v;
                    activeConvoyIndex++;
                    continue;
                }

                if (IsWaitingForGuards(v))
                {
                    if (now - st.LastBrakeAction >= 450)
                    {
                        v.MaxSpeed = 0.0f;
                        Function.Call(Hash.SET_DRIVE_TASK_CRUISE_SPEED, v.Driver, 0.0f);
                        Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, v.Driver, v, 24, 450);
                        st.LastBrakeAction = now;
                        st.CruiseCommand = 0f;
                        st.CruiseTime = now;
                        _lastEscortReissue[v] = now;
                        ClearTaskTrackingForVehicle(v);
                    }
                    actualVehicleAhead = v;
                    activeConvoyIndex++;
                    continue;
                }

                // Valet / Dismounted Tactical Parking (fast staggered pull-up right beside VIP)
                if (!IsParadeMode && (p.CurrentVehicle == null || CurrentMountState == MountState.ForceDismount))
                {
                    float distToLeader = v.Position.DistanceTo(leader.Position);
                    float parkStopRadius = (CurrentFormation == FormationType.Swarm) ? 26.0f : Math.Min(44.0f, 14.0f + ((activeConvoyIndex / 2) * 7.5f));

                    if (distToLeader > parkStopRadius + 6.0f)
                    {
                        if (now - _lastEscortReissue[v] > 1100)
                        {
                            Vector3 parkPos;
                            if (CurrentFormation == FormationType.Swarm)
                            {
                                float angle = (360.0f / Math.Max(1, _spawnedVehicles.Count)) * activeConvoyIndex;
                                float radians = angle * (float)Math.PI / 180.0f;
                                parkPos = leader.Position + new Vector3((float)Math.Cos(radians) * 24.0f, (float)Math.Sin(radians) * 24.0f, 0f);
                            }
                            else
                            {
                                Vector3 dirFromVip = v.Position - leader.Position;
                                dirFromVip.Z = 0f;
                                dirFromVip = (dirFromVip.Length() > 1.0f) ? dirFromVip.Normalized : -leader.ForwardVector;
                                Vector3 lateral = new Vector3(-dirFromVip.Y, dirFromVip.X, 0f);
                                float sideOff = (activeConvoyIndex % 2 == 0) ? -4.5f : 4.5f;
                                parkPos = leader.Position + dirFromVip * parkStopRadius + lateral * sideOff;
                            }

                            float gz = World.GetGroundHeight(new Vector2(parkPos.X, parkPos.Y));
                            if (gz > 0.1f) parkPos.Z = gz + 0.5f;

                            v.MaxSpeed = 52.0f;
                            v.EnginePowerMultiplier = 2.0f;
                            v.EngineTorqueMultiplier = 1.10f;
                            // Allow 262183 (AvoidVehicles) on foot-valet approach so trailing cars smoothly bypass already-parked SUVs!
                            Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, v.Driver, v, parkPos.X, parkPos.Y, parkPos.Z, 42.0f, 0, v.Model.Hash, 262207, 4.0f, true);
                            Function.Call(Hash.SET_DRIVE_TASK_CRUISE_SPEED, v.Driver, 42.0f);
                            _lastEscortReissue[v] = now;
                        }
                    }
                    else if (v.Speed > 0.8f)
                    {
                        v.MaxSpeed = 0.0f;
                        Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, v.Driver, v, 1, 350);
                    }

                    ClearTaskTrackingForVehicle(v);
                    if (!IsFrontRole(v))
                    {
                        actualVehicleAhead = v;
                        activeConvoyIndex++;
                    }
                    continue;
                }

                // Aircraft VIP Ground Escort
                if (p.CurrentVehicle != null && (p.CurrentVehicle.Model.IsHelicopter || p.CurrentVehicle.Model.IsPlane))
                {
                    if (now - _lastEscortReissue[v] > 2500)
                    {
                        Vector3 dest = Game.IsWaypointActive ? World.WaypointPosition : leader.Position;
                        v.MaxSpeed = 35.0f;
                        Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD_LONGRANGE, v.Driver, v, dest.X, dest.Y, dest.Z, 28.0f, 262179, 15.0f);
                        _lastEscortReissue[v] = now;
                    }
                    actualVehicleAhead = v;
                    activeConvoyIndex++;
                    continue;
                }

                // Physical center-to-center spacing
                float desiredGap = 11.0f;
                if (SpacingIndex == 0) desiredGap = 9.5f;        // Glued
                else if (SpacingIndex == 2) desiredGap = 15.0f;  // Highway
                else if (SpacingIndex == 3) desiredGap = 10.0f + Math.Min(8.0f, v.Speed * 0.25f); // Adaptive
                if (IsParadeMode) desiredGap = 9.8f;

                bool usePureFollow = (CurrentFormation == FormationType.SingleFile || IsParadeMode);

                VehicleRole vehRole = GetVehicleRole(v);
                bool isFrontRole = (vehRole == VehicleRole.Vanguard || vehRole == VehicleRole.OutriderLeft || vehRole == VehicleRole.OutriderRight);

                Entity followTarget = (actualVehicleAhead != null && actualVehicleAhead.Exists()) ? (Entity)actualVehicleAhead : leader;
                int escortMode = -1;

                if (!IsParadeMode && followTarget.Speed > 5.0f)
                {
                    desiredGap += Math.Min(5.5f, followTarget.Speed * 0.18f);
                }

                if (isFrontRole)
                {
                    // Police bike outriders flank the Lead Vanguard cruiser when present, otherwise the VIP directly
                    bool isBikeOutrider = (vehRole == VehicleRole.OutriderLeft || vehRole == VehicleRole.OutriderRight);
                    followTarget = (isBikeOutrider && leadVanguardCar != null && leadVanguardCar.Exists()) ? (Entity)leadVanguardCar : leader;
                    usePureFollow = false;
                    if (vehRole == VehicleRole.Vanguard) { escortMode = 0; desiredGap = IsParadeMode ? 20.0f : 24.0f; }
                    else if (vehRole == VehicleRole.OutriderLeft) { escortMode = 1; desiredGap = 8.0f; }
                    else { escortMode = 2; desiredGap = 8.0f; }

                    // Dynamic flank-to-column tuck: if narrow street, sharp bend, or blocked lane, tuck bikes neatly behind lead
                    if (isBikeOutrider && ShouldUseColumnFallback(v, st, followTarget, escortMode == 1 ? -1 : 1, now))
                    {
                        usePureFollow = true;
                        escortMode = 99;
                        desiredGap = 11.0f;
                    }
                }
                else if (!usePureFollow && CurrentFormation == FormationType.Box)
                {
                    followTarget = leader;
                    if (activeConvoyIndex == 0) escortMode = 0;      // Front Vanguard
                    else if (activeConvoyIndex == 1) escortMode = 1; // Left Wing
                    else if (activeConvoyIndex == 2) escortMode = 2; // Right Wing
                    else if (activeConvoyIndex == 3) escortMode = -1; // Rear Guard
                    else
                    {
                        followTarget = (actualVehicleAhead != null && actualVehicleAhead.Exists()) ? (Entity)actualVehicleAhead : leader;
                        escortMode = -1;
                        usePureFollow = true;
                    }
                    if (activeConvoyIndex < 4) desiredGap = 10.5f;
                }
                else if (!usePureFollow && (CurrentFormation == FormationType.VFormation || CurrentFormation == FormationType.Swarm))
                {
                    int wingSide = activeConvoyIndex % 2;
                    followTarget = (flankWings[wingSide] != null && flankWings[wingSide].Exists()) ? (Entity)flankWings[wingSide] : leader;
                    escortMode = (wingSide == 0) ? 3 : 4;
                    if (CurrentFormation == FormationType.Swarm) desiredGap += 6.5f;
                    flankWings[wingSide] = v;
                }

                // Dynamic flank-to-column tuck for wing/chevron/box vehicles on bends or narrow/blocked streets
                if (!isFrontRole && !usePureFollow && (escortMode == 1 || escortMode == 2 || escortMode == 3 || escortMode == 4))
                {
                    int sideSign = (escortMode == 1 || escortMode == 3) ? -1 : 1;
                    if (ShouldUseColumnFallback(v, st, followTarget, sideSign, now))
                    {
                        followTarget = (actualVehicleAhead != null && actualVehicleAhead.Exists()) ? (Entity)actualVehicleAhead : leader;
                        escortMode = -1;
                        usePureFollow = true;
                    }
                }

                float distToVIP = v.Position.DistanceTo(leader.Position);
                float distToTarget = v.Position.DistanceTo(followTarget.Position);

                Function.Call(Hash.SET_DRIVER_ABILITY, v.Driver, 1.0f);
                Function.Call(Hash.SET_DRIVER_AGGRESSIVENESS, v.Driver, 0.0f);

                // Kinematic civilian & cross-traffic lookahead speed cap
                float trafficLimit = ComputeTrafficSpeedLimit(v, st, vehRole, now);

                // Synchronized Hold-in-Lane when stopped (only hold for traffic ahead when already inside active convoy bubble)
                float forwardOffset = Vector3.Dot(v.Position - followTarget.Position, followTarget.ForwardVector);
                bool wasHolding = _isHoldingLine.ContainsKey(v) && _isHoldingLine[v];
                float holdThreshold = wasHolding ? (desiredGap + 4.5f) : (desiredGap + 2.8f);
                bool shouldHold = (trafficLimit < 0.45f && distToVIP <= 42.0f) ||
                                  (!isFrontRole && leaderSpeed < 1.2f && followTarget.Speed < 1.2f && distToTarget <= holdThreshold) ||
                                  (isFrontRole && !usePureFollow && followTarget.Speed < 1.0f && forwardOffset >= desiredGap * 0.72f && forwardOffset <= desiredGap + 12.0f) ||
                                  (isFrontRole && usePureFollow && followTarget.Speed < 1.2f && distToTarget <= holdThreshold);

                if (shouldHold)
                {
                    _isHoldingLine[v] = true;
                    v.MaxSpeed = 0.0f;
                    v.EnginePowerMultiplier = 1.0f;
                    v.EngineTorqueMultiplier = 1.0f;
                    Function.Call(Hash.SET_DRIVE_TASK_CRUISE_SPEED, v.Driver, 0.0f);
                    if (v.Speed > 0.6f && (now - st.LastBrakeAction >= 450))
                    {
                        Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, v.Driver, v, 24, 450);
                        st.LastBrakeAction = now;
                        CurrentEscortMode.Remove(v);
                        _lastEscortTarget.Remove(v);
                    }
                    st.CruiseCommand = 0f;
                    st.CruiseTime = now;
                    v.IsSirenActive = _sirensEnabled;
                    if (vehRole == VehicleRole.Vanguard && leadVanguardCar == null) leadVanguardCar = v;
                    if (!isFrontRole)
                    {
                        actualVehicleAhead = v;
                        activeConvoyIndex++;
                    }
                    continue;
                }
                if (wasHolding)
                {
                    ClearTaskTrackingForVehicle(v);
                }
                _isHoldingLine[v] = false;

                // Adaptive driving style: weave past slow/parked traffic whenever catching up (>42m from VIP or >28m gap)
                bool joiningColumn = usePureFollow && (distToTarget > 28.0f || distToVIP > 42.0f || (st.Joining && distToTarget > 16.0f));
                bool styleFlipped = (joiningColumn != st.Joining);
                st.Joining = joiningColumn;

                // 262187 = column discipline + avoid empty parked cars; 262207 = full vehicle/empty/ped/object avoidance
                int drivingStyle = 262187;
                if (isFrontRole || !usePureFollow || joiningColumn)
                {
                    drivingStyle = 262207;
                }
                if (vipOffRoad && distToVIP < 25.0f)
                {
                    drivingStyle |= 4096;
                }

                bool isHeavyTruck = IsHeavyArmoredVehicle(v);
                bool isRecallBoost = (now < _recallBoostUntil);
                bool isFastChase = (leaderSpeed > 15.0f || isRecallBoost);

                float gapError = distToTarget - desiredGap;
                float vipGap = distToVIP - (desiredGap * (activeConvoyIndex + 1));
                float requiredSpeed;

                if (isFrontRole && !usePureFollow)
                {
                    // Front Vanguard / Outriders: pull forward into lead gap instead of braking in front of target bumper
                    if (forwardOffset < desiredGap * 0.85f)
                    {
                        float leadShortfall = desiredGap - forwardOffset;
                        float pushAdd = Math.Min(20.0f, Math.Max(4.0f, leadShortfall * 0.55f));
                        requiredSpeed = Math.Max(followTarget.Speed, 4.0f) + pushAdd;
                        if (isRecallBoost && requiredSpeed < 34.0f) requiredSpeed = 34.0f;
                    }
                    else if (forwardOffset <= desiredGap + 12.0f)
                    {
                        float fineError = desiredGap - forwardOffset;
                        requiredSpeed = Math.Max(0f, followTarget.Speed + fineError * 0.35f);
                    }
                    else
                    {
                        requiredSpeed = Math.Max(3.5f, followTarget.Speed * 0.72f);
                    }
                }
                else
                {
                    bool needCatchup = (gapError > (isFastChase ? 5.0f : 18.0f)) || (vipGap > 18.0f);

                    float basePace = followTarget.Speed;
                    if (needCatchup && leaderSpeed > basePace)
                    {
                        basePace = Math.Max(basePace, leaderSpeed);
                    }

                    float catchupGain = isFastChase ? 0.68f : 0.45f;
                    float maxAdd = isFastChase ? 26.0f : 15.0f;
                    float driveGap = Math.Max(gapError, vipGap * 0.55f);
                    requiredSpeed = basePace + Math.Min(maxAdd, driveGap * catchupGain);

                    // Kinematic ACC braking & anti-overshoot
                    bool leadIsSlower = (followTarget.Speed < leaderSpeed * 0.85f) || (v.Speed > followTarget.Speed + 2.5f) || (leaderSpeed < 10.0f);
                    bool nearVipOvershoot = !isFrontRole && (distToVIP < 36.0f) && (v.Speed > leaderSpeed + 4.0f);
                    if (gapError > 0f && (leadIsSlower || nearVipOvershoot) && !isRecallBoost)
                    {
                        float vLead = Math.Max(0f, followTarget.Speed);
                        float decel = isHeavyTruck ? 3.2f : 4.2f;
                        float safeApproach = (float)Math.Sqrt((vLead * vLead) + (2.0f * decel * gapError));
                        if (requiredSpeed > safeApproach) requiredSpeed = safeApproach;
                    }

                    if (nearVipOvershoot)
                    {
                        requiredSpeed = Math.Min(requiredSpeed, leaderSpeed + 2.5f);
                    }

                    if (gapError < 16.0f && gapError >= 0f && v.Speed > followTarget.Speed + 2.5f)
                    {
                        float dampCap = followTarget.Speed + Math.Max(0.5f, gapError * 0.45f);
                        if (requiredSpeed > dampCap) requiredSpeed = dampCap;
                    }

                    if (distToTarget < desiredGap * 0.94f)
                    {
                        requiredSpeed = Math.Max(0f, followTarget.Speed * 0.40f);
                    }
                }

                // Enforce civilian traffic lookahead limit
                if (trafficLimit < requiredSpeed)
                {
                    requiredSpeed = trafficLimit;
                }

                // Progressive release from stops so column moves smoothly (braking always immediate)
                if (st.CruiseTime > 0 && now > st.CruiseTime && (now - st.CruiseTime) < 800)
                {
                    float accel = isHeavyTruck ? 3.2f : 5.5f;
                    float rampCap = Math.Max(v.Speed, st.CruiseCommand) + accel * ((now - st.CruiseTime) / 1000.0f);
                    if (requiredSpeed > rampCap) requiredSpeed = rampCap;
                }
                st.CruiseCommand = requiredSpeed;
                st.CruiseTime = now;

                if (IsParadeMode)
                {
                    float paradeCruise = SpeedValues[0];
                    if (AutoDriveSpeedIndex == 0) paradeCruise = 8.5f;
                    float paradeMax = (distToTarget > desiredGap + 5.0f || distToVIP > 28.0f) ? 20.0f : paradeCruise + 1.8f;
                    if (requiredSpeed > paradeMax) requiredSpeed = paradeMax;
                }
                if (requiredSpeed < 0f) requiredSpeed = 0f;
                if (requiredSpeed > 72f) requiredSpeed = 72f;

                int taskTag = usePureFollow ? 99 : escortMode;
                bool modeChanged = !CurrentEscortMode.ContainsKey(v) || CurrentEscortMode[v] != taskTag;
                bool targetChanged = !_lastEscortTarget.ContainsKey(v) || _lastEscortTarget[v] != followTarget;
                bool stalledRecovery = (v.Speed < 0.7f && gapError > 4.0f && (now - _lastEscortReissue[v] > 2800));

                if (modeChanged || targetChanged || styleFlipped || stalledRecovery)
                {
                    float taskSpeed = Math.Max(IsParadeMode ? 10.0f : 26.0f, requiredSpeed + 5.0f);
                    if (usePureFollow)
                    {
                        Function.Call(Hash.TASK_VEHICLE_FOLLOW, v.Driver, v, followTarget, taskSpeed, drivingStyle, (int)Math.Round(desiredGap));
                    }
                    else
                    {
                        float noRoadsDist = (vipOffRoad && distToVIP < 25.0f) ? 18.0f : 2.5f;
                        Function.Call(Hash.TASK_VEHICLE_ESCORT, v.Driver, v, followTarget, escortMode, taskSpeed, drivingStyle, desiredGap, -1, noRoadsDist);
                    }
                    CurrentEscortMode[v] = taskTag;
                    _lastEscortTarget[v] = followTarget;
                    _lastEscortReissue[v] = now;
                }

                float cruiseTarget = Math.Max(0.8f, requiredSpeed);
                Function.Call(Hash.SET_DRIVE_TASK_CRUISE_SPEED, v.Driver, cruiseTarget);
                Function.Call(Hash.SET_DRIVE_TASK_MAX_CRUISE_SPEED, v.Driver, Math.Max(cruiseTarget + 5.0f, IsParadeMode ? 22.0f : 72.0f));
                v.MaxSpeed = Math.Max(0.8f, requiredSpeed);

                if (IsParadeMode && !isRecallBoost)
                {
                    bool paradeCatchup = (distToTarget > desiredGap + 5.0f || distToVIP > 28.0f);
                    v.EnginePowerMultiplier = paradeCatchup ? 1.55f : 1.0f;
                    v.EngineTorqueMultiplier = paradeCatchup ? 1.06f : 1.0f;
                }
                else if (isRecallBoost || (isFastChase && (gapError > 8.0f || vipGap > 14.0f)))
                {
                    v.EnginePowerMultiplier = isHeavyTruck ? 2.35f : 2.65f;
                    v.EngineTorqueMultiplier = 1.15f;
                }
                else if (gapError > 20.0f || vipGap > 24.0f)
                {
                    v.EnginePowerMultiplier = isHeavyTruck ? 1.95f : 2.15f;
                    v.EngineTorqueMultiplier = 1.10f;
                }
                else if (gapError > 10.0f)
                {
                    v.EnginePowerMultiplier = isHeavyTruck ? 1.45f : 1.55f;
                    v.EngineTorqueMultiplier = 1.05f;
                }
                else
                {
                    v.EnginePowerMultiplier = 1.10f;
                    v.EngineTorqueMultiplier = 1.0f;
                }

                HandleTimeBasedUnstick(v, leader, now, activeConvoyIndex);
                ClearCivilianTrafficAhead(v, now);
                v.IsSirenActive = _sirensEnabled;

                if (vehRole == VehicleRole.Vanguard && leadVanguardCar == null) leadVanguardCar = v;
                if (!isFrontRole)
                {
                    actualVehicleAhead = v;
                    activeConvoyIndex++;
                }
            }
        }

        private float ComputeTrafficSpeedLimit(Vehicle v, ConvoyMotionState st, VehicleRole role, long now)
        {
            if (now < st.NextTrafficCheck) return st.TrafficSpeedLimit;
            st.NextTrafficCheck = now + 300;

            Vector3 forward = v.ForwardVector;
            Vector3 right = new Vector3(forward.Y, -forward.X, 0f);
            float range = Math.Max(22.0f, Math.Min(85.0f, 17.0f + v.Speed * 2.0f));
            float limit = 85.0f;
            float decel = IsHeavyArmoredVehicle(v) ? 3.2f : 4.5f;

            Vehicle[] nearby = World.GetNearbyVehicles(v.Position, range);
            for (int i = 0; i < nearby.Length; i++)
            {
                Vehicle other = nearby[i];
                if (other == null || other == v || !other.Exists() || other.IsDead) continue;

                // Ignore convoy vehicles (managed by escort gap logic) and empty/parked cars (avoid instead of freezing)
                if (_spawnedVehicles.Contains(other)) continue;
                if (other.Driver == null || !other.Driver.Exists() || other.Driver.IsDead) continue;

                Vector3 delta = other.Position - v.Position;
                if (Math.Abs(delta.Z) > 3.5f) continue;

                float ahead = Vector3.Dot(delta, forward);
                if (ahead <= 0.5f) continue;

                float lateral = Vector3.Dot(delta, right);
                float alongSpeed = Vector3.Dot(other.Velocity, forward);
                float sideSpeed = Vector3.Dot(other.Velocity, right);
                float laneHalf = (st.HalfWidth * 0.85f) + (other.Model.IsBike ? 0.45f : 0.90f);

                if (Math.Abs(lateral) > laneHalf)
                {
                    // Predict crossing intersection vehicles at our arrival window
                    float arrival = ahead / Math.Max(2.0f, v.Speed - alongSpeed);
                    if (arrival > 2.0f || Math.Abs(lateral + sideSpeed * arrival) > laneHalf) continue;
                }

                float room = ahead - st.HalfLength - (other.Model.IsBike ? 1.15f : 2.55f) - 1.5f;
                float leading = Math.Max(0f, alongSpeed);
                float closing = Math.Max(0f, v.Speed - leading);
                float brakingRoom = Math.Max(0f, room - 0.55f * closing);
                float safe = (float)Math.Sqrt((leading * leading) + (2.0f * decel * brakingRoom));
                if (room < 1.0f) safe = Math.Max(0f, leading + (room - 1.0f) * 0.8f);
                if (safe < limit) limit = safe;
            }

            st.TrafficSpeedLimit = limit;
            return limit;
        }

        private bool ShouldUseColumnFallback(Vehicle v, ConvoyMotionState st, Entity target, int side, long now)
        {
            if (now < st.ColumnFallbackUntil) return true;
            if (now < st.NextLaneCheck) return false;
            st.NextLaneCheck = now + 400;

            Vector3 forward = target.ForwardVector;
            Vector3 right = new Vector3(forward.Y, -forward.X, 0f);
            bool sharpBend = target.Speed > 2.0f && Vector3.Dot(forward, v.ForwardVector) < 0.82f;
            Vector3 probe = target.Position + right * (3.5f * side) - forward * 6.0f;
            bool laneClear = !sharpBend && Function.Call<bool>(Hash.IS_POINT_ON_ROAD, probe.X, probe.Y, probe.Z, 0);

            if (laneClear)
            {
                Vehicle[] blockers = World.GetNearbyVehicles(probe, 3.0f);
                for (int i = 0; i < blockers.Length; i++)
                {
                    Vehicle other = blockers[i];
                    if (other != null && other.Exists() && other != v && other != target && Math.Abs(other.Position.Z - probe.Z) < 3.0f)
                    {
                        laneClear = false;
                        break;
                    }
                }
            }

            if (!laneClear) st.ColumnFallbackUntil = now + 2200;
            return !laneClear;
        }

        private bool IsFrontRole(Vehicle v)
        {
            VehicleRole r = GetVehicleRole(v);
            return (r == VehicleRole.Vanguard || r == VehicleRole.OutriderLeft || r == VehicleRole.OutriderRight);
        }

        private bool IsHeavyArmoredVehicle(Vehicle v)
        {
            if (v == null || !v.Exists()) return false;
            int h = v.Model.Hash;
            return (h == Game.GenerateHash("insurgent3") ||
                    h == Game.GenerateHash("insurgent2") ||
                    h == Game.GenerateHash("insurgent") ||
                    h == Game.GenerateHash("nightshark") ||
                    h == Game.GenerateHash("menacer") ||
                    h == Game.GenerateHash("barrage") ||
                    h == Game.GenerateHash("ambulance"));
        }

        private void ClearCivilianTrafficAhead(Vehicle v, long now)
        {
            if (v == null || !v.Exists() || v.IsDead || !_sirensEnabled) return;
            if (_lastTrafficSweep.ContainsKey(v) && (now - _lastTrafficSweep[v] < 250)) return;
            _lastTrafficSweep[v] = now;

            Vector3 frontPos = v.Position + v.ForwardVector * 10.0f;
            Vehicle[] nearby = World.GetNearbyVehicles(frontPos, 6.5f);
            Ped p = Game.Player.Character;
            for (int i = 0; i < nearby.Length; i++)
            {
                Vehicle civ = nearby[i];
                if (civ == null || !civ.Exists() || civ == v || _spawnedVehicles.Contains(civ)) continue;
                if (p != null && civ == p.CurrentVehicle) continue;

                Vector3 toCiv = civ.Position - v.Position;
                if (toCiv.Length() < 1.0f) continue;
                toCiv.Normalize();
                if (Vector3.Dot(toCiv, v.ForwardVector) < 0.65f) continue;
                if (Vector3.Dot(civ.ForwardVector, v.ForwardVector) < 0.50f) continue;

                Ped civDriver = civ.Driver;
                if (civDriver != null && civDriver.Exists() && !civDriver.IsPlayer)
                {
                    Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, civDriver, civ, 1, 900);
                }
            }
        }

        private void HandleTimeBasedUnstick(Vehicle v, Entity leader, long now, int convoyIndex)
        {
            if (v == null || !v.Exists() || leader == null || !leader.Exists() || v.Driver == null || !v.Driver.Exists()) return;
            float distToVIP = v.Position.DistanceTo(leader.Position);

            if (v.Speed < 2.2f && distToVIP > 22.0f && (leader.Speed > 3.0f || distToVIP > 65.0f))
            {
                if (!_stuckSince.ContainsKey(v))
                {
                    _stuckSince[v] = now;
                    return;
                }
                long stuckDuration = now - _stuckSince[v];
                long lastReloc = _lastRelocateTime.ContainsKey(v) ? _lastRelocateTime[v] : 0;

                if (stuckDuration > 1800 && stuckDuration < 2800)
                {
                    int revAction = (convoyIndex % 2 == 0) ? 4 : 5;
                    Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, v.Driver, v, revAction, 700);
                    ClearTaskTrackingForVehicle(v);
                }
                else if (stuckDuration >= 3000 && stuckDuration < 3800)
                {
                    Function.Call(Hash.TASK_VEHICLE_FOLLOW, v.Driver, v, leader, 28.0f, 262179, 10);
                    CurrentEscortMode[v] = 99;
                    _lastEscortTarget[v] = leader;
                }
                else if (stuckDuration >= 5000 && distToVIP > 45.0f && (now - lastReloc > 8000))
                {
                    RelocateStuckVehicle(v, leader, convoyIndex);
                    _stuckSince.Remove(v);
                    _lastRelocateTime[v] = now;
                }
            }
            else
            {
                _stuckSince.Remove(v);
            }
        }

        private bool FindSafeRoadSlot(Vector3 nearPos, float preferredHeading, int slotOffsetIndex, Vehicle ignoreVeh, out Vector3 outRoadPos, out float outRoadHeading, bool allowAhead = false)
        {
            outRoadPos = nearPos;
            outRoadHeading = preferredHeading;
            OutputArgument outPos = new OutputArgument();
            OutputArgument outH = new OutputArgument();

            Ped p = Game.Player.Character;
            Entity vipRef = (p != null && p.Exists()) ? ((Entity)p.CurrentVehicle ?? p) : null;
            Vector3 vipPos = (vipRef != null) ? vipRef.Position : nearPos;
            Vector3 vipFwd2D = (vipRef != null) ? new Vector3(vipRef.ForwardVector.X, vipRef.ForwardVector.Y, 0f) : Vector3.Zero;
            if (vipFwd2D.Length() > 0.01f) vipFwd2D = vipFwd2D.Normalized;
            bool enforceSector = (vipRef != null && vipFwd2D.Length() > 0.5f && nearPos.DistanceTo(vipPos) < 140.0f);

            int[] nodeTypes = new int[] { 1, 0 };
            using (OutputArgument outDensity = new OutputArgument())
            using (OutputArgument outFlags = new OutputArgument())
            {
                for (int ntIdx = 0; ntIdx < nodeTypes.Length; ntIdx++)
                {
                    int nt = nodeTypes[ntIdx];
                    if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING, nearPos.X, nearPos.Y, nearPos.Z, outPos, outH, nt, 3.0f, 0))
                    {
                        Vector3 anchor = outPos.GetResult<Vector3>();
                        float baseH = outH.GetResult<float>();
                        float diff = Math.Abs(((baseH - preferredHeading + 540f) % 360f) - 180f);
                        if (diff > 90f) baseH = (baseH + 180f) % 360f;

                        float rad = baseH * (float)(Math.PI / 180.0);
                        Vector3 roadStepVec = allowAhead
                            ? new Vector3(-(float)Math.Sin(rad), (float)Math.Cos(rad), 0f)
                            : new Vector3((float)Math.Sin(rad), -(float)Math.Cos(rad), 0f);

                        for (int step = slotOffsetIndex; step < slotOffsetIndex + 12; step++)
                        {
                            Vector3 rawCand = anchor + roadStepVec * (8.5f * step);
                            Vector3 cand = rawCand;
                            float candH = baseH;

                            if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING, rawCand.X, rawCand.Y, rawCand.Z, outPos, outH, nt, 3.0f, 0))
                            {
                                cand = outPos.GetResult<Vector3>();
                                candH = outH.GetResult<float>();
                                float d2 = Math.Abs(((candH - preferredHeading + 540f) % 360f) - 180f);
                                if (d2 > 90f) candH = (candH + 180f) % 360f;
                            }

                            if (!Function.Call<bool>(Hash.IS_POINT_ON_ROAD, cand.X, cand.Y, cand.Z, 0)) continue;

                            // Skip private driveways / off-street terraces (density == 0 or steep elevation jump)
                            if (ntIdx == 0 && Function.Call<bool>(Hash.GET_VEHICLE_NODE_PROPERTIES, cand.X, cand.Y, cand.Z, outDensity, outFlags))
                            {
                                int density = outDensity.GetResult<int>();
                                int nFlags = outFlags.GetResult<int>();
                                if (density == 0 || (nFlags & 2) != 0) continue;
                            }

                            if (enforceSector)
                            {
                                if (Math.Abs(cand.Z - vipPos.Z) >= 4.5f) continue;
                                Vector3 toCand2D = new Vector3(cand.X - vipPos.X, cand.Y - vipPos.Y, 0f);
                                float dist2D = toCand2D.Length();
                                if (dist2D < 11.5f) continue;
                                float dot = Vector3.Dot(toCand2D / dist2D, vipFwd2D);
                                if (allowAhead)
                                {
                                    if (dot < 0.35f) continue;
                                }
                                else
                                {
                                    if (dot > -0.40f) continue;
                                }
                            }

                            bool occupied = false;
                            Vehicle[] nearVehs = World.GetNearbyVehicles(cand, 7.2f);
                            for (int k = 0; k < nearVehs.Length; k++)
                            {
                                if (nearVehs[k] != null && nearVehs[k].Exists() && nearVehs[k] != ignoreVeh)
                                {
                                    occupied = true;
                                    break;
                                }
                            }
                            if (!occupied)
                            {
                                foreach (Vehicle sv in _spawnedVehicles)
                                {
                                    if (sv != null && sv.Exists() && sv != ignoreVeh && sv.Position.DistanceTo(cand) < 7.5f)
                                    {
                                        occupied = true;
                                        break;
                                    }
                                }
                            }
                            if (!occupied)
                            {
                                outRoadPos = cand;
                                outRoadHeading = candH;
                                outPos.Dispose();
                                outH.Dispose();
                                return true;
                            }
                        }
                    }
                }
            }
            outPos.Dispose();
            outH.Dispose();
            return false;
        }

        private void RelocateBehindConvoyTail(Vehicle v, Entity leader, int fallbackIndex)
        {
            if (v == null || !v.Exists() || leader == null || !leader.Exists()) return;

            Entity tailAnchor = leader;
            float maxRearDist = 0f;
            Vector3 leaderFwd2D = new Vector3(leader.ForwardVector.X, leader.ForwardVector.Y, 0f);
            if (leaderFwd2D.Length() > 0.01f) leaderFwd2D = leaderFwd2D.Normalized;

            foreach (Vehicle sv in _spawnedVehicles)
            {
                if (sv == null || !sv.Exists() || sv.IsDead || sv == v || sv == leader || sv.Model.IsHelicopter) continue;
                VehicleRole r = GetVehicleRole(sv);
                if (r == VehicleRole.Vanguard || r == VehicleRole.OutriderLeft || r == VehicleRole.OutriderRight) continue;
                float d = sv.Position.DistanceTo(leader.Position);
                if (d < 115.0f)
                {
                    Vector3 toSv = new Vector3(sv.Position.X - leader.Position.X, sv.Position.Y - leader.Position.Y, 0f);
                    if (toSv.Length() > 5.0f && (leaderFwd2D.Length() < 0.5f || Vector3.Dot(toSv.Normalized, leaderFwd2D) < -0.15f))
                    {
                        if (d > maxRearDist)
                        {
                            maxRearDist = d;
                            tailAnchor = sv;
                        }
                    }
                }
            }

            Vector3 targetSearch = (tailAnchor != leader)
                ? (tailAnchor.Position - tailAnchor.ForwardVector * 14.0f)
                : (leader.Position - leader.ForwardVector * (22.0f + fallbackIndex * 12.0f));

            Vector3 newPos;
            float newH;
            if (FindSafeRoadSlot(targetSearch, tailAnchor.Heading, 0, v, out newPos, out newH, false))
            {
                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, v, newPos.X, newPos.Y, newPos.Z, false, false, false);
                v.Heading = newH;
                v.RotationVelocity = Vector3.Zero;
                v.PlaceOnGround();
                Function.Call(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, v);

                v.MaxSpeed = 70.0f;
                v.EnginePowerMultiplier = 1.6f;
                float safeSpeed = Math.Min(leader.Speed * 0.85f, 26.0f);
                v.Speed = safeSpeed;
                v.Velocity = v.ForwardVector * safeSpeed;

                if (v.Driver != null && v.Driver.Exists())
                {
                    v.Driver.Task.ClearAll();
                    Function.Call(Hash.TASK_VEHICLE_FOLLOW, v.Driver, v, tailAnchor, 35.0f, 262179, 10);
                }
                _lastSteerCoords.Remove(v);
                ClearTaskTrackingForVehicle(v);
                _lastEscortReissue[v] = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            }
        }

        private void RelocateStuckVehicle(Vehicle v, Entity leader, int convoyIndex = 0)
        {
            RelocateBehindConvoyTail(v, leader, convoyIndex);
        }

        private Vector3 GetMotorcadeTailPosition(float defaultOffset)
        {
            Ped p = Game.Player.Character;
            Entity vip = (p != null && p.Exists()) ? ((Entity)p.CurrentVehicle ?? p) : null;
            if (vip == null) return Vector3.Zero;

            Vector3 tailPos = vip.Position + vip.ForwardVector * defaultOffset;
            for (int i = _spawnedVehicles.Count - 1; i >= 0; i--)
            {
                Vehicle v = _spawnedVehicles[i];
                if (v != null && v.Exists() && !v.Model.IsHelicopter && v != vip && !IsFrontRole(v))
                {
                    if (Vector3.Dot(v.Position - vip.Position, vip.ForwardVector) < -2.0f)
                    {
                        return v.Position - v.ForwardVector * 12.5f;
                    }
                }
            }
            return tailPos;
        }

        private void KickstartConvoyRoll(Vehicle v, Ped p)
        {
            if (v == null || !v.Exists() || v.Driver == null || !v.Driver.Exists() || p == null || !p.Exists()) return;
            Entity leader = (Entity)p.CurrentVehicle ?? p;
            int idx = _spawnedVehicles.IndexOf(v);
            Entity followTarget = leader;
            if (idx > 0 && _spawnedVehicles[idx - 1] != null && _spawnedVehicles[idx - 1].Exists() && _spawnedVehicles[idx - 1] != p.CurrentVehicle)
            {
                followTarget = _spawnedVehicles[idx - 1];
            }
            if (leader.Speed > 2.0f)
            {
                float rollSpeed = Math.Min(leader.Speed * 0.75f, 16.0f);
                v.Speed = rollSpeed;
                v.Velocity = v.ForwardVector * rollSpeed;
            }
            Function.Call(Hash.TASK_VEHICLE_FOLLOW, v.Driver, v, followTarget, 24.0f, 262179, 10);
            CurrentEscortMode[v] = 99;
            _lastEscortTarget[v] = followTarget;
        }

        private void FillVehicleWithGuards(Vehicle v, SquadType sq, string pedModel, WeaponHash wHash, bool includeExtras = false)
        {
            if (v == null || !v.Exists()) return;
            if (v.IsSeatFree(VehicleSeat.Driver))
            {
                SpawnSoldierToVehicle(sq, v, VehicleSeat.Driver, pedModel, wHash);
            }
            int maxSeat = includeExtras ? 10 : Math.Min(v.PassengerCapacity - 1, 2);
            if (v.Model.Hash == Game.GenerateHash("insurgent3") || v.Model.Hash == Game.GenerateHash("insurgent2"))
            {
                maxSeat = 7;
            }
            for (int seat = 0; seat <= maxSeat; seat++)
            {
                VehicleSeat vs = (VehicleSeat)seat;
                if (v.IsSeatFree(vs))
                {
                    SpawnSoldierToVehicle(sq, v, vs, pedModel, wHash);
                }
            }
        }

        private Ped SpawnSoldierToVehicle(SquadType targetSquad, Vehicle v, VehicleSeat seat, string modelName, WeaponHash wep)
        {
            if (v == null || !v.Exists()) return null;
            Model m = new Model(modelName);
            if (!m.IsValid) m = new Model(PedHash.FibOffice01SMM);
            m.Request(5000);
            if (!m.IsLoaded) return null;

            Ped g = v.CreatePedOnSeat(seat, m);
            m.MarkAsNoLongerNeeded();
            if (g != null)
            {
                g.Weapons.Give(wep, 9999, false, true);
                g.Weapons.Give(WeaponHash.MicroSMG, 9999, false, true);
                g.Weapons.Give(WeaponHash.APPistol, 9999, false, true);
                g.Armor = 100;
                g.Accuracy = 100;
                g.IsPersistent = true;
                g.BlockPermanentEvents = true;
                Function.Call(Hash.SET_PED_KEEP_TASK, g, true);
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, g, _relGroup);
                Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, g, false, false);

                bool isDriver = (seat == VehicleSeat.Driver);
                bool isGunner = false;
                int vHash = v.Model.Hash;
                if ((vHash == Game.GenerateHash("insurgent3") || vHash == Game.GenerateHash("insurgent2") || vHash == Game.GenerateHash("barrage") || vHash == Game.GenerateHash("menacer")) && seat == VehicleSeat.ExtraSeat5)
                {
                    isGunner = true;
                    g.Weapons.Give(WeaponHash.CombatMG, 9999, true, true);
                }
                else if (v.Model.IsHelicopter && (seat == VehicleSeat.Passenger || seat == VehicleSeat.LeftRear || seat == VehicleSeat.RightRear))
                {
                    isGunner = true;
                }

                Soldier sol = new Soldier(g, targetSquad, isDriver, isGunner, v, seat);
                sol.IsRecalled = true;
                _army.Add(sol);
            }
            return g;
        }

        private Vehicle SpawnVehicleAtCoords(string model, Vector3 rawPos, float heading, bool useNode, CustomVehicleData customData, bool allowAhead = false)
        {
            Model m = (customData != null) ? new Model(customData.ModelHash) : new Model(model);
            if (!m.IsValid)
            {
                Notification.Show("~r~Cannot spawn: Model '" + model + "' is invalid or missing.", false);
                return null;
            }

            m.Request(10000);
            if (!m.IsLoaded)
            {
                Notification.Show("~r~Cannot spawn: Model '" + model + "' failed to load in time.", false);
                return null;
            }

            Vector3 finalPos = rawPos;
            float finalHeading = heading;
            if (useNode)
            {
                Vector3 safePos;
                float safeH;
                if (FindSafeRoadSlot(rawPos, heading, 0, null, out safePos, out safeH, allowAhead))
                {
                    finalPos = safePos;
                    finalHeading = safeH;
                }
                else
                {
                    Ped pVip = Game.Player.Character;
                    Entity vipRef = (pVip != null && pVip.Exists()) ? ((Entity)pVip.CurrentVehicle ?? pVip) : null;
                    Vector3 vipFwd2D = (vipRef != null) ? new Vector3(vipRef.ForwardVector.X, vipRef.ForwardVector.Y, 0f) : Vector3.Zero;
                    if (vipFwd2D.Length() > 0.01f) vipFwd2D = vipFwd2D.Normalized;

                    using (OutputArgument outNode = new OutputArgument())
                    using (OutputArgument outDens = new OutputArgument())
                    using (OutputArgument outFlg = new OutputArgument())
                    {
                        for (int nth = 1; nth < 24; nth++)
                        {
                            if (Function.Call<bool>(Hash.GET_NTH_CLOSEST_VEHICLE_NODE, rawPos.X, rawPos.Y, rawPos.Z, nth, outNode, 1, 3.0f, 0))
                            {
                                Vector3 candidatePos = outNode.GetResult<Vector3>();
                                if (!Function.Call<bool>(Hash.IS_POINT_ON_ROAD, candidatePos.X, candidatePos.Y, candidatePos.Z, 0)) continue;
                                if (vipRef != null && Math.Abs(candidatePos.Z - vipRef.Position.Z) >= 4.5f) continue;
                                if (Function.Call<bool>(Hash.GET_VEHICLE_NODE_PROPERTIES, candidatePos.X, candidatePos.Y, candidatePos.Z, outDens, outFlg))
                                {
                                    if (outDens.GetResult<int>() == 0 || (outFlg.GetResult<int>() & 2) != 0) continue;
                                }
                                if (!allowAhead && vipRef != null && vipFwd2D.Length() > 0.5f && rawPos.DistanceTo(vipRef.Position) < 140.0f)
                                {
                                    Vector3 toCand = new Vector3(candidatePos.X - vipRef.Position.X, candidatePos.Y - vipRef.Position.Y, 0f);
                                    float d2d = toCand.Length();
                                    if (d2d < 11.5f || Vector3.Dot(toCand / d2d, vipFwd2D) > -0.35f) continue;
                                }
                                bool occupied = false;
                                foreach (Vehicle other in _spawnedVehicles)
                                {
                                    if (other != null && other.Exists() && other.Position.DistanceTo(candidatePos) < 9.0f)
                                    {
                                        occupied = true;
                                        break;
                                    }
                                }
                                if (!occupied)
                                {
                                    finalPos = candidatePos;
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            Vehicle v = World.CreateVehicle(m, finalPos, finalHeading);
            m.MarkAsNoLongerNeeded();
            if (v != null)
            {
                v.IsPersistent = true;
                v.PlaceOnGround();
                Function.Call(Hash.SET_VEHICLE_ON_GROUND_PROPERLY, v);

                if (customData != null)
                {
                    v.Mods.PrimaryColor = customData.PrimaryColor;
                    v.Mods.SecondaryColor = customData.SecondaryColor;
                    v.Mods.WindowTint = customData.WindowTint;
                    SetVehicleRole(v, customData.Role);
                }
                else
                {
                    v.Mods.PrimaryColor = VehicleColor.MetallicBlack;
                    v.Mods.SecondaryColor = VehicleColor.MetallicBlack;
                    v.Mods.WindowTint = VehicleWindowTint.PureBlack;
                }

                v.CanTiresBurst = false;
                v.Mods.InstallModKit();
                v.Mods[VehicleModType.Armor].Index = v.Mods[VehicleModType.Armor].Count - 1;
                v.Mods[VehicleModType.Engine].Index = v.Mods[VehicleModType.Engine].Count - 1;
                v.Mods[VehicleModType.Brakes].Index = v.Mods[VehicleModType.Brakes].Count - 1;
                v.IsSirenActive = _sirensEnabled;

                Blip b = v.AddBlip();
                b.Sprite = BlipSprite.PersonalVehicleCar;
                b.Color = BlipColor.Blue;
                b.Scale = 0.65f;
                b.Name = "Escort Vehicle";
                _spawnedVehicles.Add(v);
            }
            return v;
        }

        private void SpawnFullConvoy(int amount)
        {
            DisbandAll(true);
            amount = Math.Max(1, Math.Min(amount, 10));
            Ped p = Game.Player.Character;
            SquadConfig config = Configs[SquadType.Alpha];
            WeaponHash wHash = WeaponHash.SpecialCarbine;
            Enum.TryParse(config.Weapon, out wHash);

            int spawned = 0;
            for (int i = 0; i < amount; i++)
            {
                Vector3 spawnPos = GetMotorcadeTailPosition(-12.0f);
                float spawnHeading = p.Heading;
                if (_spawnedVehicles.Count > 0)
                {
                    Vehicle lastV = _spawnedVehicles[_spawnedVehicles.Count - 1];
                    if (lastV != null && lastV.Exists()) spawnHeading = lastV.Heading;
                }
                Vehicle v = SpawnVehicleAtCoords(config.Vehicle, spawnPos, spawnHeading, true, config.CustomTemplate);
                if (v != null)
                {
                    FillVehicleWithGuards(v, SquadType.Alpha, config.Model, wHash, true);
                    KickstartConvoyRoll(v, p);
                    spawned++;
                }
            }
            CurrentFormation = FormationType.SingleFile;
            SyncFormationMenuSelection();
            Notification.Show(string.Format("~g~Motorcade Deployed ({0} Vehicles).", spawned), false);
        }

        private void SpawnMixedConvoy(int amount)
        {
            DisbandAll(true);
            amount = Math.Max(2, Math.Min(amount, 10));
            Ped p = Game.Player.Character;
            SquadConfig alphaConfig = Configs[SquadType.Alpha];
            SquadConfig deltaConfig = Configs[SquadType.Delta];
            int spawned = 0;

            // Always place lighter SUVs in front and heavy Turret Insurgents cleanly at the tail
            int heavyCount = Math.Max(1, amount / 3);
            int lightCount = amount - heavyCount;

            for (int i = 0; i < amount; i++)
            {
                Vector3 spawnPos = GetMotorcadeTailPosition(-13.0f);
                float spawnHeading = p.Heading;
                if (_spawnedVehicles.Count > 0)
                {
                    Vehicle lastV = _spawnedVehicles[_spawnedVehicles.Count - 1];
                    if (lastV != null && lastV.Exists()) spawnHeading = lastV.Heading;
                }

                bool isInsurgent = (i >= lightCount);
                SquadType sq = isInsurgent ? SquadType.Delta : SquadType.Alpha;
                SquadConfig cfg = isInsurgent ? deltaConfig : alphaConfig;
                string vModel = isInsurgent ? "insurgent3" : cfg.Vehicle;
                CustomVehicleData template = isInsurgent ? null : alphaConfig.CustomTemplate;

                Vehicle v = SpawnVehicleAtCoords(vModel, spawnPos, spawnHeading, true, template);
                if (v != null)
                {
                    WeaponHash wHash = WeaponHash.SpecialCarbine;
                    Enum.TryParse(cfg.Weapon, out wHash);
                    FillVehicleWithGuards(v, sq, cfg.Model, wHash, isInsurgent);
                    KickstartConvoyRoll(v, p);
                    spawned++;
                }
            }
            CurrentFormation = FormationType.SingleFile;
            SyncFormationMenuSelection();
            Notification.Show(string.Format("~y~Mixed Motorcade Deployed ({0} Vehicles, Tail Gunships Ready).", spawned), false);
        }

        private void SpawnOutriders()
        {
            Ped p = Game.Player.Character;
            SquadConfig config = Configs[SquadType.Charlie];
            for (int i = 0; i < 2; i++)
            {
                Vector3 spawnPos = p.Position + p.ForwardVector * (14.0f + (i * 4.0f)) + p.RightVector * (i == 0 ? -3.5f : 3.5f);
                Vehicle v = SpawnVehicleAtCoords("POLICEB", spawnPos, p.Heading, true, null, true);
                if (v != null)
                {
                    SetVehicleRole(v, i == 0 ? VehicleRole.OutriderLeft : VehicleRole.OutriderRight);
                    WeaponHash wHash = WeaponHash.Pistol;
                    Enum.TryParse(config.Weapon, out wHash);
                    Ped g = SpawnSoldierToVehicle(SquadType.Charlie, v, VehicleSeat.Driver, config.Model, wHash);
                    if (g != null)
                    {
                        Function.Call(Hash.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE, g, 1);
                        Function.Call(Hash.SET_DRIVER_ABILITY, g, 1.0f);
                        Function.Call(Hash.SET_DRIVER_AGGRESSIVENESS, g, 0.2f);
                    }
                }
            }
            Notification.Show("~b~Police Vanguard Outriders Deployed (Front Wedge).", false);
        }

        // Authentic US Presidential Motorcade (POTUS / Secret Service protocol)
        private void SpawnUSPresidentialMotorcade()
        {
            DisbandAll(true);
            Ped p = Game.Player.Character;
            SquadConfig alphaCfg = Configs[SquadType.Alpha];
            SquadConfig charlieCfg = Configs[SquadType.Charlie];
            SquadConfig deltaCfg = Configs[SquadType.Delta];
            WeaponHash alphaWep = WeaponHash.SpecialCarbine;
            Enum.TryParse(alphaCfg.Weapon, out alphaWep);
            WeaponHash deltaWep = WeaponHash.CombatMG;
            Enum.TryParse(deltaCfg.Weapon, out deltaWep);

            // 1. Two Police Motorcycle Outriders (front left & front right corners)
            for (int i = 0; i < 2; i++)
            {
                Vector3 bikePos = p.Position + p.ForwardVector * (14.0f + i * 3.0f) + p.RightVector * (i == 0 ? -3.5f : 3.5f);
                Vehicle bike = SpawnVehicleAtCoords("POLICEB", bikePos, p.Heading, true, null, true);
                if (bike != null)
                {
                    SetVehicleRole(bike, i == 0 ? VehicleRole.OutriderLeft : VehicleRole.OutriderRight);
                    SpawnSoldierToVehicle(SquadType.Charlie, bike, VehicleSeat.Driver, charlieCfg.Model, WeaponHash.Pistol);
                }
            }

            // 2. Lead Police / Secret Service Pilot Car ahead
            Vehicle leadCar = SpawnVehicleAtCoords("FBI", p.Position + p.ForwardVector * 22.0f, p.Heading, true, null, true);
            if (leadCar != null)
            {
                SetVehicleRole(leadCar, VehicleRole.Vanguard);
                FillVehicleWithGuards(leadCar, SquadType.Charlie, charlieCfg.Model, WeaponHash.CarbineRifle, false);
            }

            // 3. Decoy Beast / Spare Limo right behind VIP
            Vehicle decoy = SpawnVehicleAtCoords("COGNOSCENTI2", GetMotorcadeTailPosition(-12.0f), p.Heading, true, null);
            if (decoy != null)
            {
                FillVehicleWithGuards(decoy, SquadType.Alpha, alphaCfg.Model, alphaWep, false);
                KickstartConvoyRoll(decoy, p);
            }

            // 4. Two Halfback Secret Service Close-Protection SUVs
            for (int i = 0; i < 2; i++)
            {
                Vehicle halfback = SpawnVehicleAtCoords(alphaCfg.Vehicle, GetMotorcadeTailPosition(-12.0f), p.Heading, true, alphaCfg.CustomTemplate);
                if (halfback != null)
                {
                    SetVehicleRole(halfback, VehicleRole.Shield);
                    FillVehicleWithGuards(halfback, SquadType.Alpha, alphaCfg.Model, alphaWep, true);
                    KickstartConvoyRoll(halfback, p);
                }
            }

            // 5. Counter Assault Team (CAT Heavy Unit) + Medical Unit tail
            Vehicle cat = SpawnVehicleAtCoords("INSURGENT3", GetMotorcadeTailPosition(-13.0f), p.Heading, true, null);
            if (cat != null)
            {
                FillVehicleWithGuards(cat, SquadType.Delta, deltaCfg.Model, deltaWep, true);
                KickstartConvoyRoll(cat, p);
            }

            CurrentFormation = FormationType.SingleFile;
            SyncFormationMenuSelection();
            SpawnArmoredAmbulance();
            Notification.Show("~b~[POTUS] US Presidential Motorcade Deployed (Outriders + Lead + Decoy + Halfback + CAT + Medical).", false);
        }

        // Authentic Russian Presidential Cortege (Putin / FSO protocol)
        private void SpawnRussianCortege()
        {
            DisbandAll(true);
            Ped p = Game.Player.Character;
            SquadConfig alphaCfg = Configs[SquadType.Alpha];
            SquadConfig charlieCfg = Configs[SquadType.Charlie];
            WeaponHash alphaWep = WeaponHash.SpecialCarbine;
            Enum.TryParse(alphaCfg.Weapon, out alphaWep);

            // 1. GIBDD Advance Cruiser + 2 FSO Escort Motorcycles (front wedge)
            Vehicle gibdd = SpawnVehicleAtCoords("POLICE3", p.Position + p.ForwardVector * 22.0f, p.Heading, true, null, true);
            if (gibdd != null)
            {
                SetVehicleRole(gibdd, VehicleRole.Vanguard);
                FillVehicleWithGuards(gibdd, SquadType.Charlie, charlieCfg.Model, WeaponHash.CarbineRifle, false);
            }

            for (int i = 0; i < 2; i++)
            {
                Vector3 bikePos = p.Position + p.ForwardVector * (14.0f + i * 3.0f) + p.RightVector * (i == 0 ? -3.5f : 3.5f);
                Vehicle bike = SpawnVehicleAtCoords("POLICEB", bikePos, p.Heading, true, null, true);
                if (bike != null)
                {
                    SetVehicleRole(bike, i == 0 ? VehicleRole.OutriderLeft : VehicleRole.OutriderRight);
                    SpawnSoldierToVehicle(SquadType.Charlie, bike, VehicleSeat.Driver, charlieCfg.Model, WeaponHash.Pistol);
                }
            }

            // 2. Decoy Executive Sedan + 3 FSO Armored SUVs (G-Wagon/Komendant style)
            Vehicle decoy = SpawnVehicleAtCoords("SCHAFTER5", GetMotorcadeTailPosition(-12.0f), p.Heading, true, null);
            if (decoy != null)
            {
                FillVehicleWithGuards(decoy, SquadType.Alpha, alphaCfg.Model, alphaWep, false);
                KickstartConvoyRoll(decoy, p);
            }

            string fsoSuv = (new Model("DUBSTA2")).IsValid ? "DUBSTA2" : alphaCfg.Vehicle;
            for (int i = 0; i < 3; i++)
            {
                Vehicle fso = SpawnVehicleAtCoords(fsoSuv, GetMotorcadeTailPosition(-12.0f), p.Heading, true, alphaCfg.CustomTemplate);
                if (fso != null)
                {
                    SetVehicleRole(fso, VehicleRole.Shield);
                    FillVehicleWithGuards(fso, SquadType.Alpha, alphaCfg.Model, alphaWep, true);
                    KickstartConvoyRoll(fso, p);
                }
            }

            CurrentFormation = FormationType.SingleFile;
            SyncFormationMenuSelection();
            Notification.Show("~r~[FSO CORTEGE] Russian Presidential Motorcade Deployed (Outriders + GIBDD + Decoy + FSO G-Wagons).", false);
        }

        // Ceremonial State Police Parade Escort
        private void SpawnPoliceParadeEscort()
        {
            DisbandAll(true);
            Ped p = Game.Player.Character;
            SquadConfig charlieCfg = Configs[SquadType.Charlie];
            SquadConfig alphaCfg = Configs[SquadType.Alpha];
            WeaponHash wHash = WeaponHash.CarbineRifle;
            Enum.TryParse(alphaCfg.Weapon, out wHash);

            SpawnOutriders();

            Vehicle leadCruiser = SpawnVehicleAtCoords("POLICE", p.Position + p.ForwardVector * 22.0f, p.Heading, true, null, true);
            if (leadCruiser != null)
            {
                SetVehicleRole(leadCruiser, VehicleRole.Vanguard);
                FillVehicleWithGuards(leadCruiser, SquadType.Charlie, charlieCfg.Model, wHash, false);
            }

            string[] rearUnits = new string[] { alphaCfg.Vehicle, alphaCfg.Vehicle, "POLICE3" };
            for (int i = 0; i < rearUnits.Length; i++)
            {
                Vehicle esc = SpawnVehicleAtCoords(rearUnits[i], GetMotorcadeTailPosition(-12.0f), p.Heading, true, i < 2 ? alphaCfg.CustomTemplate : null);
                if (esc != null)
                {
                    FillVehicleWithGuards(esc, i < 2 ? SquadType.Alpha : SquadType.Charlie, i < 2 ? alphaCfg.Model : charlieCfg.Model, wHash, true);
                    KickstartConvoyRoll(esc, p);
                }
            }

            IsParadeMode = true;
            FlagStrobes = true;
            _sirensEnabled = true;
            CurrentFormation = FormationType.SingleFile;
            SyncParadeMenuSelection();
            SyncFormationMenuSelection();
            Notification.Show("~b~[STATE PARADE] Ceremonial Police Parade Active (Outriders + Strobes + Parade Pace).", false);
        }

        private void SpawnBoxFormation()
        {
            DisbandAll(true);
            Ped p = Game.Player.Character;
            SquadConfig config = Configs[SquadType.Alpha];
            WeaponHash wHash = WeaponHash.SpecialCarbine;
            Enum.TryParse(config.Weapon, out wHash);

            for (int i = 0; i < 4; i++)
            {
                Vector3 pos = GetMotorcadeTailPosition(-12.0f);
                Vehicle v = SpawnVehicleAtCoords(config.Vehicle, pos, p.Heading, true, config.CustomTemplate);
                if (v != null)
                {
                    FillVehicleWithGuards(v, SquadType.Alpha, config.Model, wHash, false);
                    KickstartConvoyRoll(v, p);
                }
            }

            CurrentFormation = FormationType.Box;
            SyncFormationMenuSelection();
            Notification.Show("~p~High-Threat Box Formation Deployed.", false);
        }

        private void SpawnTurretEscort(int amount)
        {
            amount = Math.Max(1, Math.Min(amount, 4));
            Ped p = Game.Player.Character;
            SquadConfig config = Configs[SquadType.Delta];
            WeaponHash wHash = WeaponHash.CombatMG;
            Enum.TryParse(config.Weapon, out wHash);

            for (int i = 0; i < amount; i++)
            {
                Vector3 spawnPos = GetMotorcadeTailPosition(-13.0f);
                string turretModel = config.Vehicle;
                if (turretModel.ToLower() == "insurgent") turretModel = "insurgent3";
                Vehicle v = SpawnVehicleAtCoords(turretModel, spawnPos, p.Heading, true, config.CustomTemplate);
                if (v != null)
                {
                    FillVehicleWithGuards(v, SquadType.Delta, config.Model, wHash, true);
                    KickstartConvoyRoll(v, p);
                }
            }
            Notification.Show(string.Format("~o~Heavy Turret Escort Deployed ({0}).", amount), false);
        }

        private void SpawnArmoredAmbulance()
        {
            if (_armedAmbulance != null && _armedAmbulance.Exists() && !_armedAmbulance.IsDead)
            {
                Notification.Show("~y~Armored Ambulance is already active.", false);
                return;
            }
            Ped p = Game.Player.Character;
            Model dm = new Model(PedHash.Paramedic01SMM);
            dm.Request(5000);
            _armedAmbulance = SpawnVehicleAtCoords("ambulance", GetMotorcadeTailPosition(-18.0f), p.Heading, true, null);
            if (_armedAmbulance != null)
            {
                _armedAmbulance.Mods.PrimaryColor = VehicleColor.MetallicBlack;
                _armedAmbulance.CanTiresBurst = false;
                _ambDriver = _armedAmbulance.CreatePedOnSeat(VehicleSeat.Driver, dm);
                if (_ambDriver != null)
                {
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, _ambDriver, _relGroup);
                    Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, _ambDriver, false, false);
                    _ambDriver.BlockPermanentEvents = true;
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, _ambDriver, 3, false);
                    Soldier driverSol = new Soldier(_ambDriver, SquadType.Alpha, true, false, _armedAmbulance, VehicleSeat.Driver);
                    driverSol.IsRecalled = true;
                    _army.Add(driverSol);
                    KickstartConvoyRoll(_armedAmbulance, p);
                }
                Notification.Show("~r~Armored Ambulance joined rear of motorcade.", false);
            }
            dm.MarkAsNoLongerNeeded();
        }

        private void CallAirSupport()
        {
            if (_airSupports.Count >= 3)
            {
                Notification.Show("~r~Maximum Air Overwatch Capacity Reached (3).", false);
                return;
            }

            Model heliModel = new Model(VehicleHash.Valkyrie);
            heliModel.Request(5000);
            Ped p = Game.Player.Character;

            float offsetHeight = 140.0f + (_airSupports.Count * 25.0f);
            Vector3 spawnOffset = -p.ForwardVector * 140.0f + p.RightVector * ((RNG.NextDouble() > 0.5) ? 90f : -90f);
            Vehicle newAirSupport = World.CreateVehicle(heliModel, p.Position + spawnOffset + new Vector3(0f, 0f, offsetHeight), p.Heading);
            heliModel.MarkAsNoLongerNeeded();

            if (newAirSupport != null)
            {
                newAirSupport.IsPersistent = true;
                Model pilotModel = new Model(PedHash.Pilot01SMM);
                pilotModel.Request(5000);
                Ped newPilot = newAirSupport.CreatePedOnSeat(VehicleSeat.Driver, pilotModel);
                pilotModel.MarkAsNoLongerNeeded();
                if (newPilot == null) return;

                newPilot.IsPersistent = true;
                newPilot.BlockPermanentEvents = true;
                newAirSupport.IsEngineRunning = true;
                Function.Call(Hash.SET_HELI_BLADES_FULL_SPEED, newAirSupport);
                Function.Call(Hash.SET_PED_KEEP_TASK, newPilot, true);
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, newPilot, _relGroup);
                Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, newPilot, false, false);
                Function.Call(Hash.SET_PED_COMBAT_ABILITY, newPilot, 2);
                Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, newPilot, 46, true);

                Model guardModel = new Model("u_m_y_juggernaut_01");
                guardModel.Request(5000);
                Script.Yield();

                VehicleSeat[] gunnerSeats = new VehicleSeat[] { VehicleSeat.Passenger, VehicleSeat.RightRear, VehicleSeat.LeftRear };
                for (int i = 0; i < gunnerSeats.Length; i++)
                {
                    Ped guard = newAirSupport.CreatePedOnSeat(gunnerSeats[i], guardModel);
                    if (guard != null)
                    {
                        guard.IsPersistent = true;
                        guard.Armor = 100;
                        guard.MaxHealth = 500;
                        guard.Health = 500;
                        Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, guard, _relGroup);
                        Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, guard, false, false);
                        guard.Weapons.Give(WeaponHash.CombatMG, 9999, true, true);
                        guard.Accuracy = 85;
                        Function.Call(Hash.SET_PED_SHOOT_RATE, guard, 500);
                        guard.FiringPattern = FiringPattern.BurstFire;
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 3, false);
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 292, true);
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 5, true);
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, guard, 46, true);
                        Function.Call(Hash.SET_PED_COMBAT_ABILITY, guard, 2);
                        guard.BlockPermanentEvents = false;
                        Function.Call(Hash.SET_PED_SEEING_RANGE, guard, 1200.0f);
                        guard.Task.FightAgainstHatedTargets(1200.0f);

                        Soldier sol = new Soldier(guard, SquadType.Delta, false, true, newAirSupport, gunnerSeats[i]);
                        sol.IsRecalled = false;
                        _army.Add(sol);
                    }
                }
                guardModel.MarkAsNoLongerNeeded();

                Blip b = newAirSupport.AddBlip();
                b.Sprite = BlipSprite.Helicopter;
                b.Color = BlipColor.Yellow;
                b.Name = "Air Overwatch";
                _airSupports.Add(newAirSupport);
                _airPilots.Add(newPilot);
                Notification.Show("~y~Valkyrie Air Overwatch inbound.", false);
            }
        }

        private void UpdateAirSupport()
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists()) return;
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;

            if (now - _lastGunnerCheck > 600)
            {
                _lastGunnerCheck = now;
                bool dangerClose = false;
                bool anyAlive = false;
                Ped[] nearPeds = World.GetNearbyPeds(p.Position, 220.0f);

                for (int i = 0; i < nearPeds.Length; i++)
                {
                    Ped e = nearPeds[i];
                    if (e != null && e.Exists() && e.IsAlive && e != p)
                    {
                        int rel = Function.Call<int>(Hash.GET_RELATIONSHIP_BETWEEN_PEDS, p, e);
                        if (rel >= 4 || e.IsInCombatAgainst(p))
                        {
                            anyAlive = true;
                            if (e.Position.DistanceTo(p.Position) < 25.0f)
                            {
                                dangerClose = true;
                                break;
                            }
                        }
                    }
                }

                for (int i = 0; i < _airSupports.Count; i++)
                {
                    Vehicle heli = _airSupports[i];
                    if (heli == null || !heli.Exists()) continue;

                    Ped frontGunner = heli.GetPedOnSeat(VehicleSeat.Passenger);
                    if (frontGunner != null && frontGunner.Exists() && frontGunner.IsAlive)
                    {
                        if (!anyAlive || dangerClose)
                        {
                            Function.Call(Hash.SET_PED_SHOOT_RATE, frontGunner, 0);
                            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, frontGunner, 46, false);
                        }
                        else
                        {
                            frontGunner.Accuracy = 100;
                            Function.Call(Hash.SET_PED_SHOOT_RATE, frontGunner, 20);
                            frontGunner.FiringPattern = FiringPattern.SingleShot;
                            Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, frontGunner, 46, true);
                        }
                    }
                }
            }

            if (now - _lastAirSupportReissue <= 3000) return;
            _lastAirSupportReissue = now;

            for (int i = _airSupports.Count - 1; i >= 0; i--)
            {
                Vehicle heli = _airSupports[i];
                Ped pilot = _airPilots[i];
                if (heli == null || !heli.Exists() || heli.IsDead || pilot == null || !pilot.Exists() || pilot.IsDead)
                {
                    if (heli != null && heli.Exists()) heli.MarkAsNoLongerNeeded();
                    if (pilot != null && pilot.Exists()) pilot.MarkAsNoLongerNeeded();
                    _airSupports.RemoveAt(i);
                    _airPilots.RemoveAt(i);
                    continue;
                }

                float angleOffset = i * (float)(Math.PI * 2.0 / Math.Max(1, _airSupports.Count));
                Vector3 orbitPos = p.Position + new Vector3((float)Math.Cos(angleOffset) * 55.0f, (float)Math.Sin(angleOffset) * 55.0f, 85.0f);
                Function.Call(Hash.TASK_HELI_MISSION, pilot, heli, 0, 0, orbitPos.X, orbitPos.Y, orbitPos.Z, 4, 42.0f, 20.0f, -1.0f, 80, 40, -1.0f, 0);
            }
        }

        private Vehicle _autoDriveLastCar = null;
        private Vector3 _autoDriveLastDest = Vector3.Zero;
        private float _autoDriveLastSpeed = 0f;

        private void UpdateAutoDrive()
        {
            if (!AutoDriveEnabled)
            {
                _autoDriveLastCar = null;
                return;
            }
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists() || !p.IsInVehicle())
            {
                _wanderTaskActive = false;
                _autoDriveLastCar = null;
                return;
            }
            Vehicle v = p.CurrentVehicle;
            if (v == null || !v.Exists() || v.IsDead) return;

            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            float speed = IsParadeMode ? 8.5f : SpeedValues[Math.Min(AutoDriveSpeedIndex, SpeedValues.Length - 1)];
            // 786495: full vehicle/empty-car/ped/object avoidance + shortest path + lane discipline without freezing on red lights
            int style = 786495;

            Ped driver = v.Driver;
            if (driver == null || !driver.Exists() || driver.IsDead) driver = p;

            if (Game.IsWaypointActive)
            {
                _wanderTaskActive = false;
                Vector3 wp = World.WaypointPosition;
                if (p.Position.DistanceTo(wp) < 22.0f)
                {
                    AutoDriveEnabled = false;
                    _autoDriveLastCar = null;
                    if (_autoDriveToggle != null) _autoDriveToggle.Checked = false;
                    if (driver == p) driver.Task.ClearAll();
                    Function.Call(Hash.BRING_VEHICLE_TO_HALT, v, 5.0f, 1800, false);
                    Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, driver, v, 24, 1500);
                    Notification.Show("~g~Chauffeur: Destination reached. Pulling over.", false);
                    SettingsManager.Save(this, true);
                    return;
                }

                bool changed = (v != _autoDriveLastCar) || (_autoDriveLastDest.DistanceTo(wp) > 4.0f) || (Math.Abs(_autoDriveLastSpeed - speed) > 0.5f);
                if (!changed && (v.Speed > 0.6f || now - _lastAutoDriveReissue < 5000)) return;

                _lastAutoDriveReissue = now;
                _autoDriveLastCar = v;
                _autoDriveLastDest = wp;
                _autoDriveLastSpeed = speed;
                if (!IsParadeMode) Function.Call((Hash)0xBAA045B4E42F3C06UL, v, 0.0f);
                Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD_LONGRANGE, driver, v, wp.X, wp.Y, wp.Z, speed, style, 10.0f);
                Function.Call(Hash.SET_DRIVE_TASK_MAX_CRUISE_SPEED, driver, speed);
                Function.Call(Hash.SET_DRIVE_TASK_CRUISE_SPEED, driver, speed);
            }
            else if (!_wanderTaskActive || v != _autoDriveLastCar || Math.Abs(_autoDriveLastSpeed - speed) > 0.5f || (v.Speed < 0.6f && now - _lastAutoDriveReissue >= 5000))
            {
                _wanderTaskActive = true;
                _lastAutoDriveReissue = now;
                _autoDriveLastCar = v;
                _autoDriveLastSpeed = speed;
                if (!IsParadeMode) Function.Call((Hash)0xBAA045B4E42F3C06UL, v, 0.0f);
                Function.Call(Hash.TASK_VEHICLE_DRIVE_WANDER, driver, v, speed, style);
                Function.Call(Hash.SET_DRIVE_TASK_MAX_CRUISE_SPEED, driver, speed);
                Function.Call(Hash.SET_DRIVE_TASK_CRUISE_SPEED, driver, speed);
            }
        }

        private void UpdateConvoyRotation()
        {
            if (RotationIndex == 0 || IsParadeMode || _spawnedVehicles.Count < 2) return;
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            if (_leapfrogActive && (now - _leapfrogTime < 12000)) return;

            long interval = RotationIndex == 3 ? 24000 : (RotationIndex == 2 ? 28000 : 34000);
            if (now - _lastAutoRotationTick < interval) return;

            Ped p = Game.Player.Character;
            if (p == null || !p.Exists() || !p.IsInVehicle()) return;
            Vehicle leader = p.CurrentVehicle;
            if (leader == null || leader.Speed < 10.0f || Math.Abs(leader.RotationVelocity.Z) > 0.35f) return;

            _lastAutoRotationTick = now;
            int carsToRotate = (RotationIndex == 2 || RotationIndex == 3) ? 2 : 1;
            carsToRotate = Math.Min(carsToRotate, _spawnedVehicles.Count - 1);

            _leapfrogVehicles = new Vehicle[2];
            int rotated = 0;
            float sweepSpeed = Math.Min(36.0f, Math.Max(22.0f, leader.Speed + 10.0f));

            for (int r = 0; r < carsToRotate; r++)
            {
                int targetIdx = _spawnedVehicles.Count - 1 - r;
                if (targetIdx < 0) break;
                Vehicle rearCar = _spawnedVehicles[targetIdx];
                if (rearCar == null || !rearCar.Exists() || rearCar.IsDead || rearCar.Model.IsHelicopter || rearCar == p.CurrentVehicle || rearCar.Driver == null || !rearCar.Driver.Exists()) continue;
                if (rearCar.Position.DistanceTo(leader.Position) > 120.0f) continue;

                float sideOffset = (r == 0) ? -4.5f : 4.5f;
                Vector3 rawSweepTarget = leader.Position + leader.ForwardVector * (85.0f + r * 20.0f) + leader.RightVector * sideOffset;
                OutputArgument outNode = new OutputArgument();
                Vector3 sweepTarget = rawSweepTarget;
                if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, rawSweepTarget.X, rawSweepTarget.Y, rawSweepTarget.Z, outNode, 0, 25.0f, 0))
                {
                    sweepTarget = outNode.GetResult<Vector3>();
                }

                rearCar.MaxSpeed = sweepSpeed + 4.0f;
                rearCar.EnginePowerMultiplier = 1.25f;
                rearCar.EngineTorqueMultiplier = 1.05f;
                rearCar.Driver.Task.ClearAll();
                Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, rearCar.Driver, rearCar, sweepTarget.X, sweepTarget.Y, sweepTarget.Z, sweepSpeed, 0, rearCar.Model.Hash, 262183, 5.0f, true);

                _leapfrogVehicles[rotated] = rearCar;
                _lastSteerCoords.Remove(rearCar);
                ClearTaskTrackingForVehicle(rearCar);
                rotated++;
            }

            if (rotated > 0)
            {
                _leapfrogActive = true;
                _leapfrogTime = now;
                TacticalComms.EnqueueMessage("LEAD-SWEEPER", "Outrider rotating forward to sweep next intersection clear.", RadioEventType.RoutinePatrol);
            }
        }

        private void DeployForwardSweeper()
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists()) return;

            if (!p.IsInVehicle())
            {
                CurrentMountState = MountState.Auto;
                Recall(false);
                Notification.Show("~g~[MOUNT UP] Units boarding convoy.", false);
                return;
            }

            if (IsParadeMode)
            {
                Notification.Show("~y~[PARADE] Disable Parade Mode before deploying forward sweepers.", false);
                return;
            }

            List<Vehicle> guards = new List<Vehicle>();
            foreach (Vehicle v in _spawnedVehicles)
            {
                if (v != null && v.Exists() && !v.IsDead && !v.Model.IsHelicopter && v != p.CurrentVehicle && v.Driver != null && v.Driver.Exists())
                {
                    guards.Add(v);
                }
            }

            if (guards.Count == 0) return;

            _leapfrogActive = true;
            _leapfrogTime = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            _leapfrogVehicles = new Vehicle[2];
            Notification.Show("~b~[SWEEPER] Forward Sweeper advancing ahead!", false);

            Vehicle lead = guards[guards.Count - 1];
            _leapfrogVehicles[0] = lead;
            lead.Driver.Task.ClearAll();

            float aheadDist = 95.0f + Math.Max(0f, p.CurrentVehicle.Speed * 1.4f);
            Vector3 rawTargetInt = p.Position + p.ForwardVector * aheadDist + p.RightVector * 4.0f;
            OutputArgument outNode = new OutputArgument();
            Vector3 targetInt = rawTargetInt;
            if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE, rawTargetInt.X, rawTargetInt.Y, rawTargetInt.Z, outNode, 0, 25.0f, 0))
            {
                Vector3 cand = outNode.GetResult<Vector3>();
                if (Function.Call<bool>(Hash.IS_POINT_ON_ROAD, cand.X, cand.Y, cand.Z, 0))
                {
                    targetInt = cand;
                }
            }

            float sweepSpeed = Math.Min(40.0f, Math.Max(26.0f, p.CurrentVehicle.Speed + 12.0f));
            lead.MaxSpeed = sweepSpeed + 4.0f;
            lead.EnginePowerMultiplier = 1.30f;
            lead.EngineTorqueMultiplier = 1.05f;
            Function.Call(Hash.TASK_VEHICLE_DRIVE_TO_COORD, lead.Driver, lead, targetInt.X, targetInt.Y, targetInt.Z, sweepSpeed, 0, lead.Model.Hash, 262183, 6.0f, true);

            _lastSteerCoords.Remove(lead);
            ClearTaskTrackingForVehicle(lead);
        }

        private void UpdateDynamicSirensAndStrobes()
        {
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            bool tickTock = (now / 400) % 2 == 0;
            bool allowBlip = (now - _lastSirenBlipTick) > 2200;

            foreach (Vehicle v in _spawnedVehicles)
            {
                if (v == null || !v.Exists() || v.Model.IsHelicopter) continue;

                if (FlagStrobes)
                {
                    v.IsLeftIndicatorLightOn = tickTock;
                    v.IsRightIndicatorLightOn = !tickTock;
                    v.AreHighBeamsOn = tickTock;
                }
                else
                {
                    v.IsLeftIndicatorLightOn = false;
                    v.IsRightIndicatorLightOn = false;
                }

                Function.Call(Hash.SET_VEHICLE_HAS_MUTED_SIRENS, v, SilentMode);
                if (v.IsSirenActive && !SilentMode && allowBlip)
                {
                    if ((v.Speed > 18f && RNG.Next(0, 100) > 65) || (v.Speed > 1f && v.Speed <= 18f && RNG.Next(0, 100) > 40))
                    {
                        Function.Call(Hash.BLIP_SIREN, v);
                        _lastSirenBlipTick = now;
                        allowBlip = false;
                    }
                }
            }
        }

        private void CallValkyrieExtraction()
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists()) return;

            if (_extractionHeli != null && _extractionHeli.Exists() && !_extractionHeli.IsDead)
            {
                Notification.Show("~y~[EMERGENCY RESCUE] Rescue Valkyrie descending to your position!", false);
                IsExtractingValkyrie = true;
                Vector3 lz = p.Position + p.ForwardVector * 18.0f;
                if (_extractionPilot != null && _extractionPilot.Exists() && !_extractionPilot.IsDead)
                {
                    Function.Call(Hash.TASK_HELI_MISSION, _extractionPilot, _extractionHeli, 0, 0, lz.X, lz.Y, lz.Z, 9, 32.0f, 15.0f, -1.0f, -1, -1, -1, 32);
                }
                return;
            }

            IsExtractingValkyrie = true;
            _valkyrieMenuShown = false;

            Model heliModel = new Model(VehicleHash.Valkyrie);
            heliModel.Request(5000);
            Vector3 spawnPos = p.Position - p.ForwardVector * 120.0f + new Vector3(0f, 0f, 95.0f);
            _extractionHeli = World.CreateVehicle(heliModel, spawnPos, p.Heading);
            heliModel.MarkAsNoLongerNeeded();

            if (_extractionHeli == null)
            {
                Notification.Show("~r~Airspace busy. Dispatching Armored Ambulance & Ground Rescue.", false);
                SpawnArmoredAmbulance();
                return;
            }

            _extractionHeli.IsPersistent = true;
            _extractionHeli.IsEngineRunning = true;
            Function.Call(Hash.SET_HELI_BLADES_FULL_SPEED, _extractionHeli);
            Function.Call(Hash.SET_ENTITY_INVINCIBLE, _extractionHeli, true);

            Model pilotModel = new Model(PedHash.Pilot01SMM);
            pilotModel.Request(5000);
            _extractionPilot = _extractionHeli.CreatePedOnSeat(VehicleSeat.Driver, pilotModel);
            pilotModel.MarkAsNoLongerNeeded();

            if (_extractionPilot != null)
            {
                _extractionPilot.IsPersistent = true;
                _extractionPilot.BlockPermanentEvents = true;
                Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, _extractionPilot, _relGroup);
                Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, _extractionPilot, false, false);
                Function.Call(Hash.SET_PED_KEEP_TASK, _extractionPilot, true);

                Vector3 landPos = p.Position + p.ForwardVector * 18.0f;
                Function.Call(Hash.TASK_HELI_MISSION, _extractionPilot, _extractionHeli, 0, 0, landPos.X, landPos.Y, landPos.Z, 9, 32.0f, 16.0f, -1.0f, -1, -1, -1, 32);
            }

            Model gunnerModel = new Model("s_m_y_blackops_01");
            gunnerModel.Request(5000);
            VehicleSeat[] seats = new VehicleSeat[] { VehicleSeat.LeftRear, VehicleSeat.RightRear };
            for (int i = 0; i < seats.Length; i++)
            {
                Ped g = _extractionHeli.CreatePedOnSeat(seats[i], gunnerModel);
                if (g != null)
                {
                    g.IsPersistent = true;
                    g.Armor = 100;
                    g.MaxHealth = 400;
                    g.Health = 400;
                    Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH, g, _relGroup);
                    Function.Call(Hash.SET_CAN_ATTACK_FRIENDLY, g, false, false);
                    g.Weapons.Give(WeaponHash.CombatMG, 9999, true, true);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 3, false);
                    Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, g, 46, true);
                    g.Task.FightAgainstHatedTargets(800.0f);
                    Soldier sol = new Soldier(g, SquadType.Delta, false, true, _extractionHeli, seats[i]);
                    sol.IsRecalled = false;
                    _army.Add(sol);
                }
            }
            gunnerModel.MarkAsNoLongerNeeded();

            Blip eb = _extractionHeli.AddBlip();
            eb.Sprite = BlipSprite.Helicopter;
            eb.Color = BlipColor.Green;
            eb.Name = "Emergency Rescue Chopper";

            if (_armedAmbulance == null || !_armedAmbulance.Exists())
            {
                SpawnArmoredAmbulance();
            }

            Notification.Show("~r~[EMERGENCY RESCUE] ~w~Valkyrie Medevac & Ambulance inbound to extract VIP!", false);
            TacticalComms.EnqueueMessage("MEDEVAC-1", "Principal critical! Rescue Valkyrie and trauma team descending to your position!", RadioEventType.CombatEngaged);
        }

        private void UpdateExtractionRescue(Ped p)
        {
            if (!IsExtractingValkyrie) return;

            if (_extractionHeli == null || !_extractionHeli.Exists() || _extractionHeli.IsDead)
            {
                IsExtractingValkyrie = false;
                return;
            }

            if (p.IsInVehicle() && p.CurrentVehicle == _extractionHeli)
            {
                if (!_valkyrieMenuShown && _extractionMenu != null)
                {
                    _pool.HideAll();
                    _extractionMenu.Visible = true;
                    _valkyrieMenuShown = true;
                }
                if (p.Health < p.MaxHealth)
                {
                    p.Health = p.MaxHealth;
                    p.Armor = 100;
                }
            }
            else
            {
                _valkyrieMenuShown = false;
                if (p.Position.DistanceTo(_extractionHeli.Position) < 12.0f)
                {
                    Screen.ShowHelpText("Press ~INPUT_CONTEXT~ (E) to board Emergency Rescue Chopper.");
                    if (Game.IsControlJustPressed(Control.Context) || Game.IsKeyPressed(System.Windows.Forms.Keys.E))
                    {
                        p.Task.ClearAllImmediately();
                        p.SetIntoVehicle(_extractionHeli, VehicleSeat.Passenger);
                    }
                }
            }
        }

        private void ExecuteExtractionRoute(string mode)
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists() || _extractionHeli == null || !_extractionHeli.Exists()) return;

            _pool.HideAll();
            Vector3 dest = Game.IsWaypointActive ? World.WaypointPosition : (p.Position + p.ForwardVector * 500.0f);
            float gz = World.GetGroundHeight(new Vector2(dest.X, dest.Y));
            if (gz > 0.1f) dest.Z = gz;

            if (mode == "TP")
            {
                Function.Call(Hash.DO_SCREEN_FADE_OUT, 400);
                Script.Wait(450);
                _extractionHeli.Position = dest + new Vector3(0f, 0f, 35.0f);
                p.Health = p.MaxHealth;
                p.Armor = 100;
                Function.Call(Hash.DO_SCREEN_FADE_IN, 400);
                Notification.Show("~g~[RESCUE] Tactical air insertion complete.", false);
                return;
            }

            if (mode == "DRIVE")
            {
                if (_extractionPilot != null && _extractionPilot.Exists())
                {
                    _extractionPilot.Task.LeaveVehicle(LeaveVehicleFlags.None);
                    _extractionPilot.MarkAsNoLongerNeeded();
                    _extractionPilot = null;
                }
                p.SetIntoVehicle(_extractionHeli, VehicleSeat.Driver);
                Notification.Show("~b~You have flight controls.", false);
                return;
            }

            if (_extractionPilot != null && _extractionPilot.Exists() && !_extractionPilot.IsDead)
            {
                float speed = (mode == "FAST") ? 55.0f : 28.0f;
                Function.Call(Hash.TASK_HELI_MISSION, _extractionPilot, _extractionHeli, 0, 0, dest.X, dest.Y, dest.Z, 9, speed, 15.0f, -1.0f, 90, 40, -1.0f, 32);
                Notification.Show(mode == "FAST" ? "~o~Pilot: Max throttle to destination!" : "~g~Pilot: Cruising to destination.", false);
            }
        }

        private void DisbandExtractionTeam()
        {
            IsExtractingValkyrie = false;
            _valkyrieMenuShown = false;
            if (_pool != null) _pool.HideAll();
            if (_extractionHeli != null && _extractionHeli.Exists())
            {
                if (_extractionHeli.AttachedBlip != null && _extractionHeli.AttachedBlip.Exists()) _extractionHeli.AttachedBlip.Delete();
                _extractionHeli.Delete();
            }
            if (_extractionPilot != null && _extractionPilot.Exists()) _extractionPilot.Delete();
            _extractionHeli = null;
            _extractionPilot = null;
            Notification.Show("~o~Extraction chopper dismissed.", false);
        }
    }
}
