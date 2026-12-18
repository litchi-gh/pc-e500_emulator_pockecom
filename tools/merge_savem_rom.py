#!/usr/bin/env python3
"""実機から SAVEM で吸い出した S3 ダンプ (S3A.ROM / S3B.ROM ...) を結合する。

SAVEM ファイルの先頭には 16 バイトのヘッダが付く:

    off 0..3  : FF 00 06 01  種別 (マシン語)
    off 4     : 10           (常に 0x10)
    off 5..7  : データ長   24bit little endian
    off 8..10 : 開始アドレス 24bit little endian
    off 11..13: FF FF FF
    off 14..15: 00 0F

ヘッダを取り除き、各ペイロードを開始アドレスに従って ROM イメージへ配置する。

レイアウト:
    main : 0xC0000-0xFFFFF の 256KB (PC-E500 標準。本エミュレータが読める形式)
    full : 0x20000-0x3FFFF (128KB) + 0xC0000-0xFFFFF (256KB) の 384KB
           (PC-E650 / PC-U6000 用。拡張 ROM を先頭に置く)

使い方:
    py tools/merge_savem_rom.py S3A.ROM S3B.ROM -o "PC-E650(8.5).ROM"
    py tools/merge_savem_rom.py S3A.ROM --info      (ヘッダを表示するだけ)
    py tools/merge_savem_rom.py S3A.ROM --strip     (ヘッダを取り除いて上書き)

終了コードは、成功で 0、SAVEM でないファイルや大きさの合わないファイルで 1、引数の誤りで 2。
"""

import argparse, hashlib, sys

HEADER_LEN = 16
# 本体 ROM（C0000-FFFFF、256KB）の開始アドレスと大きさ。
MAIN_ROM_START = 0xC0000
MAIN_ROM_SIZE = 0x40000
LAYOUTS = {
    # PC-E500 / E550 / 1490UII: 内蔵ROM 256KB のみ
    "main": [(0xC0000, 0x40000)],
    # PC-E650 / U6000: 内蔵4M-ROM CE3 (128KB) + CE2 (256KB) = 384KB
    "full": [(0x20000, 0x20000), (0xC0000, 0x40000)],
}


def parse_savem(path):
    """SAVEM ファイルを読み、ヘッダー・開始アドレス・長さ・データ・警告の辞書を返す。

    16バイトより短ければ ValueError。見慣れないヘッダーや長さの食い違いは warn に入れて返す。

    Args:
        path (str): SAVEM のファイル。

    Returns:
        dict: 次のキーを持つ辞書。
            path (str): path のまま。
            header (bytes): 先頭 16 バイト。
            start (int): ヘッダーの開始アドレス（8〜10 バイト目）。
            length (int): ヘッダーのデータ長（5〜7 バイト目）。
            payload (bytes): ヘッダーの後ろのデータ（実際の長さ）。
            warn (list[str]): 警告。先頭が FFh でないか 4 バイト目が 10h でないとき、
                データ長と実際の長さが違うときに入る。なければ空。

    Raises:
        ValueError: ファイルが 16 バイトより短いとき。
        OSError: ファイルが読めないとき。
    """
    data = open(path, "rb").read()
    if len(data) < HEADER_LEN:
        raise ValueError(f"{path}: ファイルが小さすぎます ({len(data)} バイト)")
    header = data[:HEADER_LEN]
    payload = data[HEADER_LEN:]
    length = int.from_bytes(header[5:8], "little")
    start = int.from_bytes(header[8:11], "little")
    warn = []
    if header[0] != 0xFF or header[4] != 0x10:
        warn.append(f"見慣れないヘッダ: {header.hex(' ')}")
    if length != len(payload):
        warn.append(f"ヘッダの長さ {length:#x} と実データ {len(payload):#x} が不一致")
    return {"path": path, "header": header, "start": start, "length": length, "payload": payload, "warn": warn}


def describe(f):
    """ダンプ1つのヘッダー・範囲・FFh の割合・警告を表示する。

    Args:
        f (dict): parse_savem が返した辞書。
    """
    payload = f["payload"]
    ff_count = sum(1 for byte in payload if byte == 0xFF)
    print(f"{f['path']}")
    print(f"  ヘッダ      : {f['header'].hex(' ')}")
    print(f"  開始アドレス: 0x{f['start']:05X}")
    print(f"  長さ        : 0x{f['length']:X} ({f['length']} バイト)")
    print(f"  範囲        : 0x{f['start']:05X}-0x{f['start'] + len(payload) - 1:05X}")
    print(f"  0xFF の割合 : {100 * ff_count / max(len(payload), 1):.1f}%")
    for warning in f["warn"]:
        print(f"  警告        : {warning}")


