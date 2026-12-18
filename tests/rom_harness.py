"""ROM を使うテストの土台：e500core.dll を ctypes で直接動かす。

既定では app/rom/PC-E500(7.2).ROM（なければ以前の名前の PC-E500.rom）を使う（ROM はリポジトリに含まれない）。
"""

from pathlib import Path
import ctypes as c
import os, sys
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
# キーの行列（Keyboard.cs の Matrix と同じ並び）。KEYS はキーの名前から（行, ビット）を引く表。
MATRIX = [
    'TEXT Q MENU A BASIC Z SHIFT CTRL',
    'W E S D X C CAPS KANA',
    'R T F G V B SPACE DOWN',
    'Y U H J N M UP LEFT',
    'I O K L , ; RIGHT ENTER',
    'RCL HYP HEX EXP 7 4 1 0',
    'STO SIN DEG ^ 8 5 2 +/-',
    'C-CE COS LN SQRT 9 6 3 .',
    'STAT TAN LOG SQUARE / * - +',
    ') FSE INV ( DEL BS INS =',
    'P 2ndF F5 F4 F3 F2 F1',
    'OFF ON/BRK',
]
KEYS = {name: (row, bit) for row, names in enumerate(MATRIX) for bit, name in enumerate(names.split())}
# The ROM the tests use when none is named: Ver.7.2 named model(version).ROM, or the older PC-E500.rom.
DEFAULT_ROM = next(
    (path for path in (ROOT / 'app' / 'rom' / name for name in ('PC-E500(7.2).ROM', 'PC-E500.rom')) if path.exists()),
    ROOT / 'app' / 'rom' / 'PC-E500.rom',
)
# SHIFT を押して入力する文字と、その元のキー。
SHIFT = {'"': 'W', ':': ';', '!': 'Q', '<': 'I', '>': 'O', '$': 'R', '?': ',', '#': 'E'}

# The C functions the tests call: name after e500_, argument types, result type.
# テストが呼ぶ C の関数：e500_ に続く名前、引数の型、戻り値の型。
_FUNCTIONS = [
    ('create_config', [c.c_void_p, c.c_int, c.c_int, c.c_int], c.c_void_p),
    ('run', [c.c_void_p, c.c_int], c.c_int),
    ('key', [c.c_void_p, c.c_int, c.c_int, c.c_int], None),
    ('pixels', [c.c_void_p, c.c_void_p], None),
    ('reg', [c.c_void_p, c.c_int], c.c_uint32),
    ('disk_mount', [c.c_void_p, c.c_wchar_p if os.name == 'nt' else c.c_char_p, c.c_int], c.c_int),
    ('disk_trace', [c.c_void_p, c.c_void_p, c.c_int], c.c_int),
    ('printer_read', [c.c_void_p, c.c_void_p, c.c_int], c.c_int),
    ('printer_connect', [c.c_void_p, c.c_int], None),
    ('peek', [c.c_void_p, c.c_int], c.c_int),
    ('audio', [c.c_void_p, c.c_void_p, c.c_int], c.c_int),
    ('reset', [c.c_void_p, c.c_int], None),
    ('imem', [c.c_void_p, c.c_void_p], c.c_int),
    ('cycles', [c.c_void_p], c.c_uint64),
    ('symbols', [c.c_void_p, c.c_int], c.c_int),
    ('destroy', [c.c_void_p], None),
]
# Register number 9 of e500_reg is the PC.
# e500_reg のレジスタ番号 9 は PC。
_REG_PC = 9
# Most cycles one e500_run call runs, and most audio samples read after it.
# 1回の e500_run で進めるサイクル数の上限と、その後に読む音声サンプル数の上限。
_RUN_CHUNK = 10240000
_AUDIO_CHUNK = 48000
# The LCD is 240x32 dots, one byte a dot; screenshots are 5 times as large.
# LCD は 240×32 ドット（1 ドット 1 バイト）。画面の保存は 5 倍にする。
_LCD_WIDTH, _LCD_HEIGHT = 240, 32
_LCD_BYTES = _LCD_WIDTH * _LCD_HEIGHT


def _library_path():
    """この OS 向けに bin/ に作ったコアのライブラリのパス。"""
    if os.name == 'nt':
        name = 'e500core.dll'
    elif sys.platform == 'darwin':
        name = 'libe500core.dylib'
    else:
        name = 'libe500core.so'
    return ROOT / 'bin' / name


def _strip_savem_header(rom_data):
    """SAVEM のヘッダーが付いていれば外した ROM のデータを返す。"""
    # A main ROM dumped with SAVEM keeps its 16-byte header; the desktop takes it off as well.
    # SAVEM のヘッダー付きの本体 ROM（C0000 から 256KB）は、デスクトップと同じくヘッダーを外す。
    if (
        len(rom_data) == 256 * 1024 + 16
        and rom_data[:5] == bytes.fromhex('ff 00 06 01 10')
        and rom_data[8:11] == bytes.fromhex('00 00 0c')
    ):
        return rom_data[16:]
    return rom_data


