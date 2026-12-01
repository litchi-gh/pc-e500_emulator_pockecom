pokecom-e500 for macOS @VERSION@ - SHARP PC-E500 series emulator, command line and MCP server
https://github.com/litchi-gh/pc-e500_emulator_pockecom

動作環境 / Requirements: macOS 15 以降（14 でも動く見込み）、Apple シリコンか Intel
                         macOS 15 or later (14 should work too), Apple silicon or Intel

ターミナルでこのフォルダに移って使います。ブラウザでダウンロードしたときは、初めに一度、
実行の制限を外してください（Apple の公証を受けていないため。curl なら要りません）。
In Terminal, in this folder. If it was downloaded with a browser, once, first, lift
the block macOS puts on it (these are not notarized by Apple; not needed with curl):

  xattr -dr com.apple.quarantine .

  ./pokecom-e500 help

ROMイメージは含まれていません。お手持ちの実機から吸い出した ROM を rom/ フォルダに
置くか、--rom で指定してください。
No ROM image is included: dump one from your own machine, and put it in rom/ or
name it with --rom.
音で吸い出すツール / A tool to dump it by sound:
  https://github.com/litchi-gh/pc-e500_beep_romdumper

ライセンス / License: GPL-2.0-or-later (LICENSE, THIRD_PARTY_NOTICES.md)
