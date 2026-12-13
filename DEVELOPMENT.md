# Extending Enco Control

## Design

The interface selects a `DeviceProfile`. `HeadsetSession` owns one `IHeadsetTransport` and a background receive loop. Wire codecs parse and encode messages without touching Windows, which allows hardware-independent tests.

Operations are serialized. Sony acknowledgements are handled on the background receiver even while the UI is idle. State is protected by a lock, and reports are snapshots. A connection is ready only after the selected adapter's initialization has received a valid response.

For Sony and Soundcore, a mode change refreshes state first and then queries it again after the write. A timeout does not imply success. For OPPO, the existing set command remains available after battery-channel validation, but active-mode reporting remains unknown.

## Adding a model

1. Identify the exact model and firmware. Do not equate name matching, audio playback, or ANC hardware capability with protocol compatibility.
2. Identify the real control service and transport using primary protocol documentation or a capture from your own device.
3. Add a conservative profile match. Avoid broad brand-prefix matches.
4. Implement a codec with framing, length validation, checksums when applicable and bounded buffering.
5. Implement read-only initialization and model-specific response validation before enabling writes.
6. Preserve unrelated parameters from a valid, recent state response. Do not borrow offsets or default parameters from a different model.
7. Add packet fixtures, invalid-input tests and simulated session tests. Include mismatched firmware, disconnects, cancellation and negative acknowledgements where applicable.
8. Test physically and record firmware and outcomes in the compatibility table. Keep software-only tests separate from hardware evidence.

The current registry and session dispatch are explicit C# implementations. They are an extension point, not a dynamic plugin loader. A new Bluetooth transport can implement `IHeadsetTransport`, but transport compatibility alone does not provide the device protocol.

## Adapter boundaries

- Sony is restricted to the WH-1000XM4 MDR v1 profile. A v2 response does not validate this session. Ambient sound, wind reduction and ANC are distinct values.
- Soundcore accepts a dedicated six-byte sound-mode reply. It does not extract guessed offsets from the full state. The write changes the mode byte and retains the remaining five bytes.
- OPPO uses the existing short-frame commands and no active-mode decoder. Unsupported long/extended frames are ignored.
- AirPods are a recognized unavailable integration. Normal Windows RFCOMM sockets cannot supply the Apple L2CAP control channel. A future bridge must be designed, installed and tested separately; changing the interface cannot solve that transport requirement.

## Verification record — 2026-12-13

- Build and ten automated test groups passed, including full simulated Sony/Soundcore sessions and rejection of false-positive write confirmation.
- Windows discovery found the user's three requested models and OPPO.
- Read-only Soundcore hardware probe opened the A3062 service and received a six-byte mode reply reporting ANC.
- No new hardware mode-write test was performed. No Sony hardware handshake was tested in this update. AirPods control is not implemented.
- English interface previews were inspected for Sony and AirPods states.

Raw full-state responses can contain identifying information. Do not commit the user's raw diagnostic logs as generic test fixtures.

## Suggested release process

Run `build.ps1 -Test`, verify on hardware, review compatibility claims, choose a license, and publish the executable with README and release notes as a preview release. A portable ZIP is sufficient for this version. Adding a kernel driver for AirPods is a separate project, not an installer checkbox.
