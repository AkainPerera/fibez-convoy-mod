using System;
using GTA;
using GTA.Math;
using GTA.UI;
using LemonUI;
using LemonUI.Menus;

namespace FibezIntelligenceMod
{
    public partial class FibezIntelligence : Script
    {
        private ObjectPool _pool;
        private NativeMenu _mainMenu;
        private NativeMenu _extractionMenu;

        private NativeCheckboxItem _strobeToggle;
        private NativeCheckboxItem _paradeToggle;
        private NativeCheckboxItem _silentToggle;
        private NativeCheckboxItem _hudToggle;
        private NativeCheckboxItem _autoRescueToggle;
        private NativeCheckboxItem _respawnToggle;
        private NativeCheckboxItem _godModeGuardsToggle;
        private NativeCheckboxItem _godModeVehiclesToggle;
        private NativeCheckboxItem _backupRandomToggle;
        private NativeCheckboxItem _autoDriveToggle;
        private NativeCheckboxItem _aiGuardsToggle;
        private NativeCheckboxItem _aiConvoyDefenseToggle;
        private NativeCheckboxItem _commsToggle;
        private NativeCheckboxItem _commsVoiceToggle;

        private NativeItem _formationItem;
        private NativeItem _speedItem;
        private NativeItem _spacingItem;
        private NativeItem _rotationItem;
        private NativeItem _roeItem;

        private static readonly string[] FormationLabels = new string[] {
            "Single File", "Box Escort", "V-Formation", "Wide Swarm"
        };

        private static readonly string[] ROELabels = new string[] {
            "Return Fire Only", "Aggressive", "Crowd Control (Taser)", "Transporter", "Executive", "Gangster", "Presidential"
        };

        private void BuildUI()
        {
            _pool = new ObjectPool();
            _mainMenu = new NativeMenu("FIBEZ CONVOY", "~b~AUTHOR: AKAINPLAYZ");
            _pool.Add(_mainMenu);

            BuildOperationsMenu();

            NativeItem orderBtn = new NativeItem("~b~Issue AI Convoy Order (Press Z)", "Type any order in plain English (e.g. 'parade', 'box formation', 'dismount', 'sirens on').");
            orderBtn.Activated += (sender, e) => PromptPlainEnglishOrder();
            _mainMenu.Add(orderBtn);

            BuildSettingsMenu();
            BuildSquadMenus();
            BuildExtractionMenu();

            NativeItem mountVipBtn = new NativeItem("~g~Mount VIP Vehicle (Press U)", "Commands closest non-driver guards to board free seats in your current vehicle.");
            mountVipBtn.Activated += (sender, e) => CommandGuardsMountVipVehicle();
            _mainMenu.Add(mountVipBtn);

            NativeItem ambBtn = new NativeItem("~r~Deploy Armored Ambulance", "Spawns an ambulance trailing the motorcade that heals you at close range.");
            ambBtn.Activated += (sender, e) => SpawnArmoredAmbulance();
            _mainMenu.Add(ambBtn);

            NativeItem airBtn = new NativeItem("~y~Call Air Overwatch", "Spawns an armed Valkyrie gunship to orbit overhead and fire on hostiles.");
            airBtn.Activated += (sender, e) => CallAirSupport();
            _mainMenu.Add(airBtn);

            NativeItem disbandExtBtn = new NativeItem("~o~Dismiss Rescue Chopper", "Dismisses the active Emergency Rescue helicopter.");
            disbandExtBtn.Activated += (sender, e) => DisbandExtractionTeam();
            _mainMenu.Add(disbandExtBtn);

            NativeItem disbandBtn = new NativeItem("~r~Disband Entire Operation", "Deletes all active squads, convoys, and vehicles instantly.");
            disbandBtn.Activated += (sender, e) => DisbandAll();
            _mainMenu.Add(disbandBtn);

            NativeItem autoDiagBtn = new NativeItem("Run Full Auto Diagnostic Suite (Press F9)", "11-phase live test: GPS parade routes, Vinewood hills, turret shootouts, foot gunfights, 4-star police + roadblocks, low-HP rescue & anomaly log.");
            autoDiagBtn.Activated += (sender, e) => ToggleAutoDiagnostics();
            _mainMenu.Add(autoDiagBtn);
        }

