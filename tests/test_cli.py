"""コマンドライン（pokecom-e500）と MCP サーバーのテスト。src/cli をビルドしたものを使う。

使うのは src/cli/bin/Release/net10.0 の pokecom-e500（環境変数 POKECOM_CLI があればそのパス）と、
app/rom の ROM（PC-E500(7.2).ROM があればそれ、なければ最初のもの）。
実行：py tests/test_cli.py
"""

import base64, json, os, pathlib, shutil, subprocess, tempfile, unittest, wave

ROOT = pathlib.Path(__file__).resolve().parents[1]
EXE = pathlib.Path(
    os.environ.get('POKECOM_CLI')
    or ROOT / 'src/cli/bin/Release/net10.0' / ('pokecom-e500.exe' if os.name == 'nt' else 'pokecom-e500')
)
# The image sizes taken: a 256KB main ROM, the same with its 16-byte SAVEM header, and a 384KB set.
# 試すイメージの大きさ：256KB の本体 ROM、16 バイトの SAVEM ヘッダー付きのもの、384KB の組。
ROM_SIZES = (256 * 1024, 256 * 1024 + 16, 384 * 1024)
ROMS = sorted(
    path
    for path in (ROOT / 'app/rom').iterdir()
    if path.suffix.lower() in ('.rom', '.bin') and path.stat().st_size in ROM_SIZES
)
ROM = next((path for path in ROMS if path.name == 'PC-E500(7.2).ROM'), ROMS[0] if ROMS else None)
PNG = b'\x89PNG\r\n\x1a\n'


def cli(*args, text=None, rom=ROM):
    """Runs pokecom-e500; returns (exit code, output, errors).

    pokecom-e500 を 1 回実行する。help・version 以外のコマンドには --rom を、どのコマンドにも --lang en を付ける。

    Args:
        *args (str): コマンドと引数（'exec', 'PRINT 1' など）。
        text (str | None): 標準入力に渡す文字列。None なら何も渡さない。
        rom (Path | str | None): --rom に渡す ROM。None なら --rom を付けない。

    Returns:
        tuple[int, str, str]: 終了コード、標準出力、標準エラー出力（UTF-8 で読んだもの）。

    Raises:
        subprocess.TimeoutExpired: 120 秒で終わらなかったとき。
    """
    extra = ['--rom', str(rom)] if rom and args and args[0] not in ('help', 'version') else []
    result = subprocess.run(
        [str(EXE), *args, *extra, '--lang', 'en'], input=text, capture_output=True, encoding='utf-8', timeout=120
    )
    return result.returncode, result.stdout, result.stderr


def saved_bin(address, data):
    """A BIN with the SAVE M header.

    SAVE M の 16 バイトのヘッダー（実行アドレスなしの FF FF FF）を付けた BIN を作る。

    Args:
        address (int): 開始アドレス（24 ビット）。
        data (bytes): 中身。

    Returns:
        bytes: ヘッダーと中身。
    """
    return (
        bytes([0xFF, 0, 6, 1, 0x10])
        + len(data).to_bytes(3, 'little')
        + address.to_bytes(3, 'little')
        + bytes([0xFF, 0xFF, 0xFF, 0, 0x0F])
        + data
    )


class Folder(unittest.TestCase):
    """テストごとに新しい一時フォルダ（self.dir）を使うテストの土台。フォルダはテストの後で消す。"""

    def setUp(self):
        """一時フォルダを作り、self.dir に入れる。"""
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.dir = pathlib.Path(temp.name)

    def path(self, name):
        """一時フォルダの中のファイルのパス。

        Args:
            name (str): ファイル名。

        Returns:
            str: self.dir / name の文字列。
        """
        return str(self.dir / name)

    def script(self, text, *args, code=0, rom=ROM):
        """script - でスクリプトを標準入力から実行し、終了コードを確かめる。

        Args:
            text (str): スクリプト（1 行 1 コマンド）。
            *args (str): script に付けるオプション（'--disk', フォルダ など）。
            code (int): 期待する終了コード。違えばテストの失敗。
            rom (Path | str | None): --rom に渡す ROM。

        Returns:
            str: code が 0 なら標準出力、それ以外なら標準エラー出力。
        """
        got, out, err = cli('script', '-', *args, text=text, rom=rom)
        self.assertEqual(got, code, out + err)
        return out if code == 0 else err


class WhereTheRomIs(Folder):
    """--rom を付けないときに選ばれる ROM。"""

    def test_first_folder_then_newest_version(self):
        """The first folder with a ROM wins, and in it the newest PC-E500, by number."""
        folders = [self.dir / 'now' / 'rom', self.dir / 'data' / 'PockeComE500' / 'rom']
        env = {name: value for name, value in os.environ.items() if name != 'POKECOM_E500_ROM'}
        env['LOCALAPPDATA'] = env['XDG_DATA_HOME'] = str(self.dir / 'data')

        def chosen():
            """--rom なしで info を実行し、選ばれた ROM の行（'ROM:' で始まる行）を返す。"""
            result = subprocess.run(
                [str(EXE), 'info', '--lang', 'en'],
                cwd=folders[0].parent,
                env=env,
                capture_output=True,
                encoding='utf-8',
                timeout=120,
            )
            return next(line for line in result.stdout.splitlines() if line.startswith('ROM:'))

        def put(folder, *names):
            """folder を作り、テストの ROM を names の名前で写す。"""
            folder.mkdir(parents=True, exist_ok=True)
            for name in names:
                shutil.copy(ROM, folder / name)

        put(folders[0], 'small.txt', 'PC-E500(7.2).ROM', 'PC-E500(10.1).ROM', 'PC-E500.ROM', 'A.ROM')
        (folders[0] / 'PC-E500(99.9).ROM').write_bytes(b'not a ROM')
        put(folders[1], 'PC-E500(12.0).ROM')
        self.assertIn('PC-E500(10.1).ROM', chosen())
        for file in folders[0].iterdir():
            if file.name != 'PC-E500.ROM':
                file.unlink()
        self.assertIn('PC-E500.ROM', chosen())


