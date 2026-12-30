// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PokeCom;

/// <summary>
/// ネイティブのエミュレーションコア（e500core.dll）の公開 API の宣言。
/// 関数の仕様は src/native/machine.cpp の各 e500_* 関数のコメントを参照。
/// </summary>
internal static class Native
{
    // "e500core.dll" on Windows, "libe500core.so" on Linux, "libe500core.dylib" on macOS.
    /// <summary>読み込むネイティブのライブラリの名前（拡張子と lib は OS ごとに付く）。</summary>
    const string Dll = "e500core";
    /// <summary>
    /// ROM イメージから本体を作る。内蔵 RAM は機種の標準の容量（384KB の ROM で機種コードが 3 以外なら 64KB、ほかは 32KB）、RAM カードはなし。
    /// </summary>
    /// <remarks>使い方：<see cref="Core"/> は容量を指定できる <see cref="e500_create_config"/> を使う。</remarks>
    /// <param name="rom">ROM イメージ。256KB（C0000h〜FFFFFh に置く）か、拡張 ROM 128KB（20000h〜3FFFFh）を先頭に結合した 384KB。</param>
    /// <param name="size"><paramref name="rom"/> のバイト数（262144 か 393216）。</param>
    /// <returns>本体のハンドル。大きさが違う、メモリが足りないときは <see cref="IntPtr.Zero"/>。使い終わったら <see cref="e500_destroy"/> で破棄する。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr e500_create(byte[] rom, int size);
    /// <summary>内蔵 RAM と RAM カードの容量を指定して本体を作る。</summary>
    /// <remarks>使い方：カードの中身は作ったあとに <see cref="e500_memory"/> で書き込む。</remarks>
    /// <param name="rom">ROM イメージ（<see cref="e500_create"/> と同じ）。</param>
    /// <param name="size"><paramref name="rom"/> のバイト数（262144 か 393216）。</param>
    /// <param name="ram">内蔵 RAM の容量（KB）。8・16・32・64・128・256。標準が 64KB の機種（PC-E650・PC-U6000）では 64・128・256 だけ。</param>
    /// <param name="card">RAM カードの容量（KB）。0 はカードなし。ほかは 2・4・8・16・32・64・128・256。</param>
    /// <returns>本体のハンドル。ROM の大きさや容量が正しくないときは <see cref="IntPtr.Zero"/>。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr e500_create_config(byte[] rom, int size, int ram, int card);
    /// <summary>内蔵 RAM か RAM カードの容量を返す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="card">0 なら内蔵 RAM、0 以外なら RAM カード。</param>
    /// <returns>容量（KB）。カードなし、または <paramref name="m"/> が <see cref="IntPtr.Zero"/> なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_capacity(IntPtr m, int card);
    /// <summary>
    /// リセットボタンを押したのと同じにする。CPU・LCD・キー・音声・CE-140F・CE-126P・シリアルを初期化し、
    /// CE-140F の開いたファイルと転送を閉じる。RAM カードの中身は残る。
    /// </summary>
    /// <param name="m">本体のハンドル（<see cref="IntPtr.Zero"/> なら何もしない）。</param>
    /// <param name="clearInternal">0 以外なら内蔵 RAM をすべて FFh にする。0 なら内蔵 RAM は残す。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_reset(IntPtr m, int clearInternal);
    /// <summary>内蔵 RAM か RAM カードの全体を、<paramref name="data"/> へ読む、または <paramref name="data"/> から書く。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="card">0 なら内蔵 RAM、0 以外なら RAM カード。</param>
    /// <param name="data">読み込み先、または書く中身。</param>
    /// <param name="size"><paramref name="data"/> のバイト数。容量（KB）×1024 ぴったりであること。</param>
    /// <param name="write">0 なら読む、0 以外なら書く。</param>
    /// <returns>1 なら成功。大きさが容量と違う、カードがない、ハンドルや <paramref name="data"/> が null なら 0（何もしない）。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_memory(IntPtr m, int card, byte[] data, int size, int write);
    /// <summary>たまった音声のサンプル（48kHz・モノラル・16 ビット）を、古い順に最大 <paramref name="count"/> 個取り出す。取り出した分は本体から消える。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="data">取り出し先。</param>
    /// <param name="count">取り出す最大の数（<paramref name="data"/> の長さ以下）。</param>
    /// <returns>取り出した数。たまっていなければ 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_audio(IntPtr m, [Out] short[] data, int count);
    /// <summary>
    /// CE-140F にフォルダをドライブとしてつなぐ。なければフォルダを作る。つなぎ直すと、開いていたファイルと転送は閉じる。
    /// </summary>
    /// <remarks>開けないフォルダなら何も変えない（それまでのフォルダ、ファイル、転送のまま）。</remarks>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="path">フォルダのパス。null か空文字列なら取り外す。</param>
    /// <param name="readOnly">0 以外なら書き込み禁止にする。</param>
    /// <returns>1 ならつないだ（取り外しは常に 1）。フォルダを開けない、またはハンドルが <see cref="IntPtr.Zero"/> なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Auto)]
    internal static extern int e500_disk_mount(IntPtr m, string? path, int readOnly);
    /// <summary>CE-140F の状態のビットを返す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>
    /// 1：接続中、2：書き込み禁止、4：通信中、8：エラー、16：今は状態保存できない、の和。フォルダをつないでいなければ 0。
    /// </returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_disk_status(IntPtr m);
    /// <summary>CE-140F のトレース（コマンドとエラーの記録）を、終端の 0 を付けた文字列で <paramref name="output"/> に書く。記録は消さない。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="output">書き込み先（UTF-8）。</param>
    /// <param name="length"><paramref name="output"/> のバイト数。入りきらない分は書かない。</param>
    /// <returns>書いたバイト数（終端の 0 を除く）。<paramref name="length"/> が 1 未満なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_disk_trace(IntPtr m, [Out] byte[] output, int length);
    /// <summary>
    /// CE-126P をつなぐ、または外す。バスで受け取っている途中のデータ（送りかけの行など）は捨てる。
    /// 外したときは、CE-126P を通したカセットのモーターのリモートも切る。
    /// </summary>
    /// <param name="m">本体のハンドル（<see cref="IntPtr.Zero"/> なら何もしない）。</param>
    /// <param name="on">0 以外ならつなぐ、0 なら外す。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_printer_connect(IntPtr m, int on);
    /// <summary>今、状態保存（<see cref="e500_save"/>）してよいかを返す。</summary>
    /// <remarks>
    /// CPU のエラー中、CE-140F の転送中・ファイルを開いている間、シリアルで文字のやり取りの途中、カセットの動作中は保存できない。
    /// </remarks>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>保存してよければ 1、だめなら 0（ハンドルが <see cref="IntPtr.Zero"/> でも 0）。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_can_save(IntPtr m);
    /// <summary>今、状態を読み込んで（<see cref="e500_load"/>）よいかを返す。</summary>
    /// <remarks>CE-140F の転送中・ファイルを開いている間、シリアルで文字のやり取りの途中、カセットの動作中は読み込めない。</remarks>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>読み込んでよければ 1、だめなら 0（ハンドルが <see cref="IntPtr.Zero"/> でも 0）。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_can_load(IntPtr m);
    /// <summary>CE-126P の状態のビットを返す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>1：接続中、2：デバイスコードのビットか行のバイトを受け取り中、の和。つないでいなければ 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_printer_status(IntPtr m);
    /// <summary>
    /// CE-126P が印字した行を PC-E500 の文字コードで取り出す。各行は 0Ah で終わる。取り出した分は本体から消える。
    /// </summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="output">取り出し先。</param>
    /// <param name="length"><paramref name="output"/> のバイト数。入りきらない分は次に呼んだときに出る（行の途中で切れることがある）。</param>
    /// <returns>取り出したバイト数。印字がなければ 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_printer_read(IntPtr m, [Out] byte[] output, int length);
    /// <summary>
    /// 15 ピンのシリアル（CPU の UART）に、PC の側をつなぐ、または外す。送受信の途中の文字と、本体へ送る待ち行列は捨てる。
    /// </summary>
    /// <param name="m">本体のハンドル（<see cref="IntPtr.Zero"/> なら何もしない）。</param>
    /// <param name="on">0 以外ならつなぐ、0 なら外す。</param>
    /// <param name="cts">0 以外なら、つないでいる間、本体の CS の入力を上げる。</param>
    /// <param name="cd">0 以外なら、つないでいる間、本体の CD の入力を上げる。</param>
    /// <param name="loopback">0 以外なら、本体が送った文字を本体の受信にも戻す。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_serial_connect(IntPtr m, int on, int cts, int cd, int loopback);
    /// <summary>
    /// シリアルで本体へ送るバイトを待ち行列に入れる。本体の UART に設定された速さで1文字ずつ、本体の RR が上がっている間に届く。
    /// </summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="data">送るバイト。</param>
    /// <param name="length"><paramref name="data"/> のうち送るバイト数。</param>
    /// <param name="status">各文字と一緒に USR（内部メモリ F8h）の下位3ビットに入れる値（ふつうは 0）。</param>
    /// <returns>待ち行列に入れた数（行列は最大 65536 バイト）。つないでいないときは 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_serial_inject(IntPtr m, byte[] data, int length, int status);
    /// <summary>本体がシリアルで送ったバイトを、古い順に取り出す。取り出した分は本体から消える。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="output">取り出し先。</param>
    /// <param name="length"><paramref name="output"/> のバイト数。</param>
    /// <returns>取り出したバイト数。なければ 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_serial_read(IntPtr m, [Out] byte[] output, int length);
    /// <summary>シリアルの状態のビットを返す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>
    /// ビット 0：PC をつないでいる、1：本体が文字を送っている、2：本体へ文字が届く途中、
    /// 4〜6：本体の出している RS・RR・ER（内部メモリ F1h のビット 4〜6）。ハンドルが <see cref="IntPtr.Zero"/> なら 0。
    /// </returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_serial_status(IntPtr m);
    /// <summary>シリアルの待ち行列に残っている、まだ本体へ送っていないバイトの数を返す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>バイト数（ハンドルが <see cref="IntPtr.Zero"/> なら 0）。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_serial_pending(IntPtr m);
    /// <summary>シリアルの待ち行列の、まだ本体へ送っていないバイトを捨てる（届く途中の文字もやめる）。</summary>
    /// <param name="m">本体のハンドル（<see cref="IntPtr.Zero"/> なら何もしない）。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_serial_clear(IntPtr m);
    /// <summary>CE-126P の1行の桁数を返す（紙の幅を決める）。本体がなくても呼べる。</summary>
    /// <returns>桁数。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_printer_columns();
    /// <summary>本体を破棄する。破棄したハンドルはもう使えない。</summary>
    /// <param name="m">本体のハンドル（<see cref="IntPtr.Zero"/> なら何もしない）。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_destroy(IntPtr m);
    /// <summary>CPU を <paramref name="cycles"/> サイクル実行する。CPU がエラー（未定義の命令）で止まれば、そこで返る。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="cycles">実行するサイクル数（768,000 で1秒）。0〜10,240,000。</param>
    /// <returns>0 なら正常、1 なら CPU のエラーで停止、-1 なら引数の誤り（ハンドルが <see cref="IntPtr.Zero"/>、サイクル数が範囲外）。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_run(IntPtr m, int cycles);
    /// <summary>キーの行列の1つを押す、または離す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="row">行（0〜11）。範囲外なら何もしない。</param>
    /// <param name="bit">ビット（0〜7）。範囲外なら何もしない。</param>
    /// <param name="down">0 以外なら押す、0 なら離す。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_key(IntPtr m, int row, int bit, int down);
    /// <summary>すべてのキーを離す。</summary>
    /// <param name="m">本体のハンドル（<see cref="IntPtr.Zero"/> なら何もしない）。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_release_keys(IntPtr m);
    /// <summary>LCD の 240×32 ドットを <paramref name="pixels"/> に書く（行ごとに左から、1 なら点灯、0 なら消灯）。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="pixels">書き込み先（7680 バイト。y×240＋x の順）。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_pixels(IntPtr m, [Out] byte[] pixels);
    /// <summary>
    /// LCD の 240×32 ドットそれぞれについて、前に呼んでから点いていた時間の割合（0〜255）を書き、数え直しを始める。
    /// 点滅で出す灰色もこの濃さになる。
    /// </summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="duty">書き込み先（7680 バイト。並びは <see cref="e500_pixels"/> と同じ）。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_pixels_duty(IntPtr m, [Out] byte[] duty);
    /// <summary>
    /// LCD の 240×32 ドットそれぞれについて、前に呼んでから液晶の走査で行が選ばれたときに点いていた割合（0〜255）を書く。
    /// その間に選ばれなかった行は、最後に選ばれたときの点灯・消灯。実機に近い残像に使う。
    /// </summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="scan">書き込み先（7680 バイト。並びは <see cref="e500_pixels"/> と同じ）。</param>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_pixels_scan(IntPtr m, [Out] byte[] scan);
    /// <summary>CPU のレジスタの値を返す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="id">ネイティブの REGNAME の番号（0 A、1 IL、2 BA、3 I、4 X、5 Y、6 PC、7 U、8 S、9 P、10 F）。</param>
    /// <returns>レジスタの値。ハンドルが <see cref="IntPtr.Zero"/> なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint e500_reg(IntPtr m, int id);
    /// <summary>CPU の状態のビットを返す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>1：電源 OFF、2：HALT 中、4：エラーで停止、の和。ハンドルが <see cref="IntPtr.Zero"/> なら 4。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_status(IntPtr m);
    /// <summary>
    /// LCD の表示シンボル（BUSY・RUN・PRO など）の点灯ビットを1バイト返す。LCD のコントローラ1 の第63桁の、<paramref name="index"/> 番目の1バイト。
    /// </summary>
    /// <remarks>たとえば 0 番目のビット 0 が BUSY、1 が RUN、2 が PRO。</remarks>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="index">何番目のバイトか（0〜7）。</param>
    /// <returns>点灯ビット。範囲外、LCD が表示 OFF、ハンドルが <see cref="IntPtr.Zero"/> なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_symbols(IntPtr m, int index);
    /// <summary>
    /// バスの1バイトを、何も変えずに読む。LCD のポートは状態を返し、データの読み出しは桁を進めず、書き込み用のポートは 0。デバッガのウォッチにも数えない。
    /// </summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="address">番地（下位 20 ビットを使う）。</param>
    /// <returns>読んだ値（0〜255）。ハンドルが <see cref="IntPtr.Zero"/> なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_peek(IntPtr m, int address);
    /// <summary>メモリの中身を、LCD の I/O に触れずにそのまま読む（デバッガ用）。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="address">先頭の番地（00000h〜FFFFFh）。</param>
    /// <param name="data">読み込み先。</param>
    /// <param name="length">バイト数（1 以上、FFFFFh を越えないこと）。</param>
    /// <returns>1 なら成功。範囲外、ハンドルや <paramref name="data"/> が null なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_dump(IntPtr m, int address, [Out] byte[] data, int length);
    /// <summary>メモリに書く（デバッガ用）。範囲のすべてが RAM（内蔵 RAM・RAM カード）のときだけ書き、1バイトでも RAM 以外なら何も書かない。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="address">先頭の番地（00000h〜FFFFFh）。</param>
    /// <param name="data">書く中身。</param>
    /// <param name="length">バイト数（1 以上、FFFFFh を越えないこと）。</param>
    /// <returns>1 なら書いた。RAM 以外を含む、RAM の大きさを超えて折り返す、範囲外、引数が null なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_write(IntPtr m, int address, byte[] data, int length);
    /// <summary>CPU の内部メモリ（256 バイト）を <paramref name="data"/> に写す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="data">書き込み先（256 バイト以上）。</param>
    /// <returns>1 なら成功、ハンドルや <paramref name="data"/> が null なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_imem(IntPtr m, [Out] byte[] data);
    /// <summary>本体を作るかリセットしてからの CPU のサイクル数を返す（768,000 で1秒。状態を読み込むと保存したときの値になる）。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>サイクル数。ハンドルが <see cref="IntPtr.Zero"/> なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ulong e500_cycles(IntPtr m);
    /// <summary>カセットデッキをつなぐ・外す（外すと録音を終え、再生を止める）。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="on">0 以外ならつなぐ。</param>
    /// <returns>1 なら成功。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_tape_connect(IntPtr m, int on);
    /// <summary>再生する区間（長さはサイクル数、レベルは 0 か 1）を置き換える。count が 0 なら空にする。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="durations">区間の長さ（1 以上）。</param>
    /// <param name="levels">区間のレベル。</param>
    /// <param name="count">区間の数（1048576 まで）。</param>
    /// <returns>1 なら置き換えた。再生中・録音中、引数が正しくなければ 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_tape_load(IntPtr m, uint[]? durations, byte[]? levels, int count);
    /// <summary>再生を待つ区間の後ろに区間を足す（再生中でも足せる）。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="durations">区間の長さ（1 以上）。</param>
    /// <param name="levels">区間のレベル。</param>
    /// <param name="count">区間の数（待っている区間と合わせて 1048576 まで）。</param>
    /// <returns>1 なら足した。録音中、上限を超える、引数が正しくなければ 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_tape_append(IntPtr m, uint[] durations, byte[] levels, int count);
    /// <summary>再生を始める（最後の区間を再生し終えると止まる）。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>1 なら始めた。つながっていない、再生中・録音中、区間がなければ 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_tape_play(IntPtr m);
    /// <summary>録音（CO のレベルの記録）を始める。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>1 なら始めた。つながっていない、再生中・録音中なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_tape_record(IntPtr m);
    /// <summary>録音と再生を止める（録音中なら最後の区間を記録する）。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>1 なら成功。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_tape_stop(IntPtr m);
    /// <summary>カセットの状態ビット（1 つながっている、2 再生中、4 録音中、8 再生を待つ区間がある、16 記録が上限を超えた）。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <returns>状態ビット。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_tape_status(IntPtr m);
    /// <summary>録音で記録した区間を古い順に取り出し、取り出した分を消す。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="durations">区間の長さの書き込み先。</param>
    /// <param name="levels">区間のレベルの書き込み先。</param>
    /// <param name="count">取り出す数の上限。</param>
    /// <returns>取り出した区間の数。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_tape_read(IntPtr m, [Out] uint[] durations, [Out] byte[] levels, int count);
    /// <summary>今の形式の状態（スナップショット）の大きさを返す。<see cref="e500_save"/> に渡す配列はこの大きさにする。</summary>
    /// <returns>バイト数。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_state_size();
    /// <summary>状態のデータに記録された RAM カードの容量を返す。データの形式はネイティブの側だけで扱う。</summary>
    /// <param name="data">状態のデータ（古い形式も可）。</param>
    /// <param name="size"><paramref name="data"/> のバイト数。</param>
    /// <returns>容量（KB、カードなしは 0）。知らない形式、壊れたデータなら -1。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_state_card(byte[] data, int size);
    /// <summary>2つの状態が、動いた時間（サイクル数とタイマーの経過）のほかは同じかを返す。同じなら書き直さなくてよい。</summary>
    /// <param name="a">今の形式の状態。</param>
    /// <param name="b">今の形式の状態。</param>
    /// <param name="size">バイト数（<see cref="e500_state_size"/> と同じであること）。</param>
    /// <returns>同じなら 1。違う、大きさが今の形式でない、引数が null なら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_state_same(byte[] a, byte[] b, int size);
    /// <summary>今の状態を <paramref name="data"/> に保存する（RAM カードの中身も入る）。</summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="data">書き込み先。</param>
    /// <param name="size"><paramref name="data"/> のバイト数（<see cref="e500_state_size"/> と同じであること）。</param>
    /// <returns>1 なら保存した。今は保存できない（<see cref="e500_can_save"/> が 0）、大きさが違うなら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_save(IntPtr m, [Out] byte[] data, int size);
    /// <summary>
    /// 状態を読み込み、本体をその状態に戻す。古い形式は今の形式に直してから読む。すべて確かめてから書き換えるので、だめなときは何も変えない。
    /// </summary>
    /// <param name="m">本体のハンドル。</param>
    /// <param name="data">状態のデータ（<see cref="e500_save"/> の出力、または古い形式）。</param>
    /// <param name="size"><paramref name="data"/> のバイト数。</param>
    /// <returns>1 なら読み込んだ。今は読み込めない（<see cref="e500_can_load"/> が 0）、不正なデータ、別の ROM のものなら 0。</returns>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_load(IntPtr m, byte[] data, int size);
}

