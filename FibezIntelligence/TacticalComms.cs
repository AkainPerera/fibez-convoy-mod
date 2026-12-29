using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;

namespace FibezIntelligenceMod
{
    public enum RadioEventType
    {
        RoutinePatrol,
        WaypointIntel,
        CombatEngaged,
        HighSpeedEvasion,
        ArrivalDestination,
        PrincipalDismount,
        VehicleDamaged
    }

    public class TacticalDirective
    {
        public string ConvoyFormation = "UNCHANGED"; // BOX, SWARM, SINGLE_FILE, V_FORMATION, UNCHANGED
        public string ConvoyAction = "HOLD";         // ROLLING_SHIELD, RAM_HOSTILE, HOLD
        public string GuardPosture = "STANDARD";     // HUMAN_SHIELD, FLANK, SEEK_COVER, EVAC_VIP, STANDARD
        public string RadioChatter = "";
    }

    // 100% offline Secret Service Tactical Comms & SAPI Voice Telemetry
    public static class TacticalComms
    {
        public static bool Enabled = true;
        public static int ChatterIntervalSeconds = 22;
        public static bool VoiceTTS = true;
        public static bool RadioBeeps = true;
        public static bool SubtitleDisplay = true;

        private static long _lastChatterTime = 0;
        private static int _lastWaypointState = 0;
        private static Vector3 _lastWaypointPos = Vector3.Zero;
        private static int _lastWantedLevel = 0;
        private static bool _wasInCombat = false;
        private static bool _wasInVehicle = false;
        private static long _lastCombatChatter = 0;
        private static long _lastSpeedChatter = 0;
        private static long _lastDamageChatter = 0;
        private static float _lastVipVehHealth = 1000f;

        private static readonly Queue<RadioMessage> _messageQueue = new Queue<RadioMessage>();
        private static readonly object _queueLock = new object();
        private static readonly Queue<TacticalDirective> _directiveQueue = new Queue<TacticalDirective>();
        private static readonly object _directiveLock = new object();

        private static object _sapiVoice = null;
        private static MethodInfo _sapiSpeakMethod = null;
        private static bool _sapiInitialized = false;
        private static readonly object _ttsLock = new object();
        private static readonly Random _rng = new Random();

        public class RadioMessage
        {
            public string CallSign;
            public string Text;
            public RadioEventType EventType;
        }

        static TacticalComms()
        {
            InitVoice();
        }

        private static void InitVoice()
        {
            if (_sapiInitialized) return;
            _sapiInitialized = true;
            try
            {
                Type voiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (voiceType != null)
                {
                    _sapiVoice = Activator.CreateInstance(voiceType);
                    _sapiSpeakMethod = voiceType.GetMethod("Speak", new Type[] { typeof(string), typeof(int) });
                }
            }
            catch { }
        }

        public static void LoadSettings(ScriptSettings cfg)
        {
            try
            {
                string marker = cfg.GetValue<string>("TacticalComms", "Enabled", "");
                string sec = !string.IsNullOrEmpty(marker) ? "TacticalComms" : "GeminiAI";
                Enabled = cfg.GetValue<bool>(sec, "Enabled", true);
                ChatterIntervalSeconds = Math.Max(8, cfg.GetValue<int>(sec, "ChatterIntervalSeconds", 22));
                VoiceTTS = cfg.GetValue<bool>(sec, "VoiceTTS", true);
                RadioBeeps = cfg.GetValue<bool>(sec, "RadioBeeps", true);
                SubtitleDisplay = cfg.GetValue<bool>(sec, "SubtitleDisplay", true);
            }
            catch { }
        }

        public static void SaveSettings(ScriptSettings cfg)
        {
            try
            {
                cfg.SetValue<bool>("TacticalComms", "Enabled", Enabled);
                cfg.SetValue<int>("TacticalComms", "ChatterIntervalSeconds", ChatterIntervalSeconds);
                cfg.SetValue<bool>("TacticalComms", "VoiceTTS", VoiceTTS);
                cfg.SetValue<bool>("TacticalComms", "RadioBeeps", RadioBeeps);
                cfg.SetValue<bool>("TacticalComms", "SubtitleDisplay", SubtitleDisplay);
            }
            catch { }
        }

