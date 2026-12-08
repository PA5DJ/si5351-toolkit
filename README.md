# SI5351 Toolkit

Control a **Si5351A / B / C clock generator** from Windows through an **Arduino Nano** - every function of
the chip, from setting a frequency to raw register access. Once it is set up, the Nano keeps the settings in
its EEPROM and runs **stand-alone**, without a PC.

![Frequencies](docs/images/frequencies.png)

- **Simple:** an output on, a frequency typed in (`14.074`, `455k`, `10 MHz`), done. Tune with the mouse wheel.
- **Sweep:** start, stop, step and dwell time; once, repeating, or up and down.
- **Everything else** on its own tabs: PLLs, drive strength, phase / quadrature (I/Q), spread spectrum, VCXO,
  CLKIN, calibration, status flags, all 188 registers.
- **Stand-alone:** *Save to Nano* - at power-up the Nano sets the Si5351 up again by itself.

## Hardware

- **Arduino Nano** (ATmega328P; old or new bootloader, CH340 clones work).
- **Si5351 module**, e.g. the common purple Si5351A breakout (25 MHz crystal, outputs CLK0 / CLK1 / CLK2).
  Si5351B (VCXO) and Si5351C (CLKIN) are supported as well, with up to 8 outputs.

| Si5351 module | Arduino Nano |
|---|---|
| VIN / VCC | 5V (or 3V3 for a 3.3 V-only module) |
| GND | GND |
| SDA | A4 |
| SCL | A5 |

The module's three output pins (0/1/2 or 1/2/3, next to the SMA footprints) are CLK0, CLK1 and CLK2: 3.3 V
square waves. To find out which pin is which, switch on one output at a time and measure.

## Quick start

1. **Install** `SI5351ToolkitSetup_vX.Y.Z.exe` (Windows 10 / 11, x64). The setup fetches the .NET 10 Desktop
   Runtime when it is missing. The firmware (`SI5351-NANO.hex`) is installed in the program's `Firmware` folder.
2. **Flash the Nano** - from a checkout of this repository: plug in the Nano and run `flash_firmware.bat`
   (it builds the firmware, asks for the COM port and tries both bootloaders).
3. **Start SI5351 Toolkit**, choose the Nano's COM port and press **Connect**.
4. On **Parameters**, check the chip type, the crystal (25 MHz on most modules) and the load capacitance.
5. On **Frequencies**, tick an output, type a frequency and press **Enter**.
6. Happy with it? **Save to Nano** (or tick *Save every change*) - the Nano now starts with these settings on
   its own.

## The program

| Tab | What it does |
|---|---|
| **Frequencies** | Every output on / off and its frequency; tuning step for wheel and arrow keys; all on / off; Save to Nano; sweep. |
| **Parameters** | Chip type and number of outputs, crystal frequency, load capacitance (6 / 8 / 10 pF), correction (ppb), Initialise / Reset; per output: PLL A / B, drive (2-8 mA), invert, power, level when disabled, source (XTAL / CLKIN / MS0 / own multisynth), integer mode, phase. |
| **PLL / Reference** | Fix PLL A / B (600-900 MHz) or leave them automatic, PLL reference (crystal / CLKIN), CLKIN frequency and correction (Si5351C), fanout, VCXO with pull range (Si5351B), spread spectrum (down / center), calibration helper (set vs. measured -> correction). |
| **Phase / Quadrature** | Two outputs with a phase offset, e.g. 90 degrees I/Q for an SDR: works out the divider, PLL and phase word and programs them. |
| **Status** | SYS_INIT, PLL A / B loss of lock, crystal / CLKIN loss of signal (now and sticky), revision ID, auto refresh; I2C bus scan. |
| **Registers** | All 188 registers with their AN619 names: read all, edit and write, single read / write, copy as text. |
| **Memory / Profiles** | Nano EEPROM: save, load, erase, apply at power-up. Profiles (`.si5351.json`) on the PC. |
| **Terminal** | All serial traffic, and type firmware commands yourself. |

