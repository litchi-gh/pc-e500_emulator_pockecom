// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

/// <summary>カセットの信号の1区間：同じレベルが続く長さ（CPU のサイクル数）と、そのレベル。</summary>
/// <param name="Cycles">長さ（1 以上）。</param>
/// <param name="High">High なら true。</param>
internal readonly record struct TapePulse(long Cycles, bool High);

/// <summary>テープから見つけたファイル1つ：種別、名前、WAV にする区間。</summary>
/// <param name="Kind">ヘッダの種別（01h：CSAVE M、02h：CSAVE、04h：SAVE "CAS:" と OPEN）。</param>
/// <param name="Name">ヘッダの名前（後ろの空白は除く）。</param>
/// <param name="Pulses">前後の無音を含めた、ファイル全体の区間。</param>
internal sealed record TapeFile(int Kind, string Name, List<TapePulse> Pulses);

// The tape signal (docs: tools analysis chapters 6 and 20). One cycle, a High
// half then a Low half, is one bit: a short High (about 126 cycles) is 0, a
// long one (about 315) is 1, told apart at 221 cycles as the ROM does. A block
// is a carrier of short cycles, a run of long cycles, a run of short ones, one
// long, then the bytes (a long start cycle, then 8 bits from the top), the
// last two the count of 1 bits, high byte first. A file is a header block of
// 48 bytes, then one body block (CSAVE, CSAVE M) or 256-byte blocks up to the
// one holding 1Ah (SAVE "CAS:", OPEN).
// テープの信号（tools の解析資料の 6 章と 20 章）。1 周期（High の半分と Low の半分）が 1 ビット：High が短い（約 126 サイクル）と 0、
// 長い（約 315）と 1。ROM と同じく 221 サイクルで分ける。ブロックは、短い周期の搬送音、長い周期の並び、短い周期の並び、
// 長い周期 1 個、バイト（長い開始の周期と、上位からの 8 ビット）で、最後の 2 バイトは 1 のビットの数（上位バイトが先）。
// ファイルは 48 バイトのヘッダのブロックと、本体のブロック 1 個（CSAVE、CSAVE M）か、1Ah を含むものまでの 256 バイトのブロック（SAVE "CAS:"、OPEN）。
/// <summary>カセットの信号を少しずつ受け取り、テープのファイルを見つける。</summary>
/// <remarks>
/// <see cref="Feed"/> で区間を渡すと、ファイルを最後のバイトまで読んだところで <see cref="TapeFile"/> を返す。
/// ふつうの BEEP の音はブロックの形にならないので、ファイルにはならない。
/// </remarks>
internal sealed class TapeReader
{
    /// <summary>CPU のクロック（Hz）。</summary>
    internal const int CpuHz = 768000;
    /// <summary>0 と 1 を分ける High の長さ（サイクル。これ以下が 0）。</summary>
    const int Threshold = 221;
    /// <summary>半周期として認める長さ（サイクル）。外れたら音が途切れたとする。</summary>
    const int HalfMin = 10, HalfMax = 3000;
    /// <summary>搬送音として認める短い周期の数（ROM は 5000 個を待ち、書くときは 10000 個か 11000 個）。</summary>
    const int CarrierMin = 2000;
    /// <summary>同期の長い周期・短い周期の数の範囲（書くときは 40 か 20）。</summary>
    const int SyncMin = 10, SyncMax = 100;
    /// <summary>ヘッダのバイト数（検査値を除く）。</summary>
    const int HeaderBytes = 48;
    /// <summary>SAVE "CAS:" と OPEN の本体の 1 ブロックのバイト数（検査値を除く）。</summary>
    const int RecordBytes = 256;
    /// <summary>ファイルの前と後ろに残す無音（サイクル）。</summary>
    const long Lead = CpuHz, Tail = CpuHz / 2;
    /// <summary>ファイルの途中で音が途切れたまま、あきらめるまでの長さ（サイクル）。</summary>
    const long GiveUp = 10L * CpuHz;
    /// <summary>ファイルの外で、ためておく区間の数の目安（越えたら古い分を捨てる）。</summary>
    const int Keep = 100_000;
    /// <summary>1つのファイルの区間の数の上限（256 KB の CSAVE M でも足りる数）。</summary>
    const int MaxPulses = 8_000_000;

    /// <summary>ブロックの中のどこを読んでいるか。</summary>
    enum Stage { Carrier, SyncLong, SyncShort, Data }

