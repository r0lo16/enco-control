# Changelog

## 0.2.0 Preview — 2026-12-13

- Split the OPPO-only prototype into a UI, native transport, profile registry, codecs and session layer.
- Add experimental Sony WH-1000XM4 and Soundcore Space One Pro noise-control adapters.
- Validate protocol responses before enabling controls; read back modes on Sony and Soundcore.
- Preserve Soundcore's five non-mode settings during changes.
- Add Sony transparency level, background acknowledgements, cancellation and disconnect-state clearing.
- Show unsupported devices and explain the separate AirPods transport requirement.
- Add exact-model overrides for renamed devices, diagnostic export and simulated-device tests.
- Keep all project UI, comments and documentation in English.
- Correct the repository .gitignore, which previously contained a PowerShell command instead of ignore patterns.

No universal ANC support is claimed. AirPods ANC control and hardware mode-change verification remain outstanding.
