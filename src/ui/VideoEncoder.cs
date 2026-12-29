using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PokeCom;

/// <summary>録画を MP4（H.264 と AAC）に書くもの。コマは BGRA（上の行から）、音は 16 ビットのモノラル。</summary>
/// <remarks>
/// Windows は Media Foundation（OS に入っている）、ほかの OS は ffmpeg を使う（<see cref="Open"/>）。
/// 作ったスレッドだけから呼ぶ。
/// </remarks>
internal interface IVideoEncoder : IDisposable
{
    /// <summary>1コマを書く。</summary>
    /// <param name="bgra">幅×高さ×4 バイトの絵。</param>
    /// <param name="frame">コマの番号（0 から。飛んだ番号の間は前のコマを見せ続ける）。</param>
    void Video(byte[] bgra, long frame);
    /// <summary>音を続けて書く。</summary>
    /// <param name="samples">音のサンプル（全部を書く）。</param>
    void Audio(short[] samples);
    /// <summary>最後のコマをその数まで見せ続け、ファイルを仕上げる。</summary>
    /// <param name="frames">動画のコマの数（音の長さに合わせる）。</param>
    void Finish(long frames);
}

/// <summary>MP4 に書くもの（<see cref="IVideoEncoder"/>）を作る。</summary>
internal static class VideoEncoder
{
    /// <summary>この OS で録画できるか（Windows なら常に true、ほかは ffmpeg を起動できるか）。</summary>
    /// <returns>録画できるとき true。</returns>
    internal static bool Available() => OperatingSystem.IsWindows() || FfmpegEncoder.Found();
    /// <summary>MP4 のファイルを作り、書き始める。</summary>
    /// <param name="path">作るファイル。</param>
    /// <param name="width">絵の幅（偶数）。</param>
    /// <param name="height">絵の高さ（偶数）。</param>
    /// <param name="fps">1 秒のコマの数。</param>
    /// <param name="rate">音の 1 秒のサンプルの数（44100 か 48000）。</param>
    /// <returns>書くもの。</returns>
    internal static IVideoEncoder Open(string path, int width, int height, int fps, int rate) =>
        OperatingSystem.IsWindows()
            ? new MediaFoundationEncoder(path, width, height, fps, rate)
            : new FfmpegEncoder(path, width, height, fps, rate);
}

/// <summary>Media Foundation の Sink Writer で MP4 に書く（Windows）。RGB32 から H.264 への変換は OS がする。</summary>
/// <remarks>COM のメソッドは、ヘッダ（mfobjects.h、mfreadwrite.h）の vtable の順番で呼ぶ。</remarks>
internal sealed unsafe class MediaFoundationEncoder : IVideoEncoder
{
    readonly int width, height, fps, rate;
    /// <summary>Sink Writer（IMFSinkWriter）。</summary>
    IntPtr writer;
    /// <summary>MFStartup が通ったか（Dispose で MFShutdown を呼ぶ）。</summary>
    bool started;
    /// <summary>Sink Writer の映像と音の番号。</summary>
    readonly uint video, audio;
    /// <summary>まだ書いていないコマ（次のコマが来て長さが決まると書く）と、その時刻（100 ns）。</summary>
    IntPtr pending;
    long pendingAt;
    /// <summary>書いた音のサンプルの数。</summary>
    long samples;

