# 8. Settings and sound

Settings is split into Display, Machine, CE-140F, Load program, Cassette, and Sound, power and more. It covers the UI language, the theme (as the system, light or dark; a new language or theme restarts the emulator when applied), the appearance (automatic, or one of nine models), internal RAM size, RAM card creation/attach/detach, CE-140F connection, folder and write protection, whether CLOAD is typed after loading a WAV ([chapter 10](10_PROGRAMS.md#cassette-csave-cload)), whether a loaded program is run (below), volume and mute, the auto power off, and always on top. With "Always on top" ticked, the main window is never hidden under other windows (the right-click menu switches it too).

With "Auto power off" cleared, the machine no longer switches itself off when left without a key (the real one does after about 11 minutes): once a second of the machine's time, the count the ROM runs down is put back to its start, as a key press does.

Load program sets what "Run after loading" does: whether BASIC is RUN, whether machine code is CALLed, and whether you are asked first when the address to CALL is a guess (all on by default). [Chapter 10](10_PROGRAMS.md#loading-a-file-load-program-drag-and-drop) tells how files load.

An open Settings window closes when a setting is changed elsewhere (mute, "Always on top", loading a state of another RAM size and so on), so that Apply does not put old values back.

Display covers the LCD look, its contrast, the LCD afterimage ([chapter 7](07_WINDOW.md)) and the window view. By default the LCD scales its dots without gaps (Standard); "Real" leaves a little space between them, as on the real LCD. The contrast works like the real unit's dial, on the dots and the legends together: lower hides the legends that are off, higher shows the dots and legends that are off, and at 100 the whole glass is black.

Right-click the case for a menu with the toolbar's commands (plus the speed, the window view, Always on top, Minimize and Exit). A double-click on the case away from the keys steps the window through Normal → Case only (no frame) → Screen only (the LCD alone) → Normal. Without the frame, drag the picture to move the window and its edge to resize it (keeping its proportions). The view, its size and its place are saved, and the next start opens in that view.

![Settings window](../../app/manual/images-en/settings.png)

Appearance switches the case's shape and colour, where the LCD and the keys sit, the colours of the keys and their lettering, and the model name and logos on the top band. With the default, "Auto (from the ROM)", the case is the one of the ROM's model. The ROM's size and the low digit of its version (the model code) narrow the models down; a file named for one of them takes that one (`PC-1490U(…).ROM` is a PC-1490U), and otherwise the version decides (6.2 is the PC-E500BL(PJ), 6.4 the PC-1490UII, 7.5 the PC-E550, and so on). With a model chosen, the case stays that model's whatever ROM is open. Appearance does not change the ROM or the RAM size: open the model's ROM with Open ROM.

The six models from the PC-E500 to the PC-1490UII have the PC-E500's case; the PC-E500S, PC-E650 and PC-U6000 have the PC-E650's, which takes a lid.

| | | |
|---|---|---|
| ![PC-E500](../../app/manual/images-en/case-pc-e500.png) | ![PC-E500BL(PJ)](../../app/manual/images-en/case-pc-e500bl.png) | ![PC-E550](../../app/manual/images-en/case-pc-e550.png) |
| PC-E500 | PC-E500BL(PJ) | PC-E550 |
| ![PC-1480U](../../app/manual/images-en/case-pc-1480u.png) | ![PC-1490U](../../app/manual/images-en/case-pc-1490u.png) | ![PC-1490UII](../../app/manual/images-en/case-pc-1490uii.png) |
| PC-1480U | PC-1490U | PC-1490UII |
| ![PC-E500S](../../app/manual/images-en/case-pc-e500s.png) | ![PC-E650](../../app/manual/images-en/case-pc-e650.png) | ![PC-U6000](../../app/manual/images-en/case-pc-u6000.png) |
| PC-E500S | PC-E650 | PC-U6000 |

## Sound

- In RUN mode, `BEEP 1` and Enter beeps. The CPU's XOUT waveform is sent to the PC's audio output. Check sound at 1x; audio is not in sync at other speeds.
- On Windows, audio is written to winmm (waveOut) from a dedicated thread, because `waveOutWrite` blocks its caller when restarting a stalled stream (91 ms on average, 1.4 s at worst here). Called on the thread that runs the CPU, it would stop the whole machine, so the UI thread only hands over the samples. The device always holds 42 ms (256 samples × 8); less than about 32 ms runs dry between frames and the stream restarts with audible gaps.
- Key click length and auto-repeat interval come from the SC62015's fast timer (the MSEC timer, about every 16 ms) that also drives the key scan, matched against a recording of a real PC-E500: 13.5 ms click, 62.5 ms repeat.
- On Ubuntu it goes to the default ALSA output (which PipeWire or PulseAudio takes).
- Toolbar buttons never take focus: a focused button would swallow Space and Enter, which are pocket computer keys.

---

[← 7. Display and windows](07_WINDOW.md) ｜ [Contents](../README_en.md) ｜ [9. Internal RAM and RAM cards →](09_RAM.md)