    /// <summary>受け取った区間（ファイルの外では古い分を捨てる）。first は先頭の区間の通し番号。</summary>
    readonly List<TapePulse> pulses = [];
    long first;
    Stage stage;
    /// <summary>carrier：搬送音の短い周期の数。syncLong・syncShort：同期の周期の数。bit：今のバイトの何ビット目か（-1 は開始の周期を待つ）。</summary>
    int carrier, syncLong, syncShort, bit = -1, value;
    /// <summary>今の搬送音の最初の区間の通し番号。</summary>
    long carrierStart = -1;
    /// <summary>今のブロックのバイト。</summary>
    readonly List<byte> bytes = [];
    /// <summary>High の半分を受け取って、Low の半分を待っているか。long：その High が長いか。</summary>
    bool half, longHalf;
    /// <summary>見つけたヘッダ（48 バイト）。null ならヘッダを探している。</summary>
    byte[]? header;
    /// <summary>ファイルの最初の区間（ヘッダの搬送音の始まり）の通し番号。</summary>
    long fileStart;

    /// <summary>ファイルを読んでいる途中か（ヘッダを見つけ、本体をまだ読み終えていない）。</summary>
    internal bool InFile => header is not null;

    /// <summary>読みかけのものを捨て、初めから探し直す。</summary>
    internal void Reset() {
        pulses.Clear();
        first = 0;
        header = null;
        half = false;
        Restart();
    }
    /// <summary>ブロックの読み取りを初めからにする（受け取った区間とヘッダは残す）。</summary>
    void Restart() {
        stage = Stage.Carrier;
        carrier = syncLong = syncShort = 0;
        bit = -1;
        bytes.Clear();
        carrierStart = -1;
    }

    /// <summary>区間を受け取る。</summary>
    /// <param name="cycles">区間の長さ（サイクル）。</param>
    /// <param name="high">区間のレベル。</param>
    /// <returns>この区間でファイルを読み終えたら、そのファイル。ほかは null。</returns>
    internal TapeFile? Feed(long cycles, bool high) {
        if (cycles <= 0)
            return null;
        // A level longer than the recorder's 32 bits comes as more than one piece.
        // 記録の 32 ビットに入らない長さは、いくつかに分かれて来る。
        if (pulses.Count > 0 && pulses[^1].High == high) {
            pulses[^1] = new(pulses[^1].Cycles + cycles, high);
            half = false;
            Break();
            return null;
        }
        pulses.Add(new(cycles, high));
        long index = first + pulses.Count - 1;
        TapeFile? done = null;
        if (high) {
            half = cycles >= HalfMin && cycles <= HalfMax;
            longHalf = cycles > Threshold;
            if (!half)
                Break();
        } else {
            if (half)
                done = Bit(longHalf, index);
            half = false;
            if (cycles < HalfMin || cycles > HalfMax)
                Break();
        }
        if (done is null)
            Trim();
        else
            Reset();
        return done;
    }
    /// <summary>今の音が途切れてからの長さを知らせる（途中で止まったファイルをあきらめるため）。</summary>
    /// <param name="cycles">最後の区間が終わってからのサイクル数。</param>
    internal void Idle(long cycles) {
        if (header is not null && cycles > GiveUp)
            Reset();
    }

    /// <summary>音が途切れた：読みかけのブロックを捨てる。</summary>
    void Break() {
        // A block cut off in its bytes ends the file too: the rest cannot follow it.
        // バイトの途中で切れたブロックは、ファイルも終わり（続きは来ない）。
        if (stage == Stage.Data && header is not null)
            header = null;
        Restart();
    }

