// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

// Reads a binary file straight into RAM at an address, or writes a range of
// memory out to one. A PC-E500 SAVE M file starts with a 16-byte header that
// names its own load address, so such a file can go back where it came from.
/// <summary>メモリとバイナリファイルのやり取り（デバッガの BIN 読込・保存）。</summary>
internal static class BinaryTransfer
{
    /// <summary>SAVEM ヘッダーの長さ。</summary>
    internal const int HeaderLength = 16;
    // FF 00 06 01 10 <length:3> <start:3> ... as CE-140F SAVE M writes it.
    /// <summary>SAVEM ヘッダー（CE-140F の SAVE M が付ける）を読む。</summary>
    /// <param name="file">ファイルの中身</param>
    /// <param name="start">書き込み先の先頭アドレス</param>
    /// <param name="length">データの長さ</param>
    /// <returns>ヘッダーがあったか</returns>
    /// <remarks>
    /// 先頭が FF 00 06 01 10 で、ヘッダーに書かれたデータの長さが 1 以上でファイルの残りと一致し、
    /// 先頭アドレスが FFFFFh 以下のときだけ true。
    /// false のときは <paramref name="start"/> と <paramref name="length"/> は意味を持たない。
    /// </remarks>
    internal static bool TryReadHeader(byte[] file, out int start, out int length) {
        start = length = 0;
        if (file.Length < HeaderLength)
            return false;
        if (file[0] != 0xff || file[1] != 0 || file[2] != 6 || file[3] != 1 || file[4] != 0x10)
            return false;
        length = file[5] | file[6] << 8 | file[7] << 16;
        start = file[8] | file[9] << 8 | file[10] << 16;
        return length > 0 && length == file.Length - HeaderLength && start <= 0xfffff;
    }
    // Bytes 11-13 of the header are the address to run, as SAVE M "X:...",start,end,run
    // writes it (checked on the CE-140F of the emulator); FF FF FF when none was given.
    /// <summary>SAVEM ヘッダーに書かれた実行アドレス（SAVE M の4つ目の引数）。なければ null。</summary>
    /// <param name="file">ヘッダー付きのファイルの中身</param>
    /// <returns>実行アドレス（00000h〜FFFFFh）。ヘッダーがないとき、書かれた値が FFFFFFh（指定なし）か FFFFFh を超えるときは null。</returns>
    internal static int? ExecAddress(byte[] file) {
        if (!TryReadHeader(file, out _, out _))
            return null;
        int exec = file[11] | file[12] << 8 | file[13] << 16;
        return exec == 0xffffff || exec > 0xfffff ? null : exec;
    }
    // Writes the file to the machine; returns where it went and how many bytes.
    /// <summary>ファイルをメモリに書く（RAM の範囲だけ）。</summary>
    /// <param name="core">書き込み先のコア</param>
    /// <param name="file">ファイルの中身</param>
    /// <param name="address">書き込み先（useHeader なら無視し、ヘッダーの値を使う）</param>
    /// <param name="useHeader">SAVEM ヘッダーのアドレスを使うか</param>
    /// <returns>書き込んだ先頭アドレスとバイト数</returns>
    /// <exception cref="InvalidDataException"><paramref name="useHeader"/> なのにヘッダーがない、または書く中身が空。</exception>
    /// <exception cref="ArgumentOutOfRangeException">範囲が 00000h〜FFFFFh に収まらない。</exception>
    /// <remarks>範囲に RAM 以外を含めば、<see cref="Core.Write"/> の例外がそのまま出る（何も書かない）。</remarks>
    internal static (int Address, int Length) Load(Core core, byte[] file, int address, bool useHeader) {
        byte[] payload = file;
        if (useHeader) {
            if (!TryReadHeader(file, out int start, out _))
                throw new InvalidDataException(L.T("SAVEMヘッダーがありません。", "The file has no SAVEM header."));
            address = start;
            payload = file.AsSpan(HeaderLength).ToArray();
        }
        if (payload.Length == 0)
            throw new InvalidDataException(L.T("ファイルが空です。", "The file is empty."));
        if (address < 0 || address > 0xfffff || payload.Length > 0x100000 - address)
            throw new ArgumentOutOfRangeException(nameof(address), L.T("アドレスが範囲外です。", "Address out of range."));
        core.Write(address, payload);
        return (address, payload.Length);
    }
    /// <summary>メモリを読み、ファイルの中身にする。</summary>
    /// <param name="core">読み出し元のコア</param>
    /// <param name="address">先頭アドレス</param>
    /// <param name="length">バイト数</param>
    /// <param name="withHeader">SAVEM ヘッダーを付けるか</param>
    /// <param name="exec">ヘッダーに書く実行アドレス（SAVE M の4つ目の値）。null なら FFFFFFh（指定なし）。</param>
    /// <returns>ファイルの中身。ヘッダー付きなら、先頭に 16 バイトのヘッダー。</returns>
    /// <exception cref="ArgumentOutOfRangeException">長さが 0 以下、範囲が 00000h〜FFFFFh に収まらない、または実行アドレスが範囲外。</exception>
    internal static byte[] Save(Core core, int address, int length, bool withHeader, int? exec = null) {
        if (length <= 0 || address < 0 || address > 0xfffff || length > 0x100000 - address)
            throw new ArgumentOutOfRangeException(nameof(length), L.T(
                "アドレスまたは長さが範囲外です。",
                "Address or length out of range."));
        if (exec is < 0 or > 0xfffff)
            throw new ArgumentOutOfRangeException(nameof(exec), L.T("実行アドレスが範囲外です。", "Run address out of range."));
        byte[] data = core.Dump(address, length);
        return withHeader ? WithHeader(address, data, exec) : data;
    }
    /// <summary>バイト列の前に SAVE M のヘッダー（16 バイト）を付ける。</summary>
    /// <param name="address">書く先頭の番地。</param>
    /// <param name="data">中身（1 バイト以上）。</param>
    /// <param name="exec">実行アドレス。null なら FFFFFFh（指定なし）。</param>
    /// <returns>ヘッダーと中身。</returns>
    internal static byte[] WithHeader(int address, byte[] data, int? exec = null) {
        int length = data.Length;
        byte[] file = new byte[HeaderLength + length];
        file[0] = 0xff;
        file[1] = 0;
        file[2] = 6;
        file[3] = 1;
        file[4] = 0x10;
        file[5] = (byte)length;
        file[6] = (byte)(length >> 8);
        file[7] = (byte)(length >> 16);
        file[8] = (byte)address;
        file[9] = (byte)(address >> 8);
        file[10] = (byte)(address >> 16);
        int run = exec ?? 0xffffff;
        file[11] = (byte)run;
        file[12] = (byte)(run >> 8);
        file[13] = (byte)(run >> 16);
        file[14] = 0;
        file[15] = 0x0f;
        data.CopyTo(file, HeaderLength);
        return file;
    }
}
