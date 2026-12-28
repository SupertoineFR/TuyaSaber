# Rustuya for C#

Control Tuya smart devices (plugs, bulbs, switches) from C# over the local network. No Tuya cloud connection and no Python at runtime.

It is a C# wrapper around [rustuya](https://github.com/3735943886/rustuya), a Rust implementation of the Tuya local protocol. Protocol versions 3.1 to 3.5 are supported.

## Requirements

- 64-bit Windows
- [.NET SDK](https://dotnet.microsoft.com/download) 10 or later
- [Rust](https://rustup.rs) 1.89 or later, with the Visual Studio C++ build tools

Rust is only needed to build. Programs that use the library need just `Rustuya.dll` and `rustuya_ffi.dll`.

## Build

Run the commands below from this folder (`Rustuya`).

```powershell
dotnet build src/TuyaConsole -c Release
```

This also builds the Rust DLL and copies it to the output folder.

## Get the local key

Every device has a secret 16-character local key, which you need along with its device ID.

1. Create a cloud project at [iot.tuya.com](https://iot.tuya.com), using the data center for your region.
2. Under **Devices**, link your Smart Life or Tuya app account by scanning the QR code with the app.
3. In **API Explorer**, run **Query Device Details** with the device ID and copy `local_key` from the result.

The key changes when the device is paired again. Treat it like a password and keep it out of source control.

## Try it from the command line

```powershell
$t = ".\src\TuyaConsole\bin\Release\net10.0\TuyaConsole.exe"

& $t scan                          # list the devices on the network
& $t status <id> <key>             # read all data points
& $t set    <id> <key> 1 true      # set data point 1
& $t listen <id> <key>             # print changes as they happen
```

The device is looked up on the network by its ID. To skip the lookup, add the IP address and protocol version to the end, for example `192.168.1.50 3.4`.

A data point is one numbered setting of a device. The numbers differ between devices, so run `status` first. The power switch is often 1 on plugs and 20 on bulbs.

## Use it in a program

Add a project reference to `src/Rustuya/Rustuya.csproj`, and build your program as 64-bit.

```csharp
using Rustuya;

using var discovery = new TuyaDiscovery();   // share one between all devices
using var device = new TuyaDevice(new TuyaDeviceOptions("DEVICE_ID", "LOCAL_KEY"), discovery);

device.Connected += (_, _) => Console.WriteLine("connected");
device.Disconnected += (_, e) => Console.WriteLine($"disconnected: {e.Reason}");
device.MessageReceived += (_, e) => Console.WriteLine(e.Json);
device.StartListening();

await device.WaitConnectedAsync(TimeSpan.FromSeconds(30));

await device.SetColorAsync(TuyaColor.FromRgb(255, 0, 0));       // whole light red
await device.SetSegmentsAsync(new TuyaColor(240), 20, 0, 1, 2); // segments 0-2 of 20 blue

string status = await device.GetStatusAsync();        // {"1":true,"2":50}
await device.SetValueAsync(1, true);                  // one data point
await device.SetDpsAsync("{\"1\":true,\"2\":80}");    // several at once
```

To connect without discovery, set the address and version yourself:

```csharp
var options = new TuyaDeviceOptions("DEVICE_ID", "LOCAL_KEY")
{
    Address = "192.168.1.50",
    Version = "3.4",
};
using var device = new TuyaDevice(options);
```

Things to know:

- Connecting happens in the background, and a lost connection is restored automatically.
- Setting a value does not wait for the device to confirm it. Call `GetStatus` afterwards to be sure.
- The methods without `Async` block, so keep them off UI and game threads.
- Events are raised on a background thread, and only after `StartListening`.
- Failures throw `TuyaException`. Its `Code` tells what kind of failure it was.

## Addressable lights

Some lights take a color per segment through data point 61. `SetSegments` does this for you. Tuya's portal does not list it, so this format was worked out from the messages the lights send. The value is these bytes, encoded as base64:

| Bytes (hex) | Meaning |
| --- | --- |
| `00 01 00` | Fixed header, as sent by the tested lights |
| `14` | Number of segments the light reports (here 20) |
| `01` | Paint the listed segments only (`00` paints all, and the value ends after the color) |
| 6 bytes | Hue (0 to 360), saturation and brightness (0 to 1000), 2 bytes each |
| `80` + count | How many segments follow |
| 1 byte each | Segment numbers, starting at 0 |

Results on real devices:

| Device | Individual segments |
| --- | --- |
| Eurodomest Smart LED Strip Kit | Work |
| Eurodomest Smart Wall Washer | **Do not work.** It reports 20 segments and confirms every paint command, but the whole light stayed on the first painted color (red). Treat it as a single-color light and use data point 24. |

A light confirming a paint command therefore does not prove that it can show it. Check new devices by eye.

Painting is slow. The strip kept up with 10 updates per second, lagged by up to half a second at 15 to 20, and dropped the connection at 30. One update can paint several segments, as long as they get the same color.

## Music mode

Music mode is made for fast color changes on the whole light. It cannot address single segments.

```csharp
using var music = new TuyaMusicMode(device, TuyaMusicMode.BulbDataPoint, maxRate: 40);
music.SetColor(TuyaColor.FromRgb(255, 0, 0));   // never blocks; call it as often as you like
```

If colors come in faster than `maxRate`, only the newest is sent. Lights do not confirm colors in this mode, so check by eye.

| Device | Data point | Suggested `maxRate` |
| --- | --- | --- |
| Bulbs | `BulbDataPoint` (28) | 40 |
| Eurodomest Smart Wall Washer | `StripDataPoint` (27) | 4 |
| Eurodomest Smart LED Strip Kit | `StripDataPoint` (27) | 4 |

By eye, 4 was the limit for both the wall washers and the strip. Their network replies take from a few up to about 200 ms, so colors arrive unevenly. Use them for slow changes, and the bulbs for anything that must follow a beat.

## Troubleshooting

| Problem | What to check |
| --- | --- |
| `Timeout` or `Authentication` error | The local key and protocol version. Many devices stay silent when either is wrong. |
| `scan` misses a device | Some devices announce themselves rarely, so scan for longer: `scan 60`. The PC and device must be on the same network, and the firewall must allow UDP ports 6666, 6667 and 7000. |
| `connection refused`, or the connection keeps dropping | Another program may be connected. Many devices accept only one local connection at a time. |
| `json obj data unvalid` | Set `Device22 = true` in the options. The command-line tool has no switch for this. |
| `DllNotFoundException` or `BadImageFormatException` | `rustuya_ffi.dll` must be next to your program, which must run as 64-bit. |

## How it was made

rustuya has Python bindings but none for C#, so this project calls its Rust library directly:

```
your program  →  Rustuya.dll (C#)  →  rustuya_ffi.dll (Rust)  →  rustuya  →  device
```

| Folder | Contents |
| --- | --- |
| `native/` | The Rust DLL. It exposes rustuya 0.4.7 as plain C functions that C# can call. |
| `src/Rustuya/` | The C# library. It wraps those functions in `TuyaDevice` and `TuyaDiscovery`. |
| `src/TuyaConsole/` | The command-line tool. |

The main design choices:

- **.NET Standard 2.0.** The library works in both modern .NET and .NET Framework. It also works in the Mono runtime that ships with Beat Saber 1.40.8, tested outside the running game.
- **Status replies.** rustuya sends commands without waiting for an answer. The Rust DLL picks the matching reply out of the incoming messages, so `GetStatus` can return a value.
- **Events.** The C# library asks the DLL for the next event on its own thread. Rust never calls into C# from a Rust thread.
- **No extra C# packages.** Data points are passed as JSON text, so you can use any JSON library.

The code was written with [Claude Code](https://claude.com/claude-code). It was tested on .NET 10 and .NET Framework 4.8 against [tuyamock](https://github.com/3735943886/tuyamock), an emulator of Tuya devices, on protocols 3.1 to 3.5. The tests covered reading, setting, events, wrong keys and reconnecting. It was also tested on five real lights: two bulbs on protocol 3.3, and an LED strip and two wall washers on 3.5. Reading, switching, color and brightness worked on all of them. The test programs are not part of this repository.

## Limitations

- Devices behind a Tuya gateway, such as Zigbee sensors, are not supported.
- The build is set up for 64-bit Windows only.

## License

You may use, change and share this library for anything noncommercial, as long as you credit the original. It is under the [PolyForm Noncommercial License 1.0.0](LICENSE.md), with an extra permission: streams and videos are fine, even if they earn money.

The DLL also contains rustuya and other Rust packages, which keep their own licenses. Both the license and the [third-party notices](THIRD-PARTY-NOTICES.txt) are embedded in `Rustuya.dll` and `rustuya_ffi.dll`. After updating a Rust package or Rust itself, run `python make-notices.py` and build again.

## Credits

[rustuya](https://github.com/3735943886/rustuya) does the protocol work and is released under the MIT license.
