# PC-E500 シリーズ エミュレータ（PokeComE500）

[English](README_en.md)

シャープのポケットコンピュータ **PC-E500 シリーズ** を、実機の ROM のまま PC で動かすエミュレータです。Windows と Ubuntu ではウィンドウで、Windows・Linux・Mac ではコマンドラインや AI のツール（MCP）からも使えます。CPU（SC62015）から液晶・キー・周辺機器までを再現しているので、BASIC も関数電卓も、ROM に入っている実機の処理がそのまま動きます。

![メインウィンドウ（PC-E500）](app/manual/images/main-e500.png)

## 対応機種

| 機種 | ROM | 本体の外観 |
|---|---|---|
| PC-E500・PC-E500BL(PJ)・PC-E550・PC-1480U・PC-1490U・PC-1490UII | 256KB | 機種ごと（PC-E500 の形のケース） |
| PC-E500S・PC-E650・PC-U6000 | 384KB（本体の S3A と拡張の S3B を結合） | 機種ごと（PC-E650 の形のケース） |

本体の外観は開いた ROM の機種に自動で合わせます。「設定」で型番を選ぶこともできます。

**ROM は含まれていません。** お手持ちの実機から吸い出してください。周辺機器がなくても、ブザーの音をスマホで録音して吸い出せる [PC-E500 BEEP ROMDump](https://github.com/litchi-gh/pc-e500_beep_romdumper) があります（[吸い出しの手順](docs/manual/04_ROM.md#実機からromを吸い出す)）。PC-E500・PC-E500BL(PJ)・PC-E500S・PC-E550・PC-1480U・PC-1490UII・PC-E650・PC-U6000 の ROM で動作確認済みです。

## 動作環境

| システム | 使えるもの | 説明 |
|---|---|---|
| Windows 10 / 11（x64） | ウィンドウのあるエミュレータ、コマンドライン、MCP | [1章](docs/manual/01_WINDOWS.md) |
| Ubuntu 24.04 以降（x86-64） | ウィンドウのあるエミュレータ、コマンドライン、MCP | [2章](docs/manual/02_LINUX.md) |
| macOS 15 以降（14 でも動く見込み）、Apple シリコンか Intel | コマンドライン、MCP | [3章](docs/manual/03_MACOS.md) |

Windows 版の詳細です。

| 項目 | 内容 |
|---|---|
| OS | **Windows 10 / 11（64ビット版、x64）**。.NET のランタイムを同梱しているので、別に入れるものはありません |
| CPU | x64 の CPU。目安は 2コア・2GHz 程度以上（ここ10年ほどの PC なら足ります） |
| メモリ | アプリが使うのは 300MB 程度です（サブウィンドウをいくつも開くと 400MB 近く）。PC としては 4GB 以上を推奨します |
| ディスク | 約 110MB（ROM・RAM カードなどのデータは別） |
| 画面 | 1280×800 以上を推奨します（ウィンドウの大きさは変えられます） |
| 音 | BEEP を鳴らすときはサウンドデバイスが要ります（なくても動きます） |

- Core i5-1235U での実測では、エミュレーションの処理は1コアで実機の約40〜90倍の速さで進みます（BASIC のプログラムによって違います）。等速で BASIC を動かしているとき、アプリ全体で CPU の1コアの1割ほどです。アプリが使ったメモリは約280MB、サブウィンドウを4つ開いて「実機に近い残像」にしたときで最大約370MBでした。
- 動作を確かめたのは Windows 11（x64）です。Windows 10 と ARM 版の Windows（x64 のエミュレーションで動くはずのもの）は確かめていません。

## 見どころ

### 実機そっくりの本体

キーの配置・形・印字、液晶の表示シンボルは、実機の写真で測った位置に合わせています。外観はシリーズの 9 機種分あり、ケースとキーの色、上の帯の型番やロゴも、それぞれの実機の写真に合わせています。キーはマウスでも PC のキーボードでも押せます。

| | | |
|---|---|---|
| ![PC-E500](app/manual/images/case-pc-e500.png) | ![PC-E500BL(PJ)](app/manual/images/case-pc-e500bl.png) | ![PC-E550](app/manual/images/case-pc-e550.png) |
| PC-E500 | PC-E500BL(PJ) | PC-E550 |
| ![PC-1480U](app/manual/images/case-pc-1480u.png) | ![PC-1490U](app/manual/images/case-pc-1490u.png) | ![PC-1490UII](app/manual/images/case-pc-1490uii.png) |
| PC-1480U | PC-1490U | PC-1490UII |
| ![PC-E500S](app/manual/images/case-pc-e500s.png) | ![PC-E650](app/manual/images/case-pc-e650.png) | ![PC-U6000](app/manual/images/case-pc-u6000.png) |
| PC-E500S | PC-E650 | PC-U6000 |

| | |
|---|---|
| ![PC-E650の外観](app/manual/images/main-e650.png) | ![リアル表示の液晶](app/manual/images/lcd-dot-lines.png) |
| PC-E650 の外観 | 実機のようにドットの間をあける「リアル」表示 |

### 液晶のリアル表示とコントラスト

ドットの間をあける実機らしい表示と、コントラスト（0〜100）を選べます。消えている表示シンボルも実機と同じくコントラストに合わせて薄く・濃くなります。

### フレーム補完でなめらかな動き

「画面」の「液晶の残像」で「見やすい残像（フレーム補完）」（既定）を選ぶと、1ドットずつ動くもの（ゲームの自機や流れる星など）を、前の位置から次の位置へなめらかに滑らせて描きます。ゲームが1秒に数回しか画面を書き換えなくても、動きがカクカクしません。リアル表示のドットの間の線は動きません。

### 実機に近い残像

「実機に近い残像」を選ぶと、PC-E500 と PC-E650 の実機の液晶を毎秒120コマで撮って測った速さと濃さで、ドットを濃くしたり薄くしたりします。動くものは尾を引き、点滅は実機と同じ濃さの灰色や、ゆっくりした明暗のうねりになります。PC-E650・PC-E500S・PC-U6000 の ROM では PC-E650 の液晶、ほかの ROM では PC-E500 の液晶の値を使います。

### ゲームパッドで遊ぶ

XInput（Xbox 系）や DirectInput のゲームパッドのボタンに、本体のキーを割り当てられます。パッドの絵で押したボタンが光るので、割り当てを確かめながら決められます。割り当てはプリセットとしていくつも持てます。

![コントローラー](app/manual/images/controller.png)

### 本体だけ・画面だけのウィンドウ

本体のキーのない所をダブルクリックすると、「通常 → 本体だけ → 画面だけ」と表示が切り替わります。枠のない表示でも、ドラッグで動かしたり大きさを変えたりできます。操作は右クリックのメニューからできます。

| 本体だけ | 画面だけ | 右クリックのメニュー |
|---|---|---|
| ![本体だけの表示](app/manual/images/window-body.png) | ![画面だけの表示](app/manual/images/window-screen.png) | ![右クリックのメニュー](app/manual/images/context-menu.png) |

### 周辺機器：CE-140F と CE-126P

- CE-140F（フロッピー）：PC のフォルダを X: ドライブとして使います。`SAVE "X:..."`・`LOAD`・`OPEN`・`FILES` などが、実機と同じ11ピンの通信で動きます。実機とプログラムをやり取りするときは、通常の形（`,A` なし）を使ってください。テキストの形は CE-140F のエミュレータ（ハード）の不具合で、実機での読み込みの最後にエラーが出ます（[詳しく](docs/manual/10_PROGRAMS.md#実機とのファイルのやり取り)）。
- CE-126P（プリンタ）：`LPRINT`・`LLIST` を24桁で印字します。紙はテキストや PNG で保存できます。USB のサーマルプリンタ（58mm）や、Windows のプリンタにも印刷できます。

| | |
|---|---|
| ![CE-140Fウィンドウ](app/manual/images/disk-trace.png) | ![CE-126Pウィンドウ](app/manual/images/printer.png) |
| CE-140F の通信の記録 | CE-126P の紙 |

### 画面の文字のコピーとプログラムの貼り付け

液晶の文字を読み取ってコピーできます。クリップボードのテキストはキー入力として送れるので、PC で書いた BASIC のプログラムを貼り付けて入力できます。

![文字入出力](app/manual/images/text-transfer.png)

### デバッガ

CPU のレジスタ、内部 RAM、メモリを見ながら、その場で書き換えられます。BIN ファイル（SAVEM のヘッダー付きにも対応）の読み書きができ、メモリの表示には8バイトごとのチェックサムが付きます。機械語のプログラムを試すのに使えます。

![デバッグウィンドウ](app/manual/images/debugger.png)

### コマンドラインと AI からの操作（MCP）

`pokecom-e500` は、ウィンドウなしでエミュレータを動かすコマンドです。BASIC を実行して液晶や印字を受け取れるので、プログラムの自動テストにも使えます。`pokecom-e500 mcp` は MCP サーバーで、Claude Code・VS Code・Cursor などの AI のツールが、BASIC のプログラムを書いて実際に動かせます。

```console
$ pokecom-e500 exec "PRINT 12*34"
PRINT 12*34
                                     408
>
```

[コマンドラインの使い方](docs/manual/16_CLI.md) ・ [MCP サーバーの使い方](docs/manual/18_MCP.md)

### Ubuntu でも同じ操作

![Ubuntu で動かしたところ](docs/images/linux-main.png)

### そのほか

- プログラム読込：PC の BAS・BIN を、ツールバーかドラッグ＆ドロップで本体に読み込めます。本体で保存した形の BAS は、`LOAD` を打たずに RAM へ直接入ります。
- メモリ：内蔵 RAM は 8〜256KB です（E650/U6000 の増設改造相当まで）。RAM カードはイメージファイルとして作り、差し替えられます。
- AMC：CPUの番地変換に対応し、カードを内蔵RAMの直前へつなぐアクセスを再現します。カードのイメージファイルと状態ファイルの形式は変わりません。
- 保存：電源を切っても内容は残ります。いつでも状態を保存・復元できます。
- 速度：0.5〜4倍で動かせます。BEEP の音も鳴ります。
- 表示言語：日本語と英語を選べます。
- 更新：画面のあるエミュレータは、新しいバージョンが出るとツールバーで知らせます。インストーラーや 1 行のコマンドで入れたものは、そのお知らせから更新できます。zip 版、`.deb`、コマンドラインは手で更新します（[Windows](docs/manual/01_WINDOWS.md#更新する)・[Ubuntu](docs/manual/02_LINUX.md#更新とアンインストール)・[Mac](docs/manual/03_MACOS.md#更新する)）。

## はじめかた（Windows）

Ubuntu は [2章](docs/manual/02_LINUX.md#入れかた)、Mac は [3章](docs/manual/03_MACOS.md#入れかた)を見てください。どちらも端末に1行貼り付けるだけで、取ってくる所から入れ終わりまで進みます。

Ubuntu：

```sh
wget -qO- https://raw.githubusercontent.com/litchi-gh/pc-e500_emulator_pockecom/main/install.sh | sh
```

Mac（コマンドラインの `pokecom-e500`）：

```sh
curl -fsSL https://raw.githubusercontent.com/litchi-gh/pc-e500_emulator_pockecom/main/install.sh | sh
```

ここからは Windows の手順です。

1. [リリース](https://github.com/litchi-gh/pc-e500_emulator_pockecom/releases)から、インストーラー（`-setup.exe`）か zip を入手します。Windows x64 用で、.NET などを別に入れる必要はありません。0.0.4 より後のリリースでは、本文に各ファイルの SHA-256 を載せています。ダウンロードしたファイルが本物かは、PowerShell の `Get-FileHash <ファイル名>` で出る値と比べて確かめられます。
2. 実機から吸い出した ROM（[ROMDump](https://github.com/litchi-gh/pc-e500_beep_romdumper) などで）を、データフォルダの `rom` に置きます。右クリックのメニューの「データフォルダを開く」で開けます。
3. 起動して **PF1**（PC の F1）でメモリを初期化し、**BASIC**（F7）を押せば使えます。

## 0.4.0 の主な変更（0.3.0 から）

- 15 ピンのシリアル：本体の `COM:` と PC の間で、ファイルや文字をやり取りできます。PC の COM ポートを通して、実機ともつなげます（レベル変換器が要ります）。コマンドラインと MCP からも使えます。
- 液晶：「実機に近い残像」を選べるようにしました。動くものの尾や、点滅で出す灰色が実機に近く見えます。液晶の色も、黄ばみを抑えました。
- 外観：9 機種のケースをそろえました。「自動（ROM に合わせる）」にすると、開いた ROM の機種のケースになります。
- 対応機種：PC-E500BL(PJ) の ROM（6.2）に対応しました。
- Windows：ウィンドウを Ubuntu 版と同じ作りにしました。機能と操作は変わりません。
- 修正：起動し直したときに違う ROM になることがあったのと、Ubuntu 版でエラーの知らせが出ないことがあったのを直しました。

## 0.3.0 の主な変更（0.2.1 から）

- BIN の CALL 番地：「プログラム読込」で BIN を読み込むと、CALL する番地を探します。探す順は、ファイルのヘッダーの実行アドレス、RAM の BASIC にある `CALL &H…`、BIN の中身からの推定です。「読み込んだら実行する」に印があれば、そのまま `CALL` して実行します（推定の番地は聞いてから）。配布されていた BIN 95 本のうち 93 本で、説明書にある番地を推定できました。
- 名前：PokeCom から PokeComE500 に変えました。コマンドラインと MCP サーバーは `pokecom-e500`、環境変数は `POKECOM_E500_ROM` です。スクリプトと AI のツールの MCP の登録は、新しい名前に直してください。
- コマンドライン：`load` が BIN を `CALL` する番地も知らせます。`run` は番地が分かれば BIN を `CALL` して実行します。
- 更新：次のバージョンからは、新しいバージョンのお知らせから、そのまま更新できます（インストーラー版と、Ubuntu の `install.sh` 版）。
- 音：`WAIT` 命令で音の長さを作るゲームなどの音が、ざらついて聞こえていたのを直しました。
- データを守る直し：ウィンドウ版を 2 つ起動できないようにし、RAM カードの中身が失われることがあったのと、CE-140F のファイルが壊れたり消えたりすることがあったのを直しました。

## 0.2.1 の主な変更（0.2.0 から）

- 液晶：ドットを速く点滅させて灰色を出すプログラムが、実機のように灰色に見えるようになりました。ドットごとに点いていた時間の割合で描きます。
- 音：ゲームのエンジン音のように鳴り続ける音に、ときどき「プチッ」というノイズが乗っていたのを直しました。
- Ubuntu：デスクトップがダークの配色のとき、ツールバーやメニューの文字が読めなかったのを直しました。
- 本体の絵：TEXT キーの印字を、実機と同じ上下の三角にしました。

## 0.2.0 の主な変更（0.1.0 から）

- Ubuntu 版：Windows 版と同じ操作のウィンドウで、Ubuntu 24.04 以降で動きます。端末に1行貼り付けて入れられます（tar.gz と `.deb` もあります）。
- コマンドライン `pokecom-e500`：BASIC の1行やプログラムの実行、キー入力、液晶の読み取り、メモリの読み書きなど37の操作を、端末やスクリプトから使えます。Windows・Ubuntu・Mac（Apple シリコンと Intel）で動きます。
- MCP サーバー：`pokecom-e500 mcp` で、AI のツールからエミュレータを操作できます。
- PC-E500S：384KB の ROM のうち PC-E500S のものを見分け、内蔵 RAM を PC-E500 と同じ 32KB にします。
- CE-140F：エラーが実機と同じ BASIC のエラーになりました。行末が LF だけのテキストも `LOAD` できます。
- 液晶の BATT：ROM が点けた BATT の表示シンボルが出るようにしました。
- マニュアル：章に分けて `docs/` に移し、Ubuntu・Mac・コマンドライン・MCP・困ったときの章を足しました。

一覧は [変更履歴](docs/CHANGELOG.md) にあります。

## ドキュメント

| ファイル | 内容 |
|---|---|
| [docs/README.md](docs/README.md) | マニュアルの目次（20章：Windows・Ubuntu・Mac、使い方、コマンドライン、MCP、困ったとき） |
| [app/manual/index.html](app/manual/index.html) | 画像付きの取扱説明書（ツールバーの「使い方」で開きます） |
| [docs/BUILD.md](docs/BUILD.md) | ビルドとテスト |
| [docs/CHANGELOG.md](docs/CHANGELOG.md) | 変更履歴 |

## ライセンス

| 対象 | ライセンス |
|---|---|
| 本プロジェクトのソースコード（`src/`、`tests/`、`tools/`） | [GNU General Public License v2.0 or later](LICENSE) |
| SC62015 CPUコア（`src/native/sc62015.*`、`third_party/pockemul/`） | GPL-2.0。[matsumo/PockEmul](https://github.com/matsumo/PockEmul/tree/898c891abb25da94df8951f13a9fc4a0b986c69d) から移植。Copyright (C) Matsumo 1998,1999 |
| ビルド済みアプリに同梱する .NET ランタイム | MIT。通知は `third_party/dotnet/` の `DOTNET-LICENSE.txt`、`DOTNET-THIRD-PARTY-NOTICES.txt`（配るファイルにも同梱） |
| ビルド済みアプリに同梱する Avalonia、SkiaSharp、HarfBuzzSharp、Tmds.DBus、MicroCom | MIT。Windows 版の ANGLE（`av_libglesv2.dll`）は BSD-3-Clause。通知は `third_party/avalonia/`（配るファイルにも同梱）と [THIRD_PARTY_NOTICES](docs/THIRD_PARTY_NOTICES.md) |
| 内蔵ROM・テクニカルリファレンスマニュアル | 本プロジェクトに**含まれません**。シャープ株式会社の著作物であり、利用者が所有する実機から各自で吸い出してください。ROMのダウンロード・埋め込み・再配布は行いません |

詳細な由来は [THIRD_PARTY_NOTICES.md](docs/THIRD_PARTY_NOTICES.md) にまとめています。SHARP、PC-E500、CE-140F などの名称は各権利者の商標です。本プロジェクトはシャープ株式会社とは無関係です。

## 謝辞

- [matsumo/PockEmul](https://github.com/matsumo/PockEmul)：SC62015 CPU コアと E500 系の周辺ハードウェア実装。本エミュレータの元になっています。
- [ffxx68/Sharp_ce140f_emul](https://github.com/ffxx68/Sharp_ce140f_emul)：CE-140F の11ピン通信プロトコル（デバイス選択、ACK/BUSY、4ビット転送、チェックサム）の解析資料と実装。X:ドライブ実装の参考にしました。
- [E500系機のメモリ増設改造](https://www.oit.ac.jp/labs/rd/rssrv/kobayashi-lab/~yagshi/old_web/misc/pocketcom/memup/index.html)：62256→628128 換装による内蔵RAM増設の情報。128KB/256KB設定の根拠です。
- PC-E500 実機の録画・実測データ（キークリック13.5ms、連打62.5ms）と、ROM解析・CE-2S01・CE-140F の調査ノートを提供してくれた利用者のみなさん。
- 本エミュレータの実装・テスト・ドキュメントは Anthropic の [Claude Code](https://claude.com/claude-code) と共同で作成しました。