        private void BuildOperationsMenu()
        {
            NativeMenu opsMenu = new NativeMenu("FIBEZ CONVOY", "DEPLOYMENT OPERATIONS");
            _pool.Add(opsMenu);
            NativeSubmenuItem opsBtn = _mainMenu.AddSubMenu(opsMenu);
            opsBtn.Description = "Deploy POTUS / Putin Presidential Motorcades, Police Parades, Convoys, and Turrets.";

            NativeItem potusBtn = new NativeItem("~b~Deploy US Presidential Motorcade (POTUS)", "Secret Service layout: 2 Outrider Bikes + Lead FBI + Decoy + 2 Halfbacks + CAT Insurgent + Ambulance.");
            potusBtn.Activated += (s, e) => SpawnUSPresidentialMotorcade();
            opsMenu.Add(potusBtn);

            NativeItem putinBtn = new NativeItem("~r~Deploy Russian FSO Cortege (Putin)", "FSO layout: GIBDD Lead Cruiser + 2 Outrider Bikes + Decoy Sedan + 3 Armored FSO SUVs.");
            putinBtn.Activated += (s, e) => SpawnRussianCortege();
            opsMenu.Add(putinBtn);

            NativeItem paradeBtn = new NativeItem("~b~Deploy Ceremonial Police Parade", "2 Police Outriders + Lead Cruiser + Escorts + Ambulance in synchronized Parade Mode with strobes.");
            paradeBtn.Activated += (s, e) => SpawnPoliceParadeEscort();
            opsMenu.Add(paradeBtn);

            NativeItem spawnConvoyBtn = new NativeItem("~g~Deploy Full Motorcade (3 SUVs - Alpha)", "Spawns 3 armored SUVs in a clean line behind you using Alpha Squad Config.");
            spawnConvoyBtn.Activated += (s, e) => SpawnFullConvoy(3);
            opsMenu.Add(spawnConvoyBtn);

            NativeItem spawnExtendedBtn = new NativeItem("~g~Deploy Massive Motorcade (5 SUVs - Alpha)", "Spawns 5 armored SUVs in single file behind you.");
            spawnExtendedBtn.Activated += (s, e) => SpawnFullConvoy(5);
            opsMenu.Add(spawnExtendedBtn);

            NativeItem spawnMixedBtn = new NativeItem("~y~Deploy Mixed Motorcade (Alpha + Delta Tail)", "Spawns Alpha SUVs ahead of heavy Delta Turret Insurgents at the tail.");
            spawnMixedBtn.Activated += (s, e) => SpawnMixedConvoy(6);
            opsMenu.Add(spawnMixedBtn);

            NativeItem spawnCustomBtn = new NativeItem("~g~Deploy Custom Size Motorcade", "Specify the exact number of Alpha SUVs to deploy (1-10).");
            spawnCustomBtn.Activated += (s, e) => {
                string input = Game.GetUserInput(WindowTitle.EnterMessage20, "3", 2);
                int amt;
                if (int.TryParse(input, out amt) && amt > 0) SpawnFullConvoy(amt);
            };
            opsMenu.Add(spawnCustomBtn);

            NativeItem spawnOutridersBtn = new NativeItem("~b~Deploy Police Outriders (Front Wedge)", "Spawns 2 police motorcycles flanking ahead of your vehicle.");
            spawnOutridersBtn.Activated += (s, e) => SpawnOutriders();
            opsMenu.Add(spawnOutridersBtn);

            NativeItem spawnBoxBtn = new NativeItem("~p~Deploy Box Formation (4 SUVs)", "Spawns 4 SUVs and locks protective diamond/box escort formation.");
            spawnBoxBtn.Activated += (s, e) => SpawnBoxFormation();
            opsMenu.Add(spawnBoxBtn);

            NativeItem spawnTurretBtn = new NativeItem("~o~Deploy Heavy Turret Escort (Custom Count)", "Specify 1-4 Insurgent Pick-Up Customs with manned .50 cal gunners.");
            spawnTurretBtn.Activated += (s, e) => {
                string input = Game.GetUserInput(WindowTitle.EnterMessage20, "1", 2);
                int amt;
                if (int.TryParse(input, out amt) && amt > 0) SpawnTurretEscort(amt);
            };
            opsMenu.Add(spawnTurretBtn);

            NativeItem rescueBtn = new NativeItem("~y~Call Emergency Rescue Valkyrie", "Dispatches Rescue Chopper + Ambulance for immediate medevac extraction.");
            rescueBtn.Activated += (s, e) => CallValkyrieExtraction();
            opsMenu.Add(rescueBtn);
        }

