// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
namespace PokeCom;

// Moved from src/desktop (2026-12-13); the Avalonia program uses it on Windows.
// The system's file window as Avalonia opens it cannot carry a control of its own, but
// Windows' own dialog can (IFileDialogCustomize): "Load program" adds its "run after
// loading" check box there, next to the Open button, as Windows' own dialogs do.
// Avalonia が開くファイルのウィンドウには自分のコントロールを足せないが、Windows のダイアログ（IFileDialogCustomize）には足せる。
/// <summary>チェックボックス付きの「ファイルを開く」ウィンドウ（Windows だけ）。</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class FileDialogs
{
    /// <summary>ファイルを1つ選ばせる。ウィンドウの下にチェックボックスを1つ出す。</summary>
    /// <param name="owner">持ち主のウィンドウのハンドル</param>
    /// <param name="filters">種類の一覧（表示名とパターン。パターンは ; で区切る）</param>
    /// <param name="folder">はじめに開くフォルダ（空なら Windows に任せる）</param>
    /// <param name="checkText">チェックボックスの文字</param>
    /// <param name="check">チェックの初めの状態。閉じたときの状態が返る</param>
    /// <returns>選んだファイル（やめたら null）</returns>
    /// <remarks>
    /// Windows の「プログラムを読み込む」から呼ぶ（UI のスレッド）。ウィンドウを閉じるまで戻らない。
    /// やめたときは <paramref name="check"/> を変えない。
    /// </remarks>
    internal static string? OpenWithCheck(
        IntPtr owner, (string Name, string Pattern)[] filters, string folder, string checkText, ref bool check) {
        var dialog = (IFileDialog)new FileOpenDialogClass();
        try {
            dialog.SetOptions(OpenOptions);
            var specs = filters.Select(f => new FilterSpec { Name = f.Name, Spec = f.Pattern }).ToArray();
            dialog.SetFileTypes((uint)specs.Length, specs);
            dialog.SetFileTypeIndex(1);
            if (folder.Length > 0 && Directory.Exists(folder)) {
                var iid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(folder, IntPtr.Zero, ref iid, out var item) == 0) {
                    dialog.SetFolder(item);
                    Marshal.ReleaseComObject(item);
                }
            }
            var custom = (IFileDialogCustomize)dialog;
            custom.AddCheckButton(CheckId, checkText, check);
            int hr = dialog.Show(owner);
            if (hr != 0)
                return null;
            custom.GetCheckButtonState(CheckId, out check);
            dialog.GetResult(out var result);
            try {
                result.GetDisplayName(SIGDN_FILESYSPATH, out var name);
                try {
                    return Marshal.PtrToStringUni(name);
                } finally { Marshal.FreeCoTaskMem(name); }
            } finally { Marshal.ReleaseComObject(result); }
        } finally { Marshal.ReleaseComObject(dialog); }
    }
    // Everything but showing the window, for the tests: the calls go through the
    // interfaces in their vtable order, and the check box reads back as it was set.
    /// <summary>テスト用：ウィンドウを出す直前までの処理を行い、チェックボックスの状態を読み返す。</summary>
    /// <remarks>スモークテストが呼ぶ。COM の呼び出しの並び（vtable の順）が合っているかを確かめる。</remarks>
    /// <param name="folder">はじめに開くフォルダ（実在するもの）。</param>
    /// <param name="check">チェックボックスに入れる状態。</param>
    /// <returns>チェックボックスから読み返した状態（<paramref name="check"/> と同じなら正しい）。</returns>
    /// <exception cref="IOException">フォルダのシェルアイテムが作れないとき、または別のフォルダを指したとき。</exception>
    internal static bool TestPrepare(string folder, bool check) {
        var dialog = (IFileDialog)new FileOpenDialogClass();
        try {
            dialog.SetOptions(OpenOptions);
            dialog.SetFileTypes(2, [
                new FilterSpec { Name = "BASIC", Spec = "*.bas" },
                new FilterSpec { Name = "All", Spec = "*.*" }]);
            dialog.SetFileTypeIndex(1);
            var iid = typeof(IShellItem).GUID;
            if (SHCreateItemFromParsingName(folder, IntPtr.Zero, ref iid, out var item) != 0)
                throw new IOException("No shell item for " + folder);
            item.GetDisplayName(SIGDN_FILESYSPATH, out var name);
            try {
                string? named = Marshal.PtrToStringUni(name);
                string expected = Path.GetFullPath(folder).TrimEnd('\\');
                if (!string.Equals(named, expected, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The shell item names another folder");
            } finally { Marshal.FreeCoTaskMem(name); }
            dialog.SetFolder(item);
            Marshal.ReleaseComObject(item);
            var custom = (IFileDialogCustomize)dialog;
            custom.AddCheckButton(CheckId, "check", check);
            custom.GetCheckButtonState(CheckId, out bool back);
            return back;
        } finally { Marshal.ReleaseComObject(dialog); }
    }
    /// <summary>足すチェックボックスの番号。</summary>
    const uint CheckId = 1;
    /// <summary>IFileDialog::SetOptions の FOS_ の値（Windows の定義）。</summary>
    const uint FOS_NOCHANGEDIR = 0x8, FOS_FORCEFILESYSTEM = 0x40, FOS_PATHMUSTEXIST = 0x800;
    /// <summary>IFileDialog::SetOptions の FOS_FILEMUSTEXIST（実在するファイルだけ選べる）。</summary>
    const uint FOS_FILEMUSTEXIST = 0x1000;
    /// <summary>開くときのオプション：ファイルシステムのものだけ、実在するパスとファイルだけ、カレントディレクトリを変えない。</summary>
    const uint OpenOptions = FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST | FOS_NOCHANGEDIR;
    /// <summary>IShellItem::GetDisplayName でファイルシステムのパスを求める値（Windows の定義）。</summary>
    const uint SIGDN_FILESYSPATH = 0x80058000;

    /// <summary>パスからシェルアイテムを作る（shell32 の SHCreateItemFromParsingName）。</summary>
    /// <param name="path">フォルダまたはファイルのパス。</param>
    /// <param name="bindContext">バインドコンテキスト（使わないので <see cref="IntPtr.Zero"/>）。</param>
    /// <param name="iid">欲しいインターフェイス（IShellItem の GUID）。</param>
    /// <param name="item">作ったシェルアイテム。</param>
    /// <returns>HRESULT（成功なら <c>0</c>）。</returns>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IShellItem item);

    /// <summary>Windows の「ファイルを開く」ダイアログの COM クラス（FileOpenDialog）。</summary>
    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    class FileOpenDialogClass
    {
    }

    /// <summary>ファイルの種類1つ（Windows の COMDLG_FILTERSPEC）。</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FilterSpec
    {
        /// <summary>表示名。</summary>
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        /// <summary>パターン（"*.bas;*.txt" のように ; で区切る）。</summary>
        [MarshalAs(UnmanagedType.LPWStr)] public string Spec;
    }

    // The methods in their vtable order, up to the last one used.
    /// <summary>
    /// Windows のファイルダイアログ（IFileDialog）。メソッドは vtable の順に並べ、使う最後のもの（GetResult）までを持つ。
    /// 順を変えると別のメソッドが呼ばれるので、並べ替えない。
    /// </summary>
    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog
    {
        /// <summary>ダイアログを出し、閉じるまで待つ。</summary>
        /// <param name="owner">持ち主のウィンドウのハンドル。</param>
        /// <returns>HRESULT（選んだら <c>0</c>、やめたら ERROR_CANCELLED の HRESULT）。</returns>
        [PreserveSig] int Show(IntPtr owner);
        /// <summary>ファイルの種類の一覧を設定する。</summary>
        /// <param name="count">種類の数。</param>
        /// <param name="specs">種類の一覧。</param>
        void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray)] FilterSpec[] specs);
        /// <summary>はじめに選んでおく種類を設定する。</summary>
        /// <param name="index">種類の番号（1 から）。</param>
        void SetFileTypeIndex(uint index);
        /// <summary>選ばれている種類を返す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="index">種類の番号（1 から）。</param>
        void GetFileTypeIndex(out uint index);
        /// <summary>イベントの受け手を登録する（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="events">受け手（IFileDialogEvents）。</param>
        /// <param name="cookie">登録を外すときの番号。</param>
        void Advise(IntPtr events, out uint cookie);
        /// <summary>イベントの受け手の登録を外す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="cookie">Advise が返した番号。</param>
        void Unadvise(uint cookie);
        /// <summary>オプション（FOS_ の値の組み合わせ）を設定する。</summary>
        /// <param name="options">FOS_ の値の組み合わせ。</param>
        void SetOptions(uint options);
        /// <summary>オプションを返す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="options">FOS_ の値の組み合わせ。</param>
        void GetOptions(out uint options);
        /// <summary>前に使ったフォルダがないときのフォルダを設定する（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="item">フォルダ。</param>
        void SetDefaultFolder(IShellItem item);
        /// <summary>はじめに開くフォルダを設定する。</summary>
        /// <param name="item">フォルダ。</param>
        void SetFolder(IShellItem item);
        /// <summary>今のフォルダを返す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="item">フォルダ。</param>
        void GetFolder(out IShellItem item);
        /// <summary>今選ばれている項目を返す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="item">選ばれている項目。</param>
        void GetCurrentSelection(out IShellItem item);
        /// <summary>ファイル名の欄を設定する（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="name">ファイル名。</param>
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        /// <summary>ファイル名の欄を返す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="name">ファイル名（CoTaskMemFree で解放する文字列）。</param>
        void GetFileName(out IntPtr name);
        /// <summary>ダイアログのタイトルを設定する（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="title">タイトル。</param>
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        /// <summary>「開く」ボタンの文字を設定する（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="text">ボタンの文字。</param>
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        /// <summary>ファイル名の欄の見出しを設定する（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="label">見出し。</param>
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        /// <summary>選ばれたファイルを返す（Show が成功したあとに呼ぶ）。</summary>
        /// <param name="item">選ばれたファイル。</param>
        void GetResult(out IShellItem item);
    }
    /// <summary>ファイルダイアログにコントロールを足すインターフェイス（IFileDialogCustomize）。vtable の順に GetCheckButtonState までを持つ。</summary>
    [ComImport, Guid("e6fdd21a-163f-4975-9c8c-a69f1ba37034"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialogCustomize
    {
        /// <summary>「開く」ボタンをドロップダウンにする（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        void EnableOpenDropDown(uint id);
        /// <summary>メニューを足す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="label">メニューの文字。</param>
        void AddMenu(uint id, [MarshalAs(UnmanagedType.LPWStr)] string label);
        /// <summary>ボタンを足す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="label">ボタンの文字。</param>
        void AddPushButton(uint id, [MarshalAs(UnmanagedType.LPWStr)] string label);
        /// <summary>コンボボックスを足す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        void AddComboBox(uint id);
        /// <summary>ラジオボタンの組を足す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        void AddRadioButtonList(uint id);
        /// <summary>チェックボックスを足す。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="label">チェックボックスの文字。</param>
        /// <param name="check">はじめにチェックを入れておくなら <c>true</c>。</param>
        void AddCheckButton(
            uint id, [MarshalAs(UnmanagedType.LPWStr)] string label, [MarshalAs(UnmanagedType.Bool)] bool check);
        /// <summary>入力欄を足す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="text">はじめの文字。</param>
        void AddEditBox(uint id, [MarshalAs(UnmanagedType.LPWStr)] string text);
        /// <summary>区切りを足す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        void AddSeparator(uint id);
        /// <summary>文字を足す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="text">文字。</param>
        void AddText(uint id, [MarshalAs(UnmanagedType.LPWStr)] string text);
        /// <summary>コントロールの文字を変える（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="label">文字。</param>
        void SetControlLabel(uint id, [MarshalAs(UnmanagedType.LPWStr)] string label);
        /// <summary>コントロールの状態を返す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="state">CDCS_ の値の組み合わせ。</param>
        void GetControlState(uint id, out uint state);
        /// <summary>コントロールの状態を変える（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="state">CDCS_ の値の組み合わせ。</param>
        void SetControlState(uint id, uint state);
        /// <summary>入力欄の文字を返す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="text">文字（CoTaskMemFree で解放する文字列）。</param>
        void GetEditBoxText(uint id, out IntPtr text);
        /// <summary>入力欄の文字を変える（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="text">文字。</param>
        void SetEditBoxText(uint id, [MarshalAs(UnmanagedType.LPWStr)] string text);
        /// <summary>チェックボックスの状態を返す。</summary>
        /// <param name="id">コントロールの番号。</param>
        /// <param name="check">チェックが入っていれば <c>true</c>。</param>
        void GetCheckButtonState(uint id, [MarshalAs(UnmanagedType.Bool)] out bool check);
    }
    /// <summary>シェルの項目（IShellItem）。vtable の順に GetDisplayName までを持つ。</summary>
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        /// <summary>項目のハンドラを作る（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="bindContext">バインドコンテキスト。</param>
        /// <param name="handler">ハンドラの種類（BHID_ の GUID）。</param>
        /// <param name="iid">欲しいインターフェイス。</param>
        /// <param name="result">作ったハンドラ。</param>
        void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid iid, out IntPtr result);
        /// <summary>親の項目を返す（vtable の順を保つためにある。使わない）。</summary>
        /// <param name="parent">親の項目。</param>
        void GetParent(out IShellItem parent);
        /// <summary>項目の名前を返す。</summary>
        /// <param name="form">名前の形（SIGDN_ の値。パスなら <see cref="SIGDN_FILESYSPATH"/>）。</param>
        /// <param name="name">名前（CoTaskMemFree で解放する文字列）。</param>
        void GetDisplayName(uint form, out IntPtr name);
    }
}