def gaps(covered, regions):
    """未取得アドレスを連続範囲にまとめて返す。

    Args:
        covered (dict[int, bool]): 取得したアドレス（値が True のもの）。
        regions (list[tuple[int, int]]): レイアウトの範囲（開始アドレス, 大きさ）の並び。

    Returns:
        list[tuple[int, int]]: 未取得の範囲（最初のアドレス, 最後のアドレス）。両端を含む。なければ空。
    """
    out = []
    for base, size in regions:
        end = base + size
        run_start = None
        # One step past the end, so that a gap reaching the end is closed too.
        # 末尾まで続く未取得の範囲も記録されるよう、終わりの 1 つ先まで見る。
        for address in range(base, end + 1):
            inside = address < end
            filled = inside and covered.get(address, False)
            if not filled and inside:
                if run_start is None:
                    run_start = address
            elif run_start is not None:
                out.append((run_start, address - 1))
                run_start = None
    return out


def image_offset(regions, address):
    """address が ROM イメージの何バイト目に入るか（レイアウトの範囲外なら None）。

    Args:
        regions (list[tuple[int, int]]): レイアウトの範囲（開始アドレス, 大きさ）の並び（イメージの中の順）。
        address (int): CPU のアドレス。

    Returns:
        int | None: イメージの先頭からのオフセット（バイト）。どの範囲にも入らなければ None。
    """
    offset = 0
    for base, size in regions:
        if base <= address < base + size:
            return offset + address - base
        offset += size
    return None


def parse_args():
    """コマンドラインの引数を読む。

    SAVEM のファイルも --main-rom もなければ、使い方を表示して終了コード 2 で終わる（argparse の error）。

    Returns:
        argparse.Namespace: files・output・layout・base・main_rom・fill・info・strip・force。
    """
    ap = argparse.ArgumentParser(description="SAVEM 形式の S3 ダンプを結合する")
    ap.add_argument("files", nargs="*", help="S3A.ROM S3B.ROM ... (16バイトSAVEMヘッダ付き)")
    ap.add_argument("-o", "--output", help="出力する ROM イメージ")
    ap.add_argument(
        "--layout",
        choices=["auto", "main", "full"],
        default="auto",
        help="auto: 0x20000-0x3FFFF を含むダンプがあれば full、なければ main",
    )
    ap.add_argument("--base", help="穴埋めに使う既存 ROM イメージ (同じレイアウト)")
    ap.add_argument("--main-rom", help="ヘッダを除去済みの C0000-FFFFF 256KB ROM")
    ap.add_argument("--fill", type=lambda s: int(s, 0), default=0xFF, help="穴埋めバイト (既定 0xFF)")
    ap.add_argument("--info", action="store_true", help="ヘッダ解析のみ")
    ap.add_argument(
        "--strip",
        action="store_true",
        help="結合せず、各入力ファイルから 16 バイトの SAVEM ヘッダを取り除いて上書きする",
    )
    ap.add_argument(
        "--force",
        action="store_true",
        help="見慣れないヘッダや長さの食い違いがあっても続ける (通常はエラーで止める)",
    )
    args = ap.parse_args()

    if not args.files and not args.main_rom:
        ap.error("SAVEMファイルまたは --main-rom が必要です")
    return args


def report_odd_files(odd):
    """SAVEM のダンプに見えないファイルを、エラーとして表示する。

    各ファイルの警告と、--force で続けられることを標準エラー出力に書く。

    Args:
        odd (list[dict]): 警告のある parse_savem の辞書。
    """
    for f in odd:
        print(f"エラー: {f['path']}: " + " / ".join(f["warn"]), file=sys.stderr)
    print(
        "SAVEM のダンプではないか、壊れています。確かめたうえで続けるなら --force を付けてください。",
        file=sys.stderr,
    )


