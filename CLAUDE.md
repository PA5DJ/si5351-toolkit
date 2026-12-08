# SI5351 Toolkit - CLAUDE.md

## Language
- Chat with PA5DJ in Dutch. Everything in the repository is English (code, comments, UI, docs, commits).

## What it is
- `firmware\` - Nano firmware, built ONLY by batch files (PA5DJ: "build only in bat, download the SDK when it is
  not there"): `build_firmware.bat` / `flash_firmware.bat` in the project root call avr-gcc / avrdude directly with the
  Arduino IDE's Nano flags. `firmware\ensure_avr_toolchain.bat` fetches avr-gcc 7.3.0-atmel3.6.1-arduino7 + avrdude
  8.0 once (SHA-256 checked) into `%LOCALAPPDATA%\SI5351Toolkit\avr-toolchain` (local disk: from the Z: network drive
  a build took 139 s instead of 22 s). No PlatformIO / Python. One .hex for old and new bootloader.
- `src\main.cpp`: line protocol (`PROTOCOL.md`), shadow `Config` of everything set, `SAVE` / power-up autoload from
  EEPROM (stand-alone use). Spread spectrum is done in main.cpp itself (AN619 registers 149-161).
- **Libraries live in the repository** (PA5DJ: "put all libraries in the project"): Arduino AVR core 1.8.6 (Nano
  variant, Wire, EEPROM) in `firmware\arduino`, Etherkit Si5351 2.5.0 in `firmware\lib\Si5351`, System.IO.Ports
  .nupkg files in `packages\` with `nuget.config` (`<clear/>`, local source only). Tools are NOT in the repository.
- Serial is **38400 baud** (since 1.0.1), not 115200: on a 16 MHz Nano 115200 is 2.1 % off and CH340 Nanos dropped
  characters. Keep `SerialLink.Baud` and `Serial.begin` equal.
- Flash is ~92 % full on the ATmega328P: keep firmware additions small (F() strings).
- `src\SI5351Toolkit\` - WinForms .NET 10, layout in code (no designer). `SerialLink` (one command at a time,
  waits for OK/ERR), `Model.cs` (`Profile` = all settings; `ReadFirmwareConfig` parses `CFG?`, `ToCommands`
  writes it back), `ClockRow` (one output: its controls sit in the Frequencies grid AND the Parameters grid),
  `MainForm.cs` (frame, connection, sending, auto-save) and `MainForm.Pages.cs` (the tabs, sweep).
- When a firmware command changes, change `PROTOCOL.md`, `Profile` and the UI together.

## Version
`MainForm.Version` + `AssemblyVersion/FileVersion` in the csproj + `CHANGELOG.md` + `RELEASE_NOTES.txt`; firmware
version in `FW_VERSION` (main.cpp). Raise the version at every change.

## Build
`INNO\build_si5351toolkit*.bat` (same structure as QSLPrint / ShackAssistant: ensure_dotnet_sdk, ensure_inno_setup,
publish to `INNO\build`, ISCC, ZIP with RELEASE_NOTES.txt, SHA-256). The setup bat also runs `build_firmware.bat`
and puts `SI5351-NANO.hex` + `PROTOCOL.md` in `{app}\Firmware`.