    /// <summary>1 周期（1 ビット）を受け取る。</summary>
    /// <param name="one">長い周期（1）か。</param>
    /// <param name="index">その周期の Low の区間の通し番号。</param>
    /// <returns>ファイルを読み終えたら、そのファイル。</returns>
    TapeFile? Bit(bool one, long index) {
        switch (stage) {
            case Stage.Carrier:
                if (!one) {
                    if (carrier++ == 0)
                        carrierStart = index - 1;
                } else if (carrier >= CarrierMin) {
                    stage = Stage.SyncLong;
                    syncLong = 1;
                } else
                    carrier = 0;
                return null;
            case Stage.SyncLong:
                if (one) {
                    if (++syncLong > SyncMax)
                        Restart();
                } else if (syncLong >= SyncMin) {
                    stage = Stage.SyncShort;
                    syncShort = 1;
                } else {
                    Restart();
                    carrier = 1;
                    carrierStart = index - 1;
                }
                return null;
            case Stage.SyncShort:
                if (!one) {
                    if (++syncShort > SyncMax)
                        Restart();
                } else if (syncShort >= SyncMin) {
                    stage = Stage.Data;
                    bit = -1;
                    bytes.Clear();
                } else
                    Restart();
                return null;
            default:
                if (bit < 0) {
                    // Every byte starts with a long cycle.
                    if (!one) {
                        Break();
                        return null;
                    }
                    bit = 0;
                    value = 0;
                    return null;
                }
                value = value << 1 | (one ? 1 : 0);
                if (++bit < 8)
                    return null;
                bytes.Add((byte)value);
                bit = -1;
                return bytes.Count == Expected() ? Block(index) : null;
        }
    }
    /// <summary>今のブロックのバイト数（検査値を含む）。</summary>
    /// <returns>ヘッダなら 50、本体ならヘッダの長さ + 2（SAVE "CAS:" と OPEN は 258）。</returns>
    int Expected() => header is null ? HeaderBytes + 2 : (header[0] == 4 ? RecordBytes : Length(header)) + 2;
    /// <summary>ヘッダの長さ（+12h、+13h が下位 16 ビット、+1Dh が上位）。</summary>
    /// <param name="h">ヘッダ（48 バイト）。</param>
    /// <returns>本体のバイト数。</returns>
    static int Length(byte[] h) => h[0x12] | h[0x13] << 8 | (h[0x1d] & 0x0f) << 16;
    /// <summary>ブロックの検査値（最後の 2 バイト）が、1 のビットの数と合うか。</summary>
    /// <param name="block">検査値を含むブロック。</param>
    /// <returns>合えば true。</returns>
    static bool Checks(List<byte> block) {
        int ones = 0;
        for (int i = 0; i < block.Count - 2; i++)
            ones += System.Numerics.BitOperations.PopCount(block[i]);
        return (ones & 0xffff) == (block[^2] << 8 | block[^1]);
    }
    /// <summary>ブロックを読み終えた。</summary>
    /// <param name="index">最後の周期の Low の区間の通し番号。</param>
    /// <returns>ファイルを読み終えたら、そのファイル。</returns>
    TapeFile? Block(long index) {
        bool good = Checks(bytes);
        if (header is null) {
            // Only a header of a kind the ROM writes starts a file.
            if (good && bytes[0] is 1 or 2 or 4 && carrierStart >= first) {
                header = [.. bytes.GetRange(0, HeaderBytes)];
                fileStart = carrierStart;
            }
            Restart();
            return null;
        }
        if (!good) {
            header = null;
            Restart();
            return null;
        }
        bool last = header[0] != 4 || bytes.GetRange(0, RecordBytes).Contains(0x1a);
        if (!last) {
            Restart();
            return null;
        }
        return Finish(index);
    }
    /// <summary>ファイルの区間を取り出す（前の無音は <see cref="Lead"/> まで、後ろに最後の長い周期と <see cref="Tail"/> の無音を足す）。</summary>
    /// <param name="index">最後の周期の Low の区間の通し番号。</param>
    /// <returns>見つけたファイル。</returns>
    TapeFile Finish(long index) {
        var h = header!;
        int from = (int)(fileStart - first), to = (int)(index - first);
        var file = new List<TapePulse>(to - from + 4) { new(Lead, !pulses[from].High) };
        // The closing long cycle the ROM writes, and the silence after it cut short.
        // ROM が書く最後の長い周期と、そのあとの短くした無音。
        for (int i = from; i <= to; i++)
            file.Add(pulses[i]);
        file.Add(new(315, true));
        file.Add(new(Tail, false));
        return new(h[0], Text(h, 1, 8), file);
    }
    /// <summary>ヘッダの文字の欄（後ろの空白と 0 は除く）。</summary>
    /// <param name="h">ヘッダ。</param>
    /// <param name="at">欄の位置。</param>
    /// <param name="length">欄の長さ。</param>
    /// <returns>欄の文字。</returns>
    static string Text(byte[] h, int at, int length) => System.Text.Encoding.ASCII.GetString(h, at, length).TrimEnd(' ', '\0');
    /// <summary>ファイルの外なら、もう要らない古い区間を捨てる。</summary>
    void Trim() {
        if (header is not null) {
            if (pulses.Count > MaxPulses)
                Reset();
            return;
        }
        if (pulses.Count < Keep * 2)
            return;
        long keepFrom = carrierStart >= 0 ? carrierStart - 1 : first + pulses.Count - 2;
        int drop = (int)Math.Min(pulses.Count - 2, Math.Max(0, keepFrom - first));
        pulses.RemoveRange(0, drop);
        first += drop;
    }

