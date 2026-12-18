// SPDX-License-Identifier: MIT
// Copied from pc-e500_tools (DisAssembler/src/E500Disassembler.Core/Decoder.cs),
// Copyright (c) 2026 litchi-gh, MIT License.
// Used here to read machine code (Sc62015Decoder) and to tell whether bytes are what an assembler writes.
using E500Assembler;

namespace E500Disassembler;

/// <summary>逆アセンブルした命令1つ。</summary>
/// <param name="Address">命令の番地（PRE があれば PRE の番地）。</param>
/// <param name="Bytes">命令のバイト（PRE を含む）。</param>
/// <param name="Mnemonic">ニーモニック（大文字。例：<c>MV</c>、<c>JRNZ</c>）。</param>
/// <param name="Operands">オペランド（例：<c>A</c>、<c>$12</c>、<c>(BP+$10)</c>、<c>[X++]</c>、<c>[$B0000]</c>）。数は $ と 16 進で書く。</param>
/// <param name="Note">行に添える注記（この写しでは入れない）。</param>
/// <param name="BranchTarget">JP・JR・CALL などの行き先の番地（20 ビット）。行き先が決まらない（レジスタや内部メモリの番地への JP）、分岐でなければ null。</param>
internal sealed record DecodedLine(
    int Address,
    byte[] Bytes,
    string Mnemonic,
    string[] Operands,
    string Note = "",
    int? BranchTarget = null)
{
    /// <summary>データ（DB）の行か。</summary>
    public bool IsData => Mnemonic == "DB";
}