        public static void ResetTelemetry()
        {
            _lastChatterTime = 0;
            _lastWaypointState = 0;
            _lastWaypointPos = Vector3.Zero;
            _lastWantedLevel = 0;
            _wasInCombat = false;
            _wasInVehicle = false;
            _lastVipVehHealth = 1000f;
            lock (_queueLock) { _messageQueue.Clear(); }
            lock (_directiveLock) { _directiveQueue.Clear(); }
        }

        public static void EnqueueMessage(string callSign, string text, RadioEventType eventType)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            lock (_queueLock)
            {
                while (_messageQueue.Count >= 3)
                {
                    _messageQueue.Dequeue();
                }
                _messageQueue.Enqueue(new RadioMessage
                {
                    CallSign = callSign,
                    Text = text,
                    EventType = eventType
                });
            }
        }

        public static void EnqueueDirective(TacticalDirective directive)
        {
            if (directive == null) return;
            lock (_directiveLock)
            {
                _directiveQueue.Enqueue(directive);
            }
        }

        public static bool TryDequeueDirective(out TacticalDirective directive)
        {
            lock (_directiveLock)
            {
                if (_directiveQueue.Count > 0)
                {
                    directive = _directiveQueue.Dequeue();
                    return true;
                }
            }
            directive = null;
            return false;
        }

        public static void ProcessQueue()
        {
            RadioMessage msg = null;
            lock (_queueLock)
            {
                if (_messageQueue.Count > 0)
                {
                    msg = _messageQueue.Dequeue();
                }
            }

            if (msg == null) return;

            if (RadioBeeps)
            {
                try
                {
                    Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "Click", "DLC_HEIST_HACKING_SNAKE_SOUNDS", false);
                }
                catch { }
            }

            if (SubtitleDisplay)
            {
                string colorTag = "~b~";
                if (msg.EventType == RadioEventType.CombatEngaged || msg.EventType == RadioEventType.VehicleDamaged) colorTag = "~r~";
                else if (msg.EventType == RadioEventType.HighSpeedEvasion) colorTag = "~o~";
                else if (msg.EventType == RadioEventType.WaypointIntel || msg.EventType == RadioEventType.ArrivalDestination) colorTag = "~y~";

                Notification.Show(string.Format("{0}[{1}]~w~ {2}", colorTag, msg.CallSign, msg.Text), false);
            }