    /// <summary>区間の並びから、最初に見つかるファイルのヘッダを探す。</summary>
    /// <param name="wave">区間の並び。</param>
    /// <returns>種別、名前、拡張子（+0Eh〜+10h。SAVE "CAS:" は BAS、OPEN は省けば空）。見つからなければ null。</returns>
    internal static (int Kind, string Name, string Extension)? FirstHeader(IEnumerable<TapePulse> wave) {
        var reader = new TapeReader();
        foreach (var p in wave) {
            reader.Feed(p.Cycles, p.High);
            if (reader.header is { } h)
                return (h[0], Text(h, 1, 8), Text(h, 0x0e, 3));
        }
        return null;
    }
}

/// <summary>カセットの信号と WAV ファイルの間の変換。</summary>
internal static class TapeWav
{
    /// <summary>書く WAV の 1 秒のサンプル数（1 サンプル約 17 サイクル。読み込みの余裕に十分収まる）。</summary>
    const int Rate = 44100;
    /// <summary>書く WAV の High と Low のサンプルの値（8 ビット、無音の中心は 128）。</summary>
    const byte HighSample = 224, LowSample = 32;

    /// <summary>区間の並びを、8 ビット・モノラル・44.1 kHz の WAV にする。</summary>
    /// <param name="wave">区間の並び。</param>
    /// <returns>WAV ファイルの中身。</returns>
    internal static byte[] Write(IReadOnlyList<TapePulse> wave) {
        // Each edge is put at its own rounded time, so the rounding never adds up.
        // 切り替わりごとに、その時刻を丸める（丸めの誤差がたまらない）。
        long total = 0;
        foreach (var p in wave)
            total += p.Cycles;
        long samples = total * Rate / TapeReader.CpuHz;
        if (samples > int.MaxValue - 44)
            throw new InvalidDataException(L.T("WAV にするには長すぎます。", "Too long for a WAV file."));
        var data = new byte[44 + samples];
        long time = 0, at = 0;
        foreach (var p in wave) {
            time += p.Cycles;
            long end = Math.Min(samples, time * Rate / TapeReader.CpuHz);
            data.AsSpan((int)(44 + at), (int)(end - at)).Fill(p.High ? HighSample : LowSample);
            at = end;
        }
        WriteHeader(data, (int)samples);
        return data;
    }
    /// <summary>WAV のヘッダ（44 バイト）を書く。</summary>
    /// <param name="data">ファイルの中身（先頭の 44 バイトに書く）。</param>
    /// <param name="samples">サンプルの数。</param>
    static void WriteHeader(byte[] data, int samples) {
        void Text(int at, string s) => System.Text.Encoding.ASCII.GetBytes(s).CopyTo(data, at);
        void U32(int at, int v) => BitConverter.TryWriteBytes(data.AsSpan(at), v);
        void U16(int at, short v) => BitConverter.TryWriteBytes(data.AsSpan(at), v);
        Text(0, "RIFF");
        U32(4, 36 + samples);
        Text(8, "WAVEfmt ");
        U32(16, 16);
        U16(20, 1);
        U16(22, 1);
        U32(24, Rate);
        U32(28, Rate);
        U16(32, 1);
        U16(34, 8);
        Text(36, "data");
        U32(40, samples);
    }

