// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.RegularExpressions;
using E500Disassembler;
using Sc62015Decoder=E500Disassembler.Decoder;
namespace PokeCom;

// Where a block of machine code is entered (the address to CALL), guessed from its
// bytes alone, for a BIN whose header gives none.
//
// Every offset is tried as the entry and the code is followed from there: both
// ways at a branch, into calls, along jumps. Data followed as code soon goes
// wrong - an opcode or a form no assembler writes, a jump out of the block to
// anything but the ROM, two instructions overlapping, running off the end - and
// such an entry is dropped. Of those left, the one that reaches RETF (back to
// BASIC) wins; then the one whose first instructions read nothing still unset,
// for a CALL from BASIC leaves A, B, I, X, Y and the flags holding whatever was
// there, and real code sets them before it reads them (data mostly does not:
// ADD A,41h, ROL A, POPU before any PUSHU); then the one that covers the most
// code. Measured on 1,350 BINs made from 24 real programs - with data, other
// code or rubbish before and after them, the parts moved around - the first
// guess was right in 96% and one of the first three in 98.6%. What it gets wrong
// is mostly a byte or three of data just before the entry that reads as clean
// code running into it, which the bytes alone cannot tell apart.
// 機械語の入口（CALL する番地）を中身だけから推定する。全部の番地を入口として命令の流れを追い、
// 途中でおかしくなる（アセンブラが書かない形、ROM 以外の外への分岐、命令の重なり、終わりの先へ進む）ものを落とす。
// 残りから、RETF に届く・初めに値を入れる前のレジスタを読まない・コードを多く通るものを選ぶ。
/// <summary>機械語の入口の推定。</summary>
internal static class EntryFinder
{
    /// <summary>推定の確かさ。High は入口がブロックの先頭か、その前がコードの読むデータのとき。</summary>
    internal enum Confidence {Low,Mid,High}
    /// <summary>推定の結果：入口の候補（確からしい順、最大3つ）と確かさ。</summary>
    internal sealed record Guess(IReadOnlyList<int> Addresses,Confidence Confidence);

    // Opcodes the ROM's own code never starts an instruction with (counted on
    // ROM 7.2 by following its code from the vectors): rarer in code than in data.
    // ROM 7.2 のコード（ベクタから追ったもの）が一度も使わない命令の先頭バイト。
    static readonly HashSet<int> Unused=[0x10,0x20,0x25,0x26,0x27,0x31,0x33,0x35,0x36,0x37,0x47,0x50,0x51,0x52,0x53,0x55,0x56,0x57,0x58,0x59,0x5A,0x5D,0x5E,
        0x67,0x73,0x77,0x7F,0x87,0x98,0x99,0x9B,0x9D,0x9E,0xA7,0xAE,0xAF,0xB8,0xB9,0xBA,0xBB,0xBD,0xBE,0xBF,0xC0,0xC1,0xC2,0xC6,0xC7,0xCE,
        0xD2,0xD3,0xD8,0xD9,0xDA,0xE4,0xF0,0xF1,0xF2,0xF3,0xF8,0xF9,0xFA,0xFB,0xFE];
    /// <summary>命令1つの重み（NOP・RETI・HALT・OFF・RESET はコードにまず出ないので -2、ROM が使わない命令は -0.5、ほかは 1）。</summary>
    /// <summary>アセンブラならほかの形で書く命令の重み（CPU は動かすが、データのほうがよく出る）。</summary>
    const double OddWeight=-1;
    static double Weight(int op)=>op is 0x00 or 0x01 or 0xDE or 0xDF or 0xFF?-2:Unused.Contains(op)?-0.5:1;

