# FibezConvoy & FibezIntelligence (GTA V ScriptHookVDotNet3 Mod)

Source code for the GTA V single-player tactical escort, squad formation, and emergency extraction mod (`ScriptHookVDotNet3` + `LemonUI`).

## Included Source
- `FibezConvoy.cs`: Main convoy spawning, driving formations (Single File, Box, V-Formation, Swarm), ROE controls, and extraction logic.
- `FibezIntelligence/`: Modular C# source (`ConvoyDirector`, `Soldier`, `SquadConfig`, `TacticalComms`, `MenuBuilder`, `SettingsManager`, `Diagnostics`) targeting `.NET Framework 4.8` (`Free` and `Premium` build configurations).

## Build Requirements
Place `ScriptHookVDotNet3.dll` and `LemonUI.SHVDN3.dll` in the relative reference path configured in `FibezIntelligence/FibezIntelligence.csproj`, then build with MSBuild / `dotnet build`.
