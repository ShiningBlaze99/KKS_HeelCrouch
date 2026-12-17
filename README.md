# KKS_HeelCrouch

> ## ⚠️ Requires Stiletto
> **This plugin is an add-on for [Stiletto](https://github.com/IllusionMods/Stiletto) (the high-heels plugin). It does nothing on its own.**
> Install Stiletto first, then install KKS_HeelCrouch on top of it.

A BepInEx plugin for **Koikatsu Sunshine** (desktop and official VR).

Stiletto lifts the whole body by the heel height, so in H scenes the girl's hips end up higher than they should be, and standing positions no longer line up with the male. KKS_HeelCrouch keeps the hips at their normal (no-heels) height and lets the knees absorb the heel height instead:

- **Feet on the ground** (standing, squatting, cowgirl): the shoes stay on the floor, the heel pose is kept, and the knees bend slightly so the hips stay at their original height.
- **Feet off the ground** (lying, sitting, kneeling, legs lifted, being carried): nothing is lifted, and the foot pose returns to the game's original pose (optional).
- Each foot is checked separately every frame. If only one foot is on the ground, only that foot is adjusted. Switching between states is smoothed.
- Keeps ksPlug's horizontal position offset (same as KKS_StilettoKsPlugFix, which is no longer needed).

## Requirements

1. **[Stiletto](https://github.com/IllusionMods/Stiletto)** — required. Tested with Stiletto 2.4.2.1.
2. Koikatsu Sunshine (desktop and/or official VR)
3. BepInEx 5.4 or newer

## Installation

1. **Make sure Stiletto is installed and working.**
2. Download `KKS_HeelCrouch_vX.Y.Z.zip` from the [Releases](../../releases) page.
3. Extract it into your game folder. You should end up with `<game folder>\BepInEx\plugins\KKS_HeelCrouch\KKS_HeelCrouch.dll`.
4. Start the game. A config file is created at `BepInEx\config\kks.heelcrouch.cfg`.

**Upgrading from KKS_StilettoPlus (0.4.x):** delete `BepInEx\plugins\KKS_StilettoPlus\`. If both are installed, KKS_HeelCrouch disables itself and writes an error to the log, so the feet don't get lifted twice.

## Configuration

Change settings in-game with ConfigurationManager (F1) or by editing the config file. *(The in-game descriptions are currently in Chinese; this table explains each setting.)*

| Section | Setting | Default | Description |
|---|---|---|---|
| General | Enable | `true` | Turn the plugin on or off. |
| General | Only in H scene | `true` | Only work inside H scenes. |
| General | Apply to males | `false` | Also apply to male characters. |
| General | Crouch strength | `1` | How much of the heel height the knees absorb (1 = exactly one heel height). |
| General | Blend time | `0.2` | Seconds to blend between grounded and not grounded. |
| General | Toggle key | none | Hotkey to toggle Enable. |
| Ground detection | Max sole height | `0.12` | How close to the floor (m) the sole must be to count as grounded. |
| Ground detection | Release margin | `0.03` | Extra height (m) before a grounded foot counts as lifted (prevents flickering). |
| Ground detection | Min knee height | `0.25` | The knee must be higher than this (m) to count as standing. Excludes kneeling. |
| Ground detection | Max thigh angle from down | `180` | Maximum thigh angle from straight down (degrees). 180 = not checked. |
| Ground detection | Max shin angle from down | `75` | Maximum shin angle from straight down (degrees). |
| Ground detection | Stable frames | `5` | Frames a state must last before switching. |
| Heel pose | Keep heel pose when not grounded | `false` | Off: feet that are off the ground return to the game's original foot pose. On: keep Stiletto's heel pose. |
| Compat | Keep ksPlug horizontal offset | `true` | Keep ksPlug's horizontal offset on the body. |
| Debug | Log state changes | `true` | Write a log line when a foot's grounded state changes. |

## How it works

- Hooks `Stiletto.HeelInfoAnimation.Update` with Harmony (Stiletto is found by reflection, there is no hard reference).
- After Stiletto runs, the body's vertical lift is removed (horizontal offset is kept).
- For each grounded foot, a two-bone IK on the thigh and knee raises the foot by the heel height while the foot keeps its world rotation.
- When Stiletto uses `CUSTOM_POSE`, or `KNEE_BEND` with full-body IK, Stiletto's own handling is left alone.

## Known limitations

- Ground detection uses thresholds; a few unusual animations may be detected the wrong way. Tune the Ground detection settings if a pose looks wrong.
- The official VR build uses the same DLL but has had less testing than the desktop game.

## Building from source

Requires the .NET SDK. The project references the game's assemblies, so clone this repository into the game folder (so `BepInEx` and `KoikatsuSunshine_Data` are one level up), then double-click `build.bat`. Or pass the game folder:

```
dotnet build KKS_HeelCrouch\KKS_HeelCrouch.csproj -c Release -p:GameDir="D:\Games\Koikatsu Sunshine\\"
```

Close the game before building.

## Bug reports

Please open an [Issue](../../issues) and attach `BepInEx\LogOutput.log`. Include your Stiletto version, whether you were in the desktop game or VR, and the position/animation name.

## Support

This plugin is and will stay **free**. If you'd like to support development, you can do so on [Patreon](https://www.patreon.com/ShiningBlaze). Completely optional — thank you!

## License

[MIT](LICENSE)