    /// <summary>BIN を CALL する番地：番地、どこから分かったか、ほかの候補、確かか（ファイルか BASIC に書いてある）。</summary>
    internal sealed record Entry(int Address,string Source,IReadOnlyList<int> Others,bool Sure);
    // Where to CALL a BIN: the run address SAVE M wrote in the header; else the one
    // CALL &H... into it in the BASIC program in RAM; else a guess from its bytes.
    // CALL する番地：ヘッダーの実行アドレス、なければ RAM の BASIC にあるこの範囲への CALL &H...（1つのとき）、なければ中身からの推定。
    /// <summary>SAVE M のヘッダー付きの BIN を CALL する番地を探す（見つからなければ null）。</summary>
    /// <param name="core">本体（BASIC のプログラムを読む）</param>
    /// <param name="file">ヘッダー付きのファイル</param>
    /// <param name="start">書き込む番地</param>
    /// <param name="length">本体の長さ</param>
    internal static Entry? Locate(Core core,byte[] file,int start,int length) {
        if(BinaryTransfer.ExecAddress(file) is int exec)return new(exec,L.T("ファイルに書かれた実行アドレス","the run address in the file"),[],true);
        var calls=BasicImage.CallAddresses(core).Where(a=>a>=start && a<start+length).ToList();
        string basic=L.T("BASIC のプログラムの CALL","the CALL in the BASIC program");
        if(calls.Count==1)return new(calls[0],basic,[],true);
        if(calls.Count>1)return new(calls[0],basic,calls.Skip(1).ToList(),false);
        var guess=Find(file[BinaryTransfer.HeaderLength..],start);
        if(guess.Addresses.Count==0)return null;
        string level=guess.Confidence switch{Confidence.High=>L.T("高","high"),Confidence.Mid=>L.T("中","medium"),_=>L.T("低","low")};
        return new(guess.Addresses[0],L.T($"中身からの推定、確かさ：{level}",$"guessed from its contents, confidence: {level}"),guess.Addresses.Skip(1).ToList(),false);
    }
    /// <summary>ほかの候補を「。ほかの候補：…」の形にする（なければ空）。</summary>
    internal static string Others(Entry e)=>e.Others.Count==0?"":L.T("。ほかの候補："+string.Join("、",e.Others.Select(a=>$"{a:X5}h")),"; others: "+string.Join(", ",e.Others.Select(a=>$"{a:X5}h")));

    /// <summary>入口を推定する。</summary>
    /// <param name="data">機械語（ヘッダーなし）</param>
    /// <param name="origin">先頭の番地</param>
    /// <returns>推定（候補がなければ空）</returns>
    internal static Guess Find(byte[] data,int origin) {
        if(data.Length==0 || data.Length>0x10000)return new([],Confidence.Low);
        return new Finder(data,origin).Run();
    }

    sealed record Candidate(int Offset,bool Retf,double Score,int Bytes,bool Tables) {internal string Garbage="";}

    sealed class Finder
    {
        // Kinds: 0 goes on, 1 jumps, 2 branches (both ways), 3 calls (there, then on), 4 stops, 5 RETF.
        readonly record struct Inst(int Len,int Kind,int Target,bool Bad,int Key,int DataRef,int DataWidth,bool Odd=false,bool Wild=false,int Table=-1);
        static readonly Regex Abs=new(@"\$([0-9A-F]{5})"),AddressReg=new(@"\b(X|Y|U|S)\b");
        readonly byte[] data;readonly int origin,n;readonly Inst[] at;readonly DecodedLine?[] lines;
        readonly int[] visit,cover;readonly bool[] knownBad;int stamp;
        readonly Stack<int> stack=new();

        internal Finder(byte[] data,int origin) {
            this.data=data;this.origin=origin;n=data.Length;
            at=new Inst[n];lines=new DecodedLine?[n];visit=new int[n];cover=new int[n];knownBad=new bool[n];
            var dec=new Sc62015Decoder(data,origin);
            for(int o=0;o<n;o++){lines[o]=dec.At(o,out string why);at[o]=Decode(o,lines[o]) with{Odd=why.Length!=0};}
        }

