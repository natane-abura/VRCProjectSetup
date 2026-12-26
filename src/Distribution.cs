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
                            guide.WriteLine("4. プロフィールからユーザー名を確認し、個人用 PC では「Git・SSH を自動セットアップ」で進めます。");
                            guide.WriteLine("5. 公開鍵の登録を求められたらアカウントを確認します。ブラウザーから登録した場合はアプリに戻ってください。");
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