class BinCall(Folder):
    """BIN を読み込むときの CALL する番地（ヘッダーの実行アドレス、推定、--call）と、ROM の種類の判定。"""

    # MV A,5Ah / MV [BF810h],A / RC / RETF, at BF800h.
    CODE = bytes([0x08, 0x5A, 0xA8, 0x10, 0xF8, 0x0B, 0x9F, 0x07])

    def write(self, name, run=None):
        """CODE を BF800h に置く BIN を一時フォルダに書く。

        Args:
            name (str): ファイル名。
            run (int | None): ヘッダーに書く実行アドレス。None なら実行アドレスなし（FF FF FF）。

        Returns:
            str: 書いたファイルのパス。
        """
        data = saved_bin(0xBF800, self.CODE)
        # Bytes 11-13 of the header hold the run address.
        # ヘッダーの 11〜13 バイト目が実行アドレス。
        if run is not None:
            data = data[:11] + run.to_bytes(3, 'little') + data[14:]
        pathlib.Path(self.path(name)).write_bytes(data)
        return self.path(name)

    def test_load_says_where_and_run_calls(self):
        """load says where to CALL a BIN; run CALLs it at the run address in the header, or at --call, and else only loads it."""
        with_run, without = self.write('run.bin', 0xBF800), self.write('norun.bin')
        got, out, err = cli('load', with_run)
        self.assertEqual(got, 0, out + err)
        self.assertIn('CALL &HBF800 (the run address in the file)', out)
        got, out, err = cli('load', without)
        self.assertIn('the address to CALL looks like BF800h', out)
        self.assertIn('BF810: 5A', self.script(f'run "{with_run}"\nmemory BF810 1\n'))
        out = self.script(f'run "{without}"\nmemory BF810 1\n')
        self.assertNotIn('BF810: 5A', out)
        self.assertIn('To run it, give call', out)
        self.assertIn('BF810: 5A', self.script(f'run "{without}" --call BF800\nmemory BF810 1\n'))

    def test_pc_g800_rom_is_named(self):
        """A ROM of the PC-G800 series is told apart from a wrong size."""
        for size in (131136, 262208, 294976, 360448, 360512):
            pathlib.Path(self.path('g.rom')).write_bytes(bytes(size))
            got, out, err = cli('info', rom=self.path('g.rom'))
            self.assertNotEqual(got, 0)
            self.assertIn('PC-G800 series', out + err)


class Manual(unittest.TestCase):
    """docs のマニュアル（17_CLI_REFERENCE.md）が、コマンドのヘルプと合っているか。"""

    def test_reference_holds_every_command(self):
        """The manual's command reference has every command, with every argument, in both languages."""
        overview = cli('help')[1].split('Commands')[1].split('On one machine')[0]
        names = [line.split()[0] for line in overview.splitlines()[1:] if line.startswith('  ')]
        names = sorted({*names, 'start', 'key-down', 'key-up', 'script', 'mcp', 'help', 'version'})
        self.assertGreater(len(names), 36)
        for folder in ('manual', 'manual_en'):
            text = (ROOT / 'docs' / folder / '17_CLI_REFERENCE.md').read_text(encoding='utf-8')
            parts = {part.splitlines()[0]: part for part in text.split('### ')[1:]}
            for name in names:
                with self.subTest(folder=folder, command=name):
                    if name in ('script', 'mcp', 'help', 'version'):
                        self.assertIn(f'| `{name}', text)
                        continue
                    out = cli('help', name)[1].splitlines()
                    self.assertIn(out[0].strip(), parts[name])
                    for line in out[3:]:
                        if line.startswith('  '):
                            self.assertIn(f'| `{line.split()[0]}` |', parts[name])