        private void BuildSettingsMenu()
        {
            NativeMenu settingsMenu = new NativeMenu("FIBEZ CONVOY", "CONVOY SETTINGS");
            _pool.Add(settingsMenu);
            NativeSubmenuItem setBtn = _mainMenu.AddSubMenu(settingsMenu);
            setBtn.Description = "Organized Convoy Settings: Formation & ROE, Lights & Protection, AI Auto-Drive, Radio Comms, and Fleet.";

            // 1. Parade, Formation & ROE Submenu
            NativeMenu formationMenu = new NativeMenu("FIBEZ CONVOY", "PARADE, FORMATION & ROE");
            _pool.Add(formationMenu);
            NativeSubmenuItem formationSubBtn = settingsMenu.AddSubMenu(formationMenu);
            formationSubBtn.Description = "Parade pace, convoy formation, guard ROE, emergency auto-rescue, and reinforcements.";

            _paradeToggle = new NativeCheckboxItem("Parade Mode (Slow Ceremonial Pace)", "Holds tight single-file spacing at smooth 15-19 MPH parade speed.", IsParadeMode);
            _paradeToggle.CheckboxChanged += (s, e) => {
                IsParadeMode = _paradeToggle.Checked;
                if (!IsParadeMode) ApplyParadeSpeedCap(null);
                SettingsManager.Save(this, true);
            };
            formationMenu.Add(_paradeToggle);

            _formationItem = new NativeItem("Formation: " + FormationLabels[Math.Min((int)CurrentFormation, 3)], "Press ENTER to cycle: Single File, Box Escort, V-Formation, Wide Swarm.");
            _formationItem.Activated += (s, e) => {
                int next = ((int)CurrentFormation + 1) % FormationLabels.Length;
                CurrentFormation = (FormationType)next;
                _formationItem.Title = "Formation: " + FormationLabels[next];
                foreach (Soldier sol in _army) sol.ClearPerimeter();
                CurrentEscortMode.Clear();
                Notification.Show("~b~Formation set to " + FormationLabels[next], false);
                SettingsManager.Save(this, true);
            };
            formationMenu.Add(_formationItem);

            _roeItem = new NativeItem("Rules of Engagement: " + ROELabels[Math.Min((int)CurrentROE, ROELabels.Length - 1)], "Press ENTER to cycle guard combat posture & aggressiveness.");
            _roeItem.Activated += (s, e) => {
                int next = ((int)CurrentROE + 1) % ROELabels.Length;
                CurrentROE = (ROE)next;
                _roeItem.Title = "Rules of Engagement: " + ROELabels[next];
                Notification.Show("~y~ROE set to " + ROELabels[next], false);
                SettingsManager.Save(this, true);
            };
            formationMenu.Add(_roeItem);

            _autoRescueToggle = new NativeCheckboxItem("Auto Emergency Rescue (<35% Health)", "Automatically dispatches Rescue Valkyrie + Ambulance when your health drops critical.", AutoRescueLowHealth);
            _autoRescueToggle.CheckboxChanged += (s, e) => { AutoRescueLowHealth = _autoRescueToggle.Checked; SettingsManager.Save(this, true); };
            formationMenu.Add(_autoRescueToggle);

            _respawnToggle = new NativeCheckboxItem("Auto-Respawn Guards", "Replaces fallen guards with fresh reinforcements arriving by vehicle.", AutoRespawn);
            _respawnToggle.CheckboxChanged += (s, e) => { AutoRespawn = _respawnToggle.Checked; SettingsManager.Save(this, true); };
            formationMenu.Add(_respawnToggle);

            _backupRandomToggle = new NativeCheckboxItem("Use Varied Backup Vehicles", "If ON, reinforcements spawn in varied armored SUVs.", BackupRandomVehicles);
            _backupRandomToggle.CheckboxChanged += (s, e) => { BackupRandomVehicles = _backupRandomToggle.Checked; SettingsManager.Save(this, true); };
            formationMenu.Add(_backupRandomToggle);

            // 2. Lights, Sirens & Invincibility Submenu
            NativeMenu visualMenu = new NativeMenu("FIBEZ CONVOY", "LIGHTS, SIRENS & PROTECTION");
            _pool.Add(visualMenu);
            NativeSubmenuItem visualSubBtn = settingsMenu.AddSubMenu(visualMenu);
            visualSubBtn.Description = "Toggle emergency strobes, silent sirens, status HUD, and guard/vehicle invincibility.";

            _strobeToggle = new NativeCheckboxItem("Flag & Strobe System", "Creates a synchronized flashing light/indicator pattern across the motorcade.", FlagStrobes);
            _strobeToggle.CheckboxChanged += (s, e) => { FlagStrobes = _strobeToggle.Checked; SettingsManager.Save(this, true); };
            visualMenu.Add(_strobeToggle);

            _silentToggle = new NativeCheckboxItem("Silent Mode (No Sirens/Horns)", "Mutes siren audio and horns while keeping emergency lights active.", SilentMode);
            _silentToggle.CheckboxChanged += (s, e) => { SilentMode = _silentToggle.Checked; SettingsManager.Save(this, true); };
            visualMenu.Add(_silentToggle);

            _hudToggle = new NativeCheckboxItem("Show Convoy Status HUD", "Displays active convoy/squad status in the bottom-right corner.", ShowHud);
            _hudToggle.CheckboxChanged += (s, e) => { ShowHud = _hudToggle.Checked; SettingsManager.Save(this, true); };
            visualMenu.Add(_hudToggle);

            _godModeGuardsToggle = new NativeCheckboxItem("God Mode (Guards)", "Makes all bodyguards invincible.", GodModeGuards);
            _godModeGuardsToggle.CheckboxChanged += (s, e) => { GodModeGuards = _godModeGuardsToggle.Checked; SettingsManager.Save(this, true); };
            visualMenu.Add(_godModeGuardsToggle);

            _godModeVehiclesToggle = new NativeCheckboxItem("God Mode (Vehicles)", "Makes all motorcade vehicles indestructible.", GodModeVehicles);
            _godModeVehiclesToggle.CheckboxChanged += (s, e) => { GodModeVehicles = _godModeVehiclesToggle.Checked; SettingsManager.Save(this, true); };
            visualMenu.Add(_godModeVehiclesToggle);

            // 3. AI Auto-Drive & Motorcade Submenu
            NativeMenu aiDriveMenu = new NativeMenu("FIBEZ CONVOY", "AI AUTO-DRIVE & MOTORCADE");
            _pool.Add(aiDriveMenu);
            NativeSubmenuItem aiDriveBtn = settingsMenu.AddSubMenu(aiDriveMenu);
            aiDriveBtn.Description = "Configure VIP Chauffeur auto-drive, cruise speeds, spacing, rotation, and tactical AI.";

            _autoDriveToggle = new NativeCheckboxItem("VIP Chauffeur Auto-Drive", "AI chauffeur drives your car along roads or to your GPS Waypoint.", AutoDriveEnabled);
            _autoDriveToggle.CheckboxChanged += (s, e) => {
                AutoDriveEnabled = _autoDriveToggle.Checked;
                _wanderTaskActive = false;
                Ped pl = Game.Player.Character;
                if (!AutoDriveEnabled && pl != null && pl.Exists()) pl.Task.ClearAll();
                Notification.Show(AutoDriveEnabled ? "~g~Chauffeur Auto-Drive ENGAGED." : "~y~Chauffeur Auto-Drive DISENGAGED.", false);
                SettingsManager.Save(this, true);
            };
            aiDriveMenu.Add(_autoDriveToggle);

            _speedItem = new NativeItem("Convoy Cruise Speed: " + SpeedNames[AutoDriveSpeedIndex], "Press ENTER to cycle: Parade (15), City (35), Express (60), Pursuit (85+).");
            _speedItem.Activated += (s, e) => {
                AutoDriveSpeedIndex = (AutoDriveSpeedIndex + 1) % SpeedNames.Length;
                _speedItem.Title = "Convoy Cruise Speed: " + SpeedNames[AutoDriveSpeedIndex];
                Notification.Show("~b~Speed profile: " + SpeedNames[AutoDriveSpeedIndex], false);
                SettingsManager.Save(this, true);
            };
            aiDriveMenu.Add(_speedItem);

            _spacingItem = new NativeItem("Dynamic AI Spacing: " + SpacingNames[SpacingIndex], "Press ENTER to cycle: Glued (9.5m), Standard (11m), Highway (15m), Adaptive.");
            _spacingItem.Activated += (s, e) => {
                SpacingIndex = (SpacingIndex + 1) % SpacingNames.Length;
                _spacingItem.Title = "Dynamic AI Spacing: " + SpacingNames[SpacingIndex];
                Notification.Show("~b~Convoy spacing: " + SpacingNames[SpacingIndex], false);
                SettingsManager.Save(this, true);
            };
            aiDriveMenu.Add(_spacingItem);

            _rotationItem = new NativeItem("Rear-to-Front Rotation: " + RotationNames[RotationIndex], "Press ENTER to cycle sweeper rotation frequency.");
            _rotationItem.Activated += (s, e) => {
                RotationIndex = (RotationIndex + 1) % RotationNames.Length;
                _rotationItem.Title = "Rear-to-Front Rotation: " + RotationNames[RotationIndex];
                Notification.Show("~b~Rotation: " + RotationNames[RotationIndex], false);
                SettingsManager.Save(this, true);
            };
            aiDriveMenu.Add(_rotationItem);

            _aiGuardsToggle = new NativeCheckboxItem("~b~Tactical AI Bodyguards", "Commands human body shielding and flanking during gunfights.", AIGuardsEnabled);
            _aiGuardsToggle.CheckboxChanged += (s, e) => { AIGuardsEnabled = _aiGuardsToggle.Checked; SettingsManager.Save(this, true); };
            aiDriveMenu.Add(_aiGuardsToggle);

            _aiConvoyDefenseToggle = new NativeCheckboxItem("~b~Tactical AI Convoy Defense", "Tail units intercept and ram hostile attackers.", AIConvoyDefenseEnabled);
            _aiConvoyDefenseToggle.CheckboxChanged += (s, e) => { AIConvoyDefenseEnabled = _aiConvoyDefenseToggle.Checked; SettingsManager.Save(this, true); };
            aiDriveMenu.Add(_aiConvoyDefenseToggle);

            // 4. Tactical Radio Comms Submenu
            NativeMenu commsMenu = new NativeMenu("FIBEZ CONVOY", "~c~TACTICAL RADIO COMMS");
            _pool.Add(commsMenu);
            NativeSubmenuItem commsSubBtn = settingsMenu.AddSubMenu(commsMenu);
            commsSubBtn.Description = "Configure tactical radio notifications, voice speech audio, and test broadcasts.";

            _commsToggle = new NativeCheckboxItem("Tactical Radio Comms", "Enables Secret Service radio chatter and threat alerts.", TacticalComms.Enabled);
            _commsToggle.CheckboxChanged += (s, e) => { TacticalComms.Enabled = _commsToggle.Checked; SettingsManager.Save(this, true); };
            commsMenu.Add(_commsToggle);

            _commsVoiceToggle = new NativeCheckboxItem("Radio Voice Audio (TTS)", "Speaks radio transmissions aloud via Windows SAPI.", TacticalComms.VoiceTTS);
            _commsVoiceToggle.CheckboxChanged += (s, e) => { TacticalComms.VoiceTTS = _commsVoiceToggle.Checked; SettingsManager.Save(this, true); };
            commsMenu.Add(_commsVoiceToggle);

            NativeItem testRadioItem = new NativeItem("~y~Test Radio Transmission", "Sends an immediate test radio broadcast.");
            testRadioItem.Activated += (s, e) => TacticalComms.TriggerManualTest();
            commsMenu.Add(testRadioItem);

            // Top-level Fleet & Save Actions inside Convoy Settings
            NativeItem globalVehItem = new NativeItem("Global Motorcade Vehicle: " + Configs[SquadType.Alpha].Vehicle, "Press ENTER to type a custom addon name for Alpha motorcades.");
            globalVehItem.Activated += (s, e) => {
                string input = Game.GetUserInput(WindowTitle.EnterMessage20, "", 20);
                if (!string.IsNullOrWhiteSpace(input))
                {
                    Model testM = new Model(input);
                    if (testM.IsValid)
                    {
                        Configs[SquadType.Alpha].Vehicle = input;
                        Configs[SquadType.Alpha].CustomTemplate = null;
                        globalVehItem.Title = "Global Motorcade Vehicle: " + input;
                        Notification.Show("~g~Global motorcade vehicle set to " + input, false);
                        SettingsManager.Save(this, true);
                    }
                    else
                    {
                        Notification.Show("~r~Invalid vehicle model: " + input, false);
                    }
                }
            };
            settingsMenu.Add(globalVehItem);

            NativeItem saveVehItem = new NativeItem("Save Current Car to Motorcade", "Sit inside any customized car to clone its paint and model to Alpha fleet.");
            saveVehItem.Activated += (s, e) => {
                Ped p = Game.Player.Character;
                if (p != null && p.IsInVehicle())
                {
                    Vehicle v = p.CurrentVehicle;
                    CustomVehicleData data = new CustomVehicleData();
                    data.ModelHash = v.Model.Hash;
                    data.PrimaryColor = v.Mods.PrimaryColor;
                    data.SecondaryColor = v.Mods.SecondaryColor;
                    data.WindowTint = v.Mods.WindowTint;
                    Configs[SquadType.Alpha].CustomTemplate = data;
                    Configs[SquadType.Alpha].Vehicle = v.DisplayName;
                    globalVehItem.Title = "Global Motorcade Vehicle: " + v.DisplayName;
                    Notification.Show("~g~Saved custom " + v.DisplayName + " template to Alpha motorcade!", false);
                }
                else
                {
                    Notification.Show("~r~Sit inside a vehicle first.", false);
                }
            };
            settingsMenu.Add(saveVehItem);

            NativeItem saveConfigItem = new NativeItem("~g~Save Current Settings", "Saves all settings to FibezIntelligence.ini.");
            saveConfigItem.Activated += (s, e) => SettingsManager.Save(this, false);
            settingsMenu.Add(saveConfigItem);
        }