        Inst Decode(int o,DecodedLine? line) {
            if(line is null || line.Mnemonic=="RESET")return new(1,4,-1,true,data[o],-1,0);
            string m=line.Mnemonic;int len=line.Bytes.Length,key=line.Bytes[0];
            int kind=m switch {
                "JP" or "JPF" or "JR"=>line.BranchTarget.HasValue?1:4,
                "JPZ" or "JPNZ" or "JPC" or "JPNC" or "JRZ" or "JRNZ" or "JRC" or "JRNC"=>2,
                "CALL" or "CALLF"=>3,
                "RET" or "RETI"=>4,
                "RETF"=>5,
                _=>0};
            int target=-1;
            if(line.BranchTarget is int t) {
                int off=t-origin;
                if(off>=0 && off<n)target=off;
                // Out of the block, only the ROM is somewhere to go - unless the code
                // writes the address there itself before it gets there (Trace sees to that).
                else if(t<0xc0000)return new(len,kind,-1,false,key,-1,0,Wild:true);
            }
            // Bytes the code reads or writes at [address] are data, not an entry.
            int dataRef=-1,width=0;
            if(line.BranchTarget is null)
                foreach(var op in line.Operands)
                    if(op.StartsWith('[') && Abs.Match(op) is {Success:true} a && Convert.ToInt32(a.Groups[1].Value,16)-origin is int d && d>=0 && d<n)
                        {dataRef=d;width=Width(m,line.Operands);}
            // MV X,table (or Y): a table there may hold the addresses of routines.
            int table=-1;
            if(m=="MV" && line.Operands is [("X" or "Y"),var value] && Abs.Match(value) is {Success:true} v && value.StartsWith('$') && Convert.ToInt32(v.Groups[1].Value,16)-origin is int p && p>=0 && p<n)table=p;
            return new(len,kind,target,false,key,dataRef,width,Table:table);
        }
        // The routines a table of 2-byte addresses at p sends to (in p's 64 KB): the
        // entries from its start while each is a start in ok; none unless two or more.
        // 2 バイトの番地が並んだ表の行き先（先頭から、ok の候補を指す間）。2つ以上のときだけ。
        List<int> TableTargets(int p,HashSet<int> ok) {
            var found=new List<int>();int page=(origin+p)&0xf0000;
            for(int e=p;e+1<n && found.Count<256;e+=2) {
                int t=(page|data[e]|data[e+1]<<8)-origin;
                if(t<0 || t>=n || !ok.Contains(t))break;
                found.Add(t);
            }
            return found.Count>=2?found:[];
        }
        static int Width(string m,string[] ops) {
            if(m=="MVW")return 2;if(m=="MVP")return 3;
            if(m=="MV")foreach(var r in ops)switch(r){case "BA" or "I":return 2;case "X" or "Y" or "U" or "S":return 3;}
            return 1;
        }

        // Follows the code from o; null when it goes wrong. hard: it goes wrong for
        // anything that reaches o as well (not so for a start that is data the code
        // uses, or a jump out of the block whose address the code might write from
        // further back).
        Candidate? Trace(int o,HashSet<int>? keep,out bool hard,HashSet<int>? tablesTo=null) {
            stamp++;stack.Clear();stack.Push(o);hard=true;
            bool retf=false,dataStart=false,tables=false;double score=0;int bytes=0;
            List<int>? wild=null;List<(int At,int Width)> refs=[];
            while(stack.Count>0) {
                int s=stack.Pop();
                if(visit[s]==stamp)continue;
                var ins=at[s];
                if(ins.Bad || knownBad[s] || s+ins.Len>n)return null;
                for(int b=s;b<s+ins.Len;b++){if(cover[b]==stamp)return null;cover[b]=stamp;}
                visit[s]=stamp;keep?.Add(s);
                bytes+=ins.Len;score+=ins.Odd?OddWeight:Weight(ins.Key);
                if(ins.DataRef>=0){refs.Add((ins.DataRef,ins.DataWidth));if(o>=ins.DataRef && o<ins.DataRef+ins.DataWidth)dataStart=true;}
                if(ins.Wild)(wild??=[]).Add(s);
                if(ins.Table>=0) {
                    tables=true;
                    if(tablesTo is not null)foreach(int t in TableTargets(ins.Table,tablesTo))stack.Push(t);
                }
                switch(ins.Kind) {
                    case 0:if(s+ins.Len>=n)return null;stack.Push(s+ins.Len);break;
                    case 1:if(ins.Target>=0)stack.Push(ins.Target);break;
                    case 2:case 3:
                        if(ins.Target>=0)stack.Push(ins.Target);
                        if(s+ins.Len>=n)return null;stack.Push(s+ins.Len);break;
                    case 5:retf=true;break;
                }
            }
            hard=false;
            // A jump out of the block stands only when the code writes its address bytes
            // (MV [the address],I and then CALL 0000h: a table of routines).
            // ブロックの外への分岐は、その番地のバイトをコードが書き換えるときだけ認める。
            if(wild is not null)
                foreach(int s in wild)
                    if(!refs.Any(r=>r.At<s+at[s].Len && s+1<r.At+r.Width))return null;
            if(dataStart && keep is null)return null;
            return new(o,retf,score,bytes,tables);
        }

