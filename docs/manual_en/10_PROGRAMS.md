# 10. Programs and text

## Loading a file (Load program, drag and drop)

Load program on the toolbar, or a file dropped on the window, loads a PC file into the machine. The file window opens in the folder used last. With "Run after loading" ticked at the bottom of it, a BASIC program is `RUN`, and machine code is `CALL`ed when where to `CALL` it is known (below). The tick is remembered, and a dropped file follows it too. It can also be set to run only BASIC, or only machine code ([chapter 8](08_SETTINGS.md)). Files load one at a time: the next cannot load until the keys the last one types (a machine-code area reservation, a `LOAD`) are done. Nothing loads while the machine is paused.

- **BAS (as the machine saves it)**: written straight into RAM. No `LOAD` is typed, and neither the CE-140F nor a BASIC mode is needed (not while a program runs). It replaces the program in memory and leaves the variables, as `LOAD` does. With "Run after loading", `RUN` is typed when BASIC's RUN or PRO prompt is up. A file with a password is put in the CE-140F folder and `LOAD "X:name"` is typed: connect the CE-140F and be at BASIC's RUN or PRO prompt. The name is cut down to the 8.3 form (`my prog.bas` becomes `MYPROG.BAS`); if the folder has another file of that name, you are asked before it is overwritten.
- **BAS, TXT (text)**: made into the form the machine saves, then written straight into RAM in the same way. `LOAD` on a machine out of sight, with the same ROM, does the making; a long program can take a few seconds. If the program has a BASIC error, you are told of it and the program in memory stays.
  - UTF-8 and Shift_JIS (the machine's own codes) are told apart. A file that reads as both is taken the way that gives the machine's characters. If a UTF-8 file has a character the machine does not have, you are told the line and nothing is loaded.
  - Each line starts with a line number. Lines may end with CR+LF or with LF alone (made on Linux or a Mac).
- **WAV (the sound of a tape)**: put in as a tape (see [Cassette](#cassette-csave-cload) below).
- **E500 (machine code and BASIC)**: saved with "Save state". It replaces the BASIC program, widens the machine-code area, then writes the machine code ([chapter 15](15_SAVE.md)). With "Run after loading", `RUN` is typed when it has BASIC, otherwise `CALL`.
- **BIN (with the 16-byte `SAVE M` header)**: written straight into memory at the address in the header. The whole range must lie in the internal RAM or the RAM card there now (an address with no RAM is a mirror of another place, so the file is not loaded).
  - When the range lies only in free space outside the machine-code area (BASIC's free space), BASIC can overwrite it, so you are asked whether to reserve the machine-code area from its start up to `BFBFF` first. Yes reserves and writes once that is done, No writes without reserving, Cancel does nothing.
  - When the range touches space in use (BASIC's program, variables, stacks, work areas, the system and so on), it is not written as it is. Only when that range can be reserved as the machine-code area first are you asked whether to reserve it and then load (No does nothing).
  - Reserving works at BASIC's RUN or PRO prompt, when there is enough free space. For a BIN that could not be loaded, use Load BIN in the debugger and give the address.
  - Where to `CALL` it is looked for too: the run address in the header (the fourth value of `SAVE M "X:name",start,end,run`), the one `CALL &H…` into it in the BASIC program, or else a guess from its contents. The guess follows the code from each place and takes an entry whose code gets back to BASIC by `RETF` and reads no register before setting it.
  - With "Run after loading" ticked, an address from the header or the BASIC program is run by typing `CALL &H…` at BASIC's RUN or PRO prompt; a guessed one is asked about first ([chapter 8](08_SETTINGS.md) can turn the question off). Unticked, where to `CALL` it is only said (with the confidence and the other candidates for a guess).
- **BIN (without the header)**: you are asked for the address to write it at; the rest is as with the header. The address offered is the file's name when that is an address, as in `BE000.bin`, or else the start of the machine-code area if there is one.
- **HEX, IHX (Intel HEX)**: written at the addresses in the file; the rest is as for a BIN. When it has separate parts, the memory between them is left as it is.

A state file (`.e500state`) or a ROM (`.rom`) dropped on the window is opened too, as with Load state and Open ROM. Any other kind of file is not loaded, and you are told so.

On Ubuntu the question whether to run it comes after the file is chosen; a dropped file follows the last answer.

## Saving the BASIC program (Save BASIC)

Save BASIC on the toolbar saves the BASIC program in the machine's RAM (the one `LIST` shows) to a text file on the PC: numbered lines, with the characters in the machine's own codes (half-width katakana are as in Shift_JIS). Load program reads it back as it is. A program with a password cannot be saved.

## Cassette (CSAVE, CLOAD)

WAV files stand in for cassette tapes.

- Saving: when the sound of `CSAVE`, `CSAVE M` or `SAVE "CAS:"` ends, you are asked where to save it as a WAV. The emulator listens to the machine's sound all the time and asks only when one whole tape file has come, so a `BEEP` never asks.
- Loading: a WAV chosen with Load program is put in as a tape. `CLOAD`, `CLOAD M` or `LOAD "CAS:name"`, whichever fits the file, is typed, and the tape plays once the machine starts reading. It is typed only at BASIC's RUN or PRO prompt. A data file made with `OPEN` is only put in, for the program's `OPEN "CAS:name" FOR INPUT` to read. With typing turned off under Cassette in Settings, the tape is only put in, and is read when you type `CLOAD` or the like.
- A tape that has played to its end is taken out. To take it out before that, use Take out the tape in the right-click menu.
- The WAVs read are PCM (8, 16, 24 or 32 bits) and 32-bit floating point; stereo is read with both channels mixed. WAVs are saved as 44.1 kHz, 8-bit mono.

## Copying and pasting screen text

![Text I/O](../../app/manual/images-en/text-transfer.png)

"Text I/O" on the toolbar, or **Ctrl+C**, shows the current LCD as 40 columns × 4 rows of text, recognised (normal and inverse) from the 6×8 font in the ROM. Drag to select and press "Copy selection"; with no selection the whole screen is copied. "Refresh" rereads the LCD. Graphics, double-size and shapes not in the font may come out as `□`.

"Paste from clipboard", or **Ctrl+V**, converts ASCII text to key presses: line breaks become ENTER and tabs four spaces. Lower-case letters are typed as upper case, characters not on the keyboard are skipped, up to 4096 characters at a time. Long BASIC listings are typed in order, so wait or raise the speed temporarily.

## Exchanging files with a real machine

| Format | Emulator → real machine | Real machine → emulator |
|---|---|---|
| Normal (tokenized, `SAVE "X:..."`) | Fine: the file is byte for byte what the real machine saves | Fine |
| Machine code (`SAVE M` / `LOAD M`) | Fine | Fine |
| Text (`SAVE "X:...",A`) | Every line arrives, but a hardware CE-140F emulator ends the LOAD with an error (below) | Fine |

**A text LOAD through a hardware CE-140F emulator ends with an error.** At the end of a text file, the hardware emulator (ffxx68's) sends its end-of-file value (FFh) as a character before the closing 1Ah. The ROM takes it for one more line, so whatever the file's form, the LOAD ends with an error.

- With a line end (CR+LF) on every line, all lines arrive and only "Undefined line" shows at the end; the program runs as it is.
- With no line end on the last line, that line is mangled or lost (e.g. "Line buffer overflow"); with a 1Ah at the end, "I/O error".
- For a real machine, use the normal form (no `,A`). A text file becomes one when the emulator `LOAD`s it and saves it again with `SAVE "X:..."`; the emulator reads text with no line end on the last line, or with a 1Ah.

The emulator saves text as the hardware emulator does: no 1Ah, and CR+LF on every line, the last one too.


## The 15-pin serial port (COM:)

A PC can be plugged into the machine's 15-pin serial port (`COM:`). Open it with "15-pin serial..." on the right-click menu, or the Serial field of the status bar.

![The 15-pin serial window](../../app/manual/images-en/serial.png)

- With "Plug in the PC" ticked, CS and CD go up as the machine sees them: a PC is plugged in.
- PC → machine: send a file, or the text written in the box. The machine takes it with `LOAD "COM:"`, or `INPUT #` after `OPEN "COM:"`. With "Send as text" ticked, newlines become the machine's end of line and its end-of-file code goes last.
- Machine → PC: what the machine sent with `SAVE "COM:"` or `PRINT #` is shown, and "Save..." puts it in a file.
- The speed, the word length and the rest of the format, the end of line, the end of file, 5Ch (¥) and 7Ch (¦), kana, and the shift (SO and SI) with 7-bit words all follow the machine's `OPEN "COM:"` setting. Bytes go only while the machine's RR is up, so the ROM's 10-character receive buffer never overflows.
- The COM port box connects a COM port of the PC: what the machine sends goes out of the port, and what comes in on the port goes to the machine. Flow control is RTS/CTS, and the port's speed ("The PC's speed") can change while it is open. Sending to a real machine without the control lines, tick "Wait a little after each line". The real 15 pins are at CMOS levels: a level converter is needed between them and a PC's RS-232C.

The command line and MCP have `sio-send` and `sio-received` (`sio_send` and `sio_received` in MCP) ([chapter 17](17_CLI_REFERENCE.md#the-15-pin-serial-port-com)).

---

[← 9. Internal RAM and RAM cards](09_RAM.md) ｜ [Contents](../README_en.md) ｜ [11. CE-140F (drive X:) →](11_CE-140F.md)