class CommandLine(Folder):
    """1 回ずつ実行するコマンド（exec・run・type など）と、その終了コード・エラー・ヘルプ。"""

    # exec で 1 行を実行し、答え（408）を出力する。
    def test_exec(self):
        code, out, err = cli('exec', 'PRINT 12*34')
        self.assertEqual((code, out.split()[-2], err), (0, '408', ''))

    # run - で標準入力のプログラム（CRLF・空行を含む）を実行し、PRINT と LPRINT の出力を分けて出す。
    def test_run_with_print_lprint_and_blank_lines(self):
        code, out, _ = cli('run', '-', text='10 FOR I=1 TO 3\r\n20 PRINT I*I\n\n30 LPRINT "N=";I\n40 NEXT I\n')
        self.assertEqual(code, 0)
        self.assertEqual(out.split('Printed:')[0].split()[:3], ['1', '4', '9'])
        self.assertEqual(out.split('Printed:\n')[1].split('\n')[:3], ['N= 1', 'N= 2', 'N= 3'])

    # プログラムの中の記号と半角カナが、そのまま表示される。
    def test_run_signs_and_kana(self):
        # Through LOAD, so the characters are the machine's codes and not keys.
        code, out, _ = cli('run', '-', text='10 PRINT "a!#$%&\'()<>?@[]^_{}ｱｲｳ"\n')
        self.assertEqual(code, 0)
        self.assertIn('a!#$%&\'()<>?@[]^_{}ｱｲｳ', out)

    # type でキーから打った記号がすべて画面に出る。
    def test_type_every_sign(self):
        signs = '!"#$%&\'()*+,-./:;<=>?@[]^_{}~'
        code, out, _ = cli('type', signs)
        self.assertEqual(code, 0)
        self.assertIn(signs, out)

    # --program でプログラムを、--input で INPUT への答えを渡せる（\n で改行）。
    def test_run_with_input_and_program_text(self):
        code, out, _ = cli('run', '--program', '10 INPUT "NAME";A$\\n20 PRINT "HI ";A$', '--input', 'BOB\\n')
        self.assertEqual(code, 0)
        self.assertIn('HI BOB', out)

    # --seconds の間に終わらないプログラムは、終了コード 3 で止める。
    def test_not_ended(self):
        code, _, err = cli('run', '-', '--seconds', '2', text='10 GOTO 10\n')
        self.assertEqual(code, 3)
        self.assertIn('did not end', err)

    # BASIC のエラーは終了コード 4 で、メッセージと行番号を出す。プログラムが表示したエラーと同じ文字や、
    # ON ERROR で処理したエラーは、エラーにしない。
    def test_basic_errors_have_a_code(self):
        for text, word in [
            ('10 GOTO 99\n', 'Undefined line in 10'),
            ('10 A=1/0\n', 'Division by Zero in 10'),
            ('10 NEXT I\n', 'NEXT without FOR in 10'),
            ('10 PRINT "Syntax error"\n20 GOTO 20.5E9\n', ' in 20'),
        ]:
            code, out, err = cli('run', '-', text=text)
            self.assertEqual(code, 4, out + err)
            self.assertIn(word, err)
        code, _, err = cli('exec', 'PRIMT 5')
        self.assertEqual(code, 4)
        self.assertIn('Syntax error', err)
        # A long message goes on over a second line.
        for rom in ROMS:
            if rom.stem.startswith('PC-E650'):
                code, _, err = cli('run', '-', rom=rom, text='10 GOSUB 10\n')
                self.assertEqual(
                    (code, 'GOSUB,FOR,REPEAT,WHILE or SWITCH nesting exceeded in 10' in err), (4, True), err
                )
        # The same words printed by a program are not an error, nor is a value or an assignment.
        self.assertEqual(cli('run', '-', text='10 PRINT "Syntax error"\n')[0], 0)
        self.assertEqual(cli('exec', 'A=2')[0], 0)
        # One the program handles itself is none.
        self.assertEqual(
            cli('run', '-', text='10 ON ERROR GOTO 100\n20 A=1/0\n30 END\n100 PRINT "OK"\n110 END\n')[0], 0
        )

    # 行番号のない行、空のプログラム、本体にない文字は、終了コード 1 で断る。
    def test_bad_programs(self):
        for text, word in [('PRINT 1\n', 'no line number'), ('', 'empty'), ('10 PRINT "漢"\n', 'does not have')]:
            code, _, err = cli('run', '-', text=text)
            self.assertEqual(code, 1, text)
            self.assertIn(word, err)

    # 使い方の誤りは終了コード 1 か 2 で、スタックトレースを出さない。ヘルプにはすべてのコマンドがある。
    def test_usage(self):
        for args in [
            ('fly',),
            ('run',),
            ('exec',),
            ('exec', 'A', 'B'),
            ('exec', 'PRINT 1', '--speed', '3'),
            ('wait', 'long'),
            ('exec', 'A', '--png'),
            ('key-down', 'A'),
            ('start',),
            ('run', 'a.bas', '--program', '10 A=1'),
            (),
        ]:
            code, out, err = cli(*args)
            self.assertIn(code, (1, 2), args)
            self.assertNotIn('   at ', err)
        self.assertEqual(cli('fly')[0], 2)
        self.assertEqual(cli('exec')[0], 2)
        for args in [('help',), ('help', 'run'), ('run', '--help'), ('version',)]:
            self.assertEqual(cli(*args)[0], 0, args)
        for args in [
            ('exec', 'PRINT 1', '--ram', '33'),
            ('type', '漢'),
            ('run', 'no-such.bas'),
            ('key', 'NOKEY'),
            ('exec', 'A=1', '--card', 'no-such.ram'),
            ('load-state', 'x.txt'),
        ]:
            code, _, err = cli(*args)
            self.assertEqual(code, 1, args)
            self.assertTrue(err.strip())
            self.assertNotIn('   at ', err)
        self.assertEqual(cli('exec', 'PRINT 1', rom='no-such.rom')[0], 1)
        # Every command is in the help, and has its own.
        overview = cli('help')[1]
        for name in [
            'run',
            'load',
            'program',
            'exec',
            'reserve',
            'type',
            'key',
            'wait-text',
            'screen',
            'record',
            'printed',
            'drive-get',
            'card-create',
            'registers',
            'memory',
            'poke-imem',
            'ram-map',
            'save-bin',
            'script',
            'mcp',
        ]:
            self.assertIn('  ' + name, overview)

    # --json で、終了コード・画面の文字・表示シンボルを JSON で出す。
    def test_json(self):
        code, out, _ = cli('exec', 'PRINT 6*7', '--json')
        answer = json.loads(out)
        self.assertEqual((code, answer['code']), (0, 0))
        self.assertIn('42', ' '.join(answer['screen']).split())
        self.assertIn('RUN', answer['symbols'])

    # --state のファイルで、変数とプログラムが次の実行に続く。--png で 960×128 の画面の PNG を書く。
    def test_state_goes_on(self):
        state, png = self.path('s.e500state'), self.dir / 's.png'
        self.assertEqual(cli('exec', 'A=77', '--state', state)[0], 0)
        code, out, _ = cli('exec', 'PRINT A+1', '--state', state)
        self.assertEqual((code, out.split()[-2]), (0, '78'))
        cli('key', 'BASIC', '--state', state)
        self.assertEqual(cli('type', '10 PRINT 5\\n', '--state', state)[0], 0)
        cli('key', 'BASIC', '--state', state)
        code, out, _ = cli('type', 'RUN\\n', '--state', state, '--png', str(png))
        self.assertIn('5', out.split())
        data = png.read_bytes()
        # The width and height of a PNG are in its IHDR chunk, at bytes 16 and 20.
        # PNG の幅と高さは IHDR チャンクの 16・20 バイト目にある。
        width, height = int.from_bytes(data[16:20], 'big'), int.from_bytes(data[20:24], 'big')
        self.assertEqual((data[:8], width, height), (PNG, 960, 128))
        try:
            from PIL import Image
        except ImportError:
            return
        counts = dict((colour, count) for count, colour in Image.open(png).convert('RGB').getcolors())
        self.assertGreater(counts[(53, 75, 48)], 100)

    # app/rom のすべての ROM で、32KB と 256KB の RAM でプログラムを実行でき、エラー、機械語エリア、オールリセットも働く。
    def test_every_rom_and_ram(self):
        for rom in ROMS:
            for ram in ('32', '256'):
                with self.subTest(rom=rom.name, ram=ram):
                    code, out, err = cli('run', '-', '--ram', ram, rom=rom, text='10 A=6\n20 PRINT A*7\n')
                    self.assertEqual((code, '42' in out.split()), (0, True), out + err)
            with self.subTest(rom=rom.name, what='error'):
                self.assertEqual(cli('run', '-', rom=rom, text='10 GOTO 99\n')[0], 4)
            with self.subTest(rom=rom.name, what='program, machine code, all reset'):
                out = self.script(
                    'load --program "10 PRINT 5"\nprogram\nreserve 1000\ninfo\nprogram\n'
                    'exec "A=9"\nreset\nkey BASIC\nexec "PRINT A"\nall-reset yes\ninfo\n',
                    rom=rom,
                )
                self.assertEqual(out.count('10 PRINT 5\n'), 2, out)
                self.assertIn('BEC00-BFBFF', out)