            if (VoiceTTS)
            {
                string speechText = msg.CallSign + " reporting: " + msg.Text;
                ThreadPool.QueueUserWorkItem(_ => SpeakSyncSerialized(speechText));
            }
        }

        private static void SpeakSyncSerialized(string text)
        {
            if (!_sapiInitialized) InitVoice();
            if (_sapiVoice == null || _sapiSpeakMethod == null) return;

            lock (_ttsLock)
            {
                try
                {
                    _sapiSpeakMethod.Invoke(_sapiVoice, new object[] { text, 3 });
                }
                catch { }
            }
        }

        public static void UpdateTelemetry(Ped player, Vehicle vipVeh, List<Vehicle> escorts, int threatLevel)
        {
            if (!Enabled || player == null || !player.Exists()) return;
            if (escorts == null || escorts.Count == 0) return;

            long now = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
            bool inVeh = player.IsInVehicle() && vipVeh != null && vipVeh.Exists();
            float speedMph = inVeh ? (vipVeh.Speed * 2.23694f) : 0f;
            int wanted = Game.Player.WantedLevel;
            bool inCombat = player.IsInCombat || threatLevel > 0;

            string zoneName = World.GetZoneDisplayName(player.Position);
            if (string.IsNullOrEmpty(zoneName)) zoneName = "Los Santos";
            string streetName = World.GetStreetName(player.Position);
            if (string.IsNullOrEmpty(streetName)) streetName = "Main Corridor";

            string vehName = "Vehicle";
            if (inVeh)
            {
                vehName = vipVeh.DisplayName;
                if (string.IsNullOrEmpty(vehName)) vehName = "Principal Transport";
            }

            bool justDismounted = (_wasInVehicle && !inVeh);
            _wasInVehicle = inVeh;
            if (justDismounted)
            {
                EmitLocalDirective(RadioEventType.PrincipalDismount, zoneName, streetName, vehName, speedMph, threatLevel, escorts.Count);
                _lastChatterTime = now;
                return;
            }

            if (inVeh)
            {
                float curHp = vipVeh.BodyHealth;
                if (_lastVipVehHealth - curHp > 120.0f && (now - _lastDamageChatter > 18000))
                {
                    _lastVipVehHealth = curHp;
                    _lastDamageChatter = now;
                    _lastChatterTime = now;
                    EmitLocalDirective(RadioEventType.VehicleDamaged, zoneName, streetName, vehName, speedMph, Math.Max(threatLevel, 2), escorts.Count);
                    return;
                }
                _lastVipVehHealth = curHp;
            }
            else
            {
                _lastVipVehHealth = 1000f;
            }

            if ((inCombat && !_wasInCombat) || (wanted > _lastWantedLevel && wanted > 0))
            {
                _wasInCombat = inCombat;
                _lastWantedLevel = wanted;
                if (now - _lastCombatChatter > 15000)
                {
                    _lastCombatChatter = now;
                    _lastChatterTime = now;
                    EmitLocalDirective(RadioEventType.CombatEngaged, zoneName, streetName, vehName, speedMph, Math.Max(threatLevel, 1), escorts.Count);
                    return;
                }
            }
            _wasInCombat = inCombat;
            _lastWantedLevel = wanted;

            int wpActive = Game.IsWaypointActive ? 1 : 0;
            Vector3 wpPos = Game.IsWaypointActive ? World.WaypointPosition : Vector3.Zero;
            if (wpActive == 1 && (_lastWaypointState == 0 || wpPos.DistanceTo(_lastWaypointPos) > 50.0f))
            {
                _lastWaypointState = 1;
                _lastWaypointPos = wpPos;
                _lastChatterTime = now;
                EmitLocalDirective(RadioEventType.WaypointIntel, zoneName, streetName, vehName, speedMph, threatLevel, escorts.Count);
                return;
            }
            else if (wpActive == 0 && _lastWaypointState == 1)
            {
                _lastWaypointState = 0;
                if (_lastWaypointPos != Vector3.Zero && player.Position.DistanceTo(_lastWaypointPos) < 130.0f)
                {
                    _lastChatterTime = now;
                    EmitLocalDirective(RadioEventType.ArrivalDestination, zoneName, streetName, vehName, speedMph, threatLevel, escorts.Count);
                    return;
                }
            }

            if (inVeh && speedMph > 75.0f && (now - _lastSpeedChatter > 20000))
            {
                _lastSpeedChatter = now;
                _lastChatterTime = now;
                EmitLocalDirective(RadioEventType.HighSpeedEvasion, zoneName, streetName, vehName, speedMph, threatLevel, escorts.Count);
                return;
            }

            if (now - _lastChatterTime > (ChatterIntervalSeconds * 1000))
            {
                _lastChatterTime = now;
                RadioEventType ev = inCombat ? RadioEventType.CombatEngaged : RadioEventType.RoutinePatrol;
                EmitLocalDirective(ev, zoneName, streetName, vehName, speedMph, threatLevel, escorts.Count);
            }
        }

        private static void EmitLocalDirective(RadioEventType eventType, string zone, string street, string vehicle, float speed, int threatLevel, int escortCount)
        {
            TacticalDirective td = new TacticalDirective();
            string callSign = "SPECTER-1";
            string text;

            switch (eventType)
            {
                case RadioEventType.WaypointIntel:
                    callSign = "OVERWATCH";
                    text = "New vector logged toward " + zone + " via " + street + ". Motorcade maintaining escort line.";
                    break;

                case RadioEventType.CombatEngaged:
                    callSign = "ALPHA-ACTUAL";
                    td.ConvoyFormation = "BOX";
                    td.ConvoyAction = threatLevel >= 2 ? "RAM_HOSTILE" : "ROLLING_SHIELD";
                    td.GuardPosture = threatLevel >= 3 ? "HUMAN_SHIELD" : "FLANK";
                    string[] combatLines = new string[]
                    {
                        "Contact! Hostiles engaging the Principal near " + street + "! Close the gap and box them out!",
                        "Shots fired! Alpha detail form protective shield! Tail unit engage hostile vehicles!",
                        "Hostiles near " + zone + "! Weapons free, keep the Principal moving!"
                    };
                    text = combatLines[_rng.Next(combatLines.Length)];
                    break;

                case RadioEventType.VehicleDamaged:
                    callSign = "ESCORT-2";
                    td.ConvoyFormation = "BOX";
                    td.ConvoyAction = "RAM_HOSTILE";
                    td.GuardPosture = "EVAC_VIP";
                    text = "Principal vehicle taking heavy hits on " + street + "! Interceptors, intercept and ram attackers!";
                    break;

                case RadioEventType.HighSpeedEvasion:
                    callSign = "CONVOY-LEAD";
                    td.ConvoyAction = "HOLD";
                    text = "Principal pushing " + (int)speed + " MPH on " + street + ". All units hold formation cleanly.";
                    break;

                case RadioEventType.ArrivalDestination:
                    callSign = "CONVOY-LEAD";
                    td.GuardPosture = "SEEK_COVER";
                    text = "Destination reached in " + zone + ". Escorts holding perimeter around the Principal.";
                    break;

                case RadioEventType.PrincipalDismount:
                    callSign = "ALPHA-1";
                    td.GuardPosture = "HUMAN_SHIELD";
                    text = "Principal dismounted in " + zone + ". Drivers hold vehicles, close guards form 360 ring.";
                    break;

                default:
                    callSign = _rng.Next(2) == 0 ? "SPECTER-1" : "CONVOY-LEAD";
                    string[] routineLines = new string[]
                    {
                        "Lead to all units: Smooth transit through " + zone + " on " + street + ". Visuals clean.",
                        "Convoy-2 reporting: Spacing steady behind the " + vehicle + ". Route clear.",
                        "Specter-1: Sector " + zone + " status Green. " + escortCount + " escort units holding at " + (int)speed + " MPH.",
                        "Tail car: Convoy line synchronized on " + street + ". Rear flank secure."
                    };
                    text = routineLines[_rng.Next(routineLines.Length)];
                    break;
            }

            td.RadioChatter = text;
            EnqueueDirective(td);
            EnqueueMessage(callSign, text, eventType);
        }

        public static void TriggerManualTest()
        {
            EnqueueMessage("RADIO-TEST", "Tactical Comms operational. Offline radio director, squawk, and voice telemetry verified.", RadioEventType.RoutinePatrol);
        }

        public static void ProcessPlayerOrder(string userOrder, Action<string, string> onActionResolved)
        {
            if (string.IsNullOrWhiteSpace(userOrder)) return;
            string lower = userOrder.Trim().ToLower();
            string action = "ACKNOWLEDGE";
            string speech = "Copy Principal, standing by on current orders.";

            if (lower.Contains("box") || lower.Contains("diamond") || lower.Contains("wedge"))
            {
                action = "BOX_FORMATION";
                speech = "Copy Principal, shifting to defensive Box formation.";
            }
            else if (lower.Contains("vee") || lower.Contains("v formation") || lower.Contains("v-formation"))
            {
                action = "V_FORMATION";
                speech = "Copy Principal, aligning into V-Formation.";
            }
            else if (lower.Contains("swarm") || lower.Contains("wide") || lower.Contains("fan") || lower.Contains("spread"))
            {
                action = "SWARM_FORMATION";
                speech = "Understood, fanning out into wide Swarm formation.";
            }
            else if (lower.Contains("linear") || lower.Contains("line") || lower.Contains("tight") || lower.Contains("single") || lower.Contains("column"))
            {
                action = "LINEAR_FORMATION";
                speech = "Acknowledged, tightening into Single File column.";
            }
            else if (lower.Contains("clear") || lower.Contains("block") || lower.Contains("leapfrog") || lower.Contains("sweep"))
            {
                action = "SWEEPER";
                speech = "Forward sweeper advancing ahead along the route.";
            }
            else if (lower.Contains("siren") || lower.Contains("light") || lower.Contains("horn"))
            {
                action = (lower.Contains("off") || lower.Contains("mute") || lower.Contains("silent")) ? "SIRENS_OFF" : "SIRENS_ON";
                speech = action == "SIRENS_OFF" ? "Muting sirens, transitioning to silent run." : "Sirens active! Clearing traffic.";
            }
            else if (lower.Contains("dismount") || lower.Contains("exit") || lower.Contains("out") || lower.Contains("perimeter") || lower.Contains("cover"))
            {
                action = "DISMOUNT";
                speech = "Detail dismount! Establishing 360-degree security perimeter!";
            }
            else if (lower.Contains("mount") || lower.Contains("board") || lower.Contains("get in") || lower.Contains("regroup"))
            {
                action = "MOUNT";
                speech = "All units mount up! Prepare for immediate departure!";
            }
            else if (lower.Contains("trump") || lower.Contains("potus") || lower.Contains("presidential"))
            {
                action = "DEPLOY_POTUS";
                speech = "Deploying Secret Service US Presidential Motorcade.";
            }
            else if (lower.Contains("putin") || lower.Contains("russia") || lower.Contains("cortege") || lower.Contains("aurus"))
            {
                action = "DEPLOY_PUTIN";
                speech = "Deploying Russian FSO Presidential Cortege.";
            }
            else if (lower.Contains("extract") || lower.Contains("rescue") || lower.Contains("medevac") || lower.Contains("evac"))
            {
                action = "EMERGENCY_RESCUE";
                speech = "Emergency Medevac Rescue Valkyrie and trauma ambulance inbound!";
            }
            else if (lower.Contains("heli") || lower.Contains("air") || lower.Contains("overwatch") || lower.Contains("chopper"))
            {
                action = "AIR_OVERWATCH";
                speech = "Dispatching Valkyrie Air Overwatch to track motorcade.";
            }
            else if (lower.Contains("repair") || lower.Contains("fix") || lower.Contains("heal") || lower.Contains("armor") || lower.Contains("restock"))
            {
                action = "REPAIR_FLEET";
                speech = "Maintenance complete. Motorcade fleet serviced and restocked.";
            }
            else if (lower.Contains("parade") || lower.Contains("slow"))
            {
                action = "PARADE_ON";
                speech = "Parade speed engaged. Holding tight ceremonial pace.";
            }
            else if (lower.Contains("fast") || lower.Contains("pursuit") || lower.Contains("floor") || lower.Contains("speed"))
            {
                action = "PARADE_OFF";
                speech = "Copy, releasing Parade governor for full tactical speed!";
            }
            else if (lower.Contains("auto") || lower.Contains("chauffeur") || lower.Contains("drive"))
            {
                action = (lower.Contains("stop") || lower.Contains("off")) ? "AUTODRIVE_OFF" : "AUTODRIVE_ON";
                speech = action == "AUTODRIVE_OFF" ? "Disengaging Chauffeur AI. You have manual control." : "Chauffeur AI engaged. Navigating to destination.";
            }
            else if (lower.Contains("disband") || lower.Contains("abort") || lower.Contains("stand down"))
            {
                action = "DISBAND";
                speech = "Standing down entire motorcade operation.";
            }

            EnqueueMessage("SPECTER-1", speech, RadioEventType.RoutinePatrol);
            if (onActionResolved != null) onActionResolved(action, speech);
        }
    }
}