    // GUIDs from mfapi.h, mfreadwrite.h and mmreg.h (Windows SDK 10.0.26100).
    // GUID は Windows SDK のヘッダ（mfapi.h、mfreadwrite.h、mmreg.h）の値。
    static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),
        SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"),
        InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),
        FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"),
        FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
        PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"),
        DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"),
        Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"),
        SamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
        BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"),
        AvgBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731"),
        BlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d"),
        HardwareTransforms = new("a634a91c-822b-41b9-a494-4de4643612b0"),
        VideoType = new("73646976-0000-0010-8000-00aa00389b71"),
        AudioType = new("73647561-0000-0010-8000-00aa00389b71"),
        H264 = new("34363248-0000-0010-8000-00aa00389b71"),
        Rgb32 = new("00000016-0000-0010-8000-00aa00389b71"),
        Aac = new("00001610-0000-0010-8000-00aa00389b71"),
        Pcm = new("00000001-0000-0010-8000-00aa00389b71");

    [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr attributes, uint size);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(uint length, out IntPtr buffer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSinkWriterFromURL(string url, IntPtr stream, IntPtr attributes, out IntPtr writer);

    /// <summary>MP4 のファイルを作り、映像（H.264、4 Mbps）と音（AAC、128 kbps）の流れを用意する。</summary>
    /// <param name="path">作るファイル（拡張子 .mp4 で入れ物が決まる）。</param>
    /// <param name="width">絵の幅。</param>
    /// <param name="height">絵の高さ。</param>
    /// <param name="fps">1 秒のコマの数。</param>
    /// <param name="rate">音の 1 秒のサンプルの数。</param>
    /// <exception cref="COMException">Media Foundation が使えないとき。</exception>
    internal MediaFoundationEncoder(string path, int width, int height, int fps, int rate) {
        (this.width, this.height, this.fps, this.rate) = (width, height, fps, rate);
        Check(MFStartup(0x20070, 0));
        started = true;
        IntPtr attributes = 0, type = 0;
        try {
            Check(MFCreateAttributes(out attributes, 1));
            SetUInt32(attributes, HardwareTransforms, 1);
            Check(MFCreateSinkWriterFromURL(path, 0, attributes, out writer));
            ulong size = (ulong)width << 32 | (uint)height, perSecond = (ulong)fps << 32 | 1, square = 1UL << 32 | 1;
            type = NewType(VideoType, H264);
            SetUInt32(type, AvgBitrate, 4_000_000);
            SetUInt32(type, InterlaceMode, 2);
            SetUInt64(type, FrameSize, size);
            SetUInt64(type, FrameRate, perSecond);
            SetUInt64(type, PixelAspect, square);
            video = AddStream(type);
            Release(ref type);
            type = NewType(VideoType, Rgb32);
            SetUInt32(type, InterlaceMode, 2);
            SetUInt64(type, FrameSize, size);
            SetUInt64(type, FrameRate, perSecond);
            SetUInt64(type, PixelAspect, square);
            // A positive stride: the top line first.
            SetUInt32(type, DefaultStride, (uint)(width * 4));
            SetInputType(video, type);
            Release(ref type);
            type = NewType(AudioType, Aac);
            SetUInt32(type, BitsPerSample, 16);
            SetUInt32(type, SamplesPerSecond, (uint)rate);
            SetUInt32(type, Channels, 1);
            SetUInt32(type, AvgBytesPerSecond, 16000);
            audio = AddStream(type);
            Release(ref type);
            type = NewType(AudioType, Pcm);
            SetUInt32(type, BitsPerSample, 16);
            SetUInt32(type, SamplesPerSecond, (uint)rate);
            SetUInt32(type, Channels, 1);
            SetUInt32(type, BlockAlignment, 2);
            SetUInt32(type, AvgBytesPerSecond, (uint)rate * 2);
            SetInputType(audio, type);
            Check(Fn<int>(writer, 5)(writer));
        } catch {
            Dispose();
            throw;
        } finally {
            Release(ref type);
            Release(ref attributes);
        }
    }
    /// <inheritdoc/>
    public void Video(byte[] bgra, long frame) {
        long at = frame * 10_000_000 / fps;
        IntPtr sample = NewSample(bgra.Length, b => Marshal.Copy(bgra, 0, b, bgra.Length));
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 36))(sample, at));
        WritePending(at);
        (pending, pendingAt) = (sample, at);
    }
    /// <inheritdoc/>
    public void Audio(short[] data) {
        if (data.Length == 0)
            return;
        IntPtr sample = NewSample(data.Length * 2, b => Marshal.Copy(data, 0, b, data.Length));
        try {
            long at = samples * 10_000_000 / rate;
            samples += data.Length;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 36))(sample, at));
            Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 38))(sample, samples * 10_000_000 / rate - at));
            Write(audio, sample);
        } finally { Release(ref sample); }
    }
    /// <inheritdoc/>
    public void Finish(long frames) {
        WritePending(Math.Max(frames * 10_000_000 / fps, pendingAt + 10_000_000 / fps));
        Check(Fn<int>(writer, 11)(writer));
        Dispose();
    }
    /// <summary>Sink Writer を放し、Media Foundation を終える（仕上げていなければファイルは使えない）。</summary>
    public void Dispose() {
        Release(ref pending);
        Release(ref writer);
        if (started) {
            started = false;
            MFShutdown();
        }
    }
    /// <summary>待たせていたコマを、次のコマの時刻までの長さにして書く。</summary>
    /// <param name="until">次のコマの時刻（100 ns）。</param>
    void WritePending(long until) {
        if (pending == 0)
            return;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(pending, 38))(pending, until - pendingAt));
        Write(video, pending);
        Release(ref pending);
    }
    /// <summary>バッファ1つのサンプルを作り、fill でバッファを埋める。</summary>
    static IntPtr NewSample(int length, Action<IntPtr> fill) {
        Check(MFCreateMemoryBuffer((uint)length, out var buffer));
        try {
            byte* at;
            uint max, current;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &at, &max, &current));
            fill((IntPtr)at);
            Check(Fn<int>(buffer, 4)(buffer));
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(buffer, 6))(buffer, (uint)length));
            Check(MFCreateSample(out var sample));
            int added = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(sample, 42))(sample, buffer);
            if (added < 0)
                Release(ref sample);
            Check(added);
            return sample;
        } finally { Release(ref buffer); }
    }
    /// <summary>メディアの種類（IMFMediaType）を作り、大きな種類と細かい種類を決める。</summary>
    static IntPtr NewType(Guid major, Guid sub) {
        Check(MFCreateMediaType(out var type));
        SetGuid(type, MajorType, major);
        SetGuid(type, SubType, sub);
        return type;
    }
    uint AddStream(IntPtr type) {
        uint index;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)Slot(writer, 3))(writer, type, &index));
        return index;
    }
    void SetInputType(uint stream, IntPtr type) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(writer, 4))(writer, stream, type, 0));
    void Write(uint stream, IntPtr sample) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Slot(writer, 6))(writer, stream, sample));
    // IMFAttributes: SetUINT32 = 21, SetUINT64 = 22, SetGUID = 24.
    static void SetUInt32(IntPtr a, Guid key, uint value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(a, 21))(a, &key, value));
    static void SetUInt64(IntPtr a, Guid key, ulong value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Slot(a, 22))(a, &key, value));
    static void SetGuid(IntPtr a, Guid key, Guid value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(a, 24))(a, &key, &value));
    /// <summary>COM の vtable の i 番目の関数。</summary>
    static void* Slot(IntPtr p, int i) => (*(void***)p)[i];
    /// <summary>引数のない COM のメソッド。</summary>
    static delegate* unmanaged[Stdcall]<IntPtr, T> Fn<T>(IntPtr p, int i) => (delegate* unmanaged[Stdcall]<IntPtr, T>)Slot(p, i);
    /// <summary>COM の参照を放して 0 にする（0 なら何もしない）。</summary>
    static void Release(ref IntPtr p) {
        if (p == 0)
            return;
        Fn<uint>(p, 2)(p);
        p = 0;
    }
    /// <summary>HRESULT が失敗なら例外にする。</summary>
    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
}

