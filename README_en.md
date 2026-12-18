# PC-E500 Series Emulator (PokeComE500)

[日本語](README.md)

An emulator that runs the SHARP **PC-E500 series** pocket computers on a PC, straight from the real machine's ROM: in a window on Windows and Ubuntu, and from the command line or AI tools (MCP) on Windows, Linux and the Mac. The CPU (SC62015), the LCD, the keys and the peripherals are emulated, so BASIC and the scientific calculator are the machine's own code running from its ROM.

![Main window (PC-E500)](app/manual/images-en/main-e500.png)

## Supported models

| Model | ROM | Case |
|---|---|---|
| PC-E500, PC-E500BL(PJ), PC-E550, PC-1480U, PC-1490U, PC-1490UII | 256KB | Each model's own (the PC-E500's shape) |
| PC-E500S, PC-E650, PC-U6000 | 384KB (the main S3A merged with the S3B extension) | Each model's own (the PC-E650's shape) |

The case follows the model of the ROM that is open (or choose a model in Settings).

**ROM images are not included.** Dump the ROM from your own machine ([how](docs/manual_en/04_ROM.md#dumping-the-rom-from-your-machine)); with no peripherals, [PC-E500 BEEP ROMDump](https://github.com/litchi-gh/pc-e500_beep_romdumper/blob/main/README_en.md) does it by recording the buzzer with a phone. Verified to work with ROMs of the PC-E500, PC-E500BL(PJ), PC-E500S, PC-E550, PC-1480U, PC-1490UII, PC-E650 and PC-U6000.

## System requirements

| System | What runs | See |
|---|---|---|
| Windows 10 / 11 (x64) | The emulator with a window, the command line, MCP | [Chapter 1](docs/manual_en/01_WINDOWS.md) |
| Ubuntu 24.04 or later (x86-64) | The emulator with a window, the command line, MCP | [Chapter 2](docs/manual_en/02_LINUX.md) |
| macOS 15 or later (14 is expected to work), Apple silicon or Intel | The command line, MCP | [Chapter 3](docs/manual_en/03_MACOS.md) |

On Windows, in detail:

| Item | Requirement |
|---|---|
| OS | **Windows 10 / 11, 64-bit (x64)**. The .NET runtime is bundled; nothing else to install |
| CPU | Any x64 CPU; about 2 cores at 2 GHz or more as a guide (any PC from the last ten years or so) |
| Memory | The app itself uses about 300 MB (close to 400 MB with several sub-windows open); 4 GB or more for the PC is recommended |
| Disk | About 110 MB (plus your ROM, RAM cards and other data) |
| Display | 1280×800 or more recommended (the window can be resized) |
| Sound | A sound device for BEEP (it runs without one) |

- Measured on a Core i5-1235U: the emulation runs about 40 to 90 times faster than the real machine on one core (depending on the BASIC program). Running BASIC at normal speed, the whole app takes about a tenth of one core. The app used about 280 MB of memory, and at most about 370 MB with four sub-windows open and the real-like afterimage on.
- Tested on Windows 11 (x64). Windows 10 and Windows on ARM (which should run it through x64 emulation) have not been tested.

## Highlights

### A case like the real one

The keys' layout, shapes and lettering, and the LCD legends, sit where photographs of the real machines put them. There are cases for nine models of the series, with the colours of the case and the keys and the model name and logos on the top band matched to photographs of each. Press the keys with the mouse or on the PC keyboard.

| | | |
|---|---|---|
| ![PC-E500](app/manual/images-en/case-pc-e500.png) | ![PC-E500BL(PJ)](app/manual/images-en/case-pc-e500bl.png) | ![PC-E550](app/manual/images-en/case-pc-e550.png) |
| PC-E500 | PC-E500BL(PJ) | PC-E550 |
| ![PC-1480U](app/manual/images-en/case-pc-1480u.png) | ![PC-1490U](app/manual/images-en/case-pc-1490u.png) | ![PC-1490UII](app/manual/images-en/case-pc-1490uii.png) |
| PC-1480U | PC-1490U | PC-1490UII |
| ![PC-E500S](app/manual/images-en/case-pc-e500s.png) | ![PC-E650](app/manual/images-en/case-pc-e650.png) | ![PC-U6000](app/manual/images-en/case-pc-u6000.png) |
| PC-E500S | PC-E650 | PC-U6000 |

| | |
|---|---|
| ![PC-E650 appearance](app/manual/images-en/main-e650.png) | ![Real LCD](app/manual/images-en/lcd-dot-lines.png) |
| The PC-E650 case | The Real LCD look, with space between the dots |

### Real LCD look and contrast

Choose dots drawn apart as on the real glass, and a contrast from 0 to 100. As on the real unit, the legends that are off fade and darken with the contrast too.

### Smooth movement with frame interpolation

With "Easy-to-read afterimage (frame interpolation)" (the default) chosen under "LCD afterimage" in Display, something that moves a dot at a time (a game's ship, scrolling stars) is drawn sliding smoothly from its last place to the next. Even when a game redraws the screen only a few times a second, the movement does not jerk. The lines between the dots in the Real look stay still.

### An afterimage like the real LCD

"Afterimage like the real LCD" darkens and fades the dots as fast and as far as the real PC-E500 and PC-E650 LCDs do, measured from films at 120 frames a second. Moving things leave a trail, and blinking gives the same greys, or a slow swell of light and dark, as on the real glass. PC-E650, PC-E500S and PC-U6000 ROMs use the PC-E650's LCD; other ROMs the PC-E500's.

### Playing with a gamepad

Map the machine's keys to the buttons of an XInput (Xbox-style) or DirectInput gamepad. The buttons you press light up on a picture of the pad, so you can check the mapping as you set it. Keep as many mappings as you like as presets.

![Controller](app/manual/images-en/controller.png)

### Case-only and screen-only windows

Double-click the case away from the keys to step through normal → case only → screen only. The frameless views still move and resize by dragging, and the right-click menu holds every command.

| Case only | Screen only | Right-click menu |
|---|---|---|
| ![Case-only view](app/manual/images-en/window-body.png) | ![Screen-only view](app/manual/images-en/window-screen.png) | ![Right-click menu](app/manual/images-en/context-menu.png) |

### Peripherals: CE-140F and CE-126P

- **CE-140F (floppy)**: a PC folder serves as drive X:. `SAVE "X:..."`, `LOAD`, `OPEN`, `FILES` and the rest run over the same 11-pin protocol as the real drive. To exchange programs with a real machine, use the normal form (no `,A`): a bug of the hardware CE-140F emulator ends a text LOAD on the real machine with an error ([details](docs/manual_en/10_PROGRAMS.md#exchanging-files-with-a-real-machine)).
- **CE-126P (printer)**: `LPRINT` and `LLIST` print 24 columns; save the paper as text or PNG, or print it on a 58 mm USB thermal printer or any Windows printer.

| | |
|---|---|
| ![CE-140F window](app/manual/images-en/disk-trace.png) | ![CE-126P window](app/manual/images-en/printer.png) |
| The CE-140F transfer log | The CE-126P paper |

### Copying the screen, pasting programs

Copy the LCD as text. Clipboard text is typed in as key presses, so a BASIC program written on the PC can be pasted in.

![Text I/O](app/manual/images-en/text-transfer.png)

### Debugger

Watch the CPU registers, the internal RAM and memory, and edit them in place. Load and save BIN files (SAVEM headers included), and check what you type with the checksum the memory view shows for every eight bytes: handy for trying machine-code programs.

![Debug window](app/manual/images-en/debugger.png)

### The command line, and AI tools (MCP)

`pokecom-e500` runs the emulator with no window: it runs BASIC and hands back the LCD and what was printed, so programs can be tested automatically. `pokecom-e500 mcp` is an MCP server with which AI tools (Claude Code, VS Code, Cursor and others) write BASIC programs and really run them.

```console
$ pokecom-e500 exec "PRINT 12*34"
PRINT 12*34
                                     408
>
```

[Using the command line](docs/manual_en/16_CLI.md) · [Using the MCP server](docs/manual_en/18_MCP.md)

### The same on Ubuntu

![On Ubuntu](docs/images/linux-main.png)

### And more

- **Load program**: load a BAS or BIN file from the PC into the machine, from the toolbar or by drag and drop. A BAS in the form the machine saves goes straight into RAM, with no `LOAD` typed.
- **Memory**: 8 to 256KB of internal RAM (up to the E650/U6000 expansion mod). RAM cards are image files you create and swap.
- **AMC**: the CPU's address conversion is supported, so a RAM card can join directly below the internal RAM. The card image and state file formats are unchanged.
- **Saving**: the contents survive power-off. Save and restore the whole state at any time.
- **Speed**: 0.5x to 4x, with BEEP sound.
- **Language**: Japanese or English.
- **Updates**: the emulator with a window announces a newer release on the toolbar; a copy put in with the installer or the one-line command updates from that notice. The zip, the `.deb` and the command line are updated by hand ([Windows](docs/manual_en/01_WINDOWS.md#updating), [Ubuntu](docs/manual_en/02_LINUX.md#updating-and-uninstalling), [Mac](docs/manual_en/03_MACOS.md#updating)).

## Getting started (Windows)

For Ubuntu see [chapter 2](docs/manual_en/02_LINUX.md#installing), for the Mac [chapter 3](docs/manual_en/03_MACOS.md#installing): one line pasted in a terminal downloads and installs.

Ubuntu:

```sh
wget -qO- https://raw.githubusercontent.com/litchi-gh/pc-e500_emulator_pockecom/main/install.sh | sh
```

Mac (the `pokecom-e500` command line):

```sh
curl -fsSL https://raw.githubusercontent.com/litchi-gh/pc-e500_emulator_pockecom/main/install.sh | sh
```

What follows is for Windows.

1. Get the installer (`-setup.exe`) or the zip from [Releases](https://github.com/litchi-gh/pc-e500_emulator_pockecom/releases). It is for Windows x64 and needs no separate .NET install. From the release after 0.0.4 on, the release notes list each file’s SHA-256: compare it with what PowerShell’s `Get-FileHash <file>` prints to check a download.
2. Put the ROM dumped from your machine (with [ROMDump](https://github.com/litchi-gh/pc-e500_beep_romdumper/blob/main/README_en.md), for one) in the data folder's `rom`. "Open the data folder" in the right-click menu opens it.
3. Start it, press **PF1** (F1 on the PC) to initialise memory, then **BASIC** (F7).

## What is new in 0.4.0 (since 0.3.0)

- **15-pin serial**: files and text can go between the machine's `COM:` and the PC. Through a COM port of the PC it also talks to a real machine (a level converter is needed). The command line and MCP have it too.
- **LCD**: there is a new choice, "Afterimage like the real LCD". The trail behind moving things, and grey made by blinking, look closer to the real machine. The LCD's colour is less yellow.
- **Case looks**: there are now nine models. With "Auto (from the ROM)" the case is that of the ROM you open.
- **Models**: the ROM of the PC-E500BL(PJ) (6.2) is supported.
- **Windows**: the window is now built the same way as on Ubuntu. What it does and how you use it have not changed.
- **Fixes**: a restart could come up with another ROM, and on Ubuntu some errors were not shown.

## What is new in 0.3.0 (since 0.2.1)

- **CALL address of a BIN**: loading a BIN with Load program now finds the address to CALL: the run address in the file's header, a `CALL &H…` in the BASIC program in RAM, or a guess from the BIN's contents. With "Run after loading" ticked it runs the BIN with `CALL` (asking first when the address is a guess). For 93 of 95 BINs that were once handed round, the guess was the address in their manuals.
- **Name**: PokeCom is now PokeComE500. The command line and the MCP server are `pokecom-e500`, and the environment variable is `POKECOM_E500_ROM`. Change your scripts and your AI tool's MCP entry to the new names.
- **Command line**: `load` also tells the address to `CALL` a BIN at, and `run` runs a BIN with `CALL` when the address is known.
- **Updates**: from the next version on, the new-version notice can update the emulator for you (the installer copy, and on Ubuntu the `install.sh` copy).
- **Sound**: games that time their notes with `WAIT` no longer sound rough.
- **Your data**: the window version can no longer be started twice on the same data, and a RAM card's contents, or a file on the CE-140F, could be lost or broken. Fixed.

## What is new in 0.2.1 (since 0.2.0)

- **LCD**: a program that shows grey by blinking dots fast now looks grey, as on the real machine. Each dot is drawn by the share of time it was on.
- **Sound**: a tone that goes on, such as a game's engine, no longer clicks now and then.
- **Ubuntu**: with a dark desktop, the toolbar and menu text could not be read. Fixed.
- **The machine's picture**: the TEXT key now shows the two triangles of the real case.

## What is new in 0.2.0 (since 0.1.0)

- **Ubuntu**: a window with the same controls as on Windows, for Ubuntu 24.04 or later. One line pasted into a terminal installs it (a tar.gz and a `.deb` are there too).
- **The command line `pokecom-e500`**: 37 operations, from running a line of BASIC or a program to typing keys, reading the LCD and reading or writing memory, for terminals and scripts. It runs on Windows, Ubuntu and the Mac (Apple silicon and Intel).
- **MCP server**: with `pokecom-e500 mcp`, AI tools can drive the emulator.
- **PC-E500S**: a 384 KB ROM from a PC-E500S is told apart, and the internal RAM is 32 KB as on the PC-E500.
- **CE-140F**: errors are now the same BASIC errors as on the real machine, and a text with LF-only line ends can be `LOAD`ed.
- **BATT on the LCD**: the BATT symbol shows when the ROM turns it on.
- **Manual**: split into chapters under `docs/`, with new chapters on Ubuntu, the Mac, the command line, MCP and troubleshooting.

The full list is in [the change history](docs/CHANGELOG.md) (Japanese).

## Documents

| File | Contents |
|---|---|
| [docs/README_en.md](docs/README_en.md) | The contents of the manual (20 chapters: Windows, Ubuntu, the Mac, using it, the command line, MCP, troubleshooting) |
| [app/manual/index_en.html](app/manual/index_en.html) | The illustrated user manual (the Help button opens it) |
| [docs/BUILD.md](docs/BUILD.md) | Building and testing (Japanese) |
| [docs/CHANGELOG.md](docs/CHANGELOG.md) | Change history (Japanese) |

## License

| Component | License |
|---|---|
| This project's sources (`src/`, `tests/`, `tools/`) | [GNU General Public License v2.0 or later](LICENSE) |
| SC62015 CPU core (`src/native/sc62015.*`, `third_party/pockemul/`) | GPL-2.0, ported from [matsumo/PockEmul](https://github.com/matsumo/PockEmul/tree/898c891abb25da94df8951f13a9fc4a0b986c69d). Copyright (C) Matsumo 1998,1999 |
| .NET runtime bundled in the build | MIT; notices in `DOTNET-LICENSE.txt` and `DOTNET-THIRD-PARTY-NOTICES.txt` in `third_party/dotnet/` (also in the packages) |
| Avalonia, SkiaSharp, HarfBuzzSharp, Tmds.DBus, MicroCom bundled in the build | MIT; ANGLE in the Windows package (`av_libglesv2.dll`) is BSD-3-Clause. Notices in `third_party/avalonia/` (also in the packages) and [THIRD_PARTY_NOTICES](docs/THIRD_PARTY_NOTICES.md) |
| Internal ROM, Technical Reference Manual | **Not included.** Copyright Sharp Corporation; dump the ROM from your own machine. No ROM is downloaded, embedded or redistributed |

Provenance details are in [THIRD_PARTY_NOTICES.md](docs/THIRD_PARTY_NOTICES.md). SHARP, PC-E500, CE-140F and other names are trademarks of their respective owners. This project is not affiliated with Sharp Corporation.

## Acknowledgements

- **[matsumo/PockEmul](https://github.com/matsumo/PockEmul)** — the SC62015 core and E500 peripheral implementation this emulator is built on.
- **[ffxx68/Sharp_ce140f_emul](https://github.com/ffxx68/Sharp_ce140f_emul)** — analysis and implementation of the CE-140F 11-pin protocol, the reference for drive X:.
- **[E500 series memory expansion](https://www.oit.ac.jp/labs/rd/rssrv/kobayashi-lab/~yagshi/old_web/misc/pocketcom/memup/index.html)** — the 62256 → 628128 mod behind the 128KB/256KB settings.
- Users who contributed recordings and measurements of real PC-E500s (13.5 ms key click, 62.5 ms repeat) and the ROM, CE-2S01 and CE-140F analysis notes.
- Implementation, tests and documentation were written together with Anthropic's [Claude Code](https://claude.com/claude-code).