        // A CALL from BASIC leaves A, B, I, X, Y, the flags and internal RAM at an
        // unknown BP holding whatever was there, so code entered there sets them
        // before it reads them (saving with PUSHU/PUSHS is fine) and pops nothing it
        // has not pushed. Checks the run from o (along jumps and into calls) for a
        // dozen instructions; "" when it is clean.
        // BASIC から CALL された直後の A・B・I・X・Y・フラグ・BP からの内部 RAM は不定。入れる前に読む入口は怪しい。
        string Garbage(int o) {
            var set=new HashSet<string>{"U","S"};bool flags=false,bp=false;int pushed=0;
            static string[] Parts(string r)=>r switch{"BA"=>["A","B"],"I"=>["IL","IH"],_=>[r]};
            static bool IsReg(string r)=>r is "A" or "B" or "IL" or "BA" or "I" or "X" or "Y" or "U" or "S";
            static IEnumerable<string> AddressRegs(string op)=>op.StartsWith('[')?AddressReg.Matches(op).Select(m=>m.Value):[];
            string Need(IEnumerable<string> regs){foreach(var r in regs)foreach(var p in Parts(r))if(!set.Contains(p))return r;return "";}
            void Write(string r){if(r=="IL"){set.Add("IL");set.Add("IH");}else foreach(var p in Parts(r))set.Add(p);}
            for(int k=0,s=o;k<12 && s<n;k++) {
                var l=lines[s];if(l is null)return "bad";
                string m=l.Mnemonic,miss;var ops=l.Operands;
                var regs=ops.Where(IsReg).ToList();var addr=ops.SelectMany(AddressRegs).ToList();
                switch(m) {
                    case "PUSHU" or "PUSHS":pushed++;break;
                    case "POPU" or "POPS":if(pushed==0)return m+" first";pushed--;if(IsReg(ops[0]))Write(ops[0]);break;
                    case "MV" or "MVW" or "MVP" or "MVL" or "MVLD": {
                        if(ops.Length>1 && ops[1].Contains("BP+") && !bp)return m+" reads "+ops[1];
                        var reads=addr.ToList();if(ops.Length>1 && IsReg(ops[1]))reads.Add(ops[1]);
                        if(m is "MVL" or "MVLD")reads.Add("I");
                        if((miss=Need(reads))!="")return m+" reads "+miss;
                        if(IsReg(ops[0]))Write(ops[0]);if(m is "MVL" or "MVLD")Write("I");
                        // BP is internal RAM ECh: once set, (BP+n) is a known place.
                        if(ops[0]=="($EC)")bp=true;
                        break;
                    }
                    case "EX":if((miss=Need(regs.Concat(addr)))!="")return "EX reads "+miss;break;
                    case "ADD" or "SUB" or "AND" or "OR" or "XOR" or "ADC" or "SBC" or "CMP" or "TEST" or "CMPW" or "CMPP" or "INC" or "DEC" or "SHL" or "SHR" or "ROL" or "ROR" or "SWAP" or "PMDF":
                        if((miss=Need(regs.Concat(addr)))!="")return m+" reads "+miss;
                        if(!bp && ops.FirstOrDefault(op=>op.Contains("BP+")) is string where)return m+" reads "+where;
                        if(m is "ADC" or "SBC" && !flags)return m+" reads C";
                        if(m is not ("CMP" or "TEST" or "CMPW" or "CMPP") && ops.Length>0 && IsReg(ops[0]))Write(ops[0]);
                        flags=true;break;
                    case "ADCL" or "SBCL" or "DADL" or "DSBL" or "DSLL" or "DSRL":if(!set.Contains("IL"))return m+" reads I";flags=true;break;
                    case "WAIT":if(!set.Contains("IL"))return "WAIT reads I";break;
                    case "RC" or "SC":flags=true;break;
                    case "JRZ" or "JRNZ" or "JRC" or "JRNC" or "JPZ" or "JPNZ" or "JPC" or "JPNC":return flags?"":m+" reads flags";
                    case "JP" or "JR" or "JPF" or "CALL" or "CALLF" when l.BranchTarget is int t && t-origin>=0 && t-origin<n:s=t-origin;continue;
                    case "JP" or "JR" or "JPF" or "CALL" or "CALLF" or "RET" or "RETF" or "RETI":return "";
                    case "NOP" or "TCL":break;
                    default:return m+" at entry";
                }
                s+=l.Bytes.Length;
            }
            return "";
        }

