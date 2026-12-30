// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

// A BASIC program the machine saved (its own tokenised form) goes straight into
// RAM, with no LOAD typed and no CE-140F.
//
// The ROM keeps its data as a chain of named blocks from the bottom of the
// internal RAM + 18h: DATA (the variables), TEXT (the program), FUNCKEY, AER and
// so on. Each block starts FBh, an 8.3 name, then at +11h the bytes it takes
// up, at +16h the bytes in use, and at +19h the first again. One block holds
// the free space (takes up more than it uses): the variables as a rule, with
// the program packed up against the block after it; while lines are typed in
// PRO mode the ROM moves the program down and gives it the free space. The
// program block from +22h on is the very bytes of a saved file. The ROM keeps
// the program block's address in internal RAM CBh-CDh as well, and works from
// that, not from the chain.
//
// Loading here does what LOAD does: the program, packed up against the block
// after it, takes its room out of the free space; the block before it (the
// one with the free space, or the program's own when it is open) is given what
// is left; and CBh points at the new block. Checked against LOAD typed on the
// same machine, with the ROMs, RAM sizes, card and modes in the tests: the
// blocks and CBh come out byte for byte the same. Anything else - a layout of
// another kind, a file with a password, lines that do not add up - is left to
// LOAD.
// 本体が保存した形（中間コード）の BASIC を、LOAD を打たず CE-140F も使わずに RAM へ直接入れる。
// RAM には、内蔵 RAM の下端 +18h から名前付きの区画（DATA・TEXT・FUNCKEY・AER など）が並ぶ。各区画は FBh と
// 8.3 の名前で始まり、+11h に区画の大きさ、+16h に使っている大きさ、+19h にもう一度区画の大きさを持つ。
// 空きを持つ区画は1つ（ふつうは変数）で、プログラムは次の区画の前に詰めて置かれる（PRO で行を打つ間は、
// ROM がプログラムを下へ移し、プログラムの区画に空きを持たせる）。プログラムの区画の +22h から後ろは
// 保存したファイルと同じバイト。ROM はこの区画の番地を内部 RAM の CBh〜CDh にも持つ。
// ここでは LOAD と同じように、プログラムを次の区画の前に詰めて置き、残りの空きを前の区画に持たせ、
// CBh〜CDh をプログラムの区画の新しい番地に直す。
/// <summary>本体が保存した形の BASIC のプログラムを、RAM に直接入れる。</summary>
internal static class BasicImage
{
    /// <summary>
    /// BlockHeader：区画のヘッダーの大きさ（この後ろが保存したファイルと同じバイト）。ProgramAt：区画の先頭からプログラムの行までの位置
    /// （保存したファイルの +12h）。ChainStart：内蔵 RAM の下端から区画の並びまでの位置。
    /// </summary>
    const int BlockHeader = 0x22, ProgramAt = 0x34, ChainStart = 0x18;
    /// <summary>内蔵 RAM の上端の次の番地（下端は、これから内蔵 RAM の容量を引いた番地）。</summary>
    const int InternalRamEnd = 0xc0000;
    /// <summary>プログラムの区画の名前（+1 からの 12 バイト、8.3 の形）。</summary>
    static readonly byte[] TextName = "TEXT    BAS "u8.ToArray();
    /// <summary>プログラムを入れても空きとして残す大きさ（ROM が作業に使う分。LOAD より厳しめ）。</summary>
    const int Margin = 0x100;
    /// <summary>下位から並んだ3バイトを数にする。</summary>
    /// <param name="bytes">3 バイト以上の並び（先頭の3バイトを読む）。</param>
    /// <returns>24 ビットの値。</returns>
    static int Le3(ReadOnlySpan<byte> bytes) => bytes[0] | bytes[1] << 8 | bytes[2] << 16;
    /// <summary>数を下位から3バイトで書く。</summary>
    /// <param name="bytes">書き込み先。</param>
    /// <param name="at">書き始める位置。</param>
    /// <param name="value">書く値（下位 24 ビット）。</param>
    static void Put3(byte[] bytes, int at, int value) {
        bytes[at] = (byte)value;
        bytes[at + 1] = (byte)(value >> 8);
        bytes[at + 2] = (byte)(value >> 16);
    }

