// SPDX-License-Identifier: GPL-2.0-or-later
// From PockeCom_PC-G850/Emulator/src/shared/IntelHex.cs, with the upper address bits (records 02 and 04) for 20-bit addresses.
using System.Text;
namespace PokeCom;

// The PC-E500's addresses have 20 bits, an Intel HEX data record's 16: record 04 (or 02) gives the upper ones.
// PC-E500 の番地は 20 ビット、Intel HEX のデータのレコードは 16 ビットなので、上位はレコード 04（か 02）が決める。
/// <summary>Intel HEX（.hex・.ihx）と、SAVE M のヘッダーが付いた BIN の変換。</summary>
internal static class IntelHex
{
    /// <summary>中身が Intel HEX らしいか（最初の空でない行が「:」と 16 進 10 桁以上）。</summary>
    /// <param name="file">ファイルの中身。</param>
    /// <returns>そうなら <c>true</c>。</returns>
    internal static bool Looks(byte[] file) {
        string start = Encoding.Latin1.GetString(file.AsSpan(0, Math.Min(file.Length, 64))).TrimStart();
        return start.Length >= 11 && start[0] == ':' && start.Skip(1).Take(10).All(char.IsAsciiHexDigit);
    }
    // The bytes between the blocks are taken from under, so that what is there stays when the whole range is written.
    // 塊と塊の間のバイトは under から取る（範囲を全部書いても、間の中身は変わらない）。
    /// <summary>Intel HEX を、SAVE M のヘッダーが付いた BIN にする（開始番地のレコードがあれば実行アドレスにする）。</summary>
    /// <param name="file">Intel HEX のファイルの中身。</param>
    /// <param name="under">塊の間を埋めるバイト（番地と長さから、今のメモリの中身を返す）。</param>
    /// <returns>ヘッダーの付いた BIN。</returns>
    /// <exception cref="InvalidDataException">形が違う、チェックサムが合わない、データがない、番地が 20 ビットを超える。</exception>
    internal static byte[] ToBin(byte[] file, Func<int, int, byte[]> under) {
        var blocks = Read(Encoding.Latin1.GetString(file), out int? start);
        if (blocks.Count == 0)
            throw new InvalidDataException(L.T("Intel HEX に書き込むデータがありません。", "The Intel HEX has no data to write."));
        int first = blocks.Min(b => b.Address), end = blocks.Max(b => b.Address + b.Data.Length);
        byte[] data = under(first, end - first);
        foreach (var (address, bytes) in blocks)
            bytes.CopyTo(data, address - first);
        return BinaryTransfer.WithHeader(first, data, start);
    }
    /// <summary>Intel HEX のテキストを、番地とデータの塊（レコードごと）と、開始番地にする。</summary>
    /// <param name="text">Intel HEX（行の終わりは CR・LF のどちらでも。1Ah で終わってもよい）。</param>
    /// <param name="start">開始番地のレコード（03・05）の番地。なければ null。</param>
    /// <returns>塊の一覧。</returns>
    /// <exception cref="InvalidDataException">形が違う、チェックサムが合わない、番地が 20 ビットを超える。</exception>
    internal static List<(int Address, byte[] Data)> Read(string text, out int? start) {
        start = null;
        int eof = text.IndexOf('\x1a');
        if (eof >= 0)
            text = text[..eof];
        var blocks = new List<(int, byte[])>();
        long upper = 0;
        int number = 0;
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')) {
            number++;
            string line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line[0] != ':' || line.Length < 11 || line.Length % 2 == 0)
                throw Bad(number, L.T("形が違います", "not a record"));
            byte[] record;
            try {
                record = Convert.FromHexString(line.AsSpan(1));
            } catch (FormatException) {
                throw Bad(number, L.T("16 進でない文字があります", "a character that is not hex"));
            }
            int length = record[0];
            if (record.Length != length + 5)
                throw Bad(number, L.T("長さが合いません", "its length does not match"));
            if ((record.Sum(b => b) & 0xff) != 0)
                throw Bad(number, L.T("チェックサムが合いません", "its checksum does not match"));
            int type = record[3], high = length >= 2 ? record[4] << 8 | record[5] : 0;
            if (type == 1)
                break;
            if (type == 0) {
                long at = upper + (record[1] << 8 | record[2]);
                if (at + length > 0x100000)
                    throw Bad(number, L.T($"番地 {at:X} が範囲外です", $"address {at:X} is out of range"));
                if (length > 0)
                    blocks.Add(((int)at, record[4..(4 + length)]));
            } else if (type == 2 && length == 2)
                upper = high * 16L;
            else if (type == 4 && length == 2)
                upper = (long)high << 16;
            else if (type is 3 or 5 && length == 4) {
                // 03 is CS and IP (CS*16+IP), 05 a 32-bit address. 03 は CS と IP（CS×16+IP）、05 は 32 ビットの番地。
                int low = record[6] << 8 | record[7];
                long at = type == 3 ? high * 16L + low : (long)high << 16 | (uint)low;
                if (at > 0xfffff)
                    throw Bad(number, L.T($"開始番地 {at:X} が範囲外です", $"start address {at:X} is out of range"));
                start = (int)at;
            } else
                throw Bad(number, L.T($"読めない種類（{type:X2}）です", $"a type that cannot be read ({type:X2})"));
        }
        return blocks;
    }
    /// <summary>行の番号の付いたエラー。</summary>
    static InvalidDataException Bad(int number, string why) => new(L.T(
        $"Intel HEX の {number} 行目: {why}。",
        $"Line {number} of the Intel HEX: {why}."));
    /// <summary>バイト列を Intel HEX にする（1 行 16 バイト、行の終わりは CR LF）。</summary>
    /// <param name="address">先頭の番地。</param>
    /// <param name="data">中身。</param>
    /// <param name="exec">実行アドレス（開始番地のレコード 05 にする）。null なら書かない。</param>
    /// <returns>ファイルの中身。</returns>
    internal static byte[] Write(int address, byte[] data, int? exec = null) {
        var text = new StringBuilder();
        void Record(int at, int type, ReadOnlySpan<byte> bytes) {
            byte[] record = [(byte)bytes.Length, (byte)(at >> 8), (byte)at, (byte)type, .. bytes];
            text.Append(':').Append(Convert.ToHexString(record))
                .Append(((byte)-record.Sum(b => b)).ToString("X2")).Append("\r\n");
        }
        int upper = -1;
        for (int i = 0, n; i < data.Length; i += n) {
            int at = address + i;
            // A record does not cross 64KB: its 16-bit address would wrap. 1 つのレコードは 64KB の境をまたがない。
            n = Math.Min(Math.Min(16, data.Length - i), 0x10000 - (at & 0xffff));
            if (at >> 16 != upper) {
                upper = at >> 16;
                Record(0, 4, [(byte)(upper >> 8), (byte)upper]);
            }
            Record(at, 0, data.AsSpan(i, n));
        }
        if (exec is int run)
            Record(0, 5, [0, (byte)(run >> 16), (byte)(run >> 8), (byte)run]);
        Record(0, 1, []);
        return Encoding.ASCII.GetBytes(text.ToString());
    }
    /// <summary>ファイルの名前が Intel HEX のもの（.hex・.ihx）か。</summary>
    /// <param name="path">ファイルの名前。</param>
    /// <returns>そうなら <c>true</c>。</returns>
    internal static bool Named(string path) => Path.GetExtension(path).ToLowerInvariant() is ".hex" or ".ihx";
}