def strip_headers(files):
    """各入力ファイルを、SAVEM のヘッダーを除いたデータで上書きする。

    元のファイルは残らない。2 回目に呼ぶとデータの先頭 16 バイトを失うので、main が警告のあるファイルを先に止める。

    Args:
        files (list[dict]): parse_savem の辞書。
    """
    for f in files:
        open(f["path"], "wb").write(f["payload"])
        print(
            f"ヘッダ除去  : {f['path']} -> {len(f['payload'])} バイト "
            f"(0x{f['start']:05X}-0x{f['start'] + len(f['payload']) - 1:05X})"
        )


def main():
    """コマンドライン：ダンプを読み、レイアウトに並べて ROM イメージを書き出す。

    取得した範囲・未取得の範囲・ファイル間の食い違いを表示し、-o があればイメージとその SHA-256 を書く。
    --info なら表示だけ、--strip ならヘッダーを除いて上書きするだけで終わる。

    Returns:
        int: 終了コード。0 は成功。1 は SAVEM に見えないファイルがあって --force がないとき、
        --base の大きさがレイアウトと違うとき、--main-rom が 256KB でないとき。

    Raises:
        ValueError: 16 バイトより短いファイルがあるとき（parse_savem から）。
    """
    args = parse_args()
    files = [parse_savem(p) for p in args.files]
    for f in files:
        describe(f)
        print()
    if args.info:
        return 0
    # A file whose first 16 bytes are no SAVEM header is no dump: stripping it
    # cut 16 bytes off a ROM (a second --strip did that to a stripped one), and
    # merging it placed the data at an address read from the ROM's own bytes.
    # SAVEM のヘッダで始まらないファイルはダンプではない（2回目の --strip で ROM の先頭16バイトを失い、
    # 結合では ROM の中身から読んだアドレスに置いてしまった）。--force がなければ止める。
    odd = [f for f in files if f["warn"]]
    if odd and not args.force:
        report_odd_files(odd)
        return 1

    if args.strip:
        strip_headers(files)
        return 0

    layout = args.layout
    if layout == "auto":
        layout = "full" if any(f["start"] < 0x40000 for f in files) else "main"
        print(f"レイアウト自動判定: {layout}")
    regions = LAYOUTS[layout]
    total = sum(size for _, size in regions)

    image = bytearray([args.fill & 0xFF]) * total
    if args.base:
        base_image = open(args.base, "rb").read()
        if len(base_image) != total:
            print(
                f"エラー: --base のサイズ {len(base_image)} がレイアウト {layout} の {total} と違います",
                file=sys.stderr,
            )
            return 1
        image = bytearray(base_image)

    covered, conflicts, outside = {}, [], []
    if args.main_rom:
        main_rom = open(args.main_rom, "rb").read()
        if len(main_rom) != MAIN_ROM_SIZE:
            print(f"エラー: --main-rom は 262144 バイト必要です ({len(main_rom)} バイト)", file=sys.stderr)
            return 1
        for i, byte in enumerate(main_rom):
            address = MAIN_ROM_START + i
            image[image_offset(regions, address)] = byte
            covered[address] = True
    for f in files:
        for i, byte in enumerate(f["payload"]):
            address = f["start"] + i
            offset = image_offset(regions, address)
            if offset is None:
                outside.append(address)
                continue
            if covered.get(address) and image[offset] != byte:
                conflicts.append(address)
            image[offset] = byte
            covered[address] = True

    if outside:
        print(
            f"警告: レイアウト {layout} の範囲外のデータ {len(outside)} バイトを無視しました "
            f"(0x{outside[0]:05X}-0x{outside[-1]:05X})"
        )
    if conflicts:
        print(f"警告: ファイル間で内容が食い違うアドレスが {len(conflicts)} 個あります (先頭 0x{conflicts[0]:05X})")

    missing = gaps(covered, regions)
    filled = len(covered)
    print(f"レイアウト  : {layout} ({total} バイト)")
    print(f"カバー率    : {filled}/{total} ({100 * filled / total:.1f}%)")
    for lo, hi in missing:
        print(f"  未取得    : 0x{lo:05X}-0x{hi:05X} ({hi - lo + 1} バイト)")

    if args.output:
        open(args.output, "wb").write(bytes(image))
        print(f"出力        : {args.output} ({len(image)} バイト)")
        print(f"SHA-256     : {hashlib.sha256(image).hexdigest().upper()}")
        if missing and not args.base:
            print("注意: 未取得の範囲は穴埋めバイトのままです。このままでは実機の ROM として動作しません。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