    // The file as SAVE writes it: FF 00 00 00, the start (34h) and the end of the
    // program counted from the block's start, eight bytes of password, 0D, the
    // lines, FF. Each line is its number (high byte first), its length, the
    // tokens and 0D; the numbers rise.
    /// <summary>本体が保存した形のプログラムか（パスワードなし、行の並びが正しい）。</summary>
    /// <param name="file">ファイルの中身。</param>
    /// <returns>
    /// 先頭の形、パスワードなし、行番号が昇順（1〜65279）、各行の長さと 0Dh、最後の FFh がすべて正しければ true。
    /// </returns>
    internal static bool IsSaved(byte[] file) {
        if (file.Length < 0x14 || file[0] != 0xff || file[1] != 0 || file[2] != 0 || file[3] != 0)
            return false;
        if (Le3(file.AsSpan(4)) != ProgramAt || Le3(file.AsSpan(7)) != BlockHeader + file.Length - 1)
            return false;
        // A password hides the program; the ROM itself refuses to save one, so such a file is left to LOAD.
        for (int i = 10; i < 18; i++)
            if (file[i] != 0)
                return false;
        if (file[0x12] != 0x0d || file[^1] != 0xff)
            return false;
        int at = 0x13, last = 0;
        int linesEnd = file.Length - 1;
        while (at < linesEnd) {
            if (at + 3 > linesEnd)
                return false;
            int number = file[at] << 8 | file[at + 1], length = file[at + 2];
            if (number <= last || number > 65279 || length < 1)
                return false;
            if (at + 3 + length > linesEnd || file[at + 2 + length] != 0x0d)
                return false;
            last = number;
            at += 3 + length;
        }
        return at == linesEnd;
    }
    /// <summary>本体が保存した形のプログラムを、順につないで1つにする。</summary>
    /// <param name="programs">つなぐプログラム（null は、取り出せなかったもの）。</param>
    /// <returns>つないだもの。null があるか、行番号が昇順にならなければ null。</returns>
    internal static byte[]? Join(byte[]?[] programs) {
        var joined = new List<byte>();
        foreach (byte[]? program in programs) {
            if (program is null || !IsSaved(program))
                return null;
            joined.AddRange(joined.Count == 0 ? program[..^1] : program[0x13..^1]);
        }
        joined.Add(0xff);
        byte[] file = joined.ToArray();
        Put3(file, 7, BlockHeader + file.Length - 1);
        return IsSaved(file) ? file : null;
    }
    /// <summary>区画1つ：先頭の番地、大きさ、使っている大きさ。</summary>
    /// <param name="At">区画の先頭の番地。</param>
    /// <param name="Size">区画の大きさ（バイト。+11h の値）。</param>
    /// <param name="Used">使っている大きさ（バイト。+16h の値）。</param>
    /// <param name="Text">プログラムの区画（TEXT    BAS）か。</param>
    readonly record struct Block(int At, int Size, int Used, bool Text);
    /// <summary>区画の並びを読む（形が違えば null）。</summary>
    /// <param name="core">本体。</param>
    /// <returns>内蔵 RAM の下端 +18h からの区画（最大 64 個）。FBh で始まらない所で終わる。大きさの合わない区画があるか、区画が1つもなければ null。</returns>
    static List<Block>? Chain(Core core) {
        int bottom = InternalRamEnd - core.InternalKB * 1024, at = bottom + ChainStart;
        var blocks = new List<Block>();
        while (at < InternalRamEnd - BlockHeader && blocks.Count < 64) {
            var header = core.Dump(at, 0x1c);
            if (header[0] != 0xfb)
                break;
            int size = Le3(header.AsSpan(0x11)), used = Le3(header.AsSpan(0x16));
            if (size < used || used < 0x1c || Le3(header.AsSpan(0x19)) != size || at + size > InternalRamEnd)
                return null;
            blocks.Add(new(at, size, used, header.AsSpan(1, 12).SequenceEqual(TextName)));
            at += size;
        }
        return blocks.Count > 0 ? blocks : null;
    }
    // CALL is the token FE 31; an address written &H... follows as its characters
    // (CALL &HBE000 is FE 31 26 48 42 45 30 30 30, the space dropped). A number
    // written in decimal is stored as 1D and BCD and is not looked for.
    /// <summary>RAM の BASIC のプログラムにある `CALL &amp;H…` の番地（出てくる順、重なりなし）。</summary>
    /// <param name="core">本体。</param>
    /// <returns>番地の一覧（16 進 6 桁まで、FFFFFh 以下。10 進で書いた番地は含まない）。プログラムの区画が見つからなければ空。</returns>
    /// <remarks>プログラムの区画は、内部 RAM の CBh〜CDh が指すものを使う。</remarks>
    internal static List<int> CallAddresses(Core core) {
        var found = new List<int>();
        int at = Le3(core.InternalMemory().AsSpan(0xcb));
        // A text block too short to hold a program (RAM not as the ROM leaves it) has no CALL.
        // プログラムが入らないほど短い区画（RAM の中身が、ROM の残す形になっていないとき）には CALL はない。
        if (Chain(core)?.Find(b => b.At == at && b.Text) is not { Text: true } text || text.Used <= ProgramAt)
            return found;
        byte[] program = core.Dump(text.At + ProgramAt, text.Used - ProgramAt);
        for (int i = 0; i + 4 < program.Length; i++) {
            bool callHex = program[i] == 0xfe && program[i + 1] == 0x31
                && program[i + 2] == (byte)'&' && program[i + 3] == (byte)'H';
            if (!callHex)
                continue;
            int j = i + 4, address = 0, digits = 0;
            for (; j < program.Length && digits < 6 && Uri.IsHexDigit((char)program[j]); j++, digits++)
                address = address << 4 | Convert.ToInt32(((char)program[j]).ToString(), 16);
            if (digits > 0 && address <= 0xfffff && !found.Contains(address))
                found.Add(address);
        }
        return found;
    }
    /// <summary>
    /// FormAt：区画の先頭からプログラムの形のバイトまで（そのビット 3（TextForm）が、TEXT コマンドで文字の形になっている印）。
    /// PasswordAt：区画の先頭からパスワードの 8 バイトまで（なければすべて 0）。
    /// </summary>
    const int FormAt = BlockHeader + 2, TextForm = 8, PasswordAt = BlockHeader + 10;
    // The ROM tidies the blocks when it switches off, and keeps CBh-CDh at 0 after
    // a reset until BASIC is entered; then the one TEXT block is the program's.
    // ROM は電源を切るときに区画を並べ直し、リセットのあとは BASIC に入るまで CBh〜CDh を 0 にしておく。そのときは、1 つしかない TEXT の区画とする。
    /// <summary>ROM がプログラムの区画としている TEXT の区画（内部 RAM の CBh〜CDh が指すもの）。</summary>
    /// <param name="core">本体。</param>
    /// <param name="blocks">区画の並び。</param>
    /// <returns>プログラムの区画。なければ null。</returns>
    static Block? ProgramBlock(Core core, List<Block> blocks) {
        int at = Le3(core.InternalMemory().AsSpan(0xcb));
        var texts = blocks.FindAll(b => b.Text);
        if (texts.Find(b => b.At == at) is { Text: true } pointed)
            return pointed;
        bool off = (Native.e500_status(core.Handle) & 1) != 0;
        return (at == 0 || off) && texts.Count == 1 ? texts[0] : null;
    }
    /// <summary>RAM にある BASIC のプログラムを、本体が保存した形（SAVE と同じ）で取り出す。</summary>
    /// <remarks>実行して書き換わった飛び先は、打ち込んだときの形に戻す（<see cref="BasicText.RestoreTargets"/>）。</remarks>
    /// <param name="core">本体。</param>
    /// <returns>保存した形のバイト列。プログラムがない、パスワードが付いている、形が合わなければ null。</returns>
    internal static byte[]? Saved(Core core) {
        // A program of no lines is the 13h bytes before the lines and FF.
        // 行のないプログラムは、行の前の 13h バイトと FF だけ。
        if (Chain(core) is not { } blocks || ProgramBlock(core, blocks) is not { } text
            || text.Used <= BlockHeader + 0x14)
            return null;
        byte[] file = core.Dump(text.At + BlockHeader, text.Used - BlockHeader);
        return IsSaved(file) ? BasicText.RestoreTargets(file) : null;
    }
    /// <summary><see cref="Saved"/> が null を返した理由：プログラムはあるが、今の形では取り出せないとき。</summary>
    /// <param name="core">本体。</param>
    /// <returns>短い説明。プログラムがない（か理由が分からない）なら ""。</returns>
    internal static string Unreadable(Core core) {
        if (Chain(core) is not { } blocks)
            return "";
        // A password changes the block's name too, so it is looked for by CBh-CDh alone.
        // パスワードが付くと区画の名前も変わるので、CBh〜CDh だけで探す。
        int at = Le3(core.InternalMemory().AsSpan(0xcb));
        if (blocks.Exists(b => b.At == at) && core.Dump(at + PasswordAt, 8).Any(b => b != 0))
            return L.T("パスワードが付いています", "it has a password");
        if (ProgramBlock(core, blocks) is { } text && (core.Dump(text.At + FormAt, 1)[0] & TextForm) != 0)
            return L.T("TEXT コマンドで文字の形になっています", "it is in text form, by the TEXT command");
        return "";
    }
    /// <summary>区画の並びの空き領域（バイト。並びが読めなければ -1）。</summary>
    /// <param name="core">本体。</param>
    /// <returns>各区画の、大きさと使っている大きさの差の合計（バイト）。並びが読めなければ -1。</returns>
    internal static int FreeBytes(Core core) {
        var blocks = Chain(core);
        if (blocks is null)
            return -1;
        return blocks.Sum(b => b.Size - b.Used);
    }
    /// <summary>
    /// テスト用：区画の並び（番地・大きさ・使っている中身）と内部 RAM の CBh〜CDh を1つのバイト列にしたもの。
    /// </summary>
    /// <remarks>使い方：直接入れたものと LOAD で入れたものを比べるテストで使う。</remarks>
    /// <param name="core">本体。</param>
    /// <returns>CBh〜CDh の3バイトに続けて、区画ごとに番地（4 バイト）・大きさ（4 バイト）・使っている中身を並べたもの。</returns>
    internal static byte[] TestImage(Core core) {
        var image = new List<byte>(core.InternalMemory().AsSpan(0xcb, 3).ToArray());
        foreach (var b in Chain(core) ?? []) {
            image.AddRange(BitConverter.GetBytes(b.At));
            image.AddRange(BitConverter.GetBytes(b.Size));
            image.AddRange(core.Dump(b.At, b.Used));
        }
        return image.ToArray();
    }
    /// <summary>プログラムを RAM に入れる。</summary>
    /// <param name="core">本体</param>
    /// <param name="file">本体が保存した形のファイル（IsSaved が true のもの）</param>
    /// <returns>入れたら true。RAM の区画の並びが想定した形でなければ、何も変えずに false</returns>
    /// <exception cref="InvalidOperationException">空きが足りない</exception>
    /// <remarks>
    /// 今は状態保存できない（<see cref="Core.CanSnapshot"/> が false）とき、プログラムの区画が1つでないとき、
    /// CBh〜CDh がプログラムの区画を指していないときも false。
    /// 内部 RAM（CBh）を先に書き、次に区画を書く。
    /// </remarks>
    internal static bool Load(Core core, byte[] file) {
        if (!IsSaved(file) || !core.CanSnapshot)
            return false;
        var blocks = Chain(core);
        if (blocks is null)
            return false;
        int textIndex = blocks.FindIndex(b => b.Text);
        if (textIndex < 1 || blocks.FindAll(b => b.Text).Count != 1)
            return false;
        var imem = core.InternalMemory();
        if (Le3(imem.AsSpan(0xcb)) != blocks[textIndex].At)
            return false;
        var text = blocks[textIndex];
        var before = blocks[textIndex - 1];
        int size = BlockHeader + file.Length;
        // The program is packed up against the block after it, as LOAD leaves it;
        // the block before takes the room left over. That block holds the free
        // space, or the program does (open for typing in PRO mode).
        int top = text.At + text.Size, at = top - size;
        bool open = text.Size > text.Used, beforeFree = before.Size > before.Used;
        if (!open && !beforeFree)
            return false;
        int room = at - (before.At + before.Used);
        if (room < Margin) {
            int free = Math.Max(0, top - before.At - before.Used - Margin);
            throw new InvalidOperationException(L.T(
                $"プログラムが入りきりません（{size}バイト必要で、空きは{free}バイト）。",
                $"The program does not fit ({size} bytes needed, {free} free)."));
        }
        var block = new byte[size];
        core.Dump(text.At, BlockHeader).CopyTo(block, 0);
        Put3(block, 0x11, size);
        Put3(block, 0x16, size);
        Put3(block, 0x19, size);
        file.CopyTo(block, BlockHeader);
        var head = core.Dump(before.At, 0x1c);
        Put3(head, 0x11, at - before.At);
        Put3(head, 0x19, at - before.At);
        // Internal RAM first: it is the one step that can still refuse, and then nothing has been written.
        if (at != text.At)
            core.WriteInternalMemory(0xcb, [(byte)at, (byte)(at >> 8), (byte)(at >> 16)]);
        core.Write(at, block);
        core.Write(before.At, head);
        return true;
    }
}