class Emulator:
    """エミュレーションコア1台。ram・card は内蔵 RAM とカードの容量（KB）、disk は CE-140F のフォルダ、rom は ROM のパス。"""

    def __init__(self, ram=32, card=0, disk=None, rom=None):
        self.capture = None
        self.lib = c.CDLL(str(_library_path()))
        lib = self.lib
        for name, argtypes, restype in _FUNCTIONS:
            function = getattr(lib, 'e500_' + name)
            function.argtypes = argtypes
            function.restype = restype
        rom_path = Path(rom) if rom else DEFAULT_ROM
        rom_data = _strip_savem_header(rom_path.read_bytes())
        self.m = lib.e500_create_config(rom_data, len(rom_data), ram, card)
        if not self.m:
            raise ValueError(f'Unsupported ROM image: {rom_path} ({len(rom_data)} bytes)')
        (ROOT / 'tests' / 'output').mkdir(exist_ok=True)
        if disk:
            folder = Path(disk).resolve()
            lib.e500_disk_mount(self.m, os.fsencode(folder) if os.name != 'nt' else str(folder), 0)

    def run(self, cycles=1024000):
        """cycles サイクル実行する（CPU が止まったら例外）。capture がリストなら音声のサンプルを足していく。"""
        while cycles > 0:
            chunk = min(cycles, _RUN_CHUNK)
            stopped = self.lib.e500_run(self.m, chunk)
            cycles -= chunk
            if stopped:
                raise RuntimeError(f'CPU stopped PC {self.lib.e500_reg(self.m, _REG_PC):05x}')
            audio = (c.c_int16 * _AUDIO_CHUNK)()
            count = self.lib.e500_audio(self.m, audio, _AUDIO_CHUNK)
            if self.capture is not None:
                self.capture.extend(audio[:count])

    def key(self, key):
        """キーを1回押して離す（ROM のキー走査に間に合う長さで）。"""
        row, bit = KEYS[key]
        self.lib.e500_key(self.m, row, bit, 1)
        self.run(150000)
        self.lib.e500_key(self.m, row, bit, 0)
        self.run(180000)

    def type(self, text, enter=True):
        """文字列をキーで入力する（必要なら SHIFT 付き）。enter なら最後に ENTER を押して待つ。"""
        for ch in text:
            if ch in SHIFT:
                row, bit = KEYS['SHIFT']
                self.lib.e500_key(self.m, row, bit, 1)
                self.run(20000)
                self.key(SHIFT[ch])
                self.lib.e500_key(self.m, row, bit, 0)
                self.run(20000)
            else:
                self.key('SPACE' if ch == ' ' else ch.upper())
        if enter:
            self.key('ENTER')
            self.run(2048000)

    def forget_program(self):
        """RUN モードから PRO モードで NEW し、RUN モードに戻って画面を消す（RUN モードの NEW は ROM が断る）。"""
        self.key('BASIC')
        self.run()
        self.type('NEW')
        self.key('BASIC')
        self.run()
        self.type('CLS')

    def boot(self):
        """起動して PF1 で初期化し、BASIC の RUN モードにする。"""
        self.run()
        self.key('F1')
        self.run()
        self.key('BASIC')
        self.run()

    def screenshot(self, name):
        """LCD を5倍に拡大して tests/output/name に保存する。"""
        dots = self.pixels()
        path = ROOT / 'tests/output' / name
        path.parent.mkdir(exist_ok=True)
        grey = bytes(30 if lit else 192 for lit in dots)
        image = Image.frombytes('L', (_LCD_WIDTH, _LCD_HEIGHT), grey)
        image.resize((_LCD_WIDTH * 5, _LCD_HEIGHT * 5), Image.Resampling.NEAREST).save(path)

    def pixels(self):
        """LCD の 240×32 ドット（1 なら点灯）。"""
        buf = (c.c_ubyte * _LCD_BYTES)()
        self.lib.e500_pixels(self.m, buf)
        return bytes(buf)

    def symbols(self, index):
        """表示シンボルの点灯ビット（index は 0・4・5 の段）。"""
        return self.lib.e500_symbols(self.m, index)

    def trace(self):
        """CE-140F のトレース。"""
        buf = c.create_string_buffer(16385)
        self.lib.e500_disk_trace(self.m, buf, len(buf))
        return buf.value.decode()

    def printed(self):
        """CE-126P が印字した行を取り出す（PC-E500 の文字コード、行は改行で終わる）。"""
        buf = c.create_string_buffer(65536)
        length = self.lib.e500_printer_read(self.m, buf, len(buf))
        return buf.raw[:length]

    def close(self):
        """コアを破棄する。"""
        self.lib.e500_destroy(self.m)


if __name__ == '__main__':
    import tempfile

    with tempfile.TemporaryDirectory() as folder:
        e = Emulator(disk=folder)
        e.boot()
        e.type('FILES "X:"')
        e.screenshot('ce-files.png')
        print(e.trace())
        e.close()