class Scripts(Folder):
    """script で 1 台の本体に続けて送るコマンド。"""

    # スクリプトのコメント・空行・引用符、知らないコマンドの行番号、閉じていない引用符のエラー、BASIC のエラーでの打ち切り。
    def test_words_and_comments(self):
        out = self.script('# a comment\n\nexec "PRINT 1+1"   # another\n  wait 0.5\n')
        self.assertIn('2', out.split())
        self.assertIn('HI', self.script('exec "PRINT ""HI"""\n').split())
        self.assertIn('Line 2', self.script('wait 0.1\nfly\n', code=1))
        self.assertIn('not closed', self.script('type "AB\n', code=1))
        # A BASIC error ends it with its code, and nothing after it is done.
        failing = f'exec "PRIMT 5"\ncard-create "{self.path("c.ram")}" 8\n'
        self.assertIn('Syntax error', self.script(failing, code=4))
        self.assertFalse((self.dir / 'c.ram').exists())

    # key-down で押したままのキーを INKEY$ が読み、wait-text が画面の文字を待つ（来なければ終了コード 3）。
    def test_keys_held_and_text_awaited(self):
        program = (
            "10 A$=INKEY$:IF A$=CHR$ 0 OR A$=CHR$ 13 THEN 10"
            + chr(10)
            + "20 IF A$<>CHR$ 90 THEN 10"
            + chr(10)
            + "30 PRINT CHR$ 75;A$"
            + chr(10)
        )
        out = self.script(
            f'load "{self.save("k.bas", program)}"\ntype "RUN\\n"\nkey-down Z\nwait-text KZ --seconds 10\nkey-up\n'
        )
        self.assertIn('KZ', out)
        self.assertIn('did not come up', self.script('wait-text NEVER --seconds 1\n', code=3))

    def save(self, name, text):
        """text を UTF-8 で一時フォルダの name に書く。

        Args:
            name (str): ファイル名。
            text (str): 中身。

        Returns:
            str: 書いたファイルのパス。
        """
        (self.dir / name).write_text(text, encoding='utf-8')
        return self.path(name)

    # プログラムの読み込み、テキストと本体の形式（--saved）での書き出し、本体の形式からの読み込み。
    def test_program_in_and_out(self):
        bas, out_text, out_saved = self.path('a.bas'), self.dir / 'o.txt', self.dir / 'o.bas'
        (self.dir / 'a.bas').write_text('10 REM ｶﾅ ¥\n20 PRINT "HELLO"\n', encoding='utf-8')
        out = self.script(
            f'load "{bas}"\nexec "Z=3"\nprogram\nprogram --to "{out_text}"\n'
            f'program --saved --to "{out_saved}"\nexec "PRINT Z"\n'
        )
        self.assertIn('20 PRINT "HELLO"', out)
        self.assertIn('3', out.split())
        self.assertIn('ｶﾅ', out_text.read_text(encoding='utf-8'))
        self.assertEqual(out_saved.read_bytes()[0], 0xFF)
        # The machine's own form goes straight into RAM and is the same program.
        out = self.script(f'run "{out_saved}"\nprogram\n')
        self.assertIn('HELLO', out.split('\n'))
        self.assertIn('20 PRINT "HELLO"', out)
        self.assertIn('no program', self.script('program\n'))

    # PASS を付けたプログラムは取り出せないと知らせ、--to のファイルを書き換えない。プログラムがないときも書き換えない。
    def test_program_not_read(self):
        kept = self.dir / 'kept.bas'
        kept.write_text('MY COPY\n', encoding='utf-8')
        locked = 'load --program "10 PRINT 6*7"\nexec "PASS ""ABC"""\n'
        for saved in ('', ' --saved'):
            self.assertIn('Invisible program', self.script(f'{locked}program{saved} --to "{kept}"\n', code=1))
            self.assertIn('no program', self.script(f'program{saved} --to "{kept}"\n'))
        self.assertEqual(kept.read_text(encoding='utf-8'), 'MY COPY\n')

    # BASIC のテキストの文字コード：UTF-8、Shift_JIS、両方に読めるもの、本体にない文字、テキストでない中身。
    def test_program_encodings(self):
        for data, note in (
            ('\ufeff10 REM ﾊﾛｰ\n\n20 PRINT 1\n'.encode('utf-8'), False),
            ('10 REM ﾊﾛｰ\r20 PRINT 1\r\x1a30 X'.encode('cp932'), False),
            ('10 REM ﾃｷ\n20 PRINT 1\n'.encode('cp932'), True),
        ):
            (self.dir / 'e.bas').write_bytes(data)
            out = self.script(f'load "{self.path("e.bas")}"\nprogram\n')
            self.assertIn('10 REM ' + ('ﾃｷ' if note else 'ﾊﾛｰ'), out)
            self.assertIn('20 PRINT 1', out)
            self.assertNotIn('30 ', out)
            self.assertEqual('read as Shift_JIS' in out, note)
        for data, why in (
            ('10 PRINT 1\n20 REM é漢\n'.encode('utf-8'), 'Line 2 has é'),
            (b'10 REM \x00\n', 'not text'),
            (b'PRINT 1\n', 'no line number'),
        ):
            (self.dir / 'e.bas').write_bytes(data)
            self.assertIn(why, self.script(f'load "{self.path("e.bas")}"\n', code=1))

    # 長いテキストは分けて変換してつなぐ。1 回の LOAD と同じになり、順でない行は ROM が並べ、エラーはいちばん前のものが出る。
    def test_long_program(self):
        lines = [f'{n} A{n}=A+{n}:PRINT "{n}":GOTO {n + 1}' if n % 3 else f'{n} A=1' for n in range(1, 601)]
        def load(text, code=0):
            (self.dir / 'l.bas').write_text('\n'.join(text) + '\n', encoding='utf-8')
            return self.script(f'load "{self.path("l.bas")}"\nprogram --to "{self.path("back.bas")}"\n', code=code)
        load(lines)
        whole = (self.dir / 'back.bas').read_text(encoding='utf-8').split('\n')
        self.assertEqual([l.replace(' ', '') for l in whole if l], [l.replace(' ', '') for l in lines])
        load(lines[300:] + lines[:300])
        self.assertEqual((self.dir / 'back.bas').read_text(encoding='utf-8').split('\n'), whole)
        bad = lines[:]
        bad[200] = '201 A="' + 'X' * 300
        self.assertIn('overflow', load(bad, code=1))

    # Intel HEX：64KB の境をまたぐ書き出し、読み戻し（離れた塊の間は変えない）、実行アドレス、壊れたもの。
    def test_intel_hex(self):
        out_hex, code = self.dir / 'm.hex', bytes([0x08, 0x05, 0xA8, 0x00, 0xE1, 0x0B, 0x07])
        self.script(
            f'poke AFFF8 "{" ".join(f"{i:02X}" for i in range(20))}"\nsave-bin "{out_hex}" AFFF8 14\n', '--ram', '128'
        )
        lines = out_hex.read_text().split()
        self.assertEqual(
            [line[:9] for line in lines], [':02000004', ':08FFF800', ':02000004', ':0C000000', ':00000001']
        )
        out = self.script(f'load-bin "{out_hex}"\nmemory AFFF8 16\n', '--ram', '128')
        self.assertIn('AFFF8: ' + ' '.join(f'{i:02X}' for i in range(16)), out)

        def record(at, kind, data):
            body = bytes([len(data), at >> 8, at & 255, kind]) + data
            return ':' + (body + bytes([-sum(body) & 255])).hex() + '\r'

        high = record(0, 4, b'\x00\x0b')
        out_hex.write_text(
            high + record(0xE000, 0, code) + record(0xE010, 0, b'\x77') + record(0, 5, b'\x00\x0b\xe0\x00') + record(0, 1, b'')
        )
        out = self.script(f'reserve 1C00\npoke BE008 55\nrun "{out_hex}"\nmemory BE100 1\nmemory BE008 9\n')
        self.assertIn('Ran it with CALL &HBE000', out)
        self.assertIn('BE100: 05', out)
        self.assertRegex(out, r'BE008: 55 (?!77).* 77\n')
        out_hex.write_text(':0100000001FF\n')
        self.assertIn('checksum', self.script(f'load-bin "{out_hex}"\n', code=1))

    # 機械語の BIN の読み込み（機械語エリアの確保、使用中や RAM のない番地の拒否）、load-bin と save-bin。
    def test_machine_code(self):
        # MV A,5 / MV [BE100],A / RETF at BE000.
        code = bytes([0x08, 0x05, 0xA8, 0x00, 0xE1, 0x0B, 0x07])
        (self.dir / 'm.bin').write_bytes(saved_bin(0xBE000, code))
        out = self.script(
            f'load "{self.path("m.bin")}"\ninfo\nexec "CALL &HBE000"\nmemory BE100 1\nram-map\nreserve 0\ninfo\n'
        )
        self.assertIn('Reserved the machine-code area and wrote BE000-BE006', out)
        self.assertIn('BE000-BFBFF (1C00h bytes)', out)
        self.assertIn('BE100: 05', out)
        self.assertIn('Machine code', out)
        self.assertIn('Machine-code area: none', out)
        # Not over what is in use, and not where there is no RAM; by its address it goes all the same.
        (self.dir / 'u.bin').write_bytes(saved_bin(0xB8020, code))
        self.assertIn('parts in use', self.script(f'load "{self.path("u.bin")}" --no-reserve\n', code=1))
        (self.dir / 'n.bin').write_bytes(saved_bin(0xA0000, code))
        self.assertIn('not in this machine', self.script(f'load "{self.path("n.bin")}"\n', code=1))
        (self.dir / 'raw.bin').write_bytes(b'\x01\x02\x03')
        self.assertIn('needs an address', self.script(f'load "{self.path("raw.bin")}"\n', code=1))
        out = self.script(
            f'load-bin "{self.path("raw.bin")}" BD000\nmemory bd000 3\n'
            f'save-bin "{self.path("s.bin")}" BD000 3 --header\n'
            f'save-bin "{self.path("t.bin")}" &HBD000 3\n'
        )
        self.assertIn('BD000: 01 02 03', out)
        self.assertEqual((self.dir / 's.bin').read_bytes(), saved_bin(0xBD000, b'\x01\x02\x03'))
        self.assertEqual((self.dir / 't.bin').read_bytes(), b'\x01\x02\x03')
        # A machine of 256KB has it.
        self.script(f'load "{self.path("n.bin")}"\nmemory A0000 7\n', '--ram', '256')

    # レジスタ・内部メモリ・メモリの表示と書き換え、RAM の配置。ROM や範囲外への書き込みは断る。
    def test_debugger(self):
        out = self.script(
            'registers\nset-register X 12345\nregisters\nimem\npoke-imem 10 AB CD\n'.replace('AB CD', '"AB CD"')
            + 'imem\npoke BD000 "12 34"\nmemory BD000 2\nram-map\n'
        )
        self.assertIn('X=12345', out)
        self.assertIn('10: AB CD', out)
        self.assertIn('BD000: 12 34', out)
        self.assertIn('Free', out)
        for bad in [
            'poke F0000 00',
            'poke BD000 1',
            'poke-imem EE "00 00"',
            'set-register PC 1',
            'memory 100000',
            'memory BD000 5000',
            'memory XYZ',
        ]:
            self.script(bad + '\n', code=1)

    # CE-140F のフォルダとのファイルのやりとり、本体からの保存、書き込み禁止、外したとき。
    def test_drive(self):
        (self.dir / 'in.dat').write_bytes(b'12345')
        drive = self.dir / 'drive'
        drive.mkdir()
        out = self.script(
            f'drive-files\ndrive-put "{self.path("in.dat")}" DATA.TXT\ndrive-files\n'
            f'load --program "10 PRINT 1"\ndrive-files\ndrive-get DATA.TXT "{self.path("back.dat")}"\ndrive-trace\n',
            '--disk',
            str(drive),
        )
        self.assertIn('(no files)', out)
        self.assertEqual((self.dir / 'back.dat').read_bytes(), b'12345')
        # Loading a program leaves nothing in a folder of the user's.
        self.assertEqual(sorted(path.name for path in drive.iterdir()), ['DATA.TXT'])
        for bad in ['drive-get NONE.TXT x', 'drive-get ../in.dat x', f'drive-put "{self.path("none")}"']:
            self.script(bad + '\n', '--disk', str(drive), code=1)
        # The machine saves to it, and not when it is protected or away.
        (self.dir / 'p.bas').write_text(
            '10 OPEN "X:OUT.DAT" FOR OUTPUT AS #2\n20 PRINT #2,"HI"\n30 CLOSE #2\n', encoding='utf-8'
        )
        self.script(f'run "{self.path("p.bas")}"\n', '--disk', str(drive))
        self.assertEqual((drive / 'OUT.DAT').read_bytes(), b'HI\r\n')
        (drive / 'OUT.DAT').unlink()
        self.assertIn(
            'File write protected in 10',
            self.script(f'run "{self.path("p.bas")}"\n', '--disk', str(drive), '--disk-read-only', code=4),
        )
        self.assertFalse((drive / 'OUT.DAT').exists())
        self.assertIn('not connected', self.script('configure --disk none\ninfo\n'))
        self.script('configure --disk none\ndrive-files\n', code=1)
        self.script('configure --disk none\nload --program "10 A=1"\nprogram\n')

    def test_serial(self):
        """The 15-pin serial port: PRINT #1 reaches the PC, a program from the PC goes in with LOAD "COM:"."""
        out = self.script(
            'sio-received\n'
            'exec "OPEN ""COM:"":PRINT #1,""HI"";CHR$(182);CHR$(92):CLOSE"\n'
            'sio-received\n'
            'exec "OPEN ""COM:"":PRINT #1,""HI"":CLOSE"\n'
            'sio-received --hex\n'
        )
        self.assertIn('(nothing received)', out)
        self.assertIn('HIｶ¥', out)
        self.assertIn('0000: 48 49 0D 1A', out)
        # 120 lines, far more than the machine's 10-character buffer: it takes them as RR allows.
        lines = [f'{10 * i} A$="LINE {i:03d} ABCDEFGHIJKLMNOPQRSTUVWXYZ":B={i}' for i in range(1, 121)]
        (self.dir / 'p.bas').write_text('\n'.join(lines) + '\n', encoding='utf-8')
        self.script(
            f'exec "OPEN ""COM:9600,N,8,1,A,C,&H1A,N,N"":CLOSE"\nsio-send "{self.path("p.bas")}"\n'
            f'exec "LOAD ""COM:""" --seconds 60\nprogram --to "{self.path("back.bas")}"\n'
        )
        self.assertEqual((self.dir / 'back.bas').read_text(encoding='utf-8').split(), ' '.join(lines).split())
        # Seven bits with shift: codes from 80h go in SO and SI, both ways.
        # Unplugged, PRINT #1 waits for CS as on the real machine (BREAK would end it).
        self.script('exec "OPEN ""COM:"":PRINT #1,""A"":CLOSE" --seconds 2\n', code=3)
        out = self.script(
            'sio-received\n'
            'exec "OPEN ""COM:1200,N,7,1,A,C,&H1A,N,S"":PRINT #1,""A"";CHR$(200):CLOSE"\n'
            'sio-received --hex\n'
            'sio-send --text "ｱｲ"\nexec "OPEN ""COM:"" AS #1:INPUT #1,A$:CLOSE:PRINT ASC(A$);LEN(A$)"\n'
        )
        self.assertIn('0000: 41 0E 48 0F 0D 1A', out)
        self.assertIn('177  2', out)
        self.script('sio-send\n', code=1)

    # CE-140F の失敗（ファイルがない、書き込み禁止など）が、すべての ROM で BASIC のエラーになる。
    def test_drive_errors(self):
        # The ROM makes BASIC errors of the drive's statuses; FFh passed for success, and LOAD never ended.
        drive = self.dir / 'X'
        drive.mkdir()
        (drive / 'A.BAS').write_bytes(b'10 PRINT 1\r\n')
        (drive / 'B.BAS').write_bytes(b'10 PRINT 2\r\n')
        (drive / 'EMPTY.BAS').write_bytes(b'')
        on = ('--disk', str(drive))
        for rom in ROMS:
            with self.subTest(rom=rom.name):
                for line in ('LOAD "X:NONE.BAS"', 'OPEN "X:NONE.DAT" FOR INPUT AS #2', 'KILL "X:NONE.BAS"'):
                    code_and_errors = cli('exec', line, *on, rom=rom)[::2]
                    self.assertEqual(code_and_errors, (4, 'BASIC error: File not found\n'), line)
                self.assertIn(
                    'File write protected', cli('exec', 'KILL "X:A.BAS"', *on, '--disk-read-only', rom=rom)[2]
                )
        for line, error in (
            ('LOAD M "X:NONE.BIN"', 'File not found'),
            ('MERGE "X:NONE.BAS"', 'File not found'),
            ('COPY "X:NONE.BAS" TO "X:C.BAS"', 'File not found'),
            ('NAME "X:NONE.BAS" AS "X:C.BAS"', 'File not found'),
            ('NAME "X:A.BAS" AS "X:B.BAS"', 'NAME error'),
            ('SET "X:NONE.BAS","P"', 'File not found'),
            ('LOAD "X:EMPTY.BAS"', 'I/O error'),
            ('SAVE M "X:CON.BIN",&HB8000,&HB8010', 'Syntax error'),
        ):
            self.assertEqual(cli('exec', line, *on)[::2], (4, f'BASIC error: {error}\n'), line)
        errors = cli('run', '-', *on, text='10 OPEN "X:NONE.DAT" FOR INPUT AS #2\n')[2]
        self.assertIn('File not found in 10', errors)
        self.assertEqual(sorted(path.name for path in drive.iterdir()), ['A.BAS', 'B.BAS', 'EMPTY.BAS'])

    # RAM カードのファイルの作成と、動いている本体への抜き差し（内蔵 RAM は残る）。
    def test_card(self):
        card = self.path('c.ram')
        self.assertEqual(cli('card-create', card, '64')[0], 0)
        self.assertEqual(cli('card-create', card, '64')[0], 1)
        self.assertEqual((self.dir / 'c.ram').read_bytes(), b'\xff' * 65536)
        out = self.script('info\npoke 48000 "AA BB"\nmemory 48000 2\n', '--card', card)
        self.assertIn('64KB (', out)
        self.assertEqual((self.dir / 'c.ram').read_bytes()[0x8000:0x8002], b'\xaa\xbb')
        # Put in and taken out of a machine in use: the internal RAM stays.
        out = self.script(
            f'exec "A=41"\npoke BD000 77\nconfigure --card "{card}"\nmemory 48000 2\nmemory BD000 1\n'
            'configure --card none\ninfo\nmemory BD000 1\n'
        )
        self.assertIn('48000: AA BB', out)
        self.assertEqual(out.count('BD000: 77'), 2)
        self.assertIn('RAM card: none', out)

    # configure での RAM とプリンタの切り替え、printed の書き出し（テキストと PNG）、paper-cut。
    def test_configure_and_printer(self):
        out = self.script('configure --ram 128\nexec "PRINT 7*6"\nconfigure --printer off\ninfo\n')
        self.assertIn('Internal RAM: 128KB', out)
        self.assertIn('42', out.split())
        self.assertIn('CE-126P: not connected', out)
        # With no printer the ROM passes LPRINT over without an error, on every model.
        for rom in ROMS:
            self.assertIn(
                'nothing printed',
                self.script('exec "LPRINT 5"\nexec "LLIST"\nprinted\n', '--no-printer', rom=rom),
                rom.name,
            )
        out = self.script(
            'exec "LPRINT 5"\nconfigure --printer off\nexec "LPRINT 6"\nconfigure --printer on\nprinted\n'
        )
        self.assertEqual(out.strip().split('\n')[-1].strip(), '5')
        out = self.script(
            f'exec "LPRINT 11"\nexec "LPRINT 22"\n'
            f'printed --to "{self.path("p.txt")}" --png "{self.path("p.png")}"\npaper-cut\nprinted\n'
        )
        self.assertIn('nothing printed', out)
        self.assertEqual((self.dir / 'p.txt').read_text(encoding='utf-8').split(), ['11', '22'])
        self.assertEqual((self.dir / 'p.png').read_bytes()[:8], PNG)
        self.script('configure --ram 33\n', code=1)

    # record で 48kHz・16 ビット・モノラルの WAV を書き、BEEP のときだけ音が入る。
    def test_sound(self):
        self.script(
            f'record "{self.path("b.wav")}" --line "BEEP 1" --seconds 1\nrecord "{self.path("q.wav")}" --seconds 1\n'
        )
        for name, sounding in [('b.wav', True), ('q.wav', False)]:
            with wave.open(self.path(name)) as w:
                self.assertEqual((w.getframerate(), w.getnchannels(), w.getsampwidth()), (48000, 1, 2))
                data = w.readframes(w.getnframes())
                self.assertAlmostEqual(w.getnframes() / 48000, 1, delta=0.6)
            samples = [int.from_bytes(data[i : i + 2], 'little', signed=True) for i in range(0, len(data), 2)]
            changes = sum(before != after for before, after in zip(samples, samples[1:]))
            self.assertEqual(changes > 500, sounding, f'{name}: {changes}')

    # リセット、オールリセット（no・yes・問い合わせ）、OFF キー、自動電源 OFF。
    def test_resets_and_power(self):
        out = self.script(
            'exec "A=5"\nreset\nkey BASIC\nexec "PRINT A"\n'
            'all-reset no\nkey BASIC\nexec "PRINT A+1"\n'
            'key OFF --seconds 2\ninfo\nexec "PRINT A+2"\n'
        )
        for n in ('5', '6', '7'):
            self.assertIn(n, out.split())
        self.assertIn('12', self.script('key OFF --seconds 0\nexec "PRINT 5+7"\n').split())
        self.assertIn('Power: off', out)
        out = self.script('load --program "10 A=1"\nall-reset yes\nprogram\n')
        self.assertIn('(no program)', out)
        out = self.script('all-reset\n')
        self.assertIn('Y', out)
        # Left alone it stays on, unless it is let switch itself off.
        self.assertIn('Power: on', self.script('wait 700\ninfo\n'))
        self.assertIn('Power: off', self.script('configure --auto-power-off on\nwait 700\ninfo\n'))

    # save-state と load-state で変数が戻り、その状態ファイルを --state で使える。
    def test_states(self):
        state = self.path('a.e500state')
        out = self.script(f'exec "Z=5"\nsave-state "{state}"\nexec "Z=6"\nload-state "{state}"\nexec "PRINT Z+100"\n')
        self.assertIn('105', out.split())
        self.assertIn('105', cli('exec', 'PRINT Z+100', '--state', state)[1].split())

    # 起動時と違う RAM の容量の状態を読んだあとも、カードを替えてプログラムが残り、configure --ram が効く。
    def test_state_of_another_ram_size(self):
        state, card = self.path('b.e500state'), self.path('c.img')
        self.script(f'load --program "10 PRINT 5"\nsave-state "{state}"\ncard-create "{card}" 32\n', '--ram', '64')
        out = self.script(f'load-state "{state}"\nconfigure --ram 32\n')
        self.assertIn('Internal RAM: 32KB', out)
        # start with no arguments boots the RAM size of the state (a copy: --state writes it back).
        copy = self.path('d.e500state')
        shutil.copyfile(state, copy)
        for out in (self.script(f'load-state "{state}"\nstart\n'), self.script('start\n', '--state', copy)):
            self.assertIn('Internal RAM: 64KB', out)
        # Last: --state writes the state back, with the card.
        swap = f'configure --card "{card}"\ninfo\nprogram\n'
        for out in (self.script(f'load-state "{state}"\n{swap}'), self.script(swap, '--state', state)):
            self.assertIn('Internal RAM: 64KB', out)
            self.assertIn('10 PRINT 5', out)