<p>
  <img src="docs/images/parameters.png" width="49%" alt="Parameters">
  <img src="docs/images/pll-reference.png" width="49%" alt="PLL / Reference">
</p>
<p>
  <img src="docs/images/phase.png" width="49%" alt="Phase / Quadrature">
  <img src="docs/images/registers.png" width="49%" alt="Registers">
</p>

## Stand-alone use

`SAVE` (the **Save to Nano** button) stores every setting made through the program in the Nano's EEPROM:
crystal and correction, PLLs, every output with its frequency and parameters, phase, spread spectrum, VCXO.
With *Apply the stored settings at power-up* on (the default), the Nano sets the Si5351 up again every time it
gets power - a fixed reference, test oscillator or LO without a PC. Raw register writes are not stored.

## Firmware protocol

The Nano takes plain text commands over USB serial (115200 baud), so any terminal or script can drive it too:

```text
FREQ 0 1407400000      CLK0 to 14.074 MHz (frequencies in 0.01 Hz)
OE 0 1                 CLK0 on
DRV 0 3                CLK0 drive 8 mA
SAVE                   keep it for the next power-up
```

The full command list is in [firmware/PROTOCOL.md](firmware/PROTOCOL.md).

## Building

Everything is built with batch files - no Arduino IDE, PlatformIO or Python.

| What | Script | Result |
|---|---|---|
| Firmware | `build_firmware.bat` | `firmware\hex\SI5351-NANO.hex` |
| Flash the Nano | `flash_firmware.bat [COMx] [old\|new]` | builds, then flashes with avrdude |
| Program | `INNO\build_si5351toolkit.bat` (`..._and_run.bat` starts it) | `INNO\build\SI5351Toolkit.exe` |
| Installer | `INNO\build_si5351toolkit_setup.bat` | `INNO\SI5351ToolkitSetup_vX.Y.Z.exe` + `.zip` + `.sha256.txt` |

What a build needs and is missing is fetched once:

| Tool | Fetched by | Installed in |
|---|---|---|
| avr-gcc 7.3.0 + avrdude 8.0 (the Arduino IDE's, SHA-256 checked) | `firmware\ensure_avr_toolchain.bat` | `%LOCALAPPDATA%\SI5351Toolkit\avr-toolchain` |
| .NET 10 SDK | `INNO\ensure_dotnet_sdk.bat` | the machine |
| Inno Setup 6 | `INNO\ensure_inno_setup.bat` | the current user |

All libraries are in the repository: the Arduino AVR core 1.8.6 with Wire and EEPROM (`firmware\arduino`), the
Etherkit Si5351 library 2.5.0 (`firmware\lib\Si5351`), and System.IO.Ports as .nupkg files in `packages\`
(used through `nuget.config`; nothing is fetched from nuget.org).

### Repository layout

```text
build_firmware.bat, flash_firmware.bat   firmware build and flash
firmware\src\main.cpp                    the Nano firmware
firmware\arduino\, firmware\lib\         Arduino core and Si5351 library
firmware\PROTOCOL.md                     serial command reference
src\SI5351Toolkit\                       the Windows program (WinForms, .NET 10)
INNO\                                    build scripts and Inno Setup installer
packages\                                local NuGet packages
docs\images\                             screenshots
```

## License

GPL-3.0 - see [LICENSE](LICENSE). The bundled Etherkit Si5351 library is GPL-3.0, the Arduino AVR core is
LGPL-2.1 (see the files in `firmware\lib\Si5351` and `firmware\arduino`).

<img src="docs/images/about.png" align="right" width="320" alt="About">

**Developed by Björn Pasteuning - PA5DJ**
[www.pa5dj.nl](https://www.pa5dj.nl) - [www.ham4life.com](https://www.ham4life.com)