/// <summary>SC62015 の機械語を、1命令ずつ逆アセンブルする（pc-e500_tools の逆アセンブラの写し）。</summary>
/// <param name="data">機械語。</param>
/// <param name="origin"><paramref name="data"/> の先頭の番地。</param>
internal sealed class Decoder(byte[] data, int origin)
{
    /// <summary>レジスタの番号（下位3ビット）ごとの名前。</summary>
    private static readonly string[] Registers = ["A", "IL", "BA", "I", "X", "Y", "U", "S"];
    /// <summary>幅（0〜3）ごとの転送命令の名前。</summary>
    private static readonly string[] MoveNames = ["MV", "MVW", "MVP", "MVL"];
    /// <summary>命令の途中で機械語が終わったときに投げる。</summary>
    private sealed class EndOfInput : Exception;
    /// <summary>命令にならないバイト（予約の命令、続けた PRE、正しくない番地の形）のときに投げる。</summary>
    /// <param name="message">理由。</param>
    private sealed class InvalidEncoding(string message) : Exception(message);
    /// <summary>cursor：次に読む位置、start：今の命令の先頭、memoryIndex：今の命令の中で何番目の内部メモリのオペランドか。</summary>
    private int cursor, start, memoryIndex;
    /// <summary>1つ目・2つ目の内部メモリのオペランドの番地の形（0 (n)、1 (BP+n)、2 (PX/PY+n)、3 (BP+PX/PY)。PRE で決まる）。</summary>
    private int firstMode = 1, secondMode = 1;
    /// <summary>数を $ と 16 進で書く。</summary>
    /// <param name="n">数。</param>
    /// <param name="width">桁数。</param>
    /// <returns>例：<c>$0A</c>。</returns>
    private static string Hex(int n, int width = 2) => "$" + n.ToString("X" + width);
    /// <summary>PRE（番地の形を変える前置き）のバイトか。</summary>
    /// <param name="op">バイト。</param>
    /// <returns>21h〜27h、30h〜37h なら true。</returns>
    internal static bool IsPrefix(int op) => op is >= 0x21 and <= 0x27 or >= 0x30 and <= 0x37;
    /// <summary>PRE のバイトから、1つ目・2つ目の内部メモリのオペランドの番地の形を決める。</summary>
    /// <param name="op">PRE のバイト。</param>
    /// <returns>（1つ目の形, 2つ目の形）。PRE でなければ (1, 1)（どちらも (BP+n)）。</returns>
    private static (int, int) Modes(int op) => op switch {
        0x21 => (1, 3),
        0x22 => (1, 0),
        0x23 => (1, 2),
        0x24 => (3, 1),
        0x25 => (3, 3),
        0x26 => (3, 0),
        0x27 => (3, 2),
        0x30 => (0, 1),
        0x31 => (0, 3),
        0x32 => (0, 0),
        0x33 => (0, 2),
        0x34 => (2, 1),
        0x35 => (2, 3),
        0x36 => (2, 0),
        0x37 => (2, 2),
        _ => (1, 1)
    };
    /// <summary>次の1バイトを読み、位置を進める。</summary>
    /// <returns>読んだバイト。</returns>
    /// <exception cref="EndOfInput">機械語の終わりを越えた。</exception>
    private int Byte() => cursor < data.Length ? data[cursor++] : throw new EndOfInput();
    /// <summary>下位から並んだ <paramref name="size"/> バイトを読む。</summary>
    /// <param name="size">バイト数（1〜3）。</param>
    /// <returns>読んだ値。</returns>
    private int Value(int size) {
        int v = 0;
        for (int i = 0; i < size; i++)
            v |= Byte() << (i * 8);
        return v;
    }
    /// <summary>即値を読んでオペランドの形にする。</summary>
    /// <param name="size">バイト数（1〜3）。</param>
    /// <returns>$ と 16 進（バイト数×2 桁）。</returns>
    private string Immediate(int size) => Hex(Value(size), size * 2);
    /// <summary>3 バイトの番地を読み、下位 20 ビットをオペランドの形にする。</summary>
    /// <returns>$ と 16 進 5 桁。</returns>
    private string Address20() => Hex(Value(3) & 0xfffff, 5);
    /// <summary>内部メモリのオペランドを1つ読む（番地の形は PRE で決まった 1つ目・2つ目のもの）。</summary>
    /// <returns>例：<c>($EC)</c>、<c>(BP+$10)</c>、<c>(PX+$02)</c>、<c>(BP+PY)</c>。</returns>
    private string Memory() {
        int index = memoryIndex++, mode = index == 0 ? firstMode : secondMode, n = Byte();
        string pointer = index == 0 ? "PX" : "PY";
        return mode switch {
            0 => $"({Hex(n)})",
            1 => $"(BP+{Hex(n)})",
            2 => $"({pointer}+{Hex(n)})",
            _ => $"(BP+{pointer})"
        };
    }
    /// <summary>レジスタの番号の名前。</summary>
    /// <param name="code">番号（下位3ビットを使う）。</param>
    /// <returns>A・IL・BA・I・X・Y・U・S のどれか。</returns>
    private static string Reg(int code) => Registers[code & 7];
    /// <summary>外部メモリの番地を指すレジスタの書き方を、モードのバイトから決める。</summary>
    /// <param name="mode">モードのバイト（下位3ビットがレジスタ、上位4ビットが形）。</param>
    /// <returns>例：<c>X</c>、<c>X++</c>、<c>--X</c>（変位付きはレジスタだけ）。</returns>
    /// <exception cref="InvalidEncoding">上位4ビットが 0・2・3・8・C 以外。</exception>
    private static string Index(int mode) {
        string r = Reg(mode);
        return (mode & 0xf0) switch {
            0 => r,
            0x20 => r + "++",
            0x30 => "--" + r,
            0x80 or 0xc0 => r,
            _ => throw new InvalidEncoding("invalid index mode")
        };
    }
    /// <summary>変位の符号。</summary>
    /// <param name="mode">モードのバイト（ビット 6 が符号）。</param>
    /// <returns>+ か -。</returns>
    private static string Sign(int mode) => (mode & 0x40) == 0 ? "+" : "-";
    /// <summary>変位があれば読んで、符号付きの形にする。</summary>
    /// <param name="mode">モードのバイト（ビット 7 が変位あり）。</param>
    /// <returns>例：<c>+$04</c>。変位がなければ空文字列。</returns>
    private string Displacement(int mode) => (mode & 0x80) == 0 ? "" : Sign(mode) + Immediate(1);
    /// <summary>外部メモリの番地（[ ]）のオペランドと、あれば内部メモリのオペランドを、機械語の並びのとおりに読む。</summary>
    /// <param name="indirect">番地を内部メモリから取る形（[(n)] など）か。</param>
    /// <param name="hasMemory">内部メモリのオペランドもあるか（MV (n),[X] などの形）。</param>
    /// <param name="store">外部メモリへ書く向きか（内部メモリのオペランドを読む順が変わる）。</param>
    /// <returns>External：[ ] で囲んだ外部メモリのオペランド。Internal：内部メモリのオペランド（なければ null）。</returns>
    private (string External, string? Internal) Indexed(bool indirect, bool hasMemory, bool store) {
        int mode = Byte();
        string? external = null, memory = null;
        if (indirect && store)
            external = Memory();
        if (hasMemory)
            memory = Memory();
        if (indirect && !store)
            external = Memory();
        external ??= Index(mode);
        string displacement = Displacement(mode);
        return ($"[{external}{displacement}]", memory);
    }
    /// <summary>今の命令（start から cursor の前まで）の行を作る。</summary>
    /// <param name="m">ニーモニック。</param>
    /// <param name="args">オペランド。</param>
    /// <returns>行き先のない行。</returns>
    private DecodedLine Line(string m, params string[] args) => new(origin + start, data[start..cursor], m, args);
    /// <summary>分岐の命令の行を作る。</summary>
    /// <param name="m">ニーモニック。</param>
    /// <param name="value">オペランドに書く番地。</param>
    /// <param name="width">番地の桁数（16 進）。</param>
    /// <param name="target">行き先の番地（20 ビット）。</param>
    /// <returns>行き先の付いた行。</returns>
    private DecodedLine Branch(string m, int value, int width, int target) =>
        Line(m, Hex(value, width)) with {
            BranchTarget = target
        };
    /// <summary>レジスタ2つの命令（ADD BA,X、EX X,Y、MV X,Y など）を読む。</summary>
    /// <param name="m">ニーモニック。</param>
    /// <param name="wide">ED・FD の形か（番号 0・2 を BA、1・3 を I と読む）。</param>
    /// <returns>オペランドが、次のバイトのビット 4〜6 のレジスタと、ビット 0〜2 のレジスタの行。</returns>
    private DecodedLine PairRegisters(string m, bool wide = false) {
        // ED/FD use the wide register selector: 0/2=BA, 1/3=I.
        // ROM 8.5 uses FD 01, FD 10 and FD 05, among other aliases.
        // Keep noncanonical encodings as DB via Matches(), but describe their
        // actual operands rather than incorrectly naming A/IL.
        // 番号のレジスタ名（wide なら 0・1 を BA・I に読み替える）。
        string Register(int code) => wide && (code & 7) < 2 ? Reg((code & 7) + 2) : Reg(code);
        int mode = Byte();
        return Line(m, Register(mode >> 4), Register(mode));
    }
    /// <summary>内部メモリのオペランド2つの命令（MV (m),(n) など）を読む。</summary>
    /// <param name="m">ニーモニック。</param>
    /// <returns>行。</returns>
    private DecodedLine PairMemory(string m) => Line(m, Memory(), Memory());
    /// <summary>offset から1命令を CPU が実行するとおりに読む。</summary>
    /// <param name="offset">命令の先頭（PRE があれば PRE）の位置。</param>
    /// <param name="prefix">PRE のバイト（なければ null）。あれば先頭の1バイトを PRE として飛ばす。</param>
    /// <returns>読んだ行。</returns>
    /// <exception cref="EndOfInput">命令の途中で機械語が終わった。</exception>
    /// <exception cref="InvalidEncoding">予約の命令（20h・BFh）、PRE の後ろの PRE、正しくないモードのバイト。</exception>
    private DecodedLine DecodeAt(int offset, int? prefix) {
        start = offset;
        cursor = offset;
        memoryIndex = 0;
        (firstMode, secondMode) = prefix.HasValue ? Modes(prefix.Value) : (1, 1);
        if (prefix.HasValue)
            Byte();
        int instructionAddress = origin + cursor;
        int op = Byte();
        switch (op) {
            case 0x00:
                return Line("NOP");
            case 0x01:
                return Line("RETI");
            case 0x02:
            case 0x04:
            case 0x14:
            case 0x15:
            case 0x16:
            case 0x17: {
                    int v = Value(2);
                    string m = op switch {
                        2 => "JP",
                        4 => "CALL",
                        0x14 => "JPZ",
                        0x15 => "JPNZ",
                        0x16 => "JPC",
                        _ => "JPNC"
                    };
                    return Branch(m, v, 4, (instructionAddress & 0xf0000) | v);
                }
            case 0x03:
            case 0x05: {
                    int v = Value(3) & 0xfffff;
                    return Branch(op == 3 ? "JPF" : "CALLF", v, 5, v);
                }
            case 0x06:
                return Line("RET");
            case 0x07:
                return Line("RETF");
            case >= 0x08 and <= 0x0f:
                return Line("MV", Reg(op), op < 0x0a ? Immediate(1) : op < 0x0c ? Immediate(2) : Address20());
            case 0x10:
                return Line("JP", Memory());
            case 0x11:
                return Line("JP", Reg(Byte()));
            case 0x12:
            case 0x13:
            case >= 0x18 and <= 0x1f: {
                    int delta = Byte();
                    bool negative = (op & 1) != 0;
                    string m = op < 0x18 ? "JR" : new[] { "JRZ", "JRNZ", "JRC", "JRNC" }[(op - 0x18) / 2];
                    int signedDelta = negative ? -delta : delta;
                    int target = (instructionAddress & 0xf0000) | ((instructionAddress + 2 + signedDelta) & 0xffff);
                    return Line(m, (negative ? "-" : "+") + Hex(delta)) with {
                        BranchTarget = target
                    };
                }
            case 0x20:
            case 0xbf:
                throw new InvalidEncoding("reserved opcode");
            case >= 0x28 and <= 0x2f:
            case >= 0x38 and <= 0x3f:
                return Line(op < 0x30 ? "PUSHU" : "POPU", (op & 7) == 6 ? "F" : (op & 7) == 7 ? "IMR" : Reg(op));
            case >= 0x40 and <= 0x43:
            case >= 0x48 and <= 0x4b:
            case >= 0x50 and <= 0x53:
            case >= 0x58 and <= 0x5b: {
                    string m = new[] { "ADD", "SUB", "ADC", "SBC" }[(op - 0x40) / 8];
                    return (op & 3) switch {
                        0 => Line(m, "A", Immediate(1)),
                        1 => Line(m, Memory(), Immediate(1)),
                        2 => Line(m, "A", Memory()),
                        _ => Line(m, Memory(), "A")
                    };
                }
            case >= 0x44 and <= 0x46:
                return PairRegisters("ADD");
            case >= 0x4c and <= 0x4e:
                return PairRegisters("SUB");
            case 0x47:
                return Line("PMDF", Memory(), Immediate(1));
            case 0x57:
                return Line("PMDF", Memory(), "A");
            case 0x4f:
                return Line("PUSHS", "F");
            case 0x5f:
                return Line("POPS", "F");
            case 0x54:
                return PairMemory("ADCL");
            case 0x5c:
                return PairMemory("SBCL");
            case 0x55:
                return Line("ADCL", Memory(), "A");
            case 0x5d:
                return Line("SBCL", Memory(), "A");
            case 0x56:
            case 0x5e: {
                    var x = Indexed(false, true, op == 0x5e);
                    return op == 0x56 ? Line("MVL", x.Internal!, x.External) : Line("MVL", x.External, x.Internal!);
                }
            case >= 0x60 and <= 0x6b:
            case >= 0x70 and <= 0x73:
            case >= 0x78 and <= 0x7b: {
                    string m = op < 0x64 ? "CMP" : op < 0x68 ? "TEST" : op < 0x70 ? "XOR" : op < 0x78 ? "AND" : "OR";
                    return (op & 3) switch {
                        0 => Line(m, "A", Immediate(1)),
                        1 => Line(m, Memory(), Immediate(1)),
                        2 => Line(m, "[" + Address20() + "]", Immediate(1)),
                        _ => Line(m, Memory(), "A")
                    };
                }
            case 0x6c:
            case 0x7c:
                return Line(op == 0x6c ? "INC" : "DEC", Reg(Byte()));
            case 0x6d:
            case 0x7d:
                return Line(op == 0x6d ? "INC" : "DEC", Memory());
            case 0x6e:
            case 0x76:
            case 0x7e:
                return PairMemory(op == 0x6e ? "XOR" : op == 0x76 ? "AND" : "OR");
            case 0x6f:
            case 0x77:
            case 0x7f:
                return Line(op == 0x6f ? "XOR" : op == 0x77 ? "AND" : "OR", "A", Memory());
            case 0x74:
                return Line("MV", "A", "B");
            case 0x75:
                return Line("MV", "B", "A");
            case >= 0x80 and <= 0x87:
                return Line("MV", Reg(op), Memory());
            case >= 0x88 and <= 0x8f:
                return Line("MV", Reg(op), "[" + Address20() + "]");
            case >= 0x90 and <= 0x96:
            case >= 0x98 and <= 0x9e:
                return Line("MV", Reg(op), Indexed(op >= 0x98, false, false).External);
            case 0x97:
                return Line("SC");
            case 0x9f:
                return Line("RC");
            case >= 0xa0 and <= 0xa7:
                return Line("MV", Memory(), Reg(op));
            case >= 0xa8 and <= 0xaf:
                return Line("MV", "[" + Address20() + "]", Reg(op));
            case >= 0xb0 and <= 0xb6:
            case >= 0xb8 and <= 0xbe:
                return Line("MV", Indexed(op >= 0xb8, false, true).External, Reg(op));
            case 0xb7:
                return PairMemory("CMP");
            case >= 0xc0 and <= 0xc3:
                return PairMemory(new[] { "EX", "EXW", "EXP", "EXL" }[op - 0xc0]);
            case 0xc4:
                return PairMemory("DADL");
            case 0xc5:
                return Line("DADL", Memory(), "A");
            case 0xc6:
            case 0xc7:
                return PairMemory(op == 0xc6 ? "CMPW" : "CMPP");
            case >= 0xc8 and <= 0xcb:
                return PairMemory(MoveNames[op - 0xc8]);
            case 0xcc:
            case 0xcd:
            case 0xdc:
                string move = op == 0xcc ? "MV" : op == 0xcd ? "MVW" : "MVP";
                int width = op == 0xcc ? 1 : op == 0xcd ? 2 : 3;
                return Line(move, Memory(), Immediate(width));
            case 0xce:
                return Line("TCL");
            case 0xcf:
                return PairMemory("MVLD");
            case >= 0xd0 and <= 0xd3:
                return Line(MoveNames[op - 0xd0], Memory(), "[" + Address20() + "]");
            case 0xd4:
                return PairMemory("DSBL");
            case 0xd5:
                return Line("DSBL", Memory(), "A");
            case 0xd6:
            case 0xd7: {
                    string r = Reg(Byte());
                    return Line(op == 0xd6 ? "CMPW" : "CMPP", Memory(), r);
                }
            case >= 0xd8 and <= 0xdb:
                return Line(MoveNames[op - 0xd8], "[" + Address20() + "]", Memory());
            case 0xdd:
                return Line("EX", "A", "B");
            case 0xde:
                return Line("HALT");
            case 0xdf:
                return Line("OFF");
            case >= 0xe0 and <= 0xe3:
            case >= 0xe8 and <= 0xeb:
            case >= 0xf0 and <= 0xf3:
            case >= 0xf8 and <= 0xfb: {
                    bool store = (op & 8) != 0;
                    var x = Indexed(op >= 0xf0, true, store);
                    string m = MoveNames[op & 3];
                    return store ? Line(m, x.External, x.Internal!) : Line(m, x.Internal!, x.External);
                }
            case 0xe4:
            case 0xe6:
            case 0xf4:
            case 0xf6:
                return Line(op == 0xe4 ? "ROR" : op == 0xe6 ? "ROL" : op == 0xf4 ? "SHR" : "SHL", "A");
            case 0xe5:
            case 0xe7:
            case 0xf5:
            case 0xf7:
                return Line(op == 0xe5 ? "ROR" : op == 0xe7 ? "ROL" : op == 0xf5 ? "SHR" : "SHL", Memory());
            case 0xec:
            case 0xfc:
                return Line(op == 0xec ? "DSLL" : "DSRL", Memory());
            case 0xed:
                return PairRegisters("EX", true);
            case 0xfd:
                return PairRegisters("MV", true);
            case 0xee:
                return Line("SWAP", "A");
            case 0xef:
                return Line("WAIT");
            case 0xfe:
                return Line("IR");
            case 0xff:
                return Line("RESET");
            default:
                throw new InvalidEncoding("standalone PRE");
        }
    }
    /// <summary>アセンブラが同じ命令を書くと、同じバイトになるか（その命令のふつうの書き方か）。</summary>
    /// <param name="line">逆アセンブルした行。</param>
    /// <returns>
    /// <see cref="E500Assembler.InstructionEncoder"/>（厳密）で書き直したバイトが <see cref="DecodedLine.Bytes"/> と同じで、64KB の境目をまたがなければ true。
    /// 書き直せない、違うバイトになるなら false。
    /// </returns>
    private static bool Matches(DecodedLine line) {
        try {
            // As Assembler.EncodeInstruction in pc-e500_tools does.
            int address = line.Address;
            // オペランドの式を、行の番地を $ として計算する（名前は使えない）。
            long Eval(string text) =>
                new Expression(text, s => throw new AssemblyException($"Unknown symbol: {s}"), address).Evaluate();
            byte[] bytes = new InstructionEncoder(Eval, address, true).Encode(line.Mnemonic, line.Operands);
            if ((address & 0xffff) + bytes.Length > 0x10000)
                return false;
            return bytes.AsSpan().SequenceEqual(line.Bytes);
        } catch (AssemblyException) {
            return false;
        }
    }
    // One instruction at offset as the CPU runs it, or null when it cannot be one
    // (a reserved opcode, cut off by the end, a PRE before another PRE). why says
    // "noncanonical" when the bytes run but an assembler writes that instruction
    // otherwise (FD 10, a PRE it would not choose): hand-made code and ROM 8.5 use such forms.
    /// <summary>offset から1命令を、CPU が実行するとおりに逆アセンブルする。</summary>
    /// <param name="offset">機械語の中の位置（0 から <c>data.Length - 1</c>）。</param>
    /// <param name="why">
    /// 理由。空文字列：アセンブラの書く形、<c>noncanonical</c>：CPU は実行するがアセンブラならほかの形で書く、
    /// <c>pre</c>：PRE の後ろが PRE か終わり、<c>end</c>：命令の途中で終わる、<c>reserved</c>：命令にならないバイト。
    /// </param>
    /// <returns>命令の行。<paramref name="why"/> が pre・end・reserved のときは null。</returns>
    public DecodedLine? At(int offset, out string why) {
        why = "";
        int op = data[offset];
        try {
            if (IsPrefix(op)) {
                if (offset + 1 >= data.Length || IsPrefix(data[offset + 1])) {
                    why = "pre";
                    return null;
                }
                var combined = DecodeAt(offset, op);
                if (!Matches(combined))
                    why = "noncanonical";
                return combined;
            }
            var line = DecodeAt(offset, null);
            if (!Matches(line))
                why = "noncanonical";
            return line;
        } catch (EndOfInput) {
            why = "end";
            return null;
        } catch (InvalidEncoding) {
            why = "reserved";
            return null;
        }
    }
}