/// <summary>状態保存ファイル（*.e500state、JSON）の中身。</summary>
/// <param name="Version">ファイル形式のバージョン（1〜4。3 はスナップショットが E500ST04、4 は E500ST05 の形式）</param>
/// <param name="RomSha256">保存したときの ROM の SHA-256（別の ROM では読み込まない）</param>
/// <param name="DataSha256">Data の SHA-256（壊れていないかの確認）</param>
/// <param name="Data">ネイティブのスナップショット（e500_save の出力）</param>
internal sealed record SavedState(int Version, string RomSha256, string DataSha256, byte[] Data);
/// <summary>
/// エミュレーションコア1台分。ROM と RAM の構成を受け取ってネイティブの本体を作り、
/// 実行・キー入力・画面・状態保存・RAM の保存・周辺機器を扱う。使い終わったら Dispose する。
/// </summary>
internal sealed class Core : IDisposable
{
    /// <summary>LCD のドットを ROM のフォントで文字に読み取るもの（フォントもここから取る）。</summary>
    readonly LcdTextDecoder textDecoder;
    /// <summary>ネイティブの本体（Machine）へのハンドル。</summary>
    /// <remarks><see cref="Native"/> の e500_* を直接呼ぶときに渡す。<see cref="Dispose"/> のあとは <see cref="IntPtr.Zero"/>。</remarks>
    internal IntPtr Handle {
        get; private set;
    }
    /// <summary>ROM ファイルの絶対パス。</summary>
    internal string RomPath {
        get;
    }
    /// <summary>ROM の SHA-256（16進）。Hash も同じ値。状態保存ファイルと自動保存の名前に使う。</summary>
    internal string RomHash {
        get;
    }
    /// <summary>ROM の SHA-256（16進、大文字）。<see cref="RomHash"/> と同じ値。</summary>
    internal string Hash {
        get;
    }
    // The RAM card is an image file: its size is the card's capacity and its
    // bytes are the card's contents, written back whenever the internal RAM is.
    /// <summary>RAM カードのイメージファイルのパス（カードなしは null）。</summary>
    internal string? CardPath {
        get;
    }
    /// <summary>RAM カードのイメージファイルの名前（フォルダを除く。カードなしは null）。</summary>
    internal string? CardName => CardPath is null ? null : Path.GetFileName(CardPath);
    /// <summary>RAM カードのイメージファイルを指定して作ったか。</summary>
    internal bool HasCard => CardPath is not null;
    // The autosave belongs to one card, not to its size: resumed with another card
    // of the same size, the ROM's pointers into the card (S1:, a RAM disk) would
    // point into the other card's contents and the next write would damage it.
    // 自動保存はカードの容量ごとではなくカードごとに持つ（同じ容量の別のカードで再開すると、
    // ROM が持つカード内の番地が別のカードの中身を指し、次の書き込みでそのカードを壊す）。
    /// <summary>自動保存のファイル名（ROM・内蔵 RAM の容量・カードごと）。</summary>
    /// <value>
    /// <c>{ROM の SHA-256}.i{内蔵 RAM の KB}-c{カードの KB}.e500state</c>。カードがあれば c{カードの KB} の後ろに、
    /// カードのパス（Windows では大文字にしたもの）の SHA-256 の先頭8桁（小文字）を「-」で付ける。
    /// </value>
    internal string AutoSaveName {
        get {
            string card = $"c{CardKB}";
            if (CardPath is not null) {
                string key = OperatingSystem.IsWindows() ? CardPath.ToUpperInvariant() : CardPath;
                byte[] keyHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
                card += "-" + Convert.ToHexString(keyHash)[..8].ToLowerInvariant();
            }
            return $"{Hash}.i{InternalKB}-{card}.e500state";
        }
    }
    // Before the card's own name, one file served every card of a size. It is still
    // tried when there is none of the new name (once after an update, or a folder
    // moved elsewhere), and Load(sameCard) refuses it when its card differs.
    // カードごとの名前にする前は、容量ごとの名前だった。新しい名前のファイルがなければ、この名前を試す
    // （更新の直後やフォルダを移したとき）。カードの中身が違えば Load(sameCard) が断る。
    /// <summary>以前の自動保存のファイル名（カードの区別のないもの）。</summary>
    internal string LegacyAutoSaveName => $"{Hash}.i{InternalKB}-c{CardKB}.e500state";
    /// <summary>ROM の容量（KB）。256 は PC-E500・E550・1480U・1490U・1490UII、384 は PC-E500S・PC-E650・PC-U6000。</summary>
    internal int RomKB {
        get;
    }
    /// <summary>ROM の機種コード（ROM のバージョンの下の桁）。PC-E500S は 3、PC-U6000 は 4、PC-E650 は 5。</summary>
    internal int RomModel {
        get;
    }
    /// <summary>384KB の ROM のうち PC-E500S のもの（機種コード 3）。</summary>
    internal bool IsE500S => RomKB == 384 && RomModel == 3;
    /// <summary>標準の内蔵 RAM（KB）。62256 が 1 個の PC-E500・E500S は 32、2 個の PC-E650・U6000 は 64。</summary>
    internal int StandardRamKB => StandardRam(RomKB, RomModel);
    /// <summary>ROM の容量と機種コードから、標準の内蔵 RAM の容量を決める。</summary>
    /// <param name="romKB">ROM の容量（KB。256 か 384）。</param>
    /// <param name="model">ROM の機種コード（<see cref="RomModel"/>）。</param>
    /// <returns>標準の内蔵 RAM の容量（KB）。384KB の ROM で機種コードが 3（PC-E500S）以外なら 64、ほかは 32。</returns>
    internal static int StandardRam(int romKB, int model) => romKB == 384 && model != 3 ? 64 : 32;
    /// <summary>ROM のバージョン（末尾16バイトの先頭2バイト）。読めなければ「不明」。</summary>
    internal string RomVersion {
        get;
    }
    /// <summary>384KB の ROM（PC-E500S・PC-E650・PC-U6000）か。</summary>
    internal bool IsE650Family => RomKB == 384;
    /// <summary>LCD のドットの数（240×32）。</summary>
    const int LcdDots = 240 * 32;
    /// <summary>LCD の 240×32 ドット（Refresh で更新、1 なら点灯）。</summary>
    internal byte[] Pixels { get; } = new byte[LcdDots];
    /// <summary>
    /// LCD の 240×32 ドットそれぞれの、前の Refresh から点いていた時間の割合（0〜255）。
    /// 点滅で出す灰色もこの濃さになる。
    /// </summary>
    internal byte[] Duty { get; } = new byte[LcdDots];
    /// <summary>
    /// LCD の 240×32 ドットそれぞれの、前の Refresh から液晶の走査で行が選ばれたときに点いていた割合
    /// （0〜255。実機に近い残像に使う）。
    /// </summary>
    internal byte[] Scan { get; } = new byte[LcdDots];
    /// <summary>ROM の文字フォント（20h から、1文字6バイト）。</summary>
    internal byte[] Font => textDecoder.Font;
    // Where Run hands what the CE-126P printed; without one it stays in the native buffer.
    /// <summary>CE-126P の印字を受け取る紙。null なら印字はネイティブ側にたまったまま。</summary>
    internal PrinterPaper? Paper {
        get; set;
    }
    /// <summary>ネイティブから印字を取り出すときの入れ物（<see cref="DrainPrinter"/> が使う）。</summary>
    readonly byte[] printed = new byte[4096];
    /// <summary>内蔵 RAM と RAM カードの容量（KB）。</summary>
    internal int InternalKB => Native.e500_capacity(Handle, 0);
    /// <summary>RAM カードの容量（KB。カードなしは 0）。</summary>
    internal int CardKB => Native.e500_capacity(Handle, 1);
    /// <summary>ROM の大きさが違うときのメッセージ。</summary>
    static string WrongRomSize => L.T(
        "PC-E500・PC-E550・PC-1480U・PC-1490U・PC-1490UIIの256KB ROM、"
            + "またはPC-E500S/PC-E650/PC-U6000の384KB ROMを選択してください。"
            + "SAVEMヘッダー付きの吸い出しファイルはそのまま開けます。",
        "Choose a 256KB ROM of a PC-E500, PC-E550, PC-1480U, PC-1490U or PC-1490UII, "
            + "or a 384KB PC-E500S/PC-E650/PC-U6000 ROM. A dump with its SAVEM header opens as it is.");
    /// <summary>ROM を読み込み、ネイティブの本体を作る。</summary>
    /// <param name="path">ROM ファイル（256KB・384KB、または SAVEM ヘッダー付きの吸い出し）</param>
    /// <param name="ram">内蔵 RAM の容量（KB）。機種に合わなければ標準の容量にする</param>
    /// <param name="cardPath">RAM カードのイメージファイル（なしは null）</param>
    /// <exception cref="InvalidDataException">ROM やカードの大きさ・形式が正しくない</exception>
    /// <exception cref="FileNotFoundException">RAM カードのイメージファイルがない。</exception>
    /// <exception cref="InvalidOperationException">ネイティブの本体を作れなかった。</exception>
    /// <remarks>使い方：作ったら <see cref="Run"/> で動かし、<see cref="Refresh"/> で画面を読む。使い終わったら <see cref="Dispose"/> する。</remarks>
    internal Core(string path, int ram = 32, string? cardPath = null) {
        var rom = ReadRom(path);
        // RAM カードのイメージを読み、容量を確かめる。
        byte[]? card = null;
        if (!string.IsNullOrWhiteSpace(cardPath)) {
            CardPath = Path.GetFullPath(cardPath);
            card = ReadCardImage(CardPath, path);
        }
        RomKB = rom.Length / 1024;
        // The service diagnostic prints these two bytes as the major/minor ROM
        // version. They are the first two bytes of the 16-byte ROM trailer in
        // every known E500-family image (2.2 through 8.4) and in the supplied
        // E650 8.5 image. Read the image itself so renamed files stay accurate.
        byte versionMajor = rom[^16], versionMinor = rom[^15];
        bool versionReadable = versionMajor <= 99 && versionMinor <= 99;
        RomVersion = versionReadable ? $"{versionMajor}.{versionMinor}" : L.T("不明", "unknown");
        RomModel = versionMinor;
        RomPath = Path.GetFullPath(path);
        RomHash = Hash = Convert.ToHexString(SHA256.HashData(rom));
        // A stored 32KB setting from a PC-E500 session is not a size the E650/U6000
        // hardware can be built with, so fall back to that machine's stock capacity.
        int internalKB = RamSizes.CoerceInternal(StandardRamKB, ram);
        int cardKB = card is null ? 0 : card.Length / 1024;
        Handle = Native.e500_create_config(rom, rom.Length, internalKB, cardKB);
        if (Handle == IntPtr.Zero)
            throw new InvalidOperationException(L.T("エミュレータを初期化できません。", "Could not initialise the emulator."));
        if (card is not null)
            Native.e500_memory(Handle, 1, card, card.Length, 1);
        // The E650/U6000 character generator table resides in the CE3 extension.
        textDecoder = new LcdTextDecoder(rom);
    }
    /// <summary>
    /// ROM ファイルを読み、大きさとファイル名の機種を確かめる。
    /// SAVEM ヘッダー付きなら本体 ROM（C0000-FFFFF）だけを取り出す。
    /// </summary>
    /// <param name="path">ROM ファイルのパス。</param>
    /// <returns>ROM イメージ（256KB か 384KB）。</returns>
    /// <exception cref="InvalidDataException">ROM の大きさ・形式が正しくない</exception>
    static byte[] ReadRom(string path) {
        // ROM を読み、SAVEM ヘッダー付きなら本体 ROM（C0000-FFFFF）だけを取り出す。
        // A file larger than any ROM is refused before it is read: picked by mistake it may be gigabytes.
        // どの ROM より大きいファイルは読む前に断る（間違えて選んだ大きなファイルを読み込まないため）。
        // A ROM of the PC-G800 family (PC-G850, G815, E200 ...) is pages of 16KB, as a rule
        // with 64 bytes of RAM in front (8 to 22 pages); a PC-G850 one may come without them
        // (18, 19 or 22 pages). No PC-E500 ROM is of those sizes.
        // PC-G800 系（G850・G815・E200 など）の ROM は 16KB の頁の並び
        // （ふつうは先頭に 64 バイトの RAM の初期値）。E500 の ROM にこの大きさはない。
        long fileSize = new FileInfo(path).Length;
        if (IsG800RomSize(fileSize))
            throw new InvalidDataException(L.T(
                "これは PC-G800 シリーズ（PC-G850・PC-G815・PC-E200 など）の ROM のようです。"
                    + "このエミュレータは PC-E500 シリーズ用です。",
                "This looks like a ROM of the PC-G800 series (PC-G850, PC-G815, PC-E200 ...). "
                    + "This emulator is for the PC-E500 series."));
        if (fileSize > 384 * 1024 + BinaryTransfer.HeaderLength)
            throw new InvalidDataException(WrongRomSize);
        var rom = File.ReadAllBytes(path);
        // A dump straight from the machine (SAVEM "d:S3A.ROM",&HC0000,&HFFFFF)
        // carries the 16-byte SAVEM header; take the main ROM out of it as it is.
        if (BinaryTransfer.TryReadHeader(rom, out int dumpStart, out int dumpLength)) {
            string dumpRange = $"{dumpStart:X5}-{dumpStart + dumpLength - 1:X5}";
            if (dumpStart == 0xc0000 && dumpLength == 256 * 1024)
                rom = rom.AsSpan(BinaryTransfer.HeaderLength).ToArray();
            else if (dumpStart == 0x20000)
                throw new InvalidDataException(L.T(
                    $"これは拡張ROM（S3B、{dumpRange}）のダンプです。単独では起動できないので、"
                        + "tools/merge_savem_rom.py で本体ROM（S3A）と結合した384KBイメージを開いてください。",
                    $"This is a dump of the extension ROM (S3B, {dumpRange}). It cannot boot alone: "
                        + "merge it with the main ROM (S3A) into a 384KB image with tools/merge_savem_rom.py."));
            else
                throw new InvalidDataException(L.T(
                    $"SAVEMダンプの範囲 {dumpRange} は内蔵ROM（C0000-FFFFF）ではありません。"
                        + "SAVEM \"d:S3A.ROM\",&HC0000,&HFFFFF で吸い出してください。",
                    $"The SAVEM dump covers {dumpRange}, not the internal ROM (C0000-FFFFF). "
                        + "Dump it with SAVEM \"d:S3A.ROM\",&HC0000,&HFFFFF."));
        }
        // 大きさと、ファイル名から分かる機種の食い違いを確かめる。
        if (rom.Length != 256 * 1024 && rom.Length != 384 * 1024)
            throw new InvalidDataException(WrongRomSize);
        string fileName = Path.GetFileNameWithoutExtension(path);
        bool namedForE650 = fileName.Contains("E650", StringComparison.OrdinalIgnoreCase)
            || fileName.Contains("U6000", StringComparison.OrdinalIgnoreCase);
        if (rom.Length == 256 * 1024 && namedForE650)
            throw new InvalidDataException(L.T(
                "PC-E650/PC-U6000には追加128KBを先頭へ結合した384KB ROMが必要です。"
                    + "tools/merge_savem_rom.pyでfullイメージを作成してください。",
                "PC-E650/PC-U6000 needs a 384KB ROM with the 128KB extension in front. "
                    + "Build the full image with tools/merge_savem_rom.py."));
        return rom;
    }
    /// <summary>PC-G800 系の ROM の大きさか（16KB の頁の並び。先頭に 64 バイトの RAM があるものも）。</summary>
    /// <param name="size">ファイルの大きさ（バイト）。</param>
    /// <returns>16KB の倍数＋64 バイト、または 16KB の 18・19・22 倍なら true。</returns>
    static bool IsG800RomSize(long size) =>
        size % 0x4000 == 64 && size > 64 || size is 18 * 0x4000 or 19 * 0x4000 or 22 * 0x4000;
    /// <summary>RAM カードのイメージを読み、カードにできるファイルか・容量が正しいかを確かめる。</summary>
    /// <param name="cardPath">カードのイメージの絶対パス</param>
    /// <param name="romPath">使う ROM のパス</param>
    /// <returns>カードの中身（8・16・32・64・128・256KB のどれか）。</returns>
    /// <exception cref="InvalidDataException">カードにできないファイル、または容量が正しくない</exception>
    /// <exception cref="FileNotFoundException">ファイルがない。</exception>
    static byte[] ReadCardImage(string cardPath, string romPath) {
        if (!File.Exists(cardPath))
            throw new FileNotFoundException(L.T(
                "RAMカードのイメージファイルが見つかりません。\n",
                "The RAM card image file was not found.\n") + cardPath);
        // The card image is written back every few seconds: the ROM itself, the
        // internal RAM file or a state file picked as a card (they have card sizes:
        // 32KB, 256KB) would be overwritten with the card's contents.
        // カードのイメージは数秒ごとに書き戻されるので、ROM・内蔵 RAM のファイル・状態ファイルはカードにしない
        // （これらのファイルは 32KB や 256KB でカードの容量と同じ大きさになり、カードの中身で上書きされてしまう）。
        CheckCardFile(cardPath, romPath);
        // Its size is checked before it is read, as the ROM's is.
        long bytes = new FileInfo(cardPath).Length;
        if (bytes % 1024 != 0 || bytes > 256 * 1024 || !RamSizes.Sizes.Contains((int)(bytes / 1024)))
            throw new InvalidDataException(L.T(
                $"RAMカードのイメージは8/16/32/64/128/256KBのいずれかにしてください。\n{cardPath} ({bytes}バイト)",
                $"A RAM card image must be 8, 16, 32, 64, 128 or 256KB.\n{cardPath} ({bytes} bytes)"));
        var card = File.ReadAllBytes(cardPath);
        if (card.Length != bytes)
            throw new InvalidDataException(L.T(
                "RAMカードのイメージが読み込みの途中で変わりました。\n",
                "The RAM card image changed while it was being read.\n") + cardPath);
        return card;
    }
    // Every run hands what was printed to Paper, so no caller can leave lines in a
    // core it then disposes. With nothing printed that is one call returning 0.
    /// <summary>CPU を指定のサイクル数だけ実行し、印字された行を紙へ渡す。</summary>
    /// <param name="cycles">実行するサイクル数（768,000 で1秒。0〜10,240,000）</param>
    /// <exception cref="InvalidOperationException">
    /// 未定義の命令で止まった（サイクル数が範囲外のときも、同じメッセージで投げる）。止まった CPU は <see cref="Faulted"/> が true になり、リセットで立ち直る。
    /// </exception>
    internal void Run(int cycles) {
        int result = Native.e500_run(Handle, cycles);
        DrainPrinter();
        if (result != 0) {
            uint pc = Native.e500_reg(Handle, 9);
            throw new InvalidOperationException(L.T(
                $"未定義命令で停止しました。PC={pc:X5}",
                $"Stopped on an undefined instruction. PC={pc:X5}"));
        }
    }
    /// <summary>ネイティブ側にたまった印字を、すべて紙（Paper）へ移す。</summary>
    /// <remarks><see cref="Paper"/> が null なら何もしない（印字はネイティブ側に残る）。</remarks>
    void DrainPrinter() {
        if (Paper is null)
            return;
        int n;
        while ((n = Native.e500_printer_read(Handle, printed, printed.Length)) > 0)
            Paper.Feed(printed.AsSpan(0, n));
    }
    /// <summary>LCD のドットを Pixels に、前の Refresh から点いていた時間の割合を Duty に、走査で選ばれたときに点いていた割合を Scan に読み直す。</summary>
    /// <remarks>
    /// 使い方：画面を描く前に呼ぶ。Duty と Scan は呼んだときに数え直しが始まるので、呼ぶ間隔がその割合の期間になる。
    /// </remarks>
    internal void Refresh() {
        Native.e500_pixels(Handle, Pixels);
        Native.e500_pixels_duty(Handle, Duty);
        Native.e500_pixels_scan(Handle, Scan);
    }
    /// <summary>メモリを読む（LCD の I/O に触れない、デバッガ用）。</summary>
    /// <param name="address">先頭アドレス（00000〜FFFFF）</param>
    /// <param name="length">バイト数</param>
    /// <returns>読んだ中身（<paramref name="length"/> バイト）。</returns>
    /// <exception cref="ArgumentOutOfRangeException">範囲が 00000h〜FFFFFh に収まらない、または <paramref name="length"/> が 0。</exception>
    internal byte[] Dump(int address, int length) {
        var data = new byte[length];
        if (Native.e500_dump(Handle, address, data, length) == 0)
            throw new ArgumentOutOfRangeException(nameof(address), L.T("アドレスが範囲外です。", "Address out of range."));
        return data;
    }
    // Debugger writes: RAM only, so a poke can never patch ROM or fall into
    // unmapped space by accident, and all or nothing.
    /// <summary>メモリに書く（デバッガ用）。範囲がすべて RAM のときだけ書く。</summary>
    /// <param name="address">先頭アドレス</param>
    /// <param name="data">書くバイト列（空なら何もしない）</param>
    /// <exception cref="InvalidOperationException">RAM 以外を含む</exception>
    /// <remarks>RAM の大きさを超えて折り返す範囲も書かない（何も書かずに例外）。</remarks>
    internal void Write(int address, byte[] data) {
        if (data.Length == 0)
            return;
        if (Native.e500_write(Handle, address, data, data.Length) == 0) {
            string range = $"{address:X5}-{(long)address + data.Length - 1:X5}";
            throw new InvalidOperationException(L.T(
                $"{range} はRAM以外の領域を含むか、RAMの大きさを超えて折り返すため書き込めません。"
                    + "内蔵RAM・RAMカードの範囲に収まるように指定してください。",
                $"{range} includes non-RAM space, or is longer than the RAM and would wrap round it, "
                    + "and cannot be written. Stay within internal RAM or the RAM card."));
        }
    }
    // The ROM counts down to its auto power off: at every slow-timer tick (about
    // 0.5 s) it takes one from the word at +06h of the IOCS work area, whose
    // address is in internal RAM E6h-E8h, and switches off at 0; a key puts the
    // word back to the start value kept at BFCBCh (04B0h, about 10 minutes, after
    // a reset). Putting it back here holds the power on as a key would, the way the
    // ESP32 build does (pocket.cpp, hold_power). Nothing is written unless the
    // count is in RAM and not above the start value, so a ROM laid out otherwise
    // is left alone.
    // 自動電源 OFF の残り時間（IOCS の作業域 +06h。番地は内部 RAM の E6h〜E8h）を、初めの値（BFCBCh）に戻す
    //（キーを押したのと同じ。ESP32 版の hold_power と同じ）。RAM でない・初めの値より大きいときは書かない。
    /// <summary>自動電源 OFF の残り時間を初めの値に戻す（戻したら true）。</summary>
    /// <remarks>使い方：自動電源 OFF を止める設定のとき、定期的に呼ぶ（キーを押したのと同じ効き目）。</remarks>
    /// <returns>
    /// 戻したら true。E6h〜E8h が IOCS の作業域を指していない、残り時間が初めの値と同じかそれより大きい、初めの値が 2 未満、書けないなら false（何も書かない）。
    /// </returns>
    internal bool HoldPower() {
        var imem = InternalMemory();
        int iocs = (imem[0xe6] | imem[0xe7] << 8 | imem[0xe8] << 16) & 0xfffff;
        // Only while E6h-E8h still holds the IOCS work area the ROM's table at BFCDEh
        // names (entry 19; BF9B4h on every ROM): a machine-code program may use those
        // bytes for itself, and then they point anywhere, into its data or a program.
        // E6h〜E8h が BFCDEh の表の IOCS 作業域（19番目）と同じときだけ書く（機械語のプログラムが
        // ここを自分の作業に使うと、どこを指すか分からない）。
        var entry = Dump(0xbfcde + 19 * 3, 3);
        if (iocs != (entry[0] | entry[1] << 8 | entry[2] << 16))
            return false;
        int at = iocs + 6;
        if (at + 1 > 0xfffff)
            return false;
        var start = Dump(0xbfcbc, 2);
        var left = Dump(at, 2);
        int init = start[0] | start[1] << 8, count = left[0] | left[1] << 8;
        if (init < 2 || count > init || count == init)
            return false;
        return Native.e500_write(Handle, at, start, 2) != 0;
    }
    /// <summary>CPU の内部メモリ（256バイト）を読む。</summary>
    /// <returns>内部メモリの写し（256 バイト、00h〜FFh の順）。</returns>
    internal byte[] InternalMemory() {
        var data = new byte[256];
        Native.e500_imem(Handle, data);
        return data;
    }
    // The core has no call that writes internal RAM, so the bytes go through a
    // snapshot: taken, patched where the 256 bytes of internal RAM are found in
    // it (found, not assumed, so the layout stays the native code's own), and
    // restored. Nothing else in the snapshot changes, so the machine goes on as it was.
    // ネイティブに内部 RAM へ書く関数がないので、状態を取り出し、その中の内部 RAM（中身で探す）を直して読み戻す。
    /// <summary>CPU の内部メモリの at から data を書く（状態の取り出しと読み戻しで行う）。</summary>
    /// <param name="at">書き始める内部メモリの番地（00h〜FFh）。</param>
    /// <param name="data">書く中身（<paramref name="at"/> から FFh までに収まること）。</param>
    /// <exception cref="InvalidOperationException">今は状態を取り出せない、または内部メモリが状態の中に見つからない</exception>
    /// <exception cref="ArgumentOutOfRangeException">範囲が 00h〜FFh に収まらない。</exception>
    internal void WriteInternalMemory(int at, byte[] data) {
        if (at < 0 || at + data.Length > 256)
            throw new ArgumentOutOfRangeException(nameof(at));
        byte[] state = Snapshot(), imem = InternalMemory();
        int found = state.AsSpan().IndexOf(imem);
        if (found < 0 || state.AsSpan(found + 1).IndexOf(imem) >= 0)
            throw new InvalidOperationException("Internal RAM not found in the snapshot");
        data.CopyTo(state, found + at);
        if (Native.e500_load(Handle, state, state.Length) == 0)
            throw new InvalidOperationException(CannotSave);
    }
    /// <summary>本体を作るかリセットしてからの CPU のサイクル数。</summary>
    internal ulong Cycles => Native.e500_cycles(Handle);
    /// <summary>CPU のレジスタの値（id はネイティブの REGNAME）。</summary>
    /// <param name="id">REGNAME の番号（0 A、1 IL、2 BA、3 I、4 X、5 Y、6 PC、7 U、8 S、9 P、10 F）。</param>
    /// <returns>レジスタの値。</returns>
    internal uint Register(int id) => Native.e500_reg(Handle, id);
    /// <summary>LCD の表示を、ROM のフォントと照らして文字列（40桁×4行）に読み取る。</summary>
    /// <remarks>先に <see cref="Refresh"/> を呼ぶので、<see cref="Duty"/> と <see cref="Scan"/> の数え直しも始まる。</remarks>
    /// <returns>4行の文字列（行の末尾の空白は削り、改行で区切る）。フォントが見つからない ROM ではその旨のメッセージ。</returns>
    internal string ScreenText() {
        Refresh();
        return textDecoder.Decode(Pixels);
    }
    /// <summary>キーを押す・離す。</summary>
    /// <param name="code">キーコード（行×8＋ビット、Keyboard.Codes の値）</param>
    /// <param name="down">押すなら true</param>
    internal void Key(int code, bool down) => Native.e500_key(Handle, code / 8, code % 8, down ? 1 : 0);
    /// <summary>すべてのキーを離す。</summary>
    internal void Release() => Native.e500_release_keys(Handle);
    // Raised with each native layout, so that a build that cannot read a newer
    // file says so: 3 came with E500ST04. Older ones load still.
    /// <summary>保存するファイル形式のバージョン（ネイティブの形式が変わるたびに上げる。3 は E500ST04、今の 4 は E500ST05）。</summary>
    const int CurrentVersion = 4;
    /// <summary>状態を保存する（一時ファイルに書いてから置き換える）。</summary>
    /// <param name="path">保存先（*.e500state）</param>
    /// <exception cref="InvalidOperationException">今は保存できない状態（CannotSave を参照）</exception>
    /// <remarks>UI スレッドを止めたくないときは、<see cref="Snapshot"/> で取り出し、<see cref="WriteState"/> を別のスレッドで呼ぶ。</remarks>
    internal void Save(string path) => WriteState(path, Hash, Snapshot());
    // Taking the snapshot is a quarter of a millisecond; turning it into the file
    // (hash, JSON, disk) is the rest, and can be done off the UI thread.
    /// <summary>今の状態を取り出す（ファイルには書かない）。</summary>
    /// <exception cref="InvalidOperationException">今は保存できない状態（CannotSave を参照）</exception>
    /// <returns>ネイティブのスナップショット（<see cref="Native.e500_state_size"/> バイト）。</returns>
    internal byte[] Snapshot() {
        byte[] data = new byte[Native.e500_state_size()];
        if (Native.e500_save(Handle, data, data.Length) == 0)
            throw new InvalidOperationException(CannotSave);
        return data;
    }
    /// <summary>取り出した状態を状態ファイルに書く（一時ファイルに書いてから置き換える。どのスレッドからでもよい）。</summary>
    /// <param name="path">保存先（*.e500state）</param>
    /// <param name="romHash">ROM の SHA-256（Hash）</param>
    /// <param name="data">Snapshot で取り出した状態</param>
    /// <returns>書いたファイルの更新時刻（UTC）</returns>
    internal static DateTime WriteState(string path, string romHash, byte[] data) {
        string dataHash = Convert.ToHexString(SHA256.HashData(data));
        var json = JsonSerializer.SerializeToUtf8Bytes(new SavedState(CurrentVersion, romHash, dataHash, data));
        return AtomicFile.Write(path, json);
    }
    /// <summary>状態を読み込むかリセットするたびに増える数（変わっていれば、同じ Core でも前とは別の本体）。</summary>
    internal int Generation {
        get; private set;
    }
    /// <summary>RESET の穴を押す（メモリは残る）。</summary>
    internal void Reset() {
        Native.e500_reset(Handle, 0);
        Generation++;
    }
    /// <summary>状態を読み込む。RAM カードはファイルの中身のまま使い、スナップショットからは戻さない。</summary>
    /// <param name="path">状態保存ファイル</param>
    /// <param name="sameCard">スナップショットの中のカードが今のカードと同じ中身のときだけ読む（自動保存の復元）</param>
    /// <exception cref="InvalidDataException">ファイルが不正、ROM が違う、カードの容量が違う、または知らない形式</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="sameCard"/> が true でカードがあり、今は状態を取り出せない（カードが違ったときに元へ戻せないため）。
    /// </exception>
    /// <remarks>
    /// 読み込めないときは本体を変えない。<paramref name="sameCard"/> でカードの中身が違ったときは、読み込む前の状態に戻してから例外を投げる。
    /// 読み込んだあと <see cref="Refresh"/> する。
    /// </remarks>
    internal void Load(string path, bool sameCard = false) {
        if (new FileInfo(path).Length > 2000000)
            throw new InvalidDataException(L.T("保存ファイルのサイズが不正です。", "The state file has an invalid size."));
        // ファイルの形式・ROM・中身のハッシュを確かめる。
        var state = JsonSerializer.Deserialize<SavedState>(File.ReadAllText(path));
        if (state is not null && state.Version > CurrentVersion)
            throw new InvalidDataException(L.T(
                "保存ファイルは新しいバージョンのエミュレータで作られています。",
                "The state file was made by a newer version of the emulator."));
        if (state is null || state.Version < 1 || state.RomSha256 != Hash || state.Data is null ||
           state.DataSha256 != Convert.ToHexString(SHA256.HashData(state.Data)))
            throw new InvalidDataException(InvalidOrOtherRom);
        // The snapshot carries the card slot too, but the card is a file of its
        // own: a snapshot must not swap in another card's bytes, and it cannot be
        // resumed with a card of another capacity in the slot. The native core reads
        // the capacity, so the layouts are known in one place; a layout it does not
        // know is no card question but an invalid file.
        // カードの容量はネイティブ側が読む（状態のデータの形式はネイティブ側だけで扱う）。
        int snapshotCard = Native.e500_state_card(state.Data, state.Data.Length);
        if (snapshotCard < 0)
            throw new InvalidDataException(L.T(
                "保存ファイルが不正、または対応していない形式です。",
                "The state file is invalid or in a format this version does not support."));
        if (snapshotCard != CardKB) {
            int currentCard = CardKB;
            string savedJa = snapshotCard == 0 ? "未装着" : snapshotCard + "KB";
            string currentJa = currentCard == 0 ? "未装着" : currentCard + "KB";
            string savedEn = snapshotCard == 0 ? "none" : snapshotCard + "KB";
            string currentEn = currentCard == 0 ? "none" : currentCard + "KB";
            throw new InvalidDataException(L.T(
                $"保存時のRAMカード({savedJa})と現在のRAMカード({currentJa})が異なります。"
                    + "同じ容量のカードを装着してから読み込んでください。",
                $"The RAM card at save time ({savedEn}) differs from the current one ({currentEn}). "
                    + "Attach a card of the same capacity before loading."));
        }
        // カードの中身は読み込みの前に取っておき、読み込んだあと書き戻す。
        byte[]? card = CardKB > 0 ? CardImage() : null;
        // An autosave resumes only with the card it was taken with: the card file put
        // back from a copy, or another card at this path, would have the ROM's pointers
        // into the card point into other contents. Then the saved RAM starts instead.
        // 自動保存は、取ったときと同じ中身のカードでだけ再開する（コピーから戻したカードなどでは、
        // ROM が持つカード内の番地が別の中身を指す）。中身が違うときは、保存してある RAM から起動する。
        if (sameCard && card is not null && !CanSnapshot)
            throw new InvalidOperationException(CannotSave);
        byte[]? before = sameCard && card is not null ? Snapshot() : null;
        if (Native.e500_load(Handle, state.Data, state.Data.Length) == 0)
            throw new InvalidDataException(InvalidOrOtherRom);
        if (sameCard && card is not null && !CardImage().AsSpan().SequenceEqual(card)) {
            if (before is not null)
                Native.e500_load(Handle, before, before.Length);
            Native.e500_memory(Handle, 1, card, card.Length, 1);
            Refresh();
            throw new InvalidDataException(L.T(
                "自動保存の状態は、今の RAM カードとは中身の違うカードのものです。",
                "The autosave belongs to a RAM card with other contents than the one attached."));
        }
        if (card is not null)
            Native.e500_memory(Handle, 1, card, card.Length, 1);
        Generation++;
        Refresh();
    }
    /// <summary>状態ファイルが壊れているか、別の ROM のものだったときのメッセージ。</summary>
    static string InvalidOrOtherRom => L.T(
        "保存ファイルが不正、またはROMが異なります。",
        "The state file is invalid or belongs to another ROM.");
    /// <summary>RAM カードの今の中身（カードなしは空）。</summary>
    /// <returns>カードの中身の写し（<see cref="CardKB"/>×1024 バイト）。カードなしは長さ 0 の配列。</returns>
    internal byte[] CardImage() {
        var data = new byte[CardKB * 1024];
        if (data.Length > 0)
            Native.e500_memory(Handle, 1, data, data.Length, 0);
        return data;
    }
    // Writes the card's contents back into its image file.
    /// <summary>RAM カードの中身をイメージファイルへ書き戻す。</summary>
    /// <remarks>カードがなければ何もしない。その場で書く（裏で書くときは <see cref="CardItem"/> を <see cref="PersistentWriter"/> に渡す）。</remarks>
    internal void SaveCard() {
        if (CardItem() is PersistentWriter.Item card)
            AtomicFile.Write(card.Path, card.Data);
    }
    /// <summary>RAM カードのファイルとその中身（カードがなければ null）。</summary>
    /// <returns><see cref="PersistentWriter"/> に渡す項目（書くファイルと中身）。カードのファイルがない、または容量が 0 なら null。</returns>
    internal PersistentWriter.Item? CardItem() => CardPath is null || CardKB == 0 ? null : new(CardPath, CardImage());
    /// <summary>CE-140F にフォルダを接続する。</summary>
    /// <param name="path">フォルダ（null なら取り外す）</param>
    /// <param name="readOnly">書き込み禁止にするか</param>
    /// <exception cref="IOException">フォルダを開けない</exception>
    /// <remarks>なければフォルダを作る。開けないフォルダなら、それまでの接続のまま変えずに例外を投げる。</remarks>
    internal void MountDisk(string? path, bool readOnly) {
        if (Native.e500_disk_mount(Handle, path, readOnly ? 1 : 0) == 0)
            throw new IOException(L.T("CE-140Fの保存フォルダを開けません。", "Could not open the CE-140F folder."));
    }
    /// <summary>CE-126P が接続されているか（設定するとネイティブ側の接続を切り替える）。</summary>
    internal bool PrinterConnected {
        get => (Native.e500_printer_status(Handle) & 1) != 0;
        set => Native.e500_printer_connect(Handle, value ? 1 : 0);
    }
    // The PC end of the 15-pin serial port (COM:, the CPU's UART; src/native/serial.h): plugged in, it
    // holds CS and CD up, takes what the machine sends, and sends bytes while the machine's RR is up.
    // 15 ピンのシリアル（COM:、CPU の UART）の PC の側：つなぐと CS と CD を上げ、本体が送るバイトを受け、
    // 本体の RR が上がっている間に本体へバイトを送る。
    /// <summary>15 ピンのシリアルに PC をつないでいるか。</summary>
    /// <value>
    /// 設定すると、今と違うときだけつなぎ直す（つなぐときは CS と CD を上げ、折り返しはなし）。つなぎ直すと、まだ送っていないバイトは捨てる。
    /// </value>
    internal bool SioConnected {
        get => (Native.e500_serial_status(Handle) & 1) != 0;
        set {
            if (SioConnected != value)
                Native.e500_serial_connect(Handle, value ? 1 : 0, 1, 1, 0);
        }
    }
    /// <summary>シリアルで本体へ送るバイトを待ち行列に入れる（入れた数。つないでいなければ 0）。</summary>
    /// <param name="data">送るバイト（本体の文字コード。たとえば <see cref="SioText.ForMachine"/> の出力）。</param>
    /// <returns>待ち行列に入れた数。行列がいっぱいなら <paramref name="data"/> の長さより少ない。空かつないでいなければ 0。</returns>
    internal int SioSend(byte[] data) => data.Length == 0 ? 0 : Native.e500_serial_inject(Handle, data, data.Length, 0);
    /// <summary>本体がシリアルで送ったバイトを取り出す。</summary>
    /// <returns>前に取り出してから本体が送ったバイトのすべて（古い順。なければ空）。取り出した分はネイティブ側から消える。</returns>
    internal byte[] SioReceive() {
        var all = new List<byte>();
        var buffer = new byte[4096];
        int n;
        while ((n = Native.e500_serial_read(Handle, buffer, buffer.Length)) > 0)
            all.AddRange(buffer.AsSpan(0, n));
        return all.ToArray();
    }
    /// <summary>まだ本体へ送っていないバイトの数。</summary>
    internal int SioPending => Native.e500_serial_pending(Handle);
    /// <summary>本体がバイトを送っている、または本体へ送っている途中か。</summary>
    internal bool SioBusy => (Native.e500_serial_status(Handle) & 6) != 0;
    /// <summary>本体の出している線：ビット 4 RS、5 RR、6 ER（OPEN 中は ER が上がる）。</summary>
    internal int SioLines => Native.e500_serial_status(Handle) & 0x70;
    /// <summary>まだ本体へ送っていないバイトを捨てる。</summary>
    internal void SioClear() => Native.e500_serial_clear(Handle);
    // The native rule, the same one Save and Load meet: no save with the CE-140F
    // mid-transfer or a file open, or after a CPU fault; no load over a CE-140F
    // transfer or open file. The CE-126P goes into the snapshot, mid-line or not.
    /// <summary>今、状態保存できるか（ネイティブの e500_can_save と同じ規則）。</summary>
    internal bool CanSnapshot => Native.e500_can_save(Handle) != 0;
    /// <summary>今、状態を読み込めるか（ネイティブの e500_can_load と同じ規則）。</summary>
    internal bool CanLoad => Native.e500_can_load(Handle) != 0;
    /// <summary>CPU が未定義の命令で止まっているか（状態保存はできないが、リセットで立ち直れる）。</summary>
    internal bool Faulted => (Native.e500_status(Handle) & 4) != 0;
    /// <summary>状態を読み込めないときに示すメッセージ。</summary>
    internal static string CannotLoad => L.T(
        DiskJa + "は状態を読み込めません。CLOSEの後に読み込んでください。",
        $"A state cannot be loaded {DiskEn}. Load after CLOSE.");
    // The CE-140F's part, the same in every message about it.
    /// <summary>状態を保存・読み込みできない理由のうち、CE-140F の分（各メッセージで共通）。</summary>
    const string DiskJa = "CE-140Fの通信中・ファイルOPEN中", DiskEn = "during a CE-140F transfer or with a file OPEN";
    /// <summary>CPU のエラー中でないのに状態保存できないときに示すメッセージ（理由として挙げるのは CE-140F だけ）。</summary>
    internal static string DiskBusy => L.T(
        DiskJa + "は状態保存できません。CLOSEの後にやり直してください。",
        $"The state cannot be saved {DiskEn}. Try again after CLOSE.");
    /// <summary>状態保存できないときに示すメッセージ。</summary>
    internal static string CannotSave => L.T(
        DiskJa + "、またはCPUのエラー中は状態保存できません。CLOSEの後に保存してください。",
        $"The state cannot be saved {DiskEn}, or after a CPU fault. Save after CLOSE.");
    /// <summary>CE-140F のトレース（コマンドとエラーの記録）。</summary>
    /// <returns>トレースの文字列（最大 16384 バイト分。記録は消さない）。</returns>
    internal string DiskTrace() {
        byte[] buffer = new byte[16385];
        int length = Native.e500_disk_trace(Handle, buffer, buffer.Length);
        return System.Text.Encoding.UTF8.GetString(buffer, 0, length);
    }
    // The internal RAM file for the current capacity: one per capacity, so
    // switching back to a size restores what it held.
    /// <summary>今の容量の内蔵 RAM を保存するファイルのパス（容量ごとに別のファイル）。</summary>
    /// <param name="directory">保存先のフォルダ</param>
    /// <returns><paramref name="directory"/> の中の <c>internal-{容量}KB.ram</c> のパス。</returns>
    internal string InternalFile(string directory) => Path.Combine(directory, $"internal-{InternalKB}KB.ram");
    /// <summary>内蔵 RAM をファイルから読む、またはファイルへ書く。</summary>
    /// <param name="directory">保存先のフォルダ</param>
    /// <param name="load">true なら読む（ファイルがなければ何もしない）、false なら書く</param>
    /// <remarks>フォルダがなければ作る。ファイルは <see cref="InternalFile"/> のもの。</remarks>
    /// <exception cref="InvalidDataException">読むとき、ファイルの大きさが今の内蔵 RAM の容量と違う。</exception>
    internal void MemoryFiles(string directory, bool load) {
        Directory.CreateDirectory(directory);
        string path = InternalFile(directory);
        if (load) {
            if (!File.Exists(path))
                return;
            var data = File.ReadAllBytes(path);
            if (data.Length != InternalKB * 1024 || Native.e500_memory(Handle, 0, data, data.Length, 1) == 0)
                throw new InvalidDataException(L.T(
                    "RAM保存ファイルのサイズが不正です: ",
                    "The RAM file has an invalid size: ") + path);
        } else {
            var item = InternalItem(directory);
            AtomicFile.Write(item.Path, item.Data);
        }
    }
    /// <summary>今の容量の内蔵 RAM のファイルとその中身。</summary>
    /// <param name="directory">保存先のフォルダ</param>
    /// <returns><see cref="PersistentWriter"/> に渡す項目（書くファイルと中身。パスは <see cref="InternalFile"/>）。</returns>
    internal PersistentWriter.Item InternalItem(string directory) => new(InternalFile(directory), InternalImage());
    /// <summary>内蔵 RAM の今の中身。</summary>
    /// <returns>内蔵 RAM の写し（<see cref="InternalKB"/>×1024 バイト、下端の番地から順）。</returns>
    internal byte[] InternalImage() {
        var data = new byte[InternalKB * 1024];
        Native.e500_memory(Handle, 0, data, data.Length, 0);
        return data;
    }
    // A fresh card is all 0xFF, which is what the ROM sees in a card that was
    // never initialised, so the first PF1 formats it.
    /// <summary>カードのイメージにしてはいけないファイル（ROM・内蔵 RAM・状態のファイル）なら断る。</summary>
    /// <param name="card">カードのイメージの絶対パス</param>
    /// <param name="rom">使う ROM のパス（分からなければ null）</param>
    /// <exception cref="InvalidDataException">カードにできないファイル</exception>
    static void CheckCardFile(string card, string? rom) {
        string name = Path.GetFileName(card);
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        bool isTheRom = rom is not null && string.Equals(card, Path.GetFullPath(rom), pathComparison);
        bool isInternalRamFile = Regex.IsMatch(name, @"^internal-\d+KB\.ram$", RegexOptions.IgnoreCase);
        bool isRomOrStateFile = Path.GetExtension(name).ToLowerInvariant() is ".rom" or ".e500state";
        if (isTheRom || isInternalRamFile || isRomOrStateFile)
            throw new InvalidDataException(L.T(
                "このファイルは RAM カードのイメージにできません"
                    + "（ROM・内蔵 RAM・状態のファイルは、カードの中身で上書きされてしまいます）。\n",
                "This file cannot be a RAM card image "
                    + "(a ROM, internal RAM or state file would be overwritten with the card's contents).\n") + card);
    }
    /// <summary>新しい RAM カードのイメージ（すべて FFh）を作る。</summary>
    /// <param name="path">作るファイル</param>
    /// <param name="kb">容量（8〜256KB）</param>
    /// <remarks>同じ名前のファイルがあれば置き換える。</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kb"/> が 8・16・32・64・128・256 のどれでもない。</exception>
    /// <exception cref="InvalidDataException">カードにしてはいけないファイル（ROM・内蔵 RAM・状態のファイル）の名前。</exception>
    internal static void CreateCardImage(string path, int kb) {
        if (!RamSizes.Sizes.Contains(kb))
            throw new ArgumentOutOfRangeException(nameof(kb));
        CheckCardFile(Path.GetFullPath(path), null);
        var data = new byte[kb * 1024];
        Array.Fill(data, (byte)0xff);
        AtomicFile.Write(path, data);
    }
    /// <summary>ネイティブの本体を破棄する。</summary>
    /// <remarks>2回目からは何もしない。RAM やカードはファイルに書かないので、残すなら先に <see cref="MemoryFiles"/> や <see cref="SaveCard"/> を呼ぶ。</remarks>
    public void Dispose() {
        if (Handle != IntPtr.Zero) {
            Native.e500_destroy(Handle);
            Handle = IntPtr.Zero;
        }
    }
}