class Client:
    """pokecom-e500 mcp を起動し、標準入出力で JSON-RPC の 1 行ずつのやりとりをする MCP のクライアント。"""

    def __init__(self):
        """テストの ROM で MCP サーバーを起動する（終わったら close() を呼ぶ）。"""
        self.process = subprocess.Popen(
            [str(EXE), 'mcp', '--rom', str(ROM), '--lang', 'en'],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            encoding='utf-8',
        )
        self.last_id = 0

    def send(self, line):
        """1 行をサーバーに送る（答えは読まない）。

        Args:
            line (str): 送る行（改行なし）。
        """
        self.process.stdin.write(line + '\n')
        self.process.stdin.flush()

    def ask(self, method, **params):
        """要求を 1 つ送り、その答えを読む。

        Args:
            method (str): メソッドの名前（'tools/call' など）。
            **params: 要求の params。

        Returns:
            dict: 答えの JSON（result か error を持つ）。

        Raises:
            AssertionError: 答えの id が送った要求の id と違うとき。
        """
        self.last_id += 1
        self.send(json.dumps({'jsonrpc': '2.0', 'id': self.last_id, 'method': method, 'params': params}))
        result = self.read()
        assert result['id'] == self.last_id
        return result

    def read(self):
        """The server's next answer line, as JSON.

        サーバーの次の 1 行を読み、JSON として返す。

        Returns:
            dict | list: 読んだ JSON。
        """
        return json.loads(self.process.stdout.readline())

    def call(self, tool, **arguments):
        """ツールを呼ぶ（tools/call）。

        Args:
            tool (str): ツールの名前（'run'、'exec' など）。
            **arguments: ツールに渡す引数。

        Returns:
            dict: 答えの result（content と、失敗なら isError）。

        Raises:
            KeyError: 答えに result がない（JSON-RPC のエラーだった）とき。
        """
        return self.ask('tools/call', name=tool, arguments=arguments)['result']

    def close(self):
        """標準入力を閉じてサーバーを終わらせ、終わるのを最大 20 秒待つ。

        Returns:
            int: サーバーの終了コード。

        Raises:
            subprocess.TimeoutExpired: 20 秒で終わらなかったとき。
        """
        self.process.stdin.close()
        code = self.process.wait(20)
        self.process.stdout.close()
        return code


