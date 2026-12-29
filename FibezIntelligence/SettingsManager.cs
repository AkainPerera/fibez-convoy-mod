using System;
using System.Collections.Generic;
using GTA;

namespace FibezIntelligenceMod
{
    public static class SettingsManager
    {
        private const string IniPath = "scripts\\FibezIntelligence.ini";

        public static readonly string[] PresetPeds = new string[] {
            "s_m_m_fiboffice_01", "s_m_y_swat_01", "s_m_y_blackops_01",
            "s_m_m_marine_01", "u_m_y_juggernaut_01", "s_m_y_cop_01"
        };

        public static readonly string[] PresetWeapons = new string[] {
            "CarbineRifle", "SpecialCarbine", "CombatMG",
            "PumpShotgun", "MicroSMG", "SniperRifle", "Pistol"
        };

        public static readonly string[] PresetVehicles = new string[] {
            "FBI2", "FBI", "POLICE", "POLICE2", "POLICE3", "PRANGER",
            "INSURGENT3", "COGNOSCENTI2", "KURUMA2", "SCHAFTER5", "XLS2", "POLICEB"
        };

        public static void Load(FibezIntelligence mod)
        {
            try
            {
                ScriptSettings cfg = ScriptSettings.Load(IniPath);
                mod.FlagStrobes = cfg.GetValue<bool>("Settings", "Strobes", false);
                mod.IsParadeMode = cfg.GetValue<bool>("Settings", "ParadeMode", false);
                mod.SilentMode = cfg.GetValue<bool>("Settings", "SilentMode", false);
                mod.ShowHud = cfg.GetValue<bool>("Settings", "ShowHud", true);
                mod.AutoRescueLowHealth = cfg.GetValue<bool>("Settings", "AutoRescueLowHealth", true);
                mod.AutoRespawn = cfg.GetValue<bool>("Settings", "AutoRespawn", false);
                mod.GodModeGuards = cfg.GetValue<bool>("Settings", "GodModeGuards", false);
                mod.GodModeVehicles = cfg.GetValue<bool>("Settings", "GodModeVehicles", false);
                mod.BackupRandomVehicles = cfg.GetValue<bool>("Settings", "BackupRandomVehicles", false);

                mod.AutoDriveEnabled = cfg.GetValue<bool>("Settings", "AutoDriveEnabled", false);
                mod.AutoDriveSpeedIndex = Clamp(cfg.GetValue<int>("Settings", "AutoDriveSpeed", 1), 0, mod.SpeedNames.Length - 1);
                mod.SpacingIndex = Clamp(cfg.GetValue<int>("Settings", "SpacingIndex", 1), 0, mod.SpacingNames.Length - 1);
                mod.RotationIndex = Clamp(cfg.GetValue<int>("Settings", "RotationIndex", 0), 0, mod.RotationNames.Length - 1);
                mod.AIGuardsEnabled = cfg.GetValue<bool>("Settings", "AIGuardsEnabled", true);
                mod.AIConvoyDefenseEnabled = cfg.GetValue<bool>("Settings", "AIConvoyDefenseEnabled", true);

                int formIdx = Clamp(cfg.GetValue<int>("Settings", "FormationIndex", 0), 0, 3);
                FibezIntelligence.CurrentFormation = (FormationType)formIdx;

                int roeCount = Enum.GetValues(typeof(ROE)).Length;
                int roeIdx = Clamp(cfg.GetValue<int>("Settings", "ROEIndex", (int)ROE.Aggressive), 0, roeCount - 1);
                mod.CurrentROE = (ROE)roeIdx;

                TacticalComms.LoadSettings(cfg);

                foreach (SquadType sq in Enum.GetValues(typeof(SquadType)))
                {
                    if (!mod.Configs.ContainsKey(sq))
                    {
                        string defVeh = (sq == SquadType.Delta) ? "INSURGENT3" : (sq == SquadType.Charlie ? "POLICEB" : PresetVehicles[0]);
                        string defWep = (sq == SquadType.Delta) ? "CombatMG" : PresetWeapons[0];
                        mod.Configs[sq] = new SquadConfig { Model = PresetPeds[0], Weapon = defWep, Vehicle = defVeh };
                    }
                    mod.Configs[sq].Model = cfg.GetValue<string>("Squads", sq.ToString() + "_Model", mod.Configs[sq].Model);
                    mod.Configs[sq].Weapon = cfg.GetValue<string>("Squads", sq.ToString() + "_Weapon", mod.Configs[sq].Weapon);
                    mod.Configs[sq].Vehicle = cfg.GetValue<string>("Squads", sq.ToString() + "_Vehicle", mod.Configs[sq].Vehicle);
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "SettingsManager.Load");
            }
        }

        public static void Save(FibezIntelligence mod, bool silent)
        {
            try
            {
                ScriptSettings cfg = ScriptSettings.Load(IniPath);
                cfg.SetValue<bool>("Settings", "Strobes", mod.FlagStrobes);
                cfg.SetValue<bool>("Settings", "ParadeMode", mod.IsParadeMode);
                cfg.SetValue<bool>("Settings", "SilentMode", mod.SilentMode);
                cfg.SetValue<bool>("Settings", "ShowHud", mod.ShowHud);
                cfg.SetValue<bool>("Settings", "AutoRescueLowHealth", mod.AutoRescueLowHealth);
                cfg.SetValue<bool>("Settings", "AutoRespawn", mod.AutoRespawn);
                cfg.SetValue<bool>("Settings", "GodModeGuards", mod.GodModeGuards);
                cfg.SetValue<bool>("Settings", "GodModeVehicles", mod.GodModeVehicles);
                cfg.SetValue<bool>("Settings", "BackupRandomVehicles", mod.BackupRandomVehicles);
                cfg.SetValue<bool>("Settings", "AutoDriveEnabled", mod.AutoDriveEnabled);
                cfg.SetValue<int>("Settings", "AutoDriveSpeed", mod.AutoDriveSpeedIndex);
                cfg.SetValue<int>("Settings", "SpacingIndex", mod.SpacingIndex);
                cfg.SetValue<int>("Settings", "RotationIndex", mod.RotationIndex);
                cfg.SetValue<bool>("Settings", "AIGuardsEnabled", mod.AIGuardsEnabled);
                cfg.SetValue<bool>("Settings", "AIConvoyDefenseEnabled", mod.AIConvoyDefenseEnabled);
                cfg.SetValue<int>("Settings", "FormationIndex", (int)FibezIntelligence.CurrentFormation);
                cfg.SetValue<int>("Settings", "ROEIndex", (int)mod.CurrentROE);

                TacticalComms.SaveSettings(cfg);

                foreach (SquadType sq in Enum.GetValues(typeof(SquadType)))
                {
                    if (mod.Configs.ContainsKey(sq))
                    {
                        cfg.SetValue<string>("Squads", sq.ToString() + "_Model", mod.Configs[sq].Model);
                        cfg.SetValue<string>("Squads", sq.ToString() + "_Weapon", mod.Configs[sq].Weapon);
                        cfg.SetValue<string>("Squads", sq.ToString() + "_Vehicle", mod.Configs[sq].Vehicle);
                    }
                }

                cfg.Save();
                if (!silent)
                {
                    GTA.UI.Notification.Show("~g~Settings Saved to FibezIntelligence.ini!", false);
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "SettingsManager.Save");
            }
        }

        private static int Clamp(int val, int min, int max)
        {
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }
    }
}