// The autosave every five seconds wrote a megabyte on the UI thread - 7 ms, and
// 17 ms in a OneDrive folder - so the machine and its sound stalled for a frame
// each time; and a file held by a sync client threw out of the tick, which
// paused the machine with a message box. The machine's contents are now taken
// on the UI thread, a copy that costs well under a millisecond, and written on
// another; a failure is kept for the status line and the next round tries again.
// Writes never overlap: a save that has to land now (closing, switching the ROM)
// waits for the one in the background first. A RAM or card file whose bytes
// are what was last written there is left alone, so an idle machine does not
// rewrite its card for the sync client every five seconds.
// 自動保存：中身の取り出しは UI スレッドで、ファイルへの書き込みは別のスレッドで行う。書き込みは重ならない。
// 失敗はステータスバーに出し、次の回にもう一度試す。前に書いた中身と同じ RAM・カードのファイルは書き直さない。
/// <summary>内蔵 RAM・RAM カード・状態のファイルを書く（別のスレッドでも、その場でも）。</summary>
internal sealed class PersistentWriter
{
    /// <summary>書くもの：ファイル、中身、状態ファイルなら ROM の SHA-256（RAM・カードなら null）。</summary>
    /// <param name="Path">書くファイルのパス。</param>
    /// <param name="Data">中身。状態ファイルなら <see cref="Core.Snapshot"/> で取り出したスナップショット。</param>
    /// <param name="RomHash">状態ファイルなら ROM の SHA-256（<see cref="Core.Hash"/>）。RAM・カードのファイルなら null。</param>
    internal readonly record struct Item(string Path, byte[] Data, string? RomHash = null);
    /// <summary>裏で動いている書き込み（なければ終わったタスク）。</summary>
    Task pending = Task.CompletedTask;
    // What was last written to each RAM or card file, and the file's time after it.
    /// <summary>ファイルごとの、最後に書いた中身と、書いたあとのファイルの更新時刻（UTC）。パスの大文字・小文字は区別しない。</summary>
    readonly Dictionary<string, (byte[] Data, DateTime Time)> written = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>最後の書き込みの失敗（成功していれば null）。</summary>
    volatile Exception? failure;
    /// <summary>裏で書いている途中か。</summary>
    internal bool Busy => !pending.IsCompleted;
    /// <summary>裏で書き始める（前の書き込みが終わっていなければ何もしない）。</summary>
    /// <remarks>
    /// 使い方：UI スレッドで中身を取り出して（<see cref="Core.InternalItem"/>、<see cref="Core.CardItem"/>、<see cref="Core.Snapshot"/>）渡す。
    /// 失敗は例外にせず <see cref="Failure"/> に残す。
    /// </remarks>
    /// <param name="items">書くもの（並びの順に書く）。</param>
    /// <returns>書き始めたか</returns>
    internal bool Start(IReadOnlyList<Item> items) {
        if (Busy)
            return false;
        pending = Task.Run(() => {
            try {
                Write(items);
                failure = null;
            } catch (Exception ex) {
                failure = ex;
            }
        });
        return true;
    }
    /// <summary>裏の書き込みが終わるのを待ってから、その場で書く（失敗は例外）。</summary>
    /// <remarks>使い方：閉じるとき、ROM を切り替えるときなど、今書き終えなければならないときに呼ぶ。成功すれば <see cref="Failure"/> を消す。</remarks>
    /// <param name="items">書くもの（並びの順に書く）。</param>
    internal void WriteNow(IReadOnlyList<Item> items) {
        Wait();
        Write(items);
        failure = null;
    }
    /// <summary>裏の書き込みが終わるのを待つ。</summary>
    internal void Wait() => pending.Wait();
    /// <summary>最後の書き込みが失敗していれば、その理由（次に成功するまで残る。成功していれば null）。</summary>
    internal Exception? Failure => failure;
    /// <summary>ファイルが前に書いたままで、中身も同じか（written を lock してから呼ぶ）。</summary>
    /// <param name="item">これから書くもの。</param>
    /// <returns>
    /// 前に書いたあとファイルの更新時刻が変わっておらず、中身が同じなら true（状態ファイルは、動いた時間のほかが同じなら同じとみなす）。
    /// まだ書いていない、ファイルがないなら false。
    /// </returns>
    bool IsAsLastWritten(Item item) {
        if (!written.TryGetValue(item.Path, out var last) || !File.Exists(item.Path))
            return false;
        if (File.GetLastWriteTimeUtc(item.Path) != last.Time)
            return false;
        if (item.RomHash is null)
            return last.Data.AsSpan().SequenceEqual(item.Data);
        return last.Data.Length == item.Data.Length
            && Native.e500_state_same(last.Data, item.Data, item.Data.Length) != 0;
    }
    /// <summary>書くものを順に書く。前に書いたままのファイルは飛ばす。</summary>
    /// <param name="items">書くもの。</param>
    /// <remarks>ファイルを書けなければ、ファイル操作の例外がそのまま出て、残りは書かない。</remarks>
    void Write(IReadOnlyList<Item> items) {
        foreach (var item in items) {
            // Skipped only while the file is as this left it: anything else writing
            // there (a card made again in the settings) changes its time. A state
            // counts as the same when only the time it has run differs: a machine
            // left off rewrote 0.75 MB every five seconds for the sync client.
            // 前に書いたままのファイルなら書き直さない。状態は、経過時間だけが違えば同じとみなす
            // （電源を切って置いておくと、5秒ごとに 0.75MB を書き直していた）。
            lock (written) {
                if (IsAsLastWritten(item))
                    continue;
            }
            var time = item.RomHash is null
                ? AtomicFile.Write(item.Path, item.Data)
                : Core.WriteState(item.Path, item.RomHash, item.Data);
            lock (written)
                written[item.Path] = (item.Data, time);
        }
    }
}

/// <summary>ファイルを一時ファイル経由で置き換える（書き込みの途中で失敗しても元のファイルは壊れない）。</summary>
internal static class AtomicFile
{
    // The time is the temporary file's, taken before it is moved into place (a
    // move keeps it): read afterwards, a write by someone else in between would
    // pass for this one.
    /// <summary>bytes を path に書く。フォルダがなければ作る。</summary>
    /// <param name="path">書き込み先</param>
    /// <param name="bytes">中身</param>
    /// <returns>書いたファイルの更新時刻（UTC）</returns>
    internal static DateTime Write(string path, byte[] bytes) {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            // On the disk before the rename: a power cut could leave the new name with no contents.
            // 名前を替える前にディスクまで書く（直後の停電で、中身のないファイルが残らないように）。
            using (var file = File.Create(temp)) {
                file.Write(bytes);
                file.Flush(true);
            }
            var time = File.GetLastWriteTimeUtc(temp);
            File.Move(temp, path, true);
            return time;
        } finally {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
