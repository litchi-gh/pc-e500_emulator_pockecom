// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using System.IO.Compression;
namespace PokeCom;

// Pictures and sound written by hand: two colours and one channel need no
// graphics or audio library, so they are the same on every system.
/// <summary>LCD と CE-126P の紙を PNG に、音を WAV にする（画像・音声のライブラリを使わない）。</summary>
internal static class Png
{
    /// <summary>240×32 のドットを、1ドット scale ピクセルの PNG にする（点灯は濃い色、消灯は液晶の緑）。</summary>
    /// <param name="pixels">LCD のドット（240×32、左上から横に並べたもの。0 でなければ点灯。<see cref="Core.Pixels"/>）。</param>
    /// <param name="scale">1ドットのピクセル数（1 以上）。</param>
    /// <returns>PNG ファイルの中身（幅 240×<paramref name="scale"/>、高さ 32×<paramref name="scale"/>）。</returns>
    internal static byte[] Lcd(byte[] pixels, int scale = 4) =>
        Encode(240 * scale, 32 * scale, (x, y) => pixels[y / scale * 240 + x / scale] != 0, [181, 202, 125, 53, 75, 48]);
    /// <summary>紙の全体を PNG にする（白地に黒）。</summary>
    /// <remarks>
    /// 紙の行を <paramref name="font"/> の文字で描く。1文字は <see cref="PrinterPaper.CellWidth"/> ドットの幅で、
    /// フォントの1バイトが縦1列（ビット 0 が上、8 ドット）。フォントにない文字コードは空白にする。
    /// </remarks>
    /// <param name="paper">CE-126P の紙。</param>
    /// <param name="font">ROM のフォント（文字コード 20h から、1文字 <see cref="PrinterPaper.CellWidth"/> バイト。<see cref="Core.Font"/>）。</param>
    /// <param name="scale">1ドットのピクセル数（1 以上）。</param>
    /// <returns>PNG ファイルの中身（幅 <see cref="PrinterPaper.Width"/>、高さ <see cref="PrinterPaper.Height"/> の <paramref name="scale"/> 倍）。</returns>
    internal static byte[] Paper(PrinterPaper paper, byte[] font, int scale = 2) {
        int width = PrinterPaper.Width, height = paper.Height;
        var ink = new bool[width * height];
        for (int row = 0; row < paper.Count; row++) {
            var line = paper.Lines[row];
            int top = PrinterPaper.Margin + row * PrinterPaper.LineHeight;
            for (int col = 0; col < Math.Min(PrinterPaper.Columns, line.Length); col++) {
                int at = (line[col] - 0x20) * PrinterPaper.CellWidth;
                if (at < 0 || at + PrinterPaper.CellWidth > font.Length)
                    continue;
                int left = PrinterPaper.Margin + col * PrinterPaper.CellWidth;
                for (int x = 0; x < PrinterPaper.CellWidth; x++)
                    for (int y = 0; y < 8; y++)
                        if ((font[at + x] >> y & 1) != 0)
                            ink[(top + y) * width + left + x] = true;
            }
        }
        return Encode(
            width * scale, height * scale, (x, y) => ink[y / scale * width + x / scale], [255, 255, 255, 40, 40, 48]);
    }
    /// <summary>2色の絵を PNG にする。</summary>
    /// <remarks>8 ビットのパレット形式（色の種類 3）、各行のフィルタはなし。</remarks>
    /// <param name="width">幅（ピクセル）。</param>
    /// <param name="height">高さ（ピクセル）。</param>
    /// <param name="on">ピクセル (x, y) を on の色にするか。</param>
    /// <param name="palette">地の色と、on が true の所の色（RGB を3バイトずつ）</param>
    /// <returns>PNG ファイルの中身。</returns>
    static byte[] Encode(int width, int height, Func<int, int, bool> on, byte[] palette) {
        var raw = new byte[height * (width + 1)];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                raw[y * (width + 1) + 1 + x] = on(x, y) ? (byte)1 : (byte)0;
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true))
            z.Write(raw);
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 3;
        Chunk(file, "IHDR", header);
        Chunk(file, "PLTE", palette);
        Chunk(file, "IDAT", packed.ToArray());
        Chunk(file, "IEND", []);
        return file.ToArray();
    }
    /// <summary>PNG のチャンクを1つ書く（長さ、種類、データ、CRC-32）。</summary>
    /// <param name="to">書く先。</param>
    /// <param name="type">チャンクの種類（ASCII の4文字。例：<c>IHDR</c>）。</param>
    /// <param name="data">チャンクのデータ。</param>
    static void Chunk(Stream to, string type, byte[] data) {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        to.Write(word);
        var body = new byte[4 + data.Length];
        for (int i = 0; i < 4; i++)
            body[i] = (byte)type[i];
        data.CopyTo(body, 4);
        to.Write(body);
        uint crc = 0xffffffff;
        foreach (byte b in body) {
            crc ^= b;
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xedb88320 : crc >> 1;
        }
        BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
        to.Write(word);
    }
    /// <summary>48kHz・16ビット・モノラルの WAV。</summary>
    /// <param name="samples">サンプル（48kHz・16 ビット）。</param>
    /// <returns>WAV ファイルの中身（RIFF のヘッダーと data）。</returns>
    internal static byte[] Wave(IReadOnlyCollection<short> samples) {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        int bytes = samples.Count * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(48000);
        writer.Write(96000);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);
        foreach (short s in samples)
            writer.Write(s);
        writer.Flush();
        return file.ToArray();
    }
}
