# KCES2 Body Adjustments

A BepInEx plugin by **ksms** for the character editor in CR EditSystem (KCES2). The optional CRC3D3 plugin restores hip joint spacing when an exported character is imported.

## Downloads and installation

| Target | Plugin | Features |
| --- | --- | --- |
| CR EditSystem (KCES2) | `KSMS.KCES2.BodyAdjustments.dll` | Hip joint spacing and glute contour controls |
| CRC 3D 3 | `KSMS.CRC3D3.HipJointSpacing.dll` | Hip joint spacing on character import and reload |

Use your own game installation with BepInEx 5 for the Windows Unity Mono build. Put the DLL for your game in that game's `BepInEx/plugins` directory. The KSMS binaries use the same plugin IDs as the earlier MODDEV body-adjustment builds. Keep a single copy of each plugin ID in a game installation.

## KCES2 controls

Press **F8** in the character editor to open or close the panel. If F8 conflicts with another mod, set `ToggleKey` under `[Controls]` in `BepInEx/config/moddev.kces2.hipjointspacing.cfg` after the first launch.

| Tab | Controls |
| --- | --- |
| **Hip Joints** | **Hip Joint Spacing** increases the distance between the left and right hip joints by 0–15%. |
| **Glutes** | **Size** adds an offset of up to ±20.0 points to the game's size slider in 0.1-point steps. The combined value stays within the game's 0–100 range. |
| **Glutes** | **Width** and **Depth** adjust the two native pelvis scales independently. |
| **Glutes** | **Tilt** adjusts forward/backward pitch by ±25°. **Lift** shifts the contour vertically by ±30 mm in model space. **Projection** shifts it forward/back by ±30 mm, with positive values moving it backward. **Stretch** scales it vertically by ±20%. |

`Reset` restores the selected control. Width, Depth, Tilt, Lift, Projection, and Stretch are enabled for the verified `crc_body001.model` body and matching bone hierarchy. Size is available on bodies that provide the game's `hipsize` morph.

Save through the game's preset panel. Loading a full or body preset restores the adjustments. Loading a clothing preset keeps the current adjustments. Older presets with the same hip joint and glute settings remain readable. The optional CRC3D3 plugin applies the hip joint spacing only. The additional glute offsets are applied in KCES2.

## Build from source

Use the .NET 10 SDK and the managed reference DLLs from your own game and BepInEx installations. The paths below are examples to replace. Run PowerShell from the repository root.

```powershell
$editor = '<CR EditSystem installation>'
$game = '<CRC 3D 3 installation>'

dotnet build projects/CREditSystem/CREditSystem.csproj -c Release --no-restore `
  "-p:ManagedDir=$editor/CR EditSystem_Data/Managed" `
  "-p:BepInExCoreDir=$editor/BepInEx/core"

dotnet build projects/CRC3D3/CRC3D3.csproj -c Release --no-restore `
  "-p:ManagedDir=$game/CRC 3D 3_Data/Managed" `
  "-p:BepInExCoreDir=$game/BepInEx/core"
```

Output DLLs are under each project's `bin/Release/netstandard2.1` directory. Build references stay in your installation and are not copied to the output. Distribution builds omit debug symbols and remap source paths.

## License

The plugin source and binaries are available under the [MIT License](LICENSE).
