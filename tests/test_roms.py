"""Every ROM image in app/rom, through the same steps.

Each ROM is booted and initialised with PF1, then made to calculate, to take
and run a BASIC program, to SAVE it to and LOAD it from a CE-140F (a fresh
temporary folder), and to LPRINT on the CE-126P. A screenshot of each step is
left in tests/output/roms/ to look at.

app/rom にあるすべての ROM で、同じ手順を試す：起動と PF1 の初期化、計算、BASIC のプログラムの
入力と実行、CE-140F への SAVE と LOAD（毎回新しい一時フォルダ）、CE-126P への LPRINT。
各段階の画面を tests/output/roms/ に残す。
実行：py tests/test_roms.py
"""

import pathlib
import tempfile
import unittest
from rom_harness import Emulator, ROOT
from test_hardware import has_three

# The image sizes taken: a 256KB main ROM, the same with its 16-byte SAVEM header, and a 384KB set.
# 試すイメージの大きさ：256KB の本体 ROM、16 バイトの SAVEM ヘッダー付きのもの、384KB の組。
ROM_SIZES = (256 * 1024, 256 * 1024 + 16, 384 * 1024)
ROMS = sorted(
    path
    for path in (ROOT / 'app' / 'rom').iterdir()
    if path.suffix.lower() in ('.rom', '.bin') and path.stat().st_size in ROM_SIZES
)


def version(rom):
    """ROM の末尾にあるバージョン（ROM Ver.）。読めなければ None。

    SAVEM のヘッダー（16 バイト）付きの 256KB のダンプは、ヘッダーを外して読む。

    Args:
        rom (Path): ROM のファイル。

    Returns:
        str | None: 末尾から 16・15 バイト目を「主.副」の形にしたバージョン（'7.2' など）。どちらかが 99 を超えれば None。
    """
    data = rom.read_bytes()
    if len(data) == 256 * 1024 + 16:
        data = data[16:]
    major, minor = data[-16], data[-15]
    return f'{major}.{minor}' if major <= 99 and minor <= 99 else None


class RomTests(unittest.TestCase):
    """app/rom のすべての ROM（ROMS）で、同じ手順を通すテスト。"""

    # app/rom の ROM を 1 つずつ（サブテストとして）check で試す。ROM が 1 つもなければ失敗。
    def test_every_rom(self):
        self.assertTrue(ROMS, 'No ROM image in app/rom')
        for rom in ROMS:
            with self.subTest(rom=rom.name):
                self.check(rom)

    def check(self, rom):
        """ROM 1 つで、起動、PF1 の初期化、計算、BASIC、CE-140F への SAVE と LOAD、CE-126P への LPRINT を試す。

        各段階の画面を tests/output/roms/（ROM の名前）-（段階）.png に書く。CE-140F は毎回新しい一時フォルダ。
        Ver.8 以降の 256KB の本体 ROM だけのイメージは、起動できないので飛ばす（skipTest）。

        Args:
            rom (Path): 試す ROM のファイル。
        """
        # Version 8 is the E650/U6000 generation (the E500S's too): its 256KB
        # main ROM (S3A) calls into the 128KB extension (S3B), and alone never
        # gets past the start. Such an image is incomplete, not unsupported:
        # S3B dumped from the same machine and merged in front of it
        # (tools/merge_savem_rom.py) makes the 384KB image.
        # Ver.8 は E650/U6000（E500S も）の世代で、256KB の本体 ROM（S3A）が 128KB の拡張 ROM（S3B）を呼ぶため、
        # 本体 ROM だけでは起動を終えない。ROM が足りないので、同じ機械の S3B を結合した 384KB にする。
        size = rom.stat().st_size
        ver = version(rom)
        if size != 384 * 1024 and ver and int(ver.split('.')[0]) >= 8:
            self.skipTest(
                f'{rom.name} is Ver.{ver}, the main ROM (S3A) of a 384KB set: merge its S3B (tools/merge_savem_rom.py)'
            )
        name = rom.stem

        def shot(step):
            """画面を tests/output/roms/（ROM の名前）-step.png に書く。"""
            e.screenshot(f'roms/{name}-{step}.png')

        with tempfile.TemporaryDirectory() as disk:
            # The E650/U6000's 384KB ROM comes with 64KB inside as standard; the
            # E500S's (model code 3, the last byte but 14) with 32KB, as the E500's.
            # 384KB の ROM の機種のうち、E650・U6000 は内蔵 RAM が標準で 64KB、E500S（機種コード 3）は E500 と同じ 32KB。
            data = rom.read_bytes()
            has_64kb = len(data) == 384 * 1024 and data[-15] != 3
            e = Emulator(rom=rom, ram=64 if has_64kb else 32, disk=disk)
            try:
                e.run(10240000)
                shot('1-start')
                e.key('F1')
                e.run(10240000)
                shot('2-initialised')
                e.key('BASIC')
                e.run()
                e.type('1+2')
                shot('3-calculation')
                self.assertTrue(has_three(e), f'{rom.name}: 1+2 does not show 3')
                # PRO mode, a line, back to RUN and run it.
                e.key('BASIC')
                e.run()
                e.type('10 PRINT 123')
                e.key('BASIC')
                e.run()
                e.type('RUN')
                shot('4-program')
                self.assertTrue(has_three(e), f'{rom.name}: the program does not print 123')
                # SAVE to the CE-140F, NEW, LOAD it back and run it.
                e.type('SAVE "X:ROMTEST.BAS"', enter=False)
                e.key('ENTER')
                e.run(20480000)
                shot('5-save')
                saved = pathlib.Path(disk) / 'ROMTEST.BAS'
                self.assertTrue(
                    saved.exists() and saved.stat().st_size > 0,
                    f'{rom.name}: SAVE "X:" wrote nothing; trace: {e.trace()[-300:]}',
                )
                # NEW in RUN mode is refused by the ROM, which left the program and made
                # this pass with LOAD broken: the program is cleared in PRO mode, and
                # shown to be gone, before it is loaded back.
                # RUN モードの NEW は ROM が断るので、PRO モードで消し、消えたことを確かめてから読み込む。
                e.forget_program()
                e.type('RUN')
                self.assertFalse(has_three(e), f'{rom.name}: NEW left the program in memory')
                e.type('CLS')
                e.type('LOAD "X:ROMTEST.BAS"', enter=False)
                e.key('ENTER')
                e.run(20480000)
                e.type('CLS')
                e.type('RUN')
                shot('6-load')
                self.assertTrue(has_three(e), f'{rom.name}: the program LOADed back does not print 123')
                # LPRINT on the CE-126P.
                e.printed()
                e.type('LPRINT "ROM OK"')
                e.run(10240000)
                shot('7-lprint')
                self.assertEqual(e.printed(), b'ROM OK\n', f'{rom.name}: LPRINT did not reach the printer')
            finally:
                e.close()


if __name__ == '__main__':
    for rom in ROMS:
        print(f'{rom.name}: {rom.stat().st_size // 1024}KB, ROM Ver.{version(rom)}')
    unittest.main(verbosity=2)
