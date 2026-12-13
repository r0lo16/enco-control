# Enco Control — Multi-brand Preview 0.2.0

A small English-language Windows application for model-specific ANC, transparency and off controls.
This is **not a universal ANC driver**. Each supported model needs a compatible Bluetooth protocol adapter.

## Compatibility

| Model | This build | Verification |
| --- | --- | --- |
| OPPO Enco Air4 Pro | Existing RFCOMM mode commands; battery query validates the channel | Earlier version connected to hardware. Mode readback is not implemented. |
| Sony WH-1000XM4 (headphones) | MDR v1 handshake, ANC / Transparency / Off, transparency level 1–20, readback and notifications | Packet fixtures and simulated sessions pass. Physical mode changes still need testing on your headset. |
| Soundcore Space One Pro (A3062) | ANC / Transparency / Off; preserves the other five parameters; reads mode before and after each change | On 2026-12-13 this build connected to the user's headphones and read ANC. Mode-writing simulations pass; physical mode changes still need testing. |
| AirPods 4 ANC / other AirPods | Detected and explained; control buttons disabled | Requires a separate Windows L2CAP bridge/driver integration, not included. |
| Other models | Visible when identified as audio devices or when Show all is enabled; controls disabled | No adapter or compatibility claim. |

Sony WH-1000XM5, WF-1000XM4, Soundcore Space One (without Pro), other OPPO models, Redmi, Bose and JBL are **not** automatically assigned one of these adapters.
Do not select a different model merely because it has the same brand.

## Run

1. Pair the headphones using Windows Bluetooth settings and turn them on.
2. Run `EncoControl.exe` and click **Refresh devices**.
3. Keep **Automatic detection**, select your device and click **Connect**.
4. Controls become available only after the model's protocol validation succeeds.
5. Select **ANC**, **Transparency** or **Off**. Sony also offers a transparency level from 1 to 20.
6. Read **Device mode** and verify the audible effect. OPPO reports a sent command, not confirmed mode state.

For a renamed device, select its exact model manually and confirm that the selected hardware is that model. Unsupported or driver-dependent devices do not receive guessed commands.

**Read device state** refreshes the state (OPPO currently queries the battery channel only).
**Cancel** aborts an operation and closes the control connection. Closing the window during an operation cancels first.
**Refresh devices** also closes an existing control session. It does not unpair the headphones.

## Diagnostics

**Export report** saves an English report to a location you choose. Raw headset replies can contain device identifiers; review reports before posting them publicly.

The following commands are available from the program directory:

```powershell
Start-Process .\EncoControl.exe -ArgumentList '--self-test' -Wait
Get-Content .\test-results.txt

Start-Process .\EncoControl.exe -ArgumentList '--diagnose' -Wait
Get-Content .\diagnostics.txt

Start-Process .\EncoControl.exe -ArgumentList '--probe "soundcore Space One Pro"' -Wait
Get-Content .\probe-results.txt
```

`--probe` requires the exact name of one paired device. It only opens the control channel and reads state; it does not switch modes. Output is written next to the executable, so diagnostic commands require a writable directory.

`--render` creates `preview.png` using example device names without scanning Bluetooth. `--render airpods` creates `preview-airpods.png`. These are interface previews, not hardware-test screenshots.

## Build

Requirements: Windows x64, .NET Framework 4.5 or later APIs (normally available with .NET Framework 4.8 on Windows 10/11), and the Framework64 C# compiler.
No additional package restore is required. Close any running copy before rebuilding.

```powershell
.\build.ps1 -Test
```

Source files:

- `EncoControl.cs`: interface, startup and diagnostic commands.
- `NativeBluetooth.cs`: native device discovery and RFCOMM endpoint.
- `Protocols.cs`: device registry and independent wire codecs.
- `HeadsetSession.cs`: transport, background receiver, initialization, cancellation and readback.
- `SelfTests.cs`: packet fixtures and simulated-headset integration tests.
- `anc-icon.ico`: existing project icon, embedded when present.

The build produces `EncoControl.exe`. Use the build script rather than compiling only the original source file.

## Limitations

- Experimental model-specific support, not all headphones with ANC.
- AirPods software control is not implemented; this application does not install drivers or change Windows security settings.
- Bluetooth LE-only devices are not enumerated by the Classic discovery API used here.
- No BLE transport fallback, adaptive ANC, equalizer, firmware update or battery UI.
- A device-reported mode is stronger evidence than a socket write, but listening tests are still required.
- No automated reconnect, installer, tray icon or automatic GitHub publication.
- UI and application-owned diagnostics are in English. Device names remain as supplied by Windows.

## Troubleshooting

- **Missing device:** pair first, power on, click Refresh, enable Show all. A renamed model can be assigned explicitly.
- **Connection refused:** close the manufacturer's phone app or another control app and retry. For Soundcore, power-cycle the headphones if the vendor service has disappeared.
- **Validation fails:** export the report. Different firmware may return a different format. Buttons stay disabled instead of sending guessed writes.
- **Connection lost:** disconnect and reconnect. A stale mode is cleared on detected transport failure.
- **No audible change:** record the model, firmware, requested mode and reported mode, and provide a reviewed diagnostic report.

## Protocol references and provenance

The new C# adapters are independently implemented from protocol facts and test exchanges. No external application is bundled.

- [Sony WH-1000XM4 protocol notes](https://github.com/ncr/omarchy-headphones/blob/main/PROTOCOL.md#wh-1000xm4)
- [Soundcore Space One Pro notes](https://github.com/ncr/omarchy-headphones/blob/main/PROTOCOL.md#space-one-pro-a3062--the-same-protocol-six-bytes-further-left)
- [OPPO protocol reference](https://github.com/Leaf-lsgtky/OppoPods#protocol)
- [Windows AirPods transport requirements](https://github.com/raab-ing/librepods-windows)
- [Microsoft SOCKADDR_BTH](https://learn.microsoft.com/en-us/windows/win32/api/ws2bth/ns-ws2bth-sockaddr_bth)

Keep attributions when distributing. No new distribution license has been selected in this update. Review third-party provenance if adding external implementations or drivers later. This project is not affiliated with the headset manufacturers.

See [DEVELOPMENT.md](DEVELOPMENT.md) for extending the adapter architecture and [CHANGELOG.md](CHANGELOG.md) for changes.