class McpServer(Folder):
    """MCP サーバー（pokecom-e500 mcp）のテスト。テストごとにサーバーを起動し、終わりに終了コード 0 で閉じるか確かめる。"""

    def setUp(self):
        """一時フォルダを作り、MCP サーバーを起動する。"""
        super().setUp()
        self.client = Client()

    def tearDown(self):
        """サーバーを閉じ、終了コードが 0 か確かめる。"""
        self.assertEqual(self.client.close(), 0)

    def text(self, result):
        """ツールの答えが失敗でないことを確かめ、最初のテキストを返す。

        Args:
            result (dict): Client.call の答え。

        Returns:
            str: content の最初の要素の text。
        """
        self.assertFalse(result.get('isError'), result)
        return result['content'][0]['text']

    # initialize でのプロトコルのバージョンの取り決め、通知、ping、知らないメソッド・ツール、壊れた JSON への JSON-RPC のエラー。
    def test_handshake_and_errors(self):
        result = self.client.ask(
            'initialize', protocolVersion='2025-03-26', capabilities={}, clientInfo={'name': 't', 'version': '1'}
        )['result']
        self.assertEqual((result['protocolVersion'], result['serverInfo']['name']), ('2025-03-26', 'pokecom-e500'))
        self.assertEqual(
            self.client.ask('initialize', protocolVersion='1999-01-01')['result']['protocolVersion'], '2025-06-18'
        )
        # A notification is not answered: the next line is the ping's.
        self.client.send('{"jsonrpc":"2.0","method":"notifications/initialized"}')
        self.assertEqual(self.client.ask('ping')['result'], {})
        self.assertEqual(self.client.ask('no/such')['error']['code'], -32601)
        self.assertEqual(self.client.ask('tools/call', name='nope', arguments={})['error']['code'], -32602)
        self.client.send('{bad')
        self.assertEqual(self.client.read()['error']['code'], -32700)
        self.client.send('[1]')
        self.assertEqual(self.client.read()['error']['code'], -32600)

    # ヘルプにあるコマンドがすべてツールにあり、どのツールにも説明と正しい入力の形がある。
    def test_every_command_is_a_tool(self):
        tools = {tool['name']: tool for tool in self.client.ask('tools/list')['result']['tools']}
        for tool in tools.values():
            self.assertEqual(tool['inputSchema']['type'], 'object')
            self.assertTrue(set(tool['inputSchema']['required']) <= set(tool['inputSchema']['properties']))
            self.assertTrue(tool['description'])
        overview = cli('help')[1].split('Commands')[1].split('On one machine')[0]
        commands = {line.split()[0].replace('-', '_') for line in overview.split('\n')[1:] if line.startswith('  ')}
        self.assertEqual(set(tools) - commands, {'start', 'key_down', 'key_up'})
        self.assertEqual(commands - set(tools), set())

    # run でプログラムを実行し、screen で画面の文字と PNG を返す。次の run は前のプログラムを置き換える。
    def test_run_and_screen(self):
        out = self.text(self.client.call('run', program='10 INPUT N\n20 PRINT N*N\n30 LPRINT "OK"', input='12'))
        self.assertIn('144', out)
        self.assertIn('Printed:\nOK', out)
        result = self.client.call('screen', picture=True)
        self.assertIn('144', self.text(result))
        self.assertEqual(base64.b64decode(result['content'][1]['data'])[:8], PNG)
        self.assertEqual(len(self.client.call('screen')['content']), 1)
        # A second program replaces the first, and the first one's printing is not told again.
        out = self.text(self.client.call('run', program='5 PRINT "SECOND"'))
        self.assertIn('SECOND', out)
        self.assertNotIn('Printed', out)
        self.assertEqual(self.text(self.client.call('program')), '5 PRINT "SECOND"')
        self.assertIn('OK', self.text(self.client.call('printed')))
        self.assertIn('BASIC error: Undefined line in 10', self.text(self.client.call('run', program='10 GOTO 5')))

    # 終わらないプログラムは動いたまま答えを返し、次の exec の前に止める。
    def test_running_program_is_stopped(self):
        self.assertIn('did not end', self.text(self.client.call('run', program='10 GOTO 10', seconds=1)))
        self.assertIn('BUSY', self.text(self.client.call('wait', seconds=0.1)))
        self.assertIn('9', self.text(self.client.call('exec', line='PRINT 4+5')).split())

    # start・key・type・poke・memory・save_state・load_state のツール。
    def test_keys_memory_start_and_state(self):
        self.assertIn('Internal RAM: 64KB', self.text(self.client.call('start', ram=64)))
        self.assertIn('ABC', self.text(self.client.call('key', keys=['a', 'B', 'c'])))
        self.assertIn('"', self.text(self.client.call('key', keys=['SHIFT+W'])))
        self.text(self.client.call('key', keys=['C-CE']))
        self.assertIn('77', self.text(self.client.call('type', text='PRINT 70+7\n')).split())
        self.text(self.client.call('poke', address='&HBD000', bytes='12 34 AB'))
        self.assertEqual(self.text(self.client.call('memory', address='bd000', length=3)), 'BD000: 12 34 AB')
        self.assertEqual(self.text(self.client.call('memory', address=0xBD000, length=1)), 'BD000: 12')
        path = self.path('a.e500state')
        self.text(self.client.call('exec', line='Z=5'))
        self.text(self.client.call('save_state', path=path))
        self.text(self.client.call('exec', line='Z=6'))
        self.text(self.client.call('load_state', path=path))
        self.assertIn('105', self.text(self.client.call('exec', line='PRINT Z+100')).split())
        # A fresh machine has none of it, and keeps the size asked for before.
        self.assertIn('64KB', self.text(self.client.call('start')))
        self.assertIn('100', self.text(self.client.call('exec', line='PRINT Z+100')).split())

    # 間違った引数は isError の答えで理由を伝え、サーバーはその後も動く。
    def test_refusals_are_told(self):
        for tool, arguments, word in [
            ('run', {}, 'program'),
            ('run', {'program': 'HELLO'}, 'line number'),
            ('run', {'file': '-'}, 'standard input'),
            ('key', {'keys': ['NOKEY']}, 'NOKEY'),
            ('key', {'keys': ['A', 'NOKEY']}, 'NOKEY'),
            ('key', {'keys': 'A'}, 'keys'),
            ('key', {'keys': [1]}, 'keys'),
            ('type', {'text': '漢'}, 'key'),
            ('type', {'text': 5}, 'text'),
            ('poke', {'address': 'F0000', 'bytes': '00'}, 'RAM'),
            ('poke', {'address': 'BD000', 'bytes': '0'}, 'hex'),
            ('memory', {'address': '123456'}, 'address'),
            ('wait', {'seconds': -1}, 'seconds'),
            ('wait', {'secs': 1}, 'secs'),
            ('save_state', {'path': 'x.txt'}, '.e500state'),
            ('load_state', {'path': 'no-such.e500state'}, 'no-such'),
            ('start', {'rom': 'none.rom'}, 'none.rom'),
            ('start', {'ram': 7}, 'size'),
        ]:
            with self.subTest(tool=tool, arguments=arguments):
                result = self.client.call(tool, **arguments)
                self.assertTrue(result.get('isError'), result)
                self.assertIn(word, result['content'][0]['text'])
        # And the server is still well.
        self.assertIn('3', self.text(self.client.call('exec', line='PRINT 1+2')).split())


if __name__ == '__main__':
    if ROM is None:
        raise SystemExit('No ROM in app/rom')
    unittest.main(verbosity=2)
