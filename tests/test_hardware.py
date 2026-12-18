"""End-to-end hardware regressions using the user's locally supplied ROM.

All disk mutations use a fresh temporary directory, never the user's disk folder.

手元の ROM を使った、実機の動きに近い通しのテスト（ROM・CPU・周辺機器を一緒に動かす）。
ディスクを書き換えるテストは、毎回新しい一時フォルダを使い、利用者のフォルダには触れない。
実行：py tests/test_hardware.py
"""

import ctypes as c
import pathlib
import tempfile
import unittest
import wave
import struct
from rom_harness import Emulator, ROOT, KEYS

THREE = ['#####.', '...#..', '..#...', '.###..', '....#.', '....#.', '####..', '......']
# The LCD is 240 dots wide, one byte a dot; a character is 6x8 dots, the last column starts at x 234.
# LCD は横 240 ドット（1 ドット 1 バイト）。文字は 6×8 ドットで、右端の桁は x 234 から。
LCD_WIDTH = 240
LAST_COLUMN_X = LCD_WIDTH - 6
# 768 core cycles make a millisecond, the unit the click times below are given in.
# コアの 768 サイクルが 1 ミリ秒（下のクリックの時間はミリ秒で書いている）。
CYCLES_PER_MS = 768.0


def has_three(e):
    """LCD の右端の桁に、どれかの行で「3」が表示されているか。

    ROM の文字の「3」（THREE の 6×8 ドット）と、ドットがすべて同じかで見る。

    Args:
        e (Emulator): 調べるコア。

    Returns:
        bool: 4 行のどれかの右端の桁が「3」なら True。
    """
    pixels = e.pixels()

    def three_at(y):
        """y ドット目から始まる行の右端の桁が「3」か（True / False）。"""
        return all(
            bool(pixels[(y + dy) * LCD_WIDTH + LAST_COLUMN_X + dx]) == (THREE[dy][dx] == '#')
            for dy in range(8)
            for dx in range(6)
        )

    return any(three_at(y) for y in [0, 8, 16, 24])


def rom_384k(e500s):
    """384KB ROM images in app/rom: the PC-E500S's (model code 3, the last byte but 14) or the E650/U6000's.

    app/rom の 384KB の ROM（拡張子 .rom）のうち、E500S のもの、または E650・U6000 のものを返す。

    Args:
        e500s (bool): True なら E500S（末尾から 15 バイト目の機種コードが 3）、False ならそれ以外。

    Returns:
        list[Path]: 当てはまる ROM のパス（名前の順）。なければ空のリスト。
    """
    # 384KB の ROM のうち、E500S（機種コード 3）のもの、または E650・U6000 のもの。
    return [
        path
        for path in sorted((ROOT / 'app' / 'rom').iterdir())
        if path.suffix.lower() == '.rom'
        and path.stat().st_size == 384 * 1024
        and (path.read_bytes()[-15] == 3) == e500s
    ]


def initialise_and_add(e):
    """起動して PF1 で初期化し、BASIC の RUN モードで 1+2 を計算する。

    Args:
        e (Emulator): 作ったばかりのコア。
    """
    e.run(10240000)
    e.key('F1')
    e.run(10240000)
    e.key('BASIC')
    e.run()
    e.type('1+2')


def press_enter(e):
    """ENTER を押し、ROM が読む間待ってから離す（離した後は待たない）。

    押してから 150000 サイクル進めて離す。離した直後からの動きを測るテストが使う。

    Args:
        e (Emulator): キーを押すコア。
    """
    row, bit = KEYS['ENTER']
    e.lib.e500_key(e.m, row, bit, 1)
    e.run(150000)
    e.lib.e500_key(e.m, row, bit, 0)


def click_tone(e, buf):
    """内部メモリを buf に読み、FDh の bit4-6（0 なら音が出ていない）を返す。

    Args:
        e (Emulator): 読むコア。
        buf (ctypes.Array): 256 バイトの c_ubyte の配列（内部メモリ全体を書き込む）。

    Returns:
        int: 内部メモリ FDh の bit4-6（0〜7）。
    """
    e.lib.e500_imem(e.m, buf)
    return (buf[0xFD] >> 4) & 7


def wait_for_file(e, path, chunks):
    """path ができるまで、最大 chunks 回 10240000 サイクルずつ実行する。

    ファイルができたかは呼んだ側が確かめる（できなくても例外にしない）。

    Args:
        e (Emulator): 動かすコア。
        path (Path): 待つファイル。
        chunks (int): 実行する回数の上限。
    """
    for _ in range(chunks):
        e.run(10240000)
        if path.exists():
            break


