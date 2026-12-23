# Building Dynamic Destruction

## Requirements

- Windows with Windows PowerShell 5.1
- .NET 10 SDK
- .NET Framework 4.7.2 targeting pack (Visual Studio or the .NET Framework 4.7.2 Developer Pack)
- A local SPT 4.1.6 installation (Escape from Tarkov 0.16.9.40743) for build references
- Fika.Core 2.4 (`Fika.Core.dll`), referenced by the co-op layer; by default from the installation's `BepInEx/plugins/Fika`

## Commands

Replace `<SPT folder>` with the path to your installation.

```powershell
# Build, test and create the installation ZIP in dist\
powershell -ExecutionPolicy Bypass -File scripts\Build.ps1 -SptRoot "<SPT folder>"
```

`SPT_ROOT` can supply the installation path. Pass `-FikaCore "<path to Fika.Core.dll>"` or set `FIKA_CORE`
when Fika is not installed in that folder.

## Projects

| Path | Output |
|---|---|
| `src/DynamicDestruction` | BepInEx plugin (.NET Framework 4.7.2) |
| `src/DynamicDestruction.Fika` | Fika co-op layer (.NET Standard 2.1), loaded by the plugin only when Fika is installed |
| `src/DynamicDestruction.Server` | SPT server mod for the tool items and their Prapor offers (.NET 10) |
| `tests/DynamicDestruction.Tests` | Geometry, discovery, damage, debris and audio tests |
| `tests/DynamicDestruction.Fika.Tests` | Co-op packet and event order tests against Fika.Core |
| `tests/DynamicDestruction.Server.Tests` | Item and offer registration tests against the SPT database |

## Assets

`assets/` contains the prebuilt S-9 and BT-43 models and the C4 bundle, which references EFT shaders and
cubemaps. The build uses these files directly; building from this source requires neither the Unity Editor
nor Blender. Wall geometry is read at runtime from the game files of the player's installation; nothing from
the game is included.
