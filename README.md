# Enco Control — Preview

A standalone Windows 10/11 x64 application written in C# and Windows Forms.
Run `EncoControl.exe`. No installer or additional library downloads are required.
The application uses the .NET Framework 4.x included with Windows.

## Getting started

1. Pair your OPPO Enco Air4 Pro in Windows Bluetooth settings.
2. Take the earbuds out of the case and connect them to your computer.
3. Open the application, select your earbuds and click **Connect**.
4. Click **ANC**, **Transparency** or **Off**.
5. Listen for the change or check the setting in HeyMelody. **Sent** does not mean that the mode change has been confirmed.

## Compatibility and verification

Hardware test on this computer (2026-09-19): the application detected OPPO Enco Air4 Pro,
opened control service `0000079a-d102-11e1-9b23-00025b00a5a5` and received a valid
`0x8106` battery response. See `probe-results.txt` for the recorded exchange.
ANC and transparency switching still need to be confirmed by listening.

This version uses Bluetooth Classic RFCOMM and two known OPPO control service UUIDs.
It does not implement the alternative BLE transport or model-specific authentication.
If connecting or switching modes fails, copy the text from the diagnostic box.
The next step is to adapt the protocol based on responses from the actual earbuds.

The application does not update firmware, pair devices, install drivers or access the Internet.
It only lists remembered or paired devices whose names contain OPPO or Enco.
Mode commands are sent only when you click a mode button.
The interface does not currently display the active mode or battery level.

## Building and testing

Run `build.ps1` in PowerShell. The application source is `EncoControl.cs`.

- `EncoControl.exe --self-test` writes its test results to `test-results.txt`.
- `EncoControl.exe --diagnose` writes the detected OPPO earbuds to `diagnostics.txt`, without Bluetooth addresses.
- `EncoControl.exe --probe` opens the Enco Air4 Pro control channel and sends only a battery query. Results are saved to `probe-results.txt`.
- `EncoControl.exe --render` generates `preview.png` without connecting to the earbuds.

## Implementation references

- [OPPO packet format and service identifiers](https://github.com/Leaf-lsgtky/OppoPods#protocol)
- [Windows Bluetooth device information](https://learn.microsoft.com/en-us/windows/win32/api/bluetoothapis/ns-bluetoothapis-bluetooth_device_info_struct)
- [RFCOMM addressing](https://learn.microsoft.com/en-us/windows/win32/api/ws2bth/ns-ws2bth-sockaddr_bth)

This is not an official OPPO application. The interface, discovery, transport and test code
were written for this project. Packet formats are based on the public protocol description.