class HardwareTests(unittest.TestCase):
    """ROM・CPU・周辺機器（CE-140F・CE-126P・音）を一緒に動かす通しのテスト。

    既定の ROM（rom_harness.DEFAULT_ROM）を使う。384KB の ROM がないテストは飛ばす。
    """

    # 結合した 384KB の PC-U6000 の ROM が、20000h〜3FFFFh と C0000h〜FFFFFh に見え、BASIC で計算できる。
    def test_pc_u6000_384k_rom_map_and_basic(self):
        # The merged 384KB image, named model(version).ROM or, as before, PC-U6000-full.rom.
        # 結合した 384KB の PC-U6000 の ROM（「機種名(バージョン).ROM」か、以前の名前の PC-U6000-full.rom）。
        rom_path = next(
            (
                path
                for path in sorted((ROOT / 'app' / 'rom').iterdir())
                if path.name.upper().startswith('PC-U6000') and path.stat().st_size == 384 * 1024
            ),
            None,
        )
        if rom_path is None:
            self.skipTest('No 384KB PC-U6000 ROM is installed')
        rom = rom_path.read_bytes()
        # The dumps it was merged from, when they are kept beside it: S3B in front, then S3A.
        main, extension = ROOT / 'app' / 'rom' / 'PC-U6000.rom', ROOT / 'app' / 'rom' / 'S3B.ROM'
        if main.exists() and extension.exists():
            extension = extension.read_bytes()
            self.assertEqual(extension[:5], bytes.fromhex('ff 00 06 01 10'))
            self.assertEqual(int.from_bytes(extension[5:8], 'little'), 128 * 1024)
            self.assertEqual(int.from_bytes(extension[8:11], 'little'), 0x20000)
            self.assertEqual(rom[: 128 * 1024], extension[16:])
            self.assertEqual(rom[128 * 1024 :], main.read_bytes())
        e = Emulator(rom=rom_path, ram=64)
        try:
            self.assertEqual(e.lib.e500_peek(e.m, 0x20000), rom[0])
            self.assertEqual(e.lib.e500_peek(e.m, 0x3FFFF), rom[0x1FFFF])
            self.assertEqual(e.lib.e500_peek(e.m, 0xC0000), rom[0x20000])
            self.assertEqual(e.lib.e500_peek(e.m, 0xFFFFF), rom[-1])
            e.boot()
            e.type('1+2')
            self.assertTrue(has_three(e))
            e.screenshot('u6000-basic.png')
        finally:
            e.close()

    # tests/output の中のフォルダ（OneDrive などの同期フォルダの代わり）を CE-140F にして、SAVE と LOAD ができる。
    def test_workspace_cloud_disk(self):
        with tempfile.TemporaryDirectory(prefix='cloud-disk-', dir=ROOT / 'tests/output') as folder:
            e = Emulator(disk=folder)
            try:
                e.boot()
                e.key('BASIC')
                e.run()
                e.type('10 PRINT 123')
                e.type('SAVE "X:CLOUD.BAS"')
                self.assertGreater(pathlib.Path(folder, 'CLOUD.BAS').stat().st_size, 0)
                e.type('NEW')
                e.type('LOAD "X:CLOUD.BAS"')
                e.key('BASIC')
                e.run()
                e.type('RUN')
                self.assertTrue(has_three(e))
                self.assertNotIn('ERROR:', e.trace())
            finally:
                e.close()

    # 内蔵 RAM・RAM カードの 8〜256KB のどの容量でも、初期化して 1+2 を計算できる。
    def test_all_ram_capacities_and_cards_boot(self):
        for kind in ['ram', 'card']:
            for kb in [8, 16, 32, 64, 128, 256]:
                with self.subTest(kind=kind, kb=kb):
                    e = Emulator(**{kind: kb})
                    try:
                        e.run(10240000)
                        e.key('F1')
                        e.run(10240000)
                        if kind == 'card':
                            e.key('F1')
                            e.run(10240000)
                        e.key('BASIC')
                        e.run()
                        e.type('1+2')
                        self.assertTrue(has_three(e))
                    finally:
                        e.close()

    def test_e500s_one_62256(self):
        """The E500S packs its 384KB ROM like the E650 but has one 62256: 32KB, the E500's sizes."""
        rom_path = next(iter(rom_384k(e500s=True)), None)
        if rom_path is None:
            self.skipTest('No 384KB PC-E500S ROM is installed')
        for kb in [32, 64]:
            with self.subTest(kb=kb):
                e = Emulator(rom=rom_path, ram=kb)
                try:
                    initialise_and_add(e)
                    self.assertTrue(has_three(e))
                finally:
                    e.close()

    def test_e650_internal_ram_expansion(self):
        """A 628128 SRAM swap takes the stock 64KB E650/U6000 to 128KB or 256KB."""
        rom_path = next(iter(rom_384k(e500s=False)), None)
        if rom_path is None:
            self.skipTest('No 384KB PC-E650/PC-U6000 ROM is installed')
        for kb in [64, 128, 256]:
            with self.subTest(kb=kb):
                e = Emulator(rom=rom_path, ram=kb)
                try:
                    initialise_and_add(e)
                    self.assertTrue(has_three(e))
                finally:
                    e.close()
        for kb in [8, 16, 32]:
            with self.subTest(kb=kb):
                with self.assertRaises(ValueError):
                    Emulator(rom=rom_path, ram=kb)

    def test_all_reset_on_plus_reset(self):
        """Releasing RESET with ON held reaches the ROM own all-reset prompt."""

        def all_reset(e):
            """ON/BRK を押したまま RESET を離し、オールリセットの問い合わせを出させる（e は Emulator）。"""
            row, bit = KEYS['ON/BRK']
            e.lib.e500_reset(e.m, 0)
            e.lib.e500_key(e.m, row, bit, 1)
            e.run(2048000)
            e.lib.e500_key(e.m, row, bit, 0)
            e.run(1024000)

        for answer, survives in [('N', True), ('Y', False)]:
            with self.subTest(answer=answer):
                e = Emulator()
                try:
                    e.boot()
                    e.key('BASIC')
                    e.run()
                    e.type('10 PRINT 123')
                    e.key('BASIC')
                    e.run()
                    e.type('RUN')
                    self.assertTrue(has_three(e))
                    all_reset(e)
                    e.key(answer)
                    e.run(4096000)
                    e.key('BASIC')
                    e.run(2048000)
                    e.type('RUN')
                    self.assertEqual(has_three(e), survives)
                finally:
                    e.close()

    def test_key_click_timing_matches_the_real_machine(self):
        """IMG_2776.MOV of a real PC-E500: 13.5ms click, auto-repeat every 62.5ms.

        Both follow the fast (MSEC) timer, 1/64 s here, so a wrong timer period is audible.
        """

        def clicks(key, count):
            """新しいコアで key を押したままにし、キーのクリック音が鳴り始めた時刻と止んだ時刻を測る。

            64 サイクルずつ進めて内部メモリ FDh を見る。鳴り始めた時刻と止んだ時刻がそれぞれ count 個そろうか、
            200000 回進めたら終わる。

            Args:
                key (str): 押したままにするキーの名前。
                count (int): 集める回数。

            Returns:
                tuple[list[int], list[int]]: 鳴り始めた時刻と止んだ時刻（押してからのサイクル数）。
            """
            e = Emulator()
            buf = (c.c_ubyte * 256)()
            try:
                e.boot()
                row, bit = KEYS[key]
                e.lib.e500_key(e.m, row, bit, 1)
                last = click_tone(e, buf)
                start = e.lib.e500_cycles(e.m)
                on = []
                off = []
                for _ in range(200000):
                    e.lib.e500_run(e.m, 64)
                    now = click_tone(e, buf)
                    if now != last:
                        (on if last == 0 else off).append(e.lib.e500_cycles(e.m) - start)
                        last = now
                        if len(on) >= count and len(off) >= count:
                            break
                return on, off
            finally:
                e.close()

        on, off = clicks('5', 1)
        self.assertAlmostEqual((off[0] - on[0]) / CYCLES_PER_MS, 13.5, delta=1.5)
        on, _ = clicks('RIGHT', 5)
        for i in range(1, 4):
            self.assertAlmostEqual((on[i + 1] - on[i]) / CYCLES_PER_MS, 62.5, delta=3.0)

    def test_shipped_key_timing_never_drops_a_key(self):
        """The UI queues 18000 cycles down and 24000 up. Every press must register.

        The ROM only counts a key whose press and release fall in different 64Hz
        scans with one scan between, so a shorter budget silently loses presses.
        """
        for key in ['5', 'A', 'RIGHT', 'ENTER']:
            with self.subTest(key=key):
                e = Emulator()
                buf = (c.c_ubyte * 256)()
                try:
                    e.boot()
                    row, bit = KEYS[key]
                    clicks = 0
                    last = 0

                    def advance(cycles):
                        """cycles サイクルを 256 サイクルずつ進め、鳴り始めたクリック音の数を clicks に足す。"""
                        nonlocal clicks, last
                        done = 0
                        while done < cycles:
                            step = min(256, cycles - done)
                            e.lib.e500_run(e.m, step)
                            done += step
                            now = click_tone(e, buf)
                            if now != last:
                                if last == 0:
                                    clicks += 1
                                last = now

                    last = click_tone(e, buf)
                    for _ in range(20):
                        e.lib.e500_key(e.m, row, bit, 1)
                        advance(18000)
                        e.lib.e500_key(e.m, row, bit, 0)
                        advance(24000)
                    advance(200000)
                    self.assertEqual(clicks, 20)
                finally:
                    e.close()

    # BEEP 1 の音が 48kHz で 6 サンプルずつの半周期（4kHz）になり、tests/output/beep.wav に書ける。
    def test_beep_waveform(self):
        e = Emulator()
        try:
            e.boot()
            e.capture = []
            e.type('BEEP 1')
            samples = e.capture
            edges = sum(samples[i] != samples[i - 1] for i in range(1, len(samples)))
            self.assertGreater(edges, 200)
            self.assertLess(edges, 10000)
            # Every 4kHz half period must be six samples wide at 48kHz. Sampling
            # XOUT once per instruction detunes whole beeps into 5/7 half periods.
            runs = []
            length = 1
            for i in range(1, len(samples)):
                if samples[i] == samples[i - 1]:
                    length += 1
                else:
                    runs.append(length)
                    length = 1
            tone = [run for run in runs if 5 <= run <= 7]
            self.assertGreater(len(tone), 1000)
            self.assertLess(sum(1 for run in tone if run != 6), len(tone) // 100)
            with wave.open(str(ROOT / 'tests/output/beep.wav'), 'wb') as w:
                w.setnchannels(1)
                w.setsampwidth(2)
                w.setframerate(48000)
                w.writeframes(struct.pack('<' + 'h' * len(samples), *samples))
        finally:
            e.close()

    def test_angle_mode_symbols(self):
        """角度の単位の表示シンボル。画面の DE・G・RAD の3つの区画を、ROM は DEG で DE と G、
        GRAD で G と RAD、RAD で RAD だけ点ける（デスクトップの描画はこのビットの割り当てに合わせている）。"""
        e = Emulator()
        try:
            e.boot()
            self.assertEqual(e.symbols(5) & 0x1C, 0x18)
            for command, bits in [('RADIAN', 0x04), ('GRAD', 0x0C), ('DEGREE', 0x18)]:
                e.type(command)
                self.assertEqual(e.symbols(5) & 0x1C, bits, command)
        finally:
            e.close()

    def test_batt_symbol_is_page_6_bit_0(self):
        """BATT の表示シンボル。ROM は作業域 BFC97h（785559）をページ 6 の 1 バイトとして書くので、
        BATT はページ 6 の bit0（ページ 5 の bit7 ではない）。CLS で表示シンボルが描き直される。"""
        e = Emulator()
        try:
            e.boot()
            for value in (1, 0):
                e.type(f'POKE 785559,{value}:CLS')
                e.run(2000000)
                self.assertEqual(e.symbols(6) & 1, value)
                self.assertEqual(e.symbols(5) & 0x80, 0)
        finally:
            e.close()

    # CE-140F に、256 バイトを超えるプログラムを中間コードと ASCII（,A）で SAVE し、LOAD して実行できる。
    def test_ce140f_binary_multiblock_and_ascii(self):
        with tempfile.TemporaryDirectory(prefix='pce500-disk-test-') as folder:
            e = Emulator(disk=folder)
            try:
                e.boot()
                e.key('BASIC')
                e.run()
                e.type('10 PRINT 123')
                for i in range(2, 25):
                    e.type(f'{i * 10} REM TEST DATA {i}')
                e.type('SAVE "X:BLOCKS.BAS"')
                e.run(10240000)
                binary = pathlib.Path(folder, 'BLOCKS.BAS').read_bytes()
                self.assertGreater(len(binary), 256)
                self.assertEqual(binary[0], 255)
                e.type('NEW')
                e.type('LOAD "X:BLOCKS.BAS"')
                e.run(10240000)
                e.key('BASIC')
                e.run()
                e.type('RUN')
                self.assertTrue(has_three(e))
                e.screenshot('ce-binary-roundtrip.png')
                e.key('BASIC')
                e.run()
                e.type('SAVE "X:ASCII.BAS",A')
                e.run(10240000)
                text = pathlib.Path(folder, 'ASCII.BAS').read_bytes()
                self.assertIn(b'10 PRINT 123\r\n', text)
                self.assertIn(b'240 REM TEST DATA 24\r\n', text)
                # No 1Ah (EOF) at the end: a hardware CE-140F emulator cannot LOAD a file with one.
                self.assertTrue(text.endswith(b'240 REM TEST DATA 24\r\n'), text[-8:])
                self.assertNotIn(b'\x1a', text)
                e.type('NEW')
                e.type('LOAD "X:ASCII.BAS"')
                e.run(10240000)
                e.key('BASIC')
                e.run()
                e.type('RUN')
                self.assertTrue(has_three(e))
                e.screenshot('ce-ascii-roundtrip.png')
                self.assertNotIn('ERROR:', e.trace())
                self.assertNotIn('timeout', e.trace())
            finally:
                e.close()

    def test_ce140f_ascii_load_stops_at_eof(self):
        """A text file ending with 1Ah (EOF) LOADs up to it, without Disk full; one without it as before.
        SAVE writes no 1Ah, as the hardware CE-140F emulator does.
        1Ah で終わるテキストは、そこまで読んで Disk full にならない。1Ah のないファイルも読める。SAVE は 1Ah を書かない。"""
        for label, data, saved in [
            ('EOF', b'10 PRINT 123\r\n20 PRINT 456\r\n\x1a', b'10 PRINT 123\r\n20 PRINT 456\r\n'),
            ('EOF right after the last line', b'10 PRINT 123\r\n20 PRINT 456\x1a', b'10 PRINT 123\r\n20 PRINT 456\r\n'),
            ('padded after EOF', b'10 PRINT 123\r\n\x1a\x00\x00\xff99 REM\r\n', b'10 PRINT 123\r\n'),
            ('no EOF', b'10 PRINT 123\r\n', b'10 PRINT 123\r\n'),
            ('LF line ends', b'10 PRINT 456\n20 PRINT 123\n', b'10 PRINT 456\r\n20 PRINT 123\r\n'),
            ('no EOF, no line end', b'10 PRINT 123\r\n20 PRINT 456', b'10 PRINT 123\r\n20 PRINT 456\r\n'),
        ]:
            with self.subTest(label), tempfile.TemporaryDirectory(prefix='pce500-eof-') as folder:
                pathlib.Path(folder, 'A.BAS').write_bytes(data)
                e = Emulator(disk=folder)
                try:
                    e.boot()
                    e.type('LOAD "X:A.BAS"', enter=False)
                    e.key('ENTER')
                    e.run(20480000)
                    # With the 1Ah sent twice the ROM showed Disk full and left the drive waiting.
                    self.assertNotIn('timeout', e.trace())
                    self.assertNotIn('ERROR:', e.trace())
                    e.type('RUN')
                    self.assertTrue(has_three(e))
                    e.key('BASIC')
                    e.run()
                    e.type('SAVE "X:B.BAS",A')
                    e.run(10240000)
                    self.assertEqual(pathlib.Path(folder, 'B.BAS').read_bytes(), saved)
                finally:
                    e.close()

    def test_ce140f_files_pages_down_and_up(self):
        """FILES "X:" lists short names, and pages down to the end and back up without an error.
        FILES "X:" で短い名前も一覧に出て、↓で最後まで進み↑で先頭まで戻ってもエラーにならない。"""
        with tempfile.TemporaryDirectory(prefix='pce500-files-') as folder:
            for i in range(10):
                pathlib.Path(folder, f'F{i}.BAS').write_bytes(b'10 PRINT 1\r\n\x1a')
            e = Emulator(disk=folder)
            try:
                e.boot()
                e.type('FILES "X:"', enter=False)
                e.key('ENTER')
                e.run(10240000)
                # The ROM asks for each name it shows; with none listed it asks for none.
                self.assertIn('CMD 06', e.trace())
                for key in ['DOWN'] * 12 + ['UP'] * 12:
                    e.key(key)
                    e.run(4096000)
                self.assertIn('CMD 07', e.trace())
                self.assertNotIn('ERROR:', e.trace())
                self.assertNotIn('timeout', e.trace())
                e.screenshot('ce-files-back-to-top.png')
            finally:
                e.close()

    # SAVE M で 64KB と 192KB のメモリを CE-140F に書け、16 バイトのヘッダーと中身が正しい。
    def test_ce140f_savem_memory_dumps(self):
        with tempfile.TemporaryDirectory(prefix='savem-dump-', dir=ROOT / 'tests/output') as folder:
            e = Emulator(disk=folder)
            try:
                e.boot()
                e.type('SAVE M "X:MEM64.BIN",65536,131071')
                path = pathlib.Path(folder, 'MEM64.BIN')
                wait_for_file(e, path, 8)
                self.assertTrue(path.exists(), '64KB SAVE M did not finish')
                dump = path.read_bytes()
                self.assertEqual(len(dump), 16 + 64 * 1024)
                self.assertEqual(dump[:16], bytes.fromhex('ff 00 06 01 10 00 00 01 00 00 01 ff ff ff 00 0f'))
                self.assertEqual(dump[16:], bytes([0xFF]) * (64 * 1024))
                e.type('SAVE M "X:MEM192.BIN",65536,262143')
                full_path = pathlib.Path(folder, 'MEM192.BIN')
                wait_for_file(e, full_path, 24)
                self.assertTrue(full_path.exists(), '192KB SAVE M did not finish')
                full = full_path.read_bytes()
                self.assertEqual(len(full), 16 + 192 * 1024)
                self.assertEqual(full[:16], bytes.fromhex('ff 00 06 01 10 00 00 03 00 00 01 ff ff ff 00 0f'))
                self.assertEqual(full[16:], bytes([0xFF]) * (192 * 1024))
                self.assertNotIn('ERROR:', e.trace())
            finally:
                e.close()

    # CE-140F のシーケンシャルファイルの読み書き（OPEN・PRINT #・INPUT #）と、COPY・NAME・SET・KILL。
    def test_ce140f_files_and_sequential_io(self):
        with tempfile.TemporaryDirectory(prefix='pce500-disk-test-') as folder:
            e = Emulator(disk=folder)
            try:
                e.boot()
                for line in ['OPEN "X:DATA.DAT" FOR OUTPUT AS #2', 'PRINT #2,"HELLO"', 'PRINT #2,"WORLD"', 'CLOSE #2']:
                    e.type(line)
                    e.run(3072000)
                self.assertEqual(pathlib.Path(folder, 'DATA.DAT').read_bytes(), b'HELLO\r\nWORLD\r\n')
                for line in [
                    'OPEN "X:DATA.DAT" FOR INPUT AS #2',
                    'INPUT #2,A$',
                    'INPUT #2,B$',
                    'CLOSE #2',
                    'PRINT A$+B$',
                ]:
                    e.type(line)
                    e.run(3072000)
                e.screenshot('ce-sequential-io.png')
                e.type('COPY "X:DATA.DAT" TO "X:COPY.DAT"')
                e.type('NAME "X:COPY.DAT" AS "X:NEW.DAT"')
                self.assertEqual(pathlib.Path(folder, 'NEW.DAT').read_bytes(), b'HELLO\r\nWORLD\r\n')
                self.assertFalse(pathlib.Path(folder, 'COPY.DAT').exists())
                e.type('SET "X:NEW.DAT","P"')
                self.assertFalse(pathlib.Path(folder, 'NEW.DAT').stat().st_mode & 0o200)
                e.type('SET "X:NEW.DAT"," "')
                # Verify the actual ROM attribute-clear variant before deleting the test file.
                self.assertTrue(pathlib.Path(folder, 'NEW.DAT').stat().st_mode & 0o200)
                e.type('KILL "X:NEW.DAT"')
                self.assertFalse(pathlib.Path(folder, 'NEW.DAT').exists())
                self.assertNotIn('ERROR:', e.trace())
            finally:
                e.close()
                for path in pathlib.Path(folder).iterdir():
                    path.chmod(0o644)

    # CE-126P への LPRINT・LLIST（24 桁での折り返し、カナと記号）、BEEP では印字しないこと、CE-126P を外したら印字しないこと。
    def test_ce126p_lprint_llist_and_disconnect(self):
        e = Emulator()
        try:
            e.boot()
            e.type('LPRINT "HELLO 0O"')
            e.run(4096000)
            self.assertEqual(e.printed(), b'HELLO 0O\n')
            # 24 columns, then the ROM wraps; katakana passes through unchanged.
            e.type('LPRINT "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123"')
            e.run(4096000)
            self.assertEqual(e.printed(), b'ABCDEFGHIJKLMNOPQRSTUVWX\nYZ0123\n')
            e.type('LPRINT CHR$(177)')
            e.run(4096000)
            self.assertEqual(e.printed(), b'\xb1\n')
            # The ROM recodes these symbols for the printer; they come back as sent.
            e.type('LPRINT CHR$(232);CHR$(235);CHR$(241);CHR$(244)')
            e.run(4096000)
            self.assertEqual(e.printed(), b'\xe8\xeb\xf1\xf4\n')
            # BEEP moves XOUT too, and must not select the printer.
            e.type('BEEP 3')
            e.run(4096000)
            self.assertEqual(e.printed(), b'')
            e.key('BASIC')
            e.run()
            e.type('10 PRINT 123')
            e.key('BASIC')
            e.run()
            e.type('LLIST')
            e.run(4096000)
            self.assertIn(b'PRINT 123', e.printed())
            e.lib.e500_printer_connect(e.m, 0)
            e.type('LPRINT 1')
            e.run(4096000)
            self.assertEqual(e.printed(), b'')
            e.screenshot('ce126p-disconnected.png')
        finally:
            e.close()

    # CE-126P と CE-140F を一緒につないでも、印字と SAVE・LOAD がどちらもできる。
    def test_ce126p_shares_the_bus_with_ce140f(self):
        with tempfile.TemporaryDirectory(prefix='pce500-disk-test-') as folder:
            e = Emulator(disk=folder)
            try:
                e.boot()
                e.key('BASIC')
                e.run()
                e.type('10 PRINT 123')
                e.key('BASIC')
                e.run()
                # The printer's codes pass the CE-140F by without a trace (the
                # ROM's own 41h at power-on is already there).
                before = e.trace()
                e.type('LPRINT "BEFORE"')
                e.run(4096000)
                self.assertEqual(e.trace(), before)
                e.type('SAVE "X:SHARE.BAS"')
                e.run(4096000)
                e.type('LPRINT "AFTER"')
                e.run(4096000)
                e.forget_program()
                e.type('RUN')
                self.assertFalse(has_three(e))
                e.type('CLS')
                e.type('LOAD "X:SHARE.BAS"')
                e.run(4096000)
                e.type('CLS')
                e.type('RUN')
                e.screenshot('ce126p-with-ce140f.png')
                self.assertTrue(has_three(e))
                self.assertEqual(e.printed(), b'BEFORE\nAFTER\n')
                self.assertGreater(pathlib.Path(folder, 'SHARE.BAS').stat().st_size, 0)
                self.assertNotIn('ERROR:', e.trace())
                self.assertNotIn('timeout', e.trace())
            finally:
                e.close()

    # 印字の途中で保存した状態を読み込むと、その行の続きを印字する（CE-140F なし）。
    def test_ce126p_snapshot_mid_line_resumes_the_line(self):
        # The printer's place on the bus goes into the snapshot, so a save in the
        # middle of a line (paused there, say) is always possible, and restoring
        # it prints the rest of the line instead of ending in a printer error.
        self.snapshot_mid_line(None)

    # 同じことを CE-140F をつないで確かめる。
    def test_ce126p_snapshot_mid_line_with_ce140f(self):
        # The CE-140F handshakes the printer's codes too; it must not refuse a
        # save while one goes by, nor lose its own place in it.
        with tempfile.TemporaryDirectory(prefix='pce500-disk-test-') as folder:
            self.snapshot_mid_line(folder)

    def snapshot_mid_line(self, disk):
        """2 行の LPRINT の途中で状態を保存し、それを読み込んでも同じ 2 行を印字するか確かめる。

        プリンタが動いている間（e500_printer_status の bit1）は 128 サイクルごとに保存し、どれも保存できること、
        96 回目に保存した状態から再開して同じ行が印字されることを確かめる。

        Args:
            disk (str | None): CE-140F のフォルダ。None なら CE-140F をつながない。
        """
        e = Emulator(disk=disk)
        try:
            for name in ('e500_save', 'e500_load'):
                getattr(e.lib, name).argtypes = [c.c_void_p, c.c_void_p, c.c_int]
                getattr(e.lib, name).restype = c.c_int
            e.lib.e500_printer_status.argtypes = [c.c_void_p]
            e.lib.e500_printer_status.restype = c.c_int
            e.lib.e500_state_size.restype = c.c_int
            state = (c.c_ubyte * e.lib.e500_state_size())()
            midline = (c.c_ubyte * len(state))()
            # Two lines, so that the second one's device code comes while sampling.
            line = b'ABCDEFGHIJKLMNOPQRSTUVWX\nYZ0123456789\n'
            e.boot()
            e.type('LPRINT "' + line.replace(b'\n', b'').decode() + '"', enter=False)
            press_enter(e)
            # Status bit 1 is the printer busy on the bus: a code or a line.
            # Fine steps, so that some land on the bits of the device codes too.
            busy = saved = 0
            for _ in range(32000):
                e.run(128)
                if e.lib.e500_printer_status(e.m) & 2:
                    busy += 1
                    saved += e.lib.e500_save(e.m, state, len(state))
                    if busy == 96:
                        c.memmove(midline, state, len(state))
            self.assertGreater(busy, 96)
            self.assertEqual(saved, busy)
            self.assertEqual(e.printed(), line)
            self.assertEqual(e.lib.e500_load(e.m, midline, len(midline)), 1)
            e.run(4096000)
            # Against a printer that had forgotten its place, the ROM would end the
            # line in a printer error with nothing printed.
            self.assertEqual(e.printed(), line)
        finally:
            e.close()

    # CE-140F をつないで BEEP が鳴っている間も、状態を保存できる（e500_can_save が 0 にならない）。
    def test_beep_does_not_hold_off_saves(self):
        # Every high half of a tone looks like the start of a device code to the
        # CE-140F; with a disk on the bus, saving must stay possible.
        with tempfile.TemporaryDirectory(prefix='pce500-disk-test-') as folder:
            e = Emulator(disk=folder)
            try:
                e.lib.e500_can_save.argtypes = [c.c_void_p]
                e.lib.e500_can_save.restype = c.c_int
                e.boot()
                e.type('BEEP 5', enter=False)
                press_enter(e)
                e.capture = []
                refused = 0
                for _ in range(2000):
                    e.run(512)
                    refused += e.lib.e500_can_save(e.m) == 0
                self.assertGreater(len(set(e.capture)), 1)
                self.assertEqual(refused, 0)
            finally:
                e.close()

    # CE-140F がないときの SAVE "X:" は、CE-126P の有無にかかわらず同じ画面、同じ時点で失敗する。
    def test_ce126p_does_not_stand_in_for_a_missing_ce140f(self):
        # The printer handshakes the bits of every device code, the CE-140F's 41h
        # included. With no disk the ROM must still fail X: access the same way,
        # at the same moment, as with nothing on the bus.
        results = []
        for connected in (0, 1):
            e = Emulator()
            try:
                e.lib.e500_printer_connect(e.m, connected)
                e.boot()
                e.key('BASIC')
                e.run()
                e.type('10 PRINT 1')
                e.key('BASIC')
                e.run()
                e.type('SAVE "X:A.BAS"', enter=False)
                press_enter(e)
                start = e.lib.e500_cycles(e.m)
                last = e.pixels()
                changed = 0
                for _ in range(100):
                    e.run(51200)
                    pixels = e.pixels()
                    if pixels != last:
                        changed = e.lib.e500_cycles(e.m) - start
                        last = pixels
                e.screenshot(f'ce126p-{connected}-no-ce140f.png')
                results.append((last, changed, e.printed()))
            finally:
                e.close()
        self.assertGreater(results[0][1], 0)
        self.assertEqual(results[0][0], results[1][0])
        self.assertLess(abs(results[0][1] - results[1][1]), 51200 * 2)
        self.assertEqual(results[1][2], b'')

    # CE-126P を外したときの LPRINT は、CE-140F の有無にかかわらず同じ画面、同じ時点で読み飛ばされる。
    def test_ce140f_does_not_stand_in_for_a_missing_ce126p(self):
        # The other way round: the disk stays silent through a code whose first
        # bit is 0, the printer's 20h, so with the printer unplugged the ROM passes
        # LPRINT over at the same moment, whether a disk is on the bus or not.
        # Answering it, the ROM went on to wait out the data phase, and PF1 at
        # power-on took long enough to swallow the keys typed after it.
        # プリンタを外した LPRINT は、ディスクの有無にかかわらず同じ時点で読み飛ばされる。
        results = []
        with tempfile.TemporaryDirectory(prefix='pce500-disk-test-') as folder:
            for disk in (None, folder):
                e = Emulator(disk=disk)
                try:
                    e.lib.e500_printer_connect(e.m, 0)
                    e.boot()
                    e.type('LPRINT "A"', enter=False)
                    row, bit = KEYS['ENTER']
                    # Timed from the press: with nothing on the bus it is over
                    # while ENTER is still down.
                    start = e.lib.e500_cycles(e.m)
                    last = e.pixels()
                    changed = 0
                    e.lib.e500_key(e.m, row, bit, 1)
                    for i in range(1250):
                        if i == 37:
                            e.lib.e500_key(e.m, row, bit, 0)
                        e.run(4096)
                        pixels = e.pixels()
                        if pixels != last:
                            changed = e.lib.e500_cycles(e.m) - start
                            last = pixels
                    e.screenshot(f'ce126p-missing-{"with" if disk else "no"}-ce140f.png')
                    results.append((last, changed))
                finally:
                    e.close()
        self.assertGreater(results[0][1], 0)
        self.assertEqual(results[0][0], results[1][0])
        self.assertLess(abs(results[0][1] - results[1][1]), 4096 * 2)


if __name__ == '__main__':
    unittest.main(verbosity=2)
