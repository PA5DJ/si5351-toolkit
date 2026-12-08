# SI5351 Toolkit - serial protocol (firmware 1.0.1)

USB serial, **38400 baud, 8N1** (115200 is 2.1 % off on a 16 MHz Nano and CH340 adapters then drop
characters; 38400 is 0.2 % off). One command per line (`\n` or `\r\n`), not case sensitive, arguments
separated by spaces or commas. Each command gets zero or more data lines and then exactly **one** final
line: `OK` or `ERR <reason>`. At start-up the Nano sends `READY SI5351-NANO <version> <found 0|1>`.

Frequencies are in **0.01 Hz** (Hz x 100): 14.074 MHz = `1407400000`. `clk` = 0..7. `pll` = `A` / `B`
(or 0 / 1). Numbers for `RD` / `WR` may be hex (`0x..`).

| Command | Meaning |
|---|---|
| `ID?` | `ID SI5351-NANO <version> <found>` |
| `PING` | `OK` |
| `HELP` | short command list (`#` lines) |
| `SCAN` | I2C bus scan, one `I2C 0xNN` line per device |
| `INIT load xtalHz corrPpb` | start the chip: load 1 = 6 pF, 2 = 8 pF, 3 = 10 pF; crystal / XO frequency; correction |
| `RESET` | library reset: all outputs off, PLLs to 800 MHz |
| `STATUS?` | `STATUS sysinit lolA lolB losXtal losClkin revid stkSysinit stkLolA stkLolB stkLosXtal stkLosClkin` |
| `CLRSTKY` | clear the sticky flags (register 1) |
| `CFG?` | `CFG xtal load corr clkin corrClkin pllInput fanout pllA pllB ssMode ssAmount vcxoPpm autoload`, eight `CLK i freq en drive inv pllB disable source int power phase manual` lines, `PLLF pllA pllB` |
| `FREQ clk f` | output frequency (PLL chosen by the library) |
| `FREQM clk f pllF` | output frequency on a fixed PLL frequency (needed for phase) |
| `PLL pll f` | fix a PLL at 600..900 MHz |
| `PLLRST pll` | PLL soft reset (after a phase change) |
| `PLLIN pll 0/1` | PLL reference: 0 = crystal, 1 = CLKIN (Si5351C) |
| `MSSRC clk pll` | which PLL feeds the output's multisynth |
| `OE clk 0/1` | output enable |
| `DRV clk 0..3` | drive 2 / 4 / 6 / 8 mA |
| `INV clk 0/1` | invert |
| `PWR clk 0/1` | output driver power |
| `DIS clk 0..3` | level while disabled: low / high / hi-Z / never disabled |
| `SRC clk 0..3` | source: XTAL / CLKIN / MS0 (MS4) / own multisynth |
| `INT clk 0/1` | multisynth integer mode |
| `PHASE clk 0..127` | phase offset in quarter VCO periods (CLK0..5) |
| `FANOUT 0..2 0/1` | fanout enable: 0 = CLKIN, 1 = XO, 2 = multisynth |
| `CORR ppb 0/1` | correction for 0 = crystal, 1 = CLKIN |
| `REF 0/1 hz` | reference frequency of 0 = crystal, 1 = CLKIN (CLKIN up to 100 MHz, divided automatically) |
| `VCXO pllF ppm` | Si5351B VCXO on PLL B, pull range 30..240 ppm |
| `SS mode amount` | spread spectrum on PLL A: mode 0 = off, 1 = down, 2 = center; amount in 0.01 % (max 500) |
| `RD reg` | `REG reg value` |
| `WR reg value` | write one register |
| `DUMP` | registers 0..187: `DUMP <first> hh hh ...` (16 per line) |
| `SAVE` | store all settings in EEPROM |
| `LOAD` | apply the settings stored in EEPROM |
| `ERASE` | erase the stored settings |
| `AUTOLOAD 0/1` | apply the stored settings at power-up (default 1) |

Errors: `ARGS` (missing value), `VALUE` (out of range), `CLK`, `PLL`, `NODEV` (no Si5351 on I2C 0x60),
`FREQ` (frequency not possible), `NOCFG`, `SS`, `VCXO`, `I2C <code>`, `UNKNOWN`.

## Stand-alone use

`SAVE` stores everything that was set with the commands above (not raw `WR` writes). With `AUTOLOAD 1`
(the default) the Nano sets the Si5351 up again at every power-up, without a PC.

## Wiring

| Nano | Si5351 module |
|---|---|
| 5V (or 3V3, see the module) | VIN / VCC |
| GND | GND |
| A4 | SDA |
| A5 | SCL |