/// <summary>ffmpeg で MP4 に書く（Windows 以外）。絵は ffmpeg に流して H.264 にし、音は最後に合わせる。</summary>
internal sealed class FfmpegEncoder : IVideoEncoder
{
    readonly string path, videoPath, audioPath;
    readonly int rate;
    readonly Process ffmpeg;
    readonly Stream pipe;
    readonly FileStream sound;
    /// <summary>ffmpeg が標準エラーに書いたこと（失敗の理由に見せる）。</summary>
    readonly System.Text.StringBuilder said = new();
    /// <summary>最後に送ったコマの番号と、その絵（同じ絵を続けて送るため）。</summary>
    long sent = -1;
    byte[]? last;

    /// <summary>ffmpeg を起動できるか。</summary>
    /// <returns>PATH に ffmpeg があり、起動できたとき true。</returns>
    internal static bool Found() {
        try {
            using var p = Process.Start(new ProcessStartInfo("ffmpeg", "-version") {
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p is null)
                return false;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0;
        } catch (Win32Exception) { return false; }
    }
    /// <summary>ffmpeg を起動し、絵を流し始める（音は横のファイルにためる）。</summary>
    /// <param name="path">作る MP4。</param>
    /// <param name="width">絵の幅。</param>
    /// <param name="height">絵の高さ。</param>
    /// <param name="fps">1 秒のコマの数。</param>
    /// <param name="rate">音の 1 秒のサンプルの数。</param>
    /// <exception cref="Win32Exception">ffmpeg を起動できないとき。</exception>
    internal FfmpegEncoder(string path, int width, int height, int fps, int rate) {
        (this.path, this.rate) = (path, rate);
        videoPath = path + ".video.mp4";
        audioPath = path + ".pcm";
        sound = File.Create(audioPath);
        ffmpeg = Run("-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{width}x{height}", "-r", $"{fps}", "-i", "-",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", videoPath);
        pipe = ffmpeg.StandardInput.BaseStream;
    }
    /// <inheritdoc/>
    public void Video(byte[] bgra, long frame) {
        // Constant frame rate: a skipped number repeats the picture.
        try {
            for (long i = sent + 1; i <= frame; i++)
                pipe.Write(bgra);
        } catch (IOException) {
            // ffmpeg has ended: what it said is the reason, not the broken pipe.
            ffmpeg.WaitForExit();
            lock (said)
                throw new IOException("ffmpeg: " + said.ToString().Trim());
        }
        sent = frame;
        last = bgra;
    }
    /// <inheritdoc/>
    public void Audio(short[] samples) => sound.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
    /// <inheritdoc/>
    public void Finish(long frames) {
        if (last is not null)
            Video(last, frames - 1);
        pipe.Close();
        Wait(ffmpeg);
        sound.Close();
        Wait(Run("-nostdin", "-i", videoPath, "-f", "s16le", "-ar", $"{rate}", "-ac", "1", "-i", audioPath,
            "-c:v", "copy", "-c:a", "aac", "-b:a", "128k", "-shortest", "-movflags", "+faststart", path));
        Dispose();
    }
    /// <summary>ffmpeg を止め、途中のファイルを消す。</summary>
    public void Dispose() {
        try {
            if (!ffmpeg.HasExited)
                ffmpeg.Kill();
        } catch (InvalidOperationException) { }
        ffmpeg.Dispose();
        sound.Dispose();
        File.Delete(videoPath);
        File.Delete(audioPath);
    }
    /// <summary>ffmpeg を上書きの指定と引数で起動する（標準エラーはためる）。</summary>
    Process Run(params string[] args) {
        var info = new ProcessStartInfo("ffmpeg") {
            RedirectStandardInput = true,
            RedirectStandardError = true
        };
        foreach (var a in (string[])["-y", "-loglevel", "error", .. args])
            info.ArgumentList.Add(a);
        var p = Process.Start(info) ?? throw new Win32Exception("ffmpeg");
        p.ErrorDataReceived += (_, e) => {
            if (e.Data is not null)
                lock (said)
                    said.AppendLine(e.Data);
        };
        p.BeginErrorReadLine();
        return p;
    }
    /// <summary>ffmpeg が終わるのを待ち、失敗なら標準エラーの中身で例外にする。</summary>
    void Wait(Process p) {
        p.WaitForExit();
        if (p.ExitCode != 0)
            lock (said)
                throw new IOException("ffmpeg: " + said.ToString().Trim());
    }
}