        private void BuildSquadMenus()
        {
            foreach (SquadType sq in Enum.GetValues(typeof(SquadType)))
            {
                string sqName = sq == SquadType.Alpha ? "Secret Service (Blue)" :
                                sq == SquadType.Bravo ? "FIB Strike Team (Green)" :
                                sq == SquadType.Charlie ? "Ghost Patrol (Yellow)" : "Heavy Escort (Purple)";

                NativeMenu squadMenu = new NativeMenu("SQUAD CONFIG", "~b~" + sqName.ToUpper());
                _pool.Add(squadMenu);
                NativeSubmenuItem sqBtn = _mainMenu.AddSubMenu(squadMenu);
                sqBtn.Description = "Configure models, weapons, and vehicles for " + sqName + ".";

                NativeItem pedItem = new NativeItem("Default Model: " + Configs[sq].Model, "Press ENTER to cycle preset guard models.");
                pedItem.Activated += (s, e) => {
                    int idx = (Array.IndexOf(SettingsManager.PresetPeds, Configs[sq].Model) + 1) % SettingsManager.PresetPeds.Length;
                    Configs[sq].Model = SettingsManager.PresetPeds[idx];
                    pedItem.Title = "Default Model: " + Configs[sq].Model;
                    SettingsManager.Save(this, true);
                };
                squadMenu.Add(pedItem);

                NativeItem wepItem = new NativeItem("Default Weapon: " + Configs[sq].Weapon, "Press ENTER to cycle preset weapons.");
                wepItem.Activated += (s, e) => {
                    int idx = (Array.IndexOf(SettingsManager.PresetWeapons, Configs[sq].Weapon) + 1) % SettingsManager.PresetWeapons.Length;
                    Configs[sq].Weapon = SettingsManager.PresetWeapons[idx];
                    wepItem.Title = "Default Weapon: " + Configs[sq].Weapon;
                    SettingsManager.Save(this, true);
                };
                squadMenu.Add(wepItem);

                NativeItem vehItem = new NativeItem("Default Vehicle: " + Configs[sq].Vehicle, "Press ENTER to cycle preset escort vehicles.");
                vehItem.Activated += (s, e) => {
                    int idx = (Array.IndexOf(SettingsManager.PresetVehicles, Configs[sq].Vehicle) + 1) % SettingsManager.PresetVehicles.Length;
                    Configs[sq].Vehicle = SettingsManager.PresetVehicles[idx];
                    Configs[sq].CustomTemplate = null;
                    vehItem.Title = "Default Vehicle: " + Configs[sq].Vehicle;
                    SettingsManager.Save(this, true);
                };
                squadMenu.Add(vehItem);

                NativeItem customVehItem = new NativeItem("Type Custom Add-on Vehicle", "Press ENTER to manually type an addon spawn name.");
                customVehItem.Activated += (s, e) => {
                    string input = Game.GetUserInput(WindowTitle.EnterMessage20, "", 20);
                    if (!string.IsNullOrWhiteSpace(input))
                    {
                        Model m = new Model(input);
                        if (m.IsValid)
                        {
                            Configs[sq].Vehicle = input;
                            Configs[sq].CustomTemplate = null;
                            vehItem.Title = "Default Vehicle: " + input;
                            Notification.Show("~g~" + sqName + " vehicle set to " + input, false);
                            SettingsManager.Save(this, true);
                        }
                        else
                        {
                            Notification.Show("~r~Invalid vehicle model: " + input, false);
                        }
                    }
                };
                squadMenu.Add(customVehItem);

                NativeItem spawnSoldier = new NativeItem("Deploy Agents", "Specify how many foot guards to deploy for this squad.");
                spawnSoldier.Activated += (s, e) => {
                    string input = Game.GetUserInput(WindowTitle.EnterMessage20, "1", 2);
                    int amount;
                    if (int.TryParse(input, out amount) && amount > 0)
                    {
                        for (int i = 0; i < amount; i++) SpawnSoldier(sq, true);
                    }
                };
                squadMenu.Add(spawnSoldier);

                NativeItem spawnVeh = new NativeItem("Deploy Squad Vehicle", "Specify how many empty vehicles to spawn for this squad.");
                spawnVeh.Activated += (s, e) => {
                    string input = Game.GetUserInput(WindowTitle.EnterMessage20, "1", 2);
                    int amount;
                    if (int.TryParse(input, out amount) && amount > 0)
                    {
                        Ped p = Game.Player.Character;
                        for (int i = 0; i < amount; i++)
                        {
                            Vector3 sPos = p.Position + p.ForwardVector * (-16.0f - (i * 12.0f));
                            SpawnVehicleAtCoords(Configs[sq].Vehicle, sPos, p.Heading, true, Configs[sq].CustomTemplate);
                        }
                    }
                };
                squadMenu.Add(spawnVeh);

                NativeItem delBtn = new NativeItem("~r~Disband Squad", "Remove all troops in this squad.");
                delBtn.Activated += (s, e) => {
                    int count = 0;
                    for (int i = _army.Count - 1; i >= 0; i--)
                    {
                        if (_army[i].Squad == sq)
                        {
                            if (_army[i].AttachedBlip != null && _army[i].AttachedBlip.Exists()) _army[i].AttachedBlip.Delete();
                            if (_army[i].Entity != null && _army[i].Entity.Exists()) _army[i].Entity.Delete();
                            _army.RemoveAt(i);
                            count++;
                        }
                    }
                    Notification.Show(string.Format("Removed {0} agents from {1}.", count, sqName), false);
                };
                squadMenu.Add(delBtn);
            }
        }

