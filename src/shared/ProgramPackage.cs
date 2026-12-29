// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

// A .e500 file: a program made of machine code and BASIC together, taken out of RAM to be handed to
// another emulator (this one, or the browser version, which has 256KB of internal RAM). It holds only
// the machine-code area and the BASIC program, in the machine's own form: no ROM, no hash of it, no
// other RAM (variables, files on E:), and no command to run it (the emulator that loads it decides).
// The area ends at BFBFFh on every RAM size, so its bytes go back to the same addresses. Made after
// the PC-G850 emulator's .g850 (PockeCom_PC-G850/Emulator/src/shared/ProgramPackage.cs).
//
//   0  "E500"                       4 bytes
//   4  version (1)                  1 byte
//   5  0                            1 byte
//   6  machine-code area size       3 bytes, low first (BFC00h - size up to BFBFFh; 0 = none)
//   9  machine-code bytes           3 bytes (written from BFC00h - size; the 00h bytes at the end of the area are left out)
//  12  BASIC bytes                  3 bytes (the program as SAVE writes it - BasicImage.IsSaved; 0 = none)
//  15  the machine code, then the BASIC program
// .e500 ファイル：機械語と BASIC を合わせたプログラムを RAM から取り出し、ほかのエミュレータ（この版や、内蔵 RAM が 256KB の
// ブラウザ版）へ渡すもの。入れるのは機械語エリアと BASIC のプログラムだけ（本体の形のまま）。ROM もそのハッシュも、ほかの RAM
// （変数、E: のファイル）も、実行の命令も入れない（実行の仕方は読み込むエミュレータが決める）。機械語エリアはどの RAM の大きさでも
// BFBFFh で終わるので、同じ番地へ戻せる。PC-G850 のエミュレータの .g850 にならった。
/// <summary>.e500 ファイル（機械語エリアと BASIC のプログラム）を作る・読む。</summary>
/// <param name="AreaSize">機械語エリアの大きさ（バイト。0 ならなし）。</param>
/// <param name="Code">機械語エリアの先頭からのバイト（終わりの 00h は除く）。</param>
/// <param name="Basic">BASIC のプログラム（SAVE と同じ形。なければ空）。</param>
internal sealed record ProgramPackage(int AreaSize, byte[] Code, byte[] Basic)
{
    /// <summary>形式の版。</summary>
    const byte Version = 1;
    /// <summary>ヘッダーの大きさ。</summary>
    const int Header = 15;
    /// <summary>機械語エリアの終わりの次（システムの番地の始まり）。</summary>
    const int AreaTop = 0xbfc00;
    /// <summary>機械語エリアのいちばん大きい値（内蔵 RAM 256KB の下端 80000h から）。</summary>
    const int MostArea = AreaTop - 0x80000;
    /// <summary>ファイルの印。</summary>
    static ReadOnlySpan<byte> Mark => "E500"u8;
    /// <summary>機械語エリアの先頭の番地。</summary>
    internal int AreaStart => AreaTop - AreaSize;

    /// <summary>今の RAM から取り出す。</summary>
    /// <param name="core">本体。</param>
    /// <returns>取り出したもの。</returns>
    /// <exception cref="InvalidOperationException">
    /// 機械語エリアが読めないとき、BASIC のプログラムが取り出せない形のとき、機械語エリアも BASIC のプログラムもないとき。
    /// </exception>
    internal static ProgramPackage Take(Core core) {
        if (MachineCodeArea.Read(core) is not { } area)
            throw new InvalidOperationException(L.T(
                "機械語エリアを読めません（メモリが初期化されていない可能性があります）。",
                "The machine-code area cannot be read (the memory may not be set up yet)."));
        byte[]? basic = BasicImage.Saved(core);
        if (basic is null && BasicImage.Unreadable(core) is { Length: > 0 } why)
            throw new InvalidOperationException(L.T(
                $"BASIC のプログラムを取り出せません（{why}）。",
                $"The BASIC program cannot be taken out ({why})."));
        byte[] code = area.Size == 0 ? [] : core.Dump(area.Start, area.Size);
        int used = code.Length;
        while (used > 0 && code[used - 1] == 0)
            used--;
        if (area.Size == 0 && basic is null)
            throw new InvalidOperationException(L.T(
                "機械語エリアも BASIC のプログラムもありません。",
                "There is no machine-code area and no BASIC program."));
        return new(area.Size, code[..used], basic ?? []);
    }

    /// <summary>ファイルの中身にする。</summary>
    /// <returns>ヘッダー、機械語、BASIC の順のバイト列。</returns>
    internal byte[] ToBytes() {
        var o = new byte[Header + Code.Length + Basic.Length];
        Mark.CopyTo(o);
        o[4] = Version;
        Put(o, 6, AreaSize);
        Put(o, 9, Code.Length);
        Put(o, 12, Basic.Length);
        Code.CopyTo(o, Header);
        Basic.CopyTo(o, Header + Code.Length);
        return o;
        static void Put(byte[] o, int at, int v) {
            o[at] = (byte)v;
            o[at + 1] = (byte)(v >> 8);
            o[at + 2] = (byte)(v >> 16);
        }
    }

    /// <summary>.e500 の印で始まるか。</summary>
    /// <param name="data">ファイルの中身。</param>
    /// <returns>始まれば <c>true</c>（中身が正しいかは <see cref="Parse"/> で確かめる）。</returns>
    internal static bool IsPackage(ReadOnlySpan<byte> data) => data.StartsWith(Mark);

    /// <summary>ファイルの中身を読む。</summary>
    /// <param name="data">ファイルの中身。</param>
    /// <returns>読んだもの。</returns>
    /// <exception cref="InvalidDataException">.e500 の形でないとき。</exception>
    internal static ProgramPackage Parse(byte[] data) {
        static InvalidDataException Bad(string ja, string en) =>
            new(L.T($".e500 ファイルとして読めません（{ja}）。", $"Not a .e500 file ({en})."));
        if (data.Length < Header || !IsPackage(data))
            throw Bad("印がありません", "no mark");
        if (data[4] != Version)
            throw Bad($"形式の版 {data[4]} は読めません", $"format version {data[4]} is not known");
        int area = Get(6), code = Get(9), basic = Get(12);
        if ((long)Header + code + basic != data.Length)
            throw Bad("長さが合いません", "the lengths do not add up");
        if (code > area || area > MostArea)
            throw Bad("機械語エリアの大きさが不正です", "bad machine-code area size");
        var package = new ProgramPackage(area, data[Header..(Header + code)], data[(Header + code)..]);
        if (basic > 0 && !BasicImage.IsSaved(package.Basic))
            throw Bad("BASIC のプログラムの形が不正です", "bad BASIC program");
        return package;
        int Get(int at) => data[at] | data[at + 1] << 8 | data[at + 2] << 16;
    }
}
