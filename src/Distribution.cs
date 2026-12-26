using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace VRCProjectSetup
{
    internal static class Distribution
    {
        public static void Write(string path, Project config, bool zip)
        {
            var expected = zip ? ".zip" : ".vrcsetup";
            if (!string.Equals(Path.GetExtension(path),expected,StringComparison.OrdinalIgnoreCase))
                throw new IOException("保存先の拡張子は " + expected + " にしてください。");
            var bytes = config.Export();
            Project.Parse(bytes);
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using (var output=File.Open(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    if (!zip) output.Write(bytes,0,bytes.Length);
                    else using (var pack=new ZipArchive(output, ZipArchiveMode.Create)) {
                        var exe = Assembly.GetExecutingAssembly();
                        using (var source=File.OpenRead(exe.Location))
                        using (var target=pack.CreateEntry("VRCProjectSetup.exe").Open()) source.CopyTo(target);
                        using (var target=pack.CreateEntry("Project.vrcsetup").Open()) target.Write(bytes,0,bytes.Length);
                        using (var source=exe.GetManifestResourceStream("LICENSE"))
                        using (var target=pack.CreateEntry("LICENSE.txt").Open()) source.CopyTo(target);
                        using (var guide=new StreamWriter(pack.CreateEntry("00_はじめに.txt").Open(),new UTF8Encoding(true))) {
                            guide.WriteLine("参加者限定です。設定には接続先が含まれます。公開しないでください。");
                            guide.WriteLine("1. 配布元と EXE の署名またはハッシュを確認して ZIP をすべて展開します。");
                            guide.WriteLine("2. VRCProjectSetup.exe を起動し、表示された GitHub の所有者・リポジトリ・ブランチを確認します。");
                            guide.WriteLine("3. 設定が署名されている場合は、別経路で入手した鍵の指紋と照合してください。");
                            guide.WriteLine("4. 「サインインしてプロフィールを開く」で GitHub のユーザー名をコピーし、アプリに貼り付けて「アカウントを確認して次へ」を押します。");
                            guide.WriteLine("5. Git がない場合は「WinGet で Git をインストール」を押します。導入を確認してから SSH の準備に進みます。");
                            guide.WriteLine("6. 個人用 PC では「SSH を自動セットアップ」を押します。共用アカウントでは暗号化済みの鍵を選びます。");
                            guide.WriteLine("7. ブラウザー登録では「タイトルをコピーして登録ページを開く」で Title 欄に貼り付け、アプリで「公開鍵をコピー」を押して同じページの Key 欄に貼り付けます。Add SSH key を押して戻ります。");
                            guide.WriteLine("8. 招待待ちなら依頼文を ZIP を受け取ったチャットに貼り付けます。招待が届いたら「GitHub の招待を開く」で承認します。");
                            guide.WriteLine("9. 「保存先を確認して取得」を押します。VCC を使う場合、手動追加時はフォルダー選択画面のアドレス欄に保存先を貼り付けます。指定版の Unity で開いてください。");
                            guide.WriteLine("画面右上の「必要な情報をコピー」から登録先 URL や保存先もコピーできます。");
                            guide.WriteLine("不明な点や警告があれば起動を止めて管理者に確認してください。");
                            guide.WriteLine("設定の署名と Windows の EXE 署名は別です。Unity は開いたプロジェクトのコードを実行します。");
                        }
                    }
                }
                File.Move(tmp,path);
            } finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}