        private void BuildExtractionMenu()
        {
            _extractionMenu = new NativeMenu("FLIGHT DIRECTOR", "~b~EMERGENCY RESCUE ROUTE");
            _pool.Add(_extractionMenu);

            NativeItem slowBtn = new NativeItem("~g~Scenic Route (Normal Speed)", "Pilot flies normally to your waypoint.");
            slowBtn.Activated += (s, e) => ExecuteExtractionRoute("SLOW");
            _extractionMenu.Add(slowBtn);

            NativeItem fastBtn = new NativeItem("~o~Evasive Route (Fast)", "Max throttle to destination.");
            fastBtn.Activated += (s, e) => ExecuteExtractionRoute("FAST");
            _extractionMenu.Add(fastBtn);

            NativeItem driveBtn = new NativeItem("~b~Take Controls (Pilot Exit)", "Pilot exits so you can fly the Valkyrie.");
            driveBtn.Activated += (s, e) => ExecuteExtractionRoute("DRIVE");
            _extractionMenu.Add(driveBtn);

            NativeItem tpBtn = new NativeItem("~p~Tactical Insertion (Teleport)", "Fade to waypoint immediately.");
            tpBtn.Activated += (s, e) => ExecuteExtractionRoute("TP");
            _extractionMenu.Add(tpBtn);
        }

        private void SyncFormationMenuSelection()
        {
            if (_formationItem != null)
            {
                _formationItem.Title = "Formation: " + FormationLabels[Math.Max(0, Math.Min((int)CurrentFormation, FormationLabels.Length - 1))];
            }
        }

        private void SyncParadeMenuSelection()
        {
            if (_paradeToggle != null)
            {
                _paradeToggle.Checked = IsParadeMode;
            }
        }
    }
}
