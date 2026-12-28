# TuyaSaber

A Beat Saber 1.40.8 mod that shows the map's lights on Tuya smart lights, over the local network.

**⚠ This mod makes real lights flash. Do not use it if you, or anyone who can see the lights, has epilepsy or is sensitive to flashing lights. ⚠**

It reads the colors that the game has already worked out for the stage. Fades, flashes, boost colors, the newer light groups and Chroma colors therefore all work the same way.

## Install

You need Beat Saber 1.40.8 on Windows with the mods BSIPA, SiraUtil and BeatSaberMarkupLanguage (BSML). Chroma is optional.

1. Download `TuyaSaber.dll` from the [latest release](https://github.com/SupertoineFR/TuyaSaber/releases/latest).
2. Put it in the `Plugins` folder of the game.
3. Start the game and open **TuyaSaber** from the mods list in the main menu.
4. Press **Connect to Tuya** and follow the steps in the browser on your PC.
5. Back in the menu, press **Scan**, then select and add your lights.

## Build

Build the library first (see [Rustuya/README.md](Rustuya/README.md)). Then close the game and run:

```powershell
dotnet build TuyaSaber -c Release -p:Deploy=true
```

This makes one file, `TuyaSaber.dll`, and copies it to the game's `Plugins` folder. For another game folder, add `-p:BeatSaberDir=...`.

The C# part of the library is compiled into the mod. Its native part is embedded, and unpacked to `UserData\TuyaSaber` when the game starts.

## Menu

Open **TuyaSaber** from the mods list in the main menu.

- **Left:** scan the network and add lights. A removed light is offered here again, with its old settings.
- **Center:** your lights, the settings for all of them, and the presets.
- **Right:** the selected light: which parts of the stage it shows, brightness, smoothing, type and speed. **Test** fades it slowly through some colors, to see which light it is.

### Tuya account

A light can only be controlled if its local key is known, and only Tuya can give it out. Press **Connect to Tuya**: the steps open in the browser on your PC. This is needed once.

Afterwards, **Update from Tuya** gets the names and keys again. Use it after pairing, re-pairing or renaming a light. Playing needs no internet.

### Presets

Set the lights in the Tuya app, then press **Save** while the game runs:

- **Menu:** shown when the game starts and after each song.
- **Exit:** shown when the game closes.

Without a preset, the lights are left alone, and go back to how they were before the song.

LED strips do not report which scene they show, only when it starts. If the menu says that the scene is unknown, pick the scene again in the app and save once more. Patterns painted on single segments are not saved.

During a pause, the lights go dark.

## Files

| File | Contents |
| --- | --- |
| `UserData\TuyaSaber.json` | The settings. Only change it while the game is closed. |
| `UserData\TuyaSaber\account.dat` | Access data of the Tuya project, encrypted |
| `UserData\TuyaSaber\devices.dat` | Names and keys of your devices, encrypted |
| `UserData\TuyaSaber\rustuya_ffi.dll` | The native library, unpacked by the mod |
| `UserData\TuyaSaber\LICENSE.md` | License of the mod |
| `UserData\TuyaSaber\THIRD-PARTY-NOTICES.txt` | Licenses of the other software in it |

Only the same Windows user on the same PC can read the encrypted files. After moving the game to another PC, connect to Tuya again.

## Code

| File | Task |
| --- | --- |
| `SongLights.cs` | Reads the stage lights on every frame of a song |
| `ChromaHook.cs` | Collects the colors that Chroma sets directly on the lamps |
| `StageColors.cs` | Sums up the lamps into one color per zone |
| `SlowLightPacer.cs` | Saves the few updates of slow lights for the big changes |
| `LightController.cs` | Runs one light: music mode, and restoring it afterwards |
| `LightRig.cs` | Keeps the list of lights, their connections and presets |
| `DeviceBook.cs` | Stores the names and local keys |
| `NativeLibrary.cs` | Unpacks and loads the native part of the library |
| `Setup/` | The setup page, the sign-in to Tuya and the encrypted files |
| `Menu/` | The menu in the game |
| `make-notices.py` | Writes `THIRD-PARTY-NOTICES.txt`. Run it after updating the library or Rust. |

## License

You may use, change and share this mod for anything noncommercial, as long as you credit the original. It is under the [PolyForm Noncommercial License 1.0.0](TuyaSaber/LICENSE.md), with an extra permission: streams and videos are fine, even if they earn money.

The library in `Rustuya` is under the same terms, with [its own license file](Rustuya/LICENSE.md).

## Credits

Created by supertoine and Claude, an AI made by Anthropic.

[rustuya](https://github.com/3735943886/rustuya) does the protocol work and is released under the MIT license. The licenses of all packages in the mod are in [THIRD-PARTY-NOTICES.txt](TuyaSaber/THIRD-PARTY-NOTICES.txt).
