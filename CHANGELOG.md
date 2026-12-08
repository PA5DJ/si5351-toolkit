# Changelog

## v1.0.1
- Serial link 38400 baud instead of 115200 (firmware 1.0.1 and program): on a 16 MHz Nano 115200 baud is 2.1 % off
  and CH340 Nano clones dropped characters (about 1 to 3 in 60 answers); at 38400 (0.2 % off) none in 150.
  Program and firmware must both be 1.0.1: flash the new firmware.

## v1.0.0
- First version: Nano firmware (built by `build_firmware.bat` with avr-gcc; Arduino core and Etherkit Si5351 library in `firmware\`) and the WinForms
  program SI5351 Toolkit (.NET 10) with Frequencies + sweep, Parameters, PLL / Reference, Phase, Status,
  Registers, Memory / Profiles and Terminal tabs. Settings stored in the Nano's EEPROM for stand-alone use.