        // Sets registers and nothing else (no memory, no stack, no jump, no flags BASIC reads at RETF).
        static bool RegisterOnly(DecodedLine l) {
            static bool Reg(string r)=>r is "A" or "B" or "IL" or "BA" or "I" or "X" or "Y";
            if(l.Mnemonic=="NOP")return true;
            if(l.Mnemonic is not ("MV" or "MVW" or "MVP" or "ADD" or "SUB" or "AND" or "OR" or "XOR" or "CMP" or "TEST" or "INC" or "DEC" or "SHL" or "SHR" or "ROL" or "ROR" or "SWAP" or "EX"))return false;
            if(l.Operands.Length==0 || !Reg(l.Operands[0]))return false;
            return l.Operands.Skip(1).All(o=>Reg(o) || o.StartsWith('$'));
        }

        // Whether the bytes before o start as data the code reads at [address].
        bool DataBefore(HashSet<int> reach,int o)=>reach.Any(s=>at[s].DataRef==0) && o>0;

        bool AfterStop(int o) {
            for(int k=1;k<=5 && k<=o;k++){var p=at[o-k];if(!p.Bad && p.Len==k && p.Kind is 1 or 4 or 5)return true;}
            return false;
        }

        internal Guess Run() {
            var ok=new List<Candidate>();
            // From the end back, so that what goes wrong further on is known when an earlier start reaches it.
            for(int o=n-1;o>=0;o--) {
                if(at[o].Bad)continue;
                if(Trace(o,null,out bool hard) is {} c)ok.Add(c);else if(hard)knownBad[o]=true;
            }
            if(ok.Count==0)return new([],Confidence.Low);
            // Again, through tables of routine addresses, for the starts that load one
            // (a dispatcher reaches its routines only so). Kept as it was if that goes wrong.
            // 番地の表を読む候補は、表の行き先も通してもう一度追う（だめなら元のまま）。
            var good=ok.Select(c=>c.Offset).ToHashSet();
            {
                for(int i=0;i<ok.Count;i++)
                    if(ok[i].Tables && Trace(ok[i].Offset,null,out _,good) is {} wider)ok[i]=wider;
            }
            foreach(var c in ok)c.Garbage=Garbage(c.Offset);
            var ranked=ok.OrderByDescending(c=>c.Retf).ThenBy(c=>c.Garbage.Length!=0).ThenByDescending(c=>Math.Round(c.Score,6)).ThenByDescending(c=>c.Bytes)
                .ThenByDescending(c=>c.Offset==0).ThenByDescending(c=>AfterStop(c.Offset)).ThenBy(c=>c.Offset).ToList();
            // Registers set before the entry and never read - data reading as MV X,... and
            // running into the code: move past them while the code after reads nothing unset.
            {
                var b=ranked[0];var byOffset=ok.ToDictionary(c=>c.Offset);
                int p=b.Offset,steps=0;Candidate? pick=null;
                while(steps<6 && p<n && lines[p] is {} l && RegisterOnly(l)) {
                    p+=l.Bytes.Length;steps++;
                    if(byOffset.TryGetValue(p,out var c) && c.Retf && c.Garbage.Length==0 && c.Score>=b.Score-steps-0.01)pick=c;
                }
                if(pick is not null){ranked.Remove(pick);ranked.Insert(0,pick);}
            }
            var best=ranked[0];var reach=new HashSet<int>();Trace(best.Offset,reach,out _,good);
            // A rival: another entry with code mostly of its own, nearly as big.
            double rival=0;
            foreach(var c in ranked.Skip(1).Take(200)) {
                var r=new HashSet<int>();if(Trace(c.Offset,r,out _,good) is null)continue;
                if(r.Count(reach.Contains)<r.Count/2)rival=Math.Max(rival,c.Score/Math.Max(best.Score,1e-9));
            }
            bool before=best.Offset==0 || DataBefore(reach,best.Offset);
            var conf=!best.Retf || best.Garbage.Length!=0?Confidence.Low:rival<0.3 && before?Confidence.High:rival<0.6?Confidence.Mid:Confidence.Low;
            return new(ranked.Take(3).Select(c=>origin+c.Offset).ToList(),conf);
        }
    }
}
