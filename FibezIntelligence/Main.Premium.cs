using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;

namespace FibezIntelligenceMod
{
#if PREMIUM
    public partial class FibezIntelligence : Script
    {
        private long _lastPremiumCheck = 0;

        private void UpdatePremiumFeatures()
        {
            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            if (now - _lastPremiumCheck < 1000) return;
            _lastPremiumCheck = now;

            ProcessQualityOfLife();
            ProcessAdvancedRoles(now);
            ProcessAdvancedROE();
        }

        private void ProcessQualityOfLife()
        {
            foreach (Vehicle veh in _spawnedVehicles)
            {
                if (veh == null || !veh.Exists() || veh.IsDead) continue;
                if (veh.EngineHealth < 450f && veh.EngineHealth > 0f)
                {
                    veh.EngineHealth = 700f;
                    veh.IsDriveable = true;
                }
            }
        }

        private void ProcessAdvancedRoles(long now)
        {
            Ped p = Game.Player.Character;
            if (p == null || !p.Exists()) return;

            foreach (Soldier soldier in _army)
            {
                if (soldier == null || soldier.Entity == null || !soldier.Entity.Exists() || soldier.Entity.IsDead) continue;
                if (!soldier.IsDriver || soldier.AssignedVehicle == null || !soldier.AssignedVehicle.Exists()) continue;

                VehicleRole role = GetVehicleRole(soldier.AssignedVehicle);
                if (role == VehicleRole.Standard) continue;

                switch (role)
                {
                    case VehicleRole.Rammer:
                        Function.Call(Hash.SET_DRIVER_AGGRESSIVENESS, soldier.Entity, 1.0f);
                        break;

                    case VehicleRole.HunterKiller:
                        if (_threatLevel > 0 && soldier.Entity.IsInCombat && _rammingVehicle == null)
                        {
                            Vehicle hostileVeh = FindNearestHostileVehicle(p, 90.0f);
                            if (hostileVeh != null)
                            {
                                _rammingVehicle = soldier.AssignedVehicle;
                                _rammingUntil = now + 4500;
                                Function.Call(Hash.TASK_VEHICLE_MISSION, soldier.Entity, soldier.AssignedVehicle, hostileVeh, 7, 65.0f, 1076369421, 4.0f, 10.0f, true);
                            }
                        }
                        break;

                    case VehicleRole.Shield:
                        if (soldier.AssignedVehicle.BodyHealth < 700f)
                        {
                            soldier.AssignedVehicle.BodyHealth = 1000f;
                        }
                        break;
                }
            }
        }

        private void ProcessAdvancedROE()
        {
            if (CurrentROE == ROE.Presidential || CurrentROE == ROE.Executive)
            {
                foreach (Soldier s in _army)
                {
                    if (s != null && s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead)
                    {
                        s.Entity.Accuracy = 100;
                    }
                }
            }
            else if (CurrentROE == ROE.Gangster)
            {
                foreach (Soldier s in _army)
                {
                    if (s != null && s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && !s.IsDriver)
                    {
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, s.Entity, 5, true);
                        Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, s.Entity, 2, true);
                    }
                }
            }
            else if (CurrentROE == ROE.Transporter)
            {
                foreach (Soldier s in _army)
                {
                    if (s != null && s.Entity != null && s.Entity.Exists() && !s.Entity.IsDead && s.IsDriver)
                    {
                        s.Entity.BlockPermanentEvents = true;
                    }
                }
            }
        }
    }
#endif
}