    // A recording of a real tape is not square: the level is told by its place
    // between the recent top and bottom (they fall back over 5 ms), with some
    // room either side so that noise does not flip it, and a near-silent stretch
    // keeps the level it had.
    // 実物のテープの録音は四角い波ではない。最近の上端と下端（5 ms でもどる）の間のどちら側かでレベルを決め、
    // 雑音でひっくり返らないよう幅を持たせる。ほとんど無音の所は、前のレベルのまま。
    /// <summary>WAV ファイルを区間の並びにする。</summary>
    /// <param name="file">WAV ファイルの中身（PCM 8・16・24・32 ビットか 32 ビットの浮動小数点。チャンネルは平均する）。</param>
    /// <returns>区間の並び（長さはサイクル数）。</returns>
    /// <exception cref="InvalidDataException">WAV でない、読めない形式、音がないとき。</exception>
    internal static List<TapePulse> Read(byte[] file) {
        var (samples, rate) = Samples(file);
        float top = float.MinValue, bottom = float.MaxValue;
        foreach (float s in samples) {
            top = Math.Max(top, s);
            bottom = Math.Min(bottom, s);
        }
        float quiet = (top - bottom) * 0.1f;
        if (!(quiet > 0))
            throw new InvalidDataException(L.T("WAV に音が入っていません。", "The WAV file has no sound in it."));
        double fall = 1 - Math.Exp(-1.0 / (rate * 0.005));
        double hi = samples[0], lo = samples[0];
        bool high = false;
        var wave = new List<TapePulse>();
        double perSample = (double)TapeReader.CpuHz / rate;
        long edge = 0;
        for (int i = 0; i < samples.Length; i++) {
            double s = samples[i];
            hi = s > hi ? s : hi + (s - hi) * fall;
            lo = s < lo ? s : lo + (s - lo) * fall;
            double span = hi - lo, mid = (hi + lo) / 2;
            if (span < quiet)
                continue;
            bool now = high ? s > mid - span * 0.15 : s > mid + span * 0.15;
            if (now == high)
                continue;
            long at = (long)Math.Round(i * perSample);
            if (at > edge)
                wave.Add(new(at - edge, high));
            edge = at;
            high = now;
        }
        long end = (long)Math.Round(samples.Length * perSample);
        if (end > edge)
            wave.Add(new(end - edge, high));
        return wave;
    }
    /// <summary>WAV ファイルのサンプルを、-1〜1 くらいのモノラルの値にする。</summary>
    /// <param name="file">WAV ファイルの中身。</param>
    /// <returns>サンプルと、1 秒のサンプル数。</returns>
    /// <exception cref="InvalidDataException">WAV でない、読めない形式のとき。</exception>
    static (float[] Samples, int Rate) Samples(byte[] file) {
        var bad = new InvalidDataException(L.T(
            "WAV ファイルとして読めません（PCM か浮動小数点の WAV にしてください）。",
            "This cannot be read as a WAV file (use a PCM or floating-point WAV)."));
        if (file.Length < 12 || System.Text.Encoding.ASCII.GetString(file, 0, 4) != "RIFF"
            || System.Text.Encoding.ASCII.GetString(file, 8, 4) != "WAVE")
            throw bad;
        int format = 0, channels = 0, rate = 0, bits = 0, at = 12;
        ReadOnlySpan<byte> data = default;
        while (at + 8 <= file.Length) {
            string id = System.Text.Encoding.ASCII.GetString(file, at, 4);
            int size = BitConverter.ToInt32(file, at + 4);
            if (size < 0 || at + 8 + (long)size > file.Length)
                size = file.Length - at - 8;
            if (id == "fmt " && size >= 16) {
                format = BitConverter.ToUInt16(file, at + 8);
                channels = BitConverter.ToUInt16(file, at + 10);
                rate = BitConverter.ToInt32(file, at + 12);
                bits = BitConverter.ToUInt16(file, at + 22);
                // WAVE_FORMAT_EXTENSIBLE names the real format in its sub-format GUID.
                if (format == 0xfffe && size >= 26)
                    format = BitConverter.ToUInt16(file, at + 32);
            } else if (id == "data")
                data = file.AsSpan(at + 8, size);
            at += 8 + size + (size & 1);
        }
        int width = bits / 8;
        bool pcm = format == 1 && bits is 8 or 16 or 24 or 32, floating = format == 3 && bits == 32;
        if (channels < 1 || rate < 8000 || (!pcm && !floating) || data.Length < width * channels)
            throw bad;
        int count = data.Length / (width * channels);
        var samples = new float[count];
        for (int i = 0; i < count; i++) {
            float sum = 0;
            for (int c = 0; c < channels; c++) {
                var s = data.Slice((i * channels + c) * width, width);
                sum += floating ? BitConverter.ToSingle(s)
                    : bits == 8 ? (s[0] - 128) / 128f
                    : bits == 16 ? BitConverter.ToInt16(s) / 32768f
                    : bits == 24 ? (s[0] << 8 | s[1] << 16 | s[2] << 24) / 2147483648f
                    : BitConverter.ToInt32(s) / 2147483648f;
            }
            samples[i] = sum / channels;
        }
        return (samples, rate);
    }
}
