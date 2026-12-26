using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace VRCProjectSetup
{
    internal sealed class StartWindow
    {
        internal readonly Window Window;
        internal Project Loaded { get; private set; }
        bool editing, needFingerprint;
        string originalKey;
        internal bool CanContinue() => Loaded!=null && Check("Confirm").IsChecked==true &&
            (!needFingerprint || string.Equals(Box("Expected").Text.Trim().Replace(" ", ""),Loaded.Fingerprint,StringComparison.OrdinalIgnoreCase));
        T Get<T>(string id) where T:class => (T)Window.FindName(id);
        TextBlock Label(string id) => Get<TextBlock>(id);
        Button Button(string id) => Get<Button>(id);
        TextBox Box(string id) => Get<TextBox>(id);
        CheckBox Check(string id) => Get<CheckBox>(id);
        internal StartWindow()
        {
            using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Start.xaml"))
                Window = (Window)XamlReader.Load(xaml);
            var area = SystemParameters.WorkArea;
            Window.MinWidth = Math.Min(Window.MinWidth,area.Width);
            Window.MinHeight = Math.Min(Window.MinHeight,area.Height);
            Window.Width = Math.Min(Window.Width,area.Width);
            Window.Height = Math.Min(Window.Height,area.Height);
            Button("Mode").Click += (s,e) => Mode(!editing);
            Button("Browse").Click += (s,e) => Pick();
            Button("CopyTarget").Click += (s,e) => {
                if (Loaded==null) return;
                try {
                    Clipboard.SetText(Loaded.ProjectName+"\nhttps://github.com/"+Loaded.Slug+"\nブランチ　"+Loaded.GitHub.Branch+"\nUnity　"+Loaded.UnityVersion);
                    Status("プロジェクト名、取得先、ブランチ、Unity の版をコピーしました。チーム内でのみ共有してください。");
                } catch (Exception) { Status("コピーできません。少し待って再度お試しください。",true); }
            };
            Button("Import").Click += (s,e) => Pick();
            Button("Export").Click += (s,e) => Save(false);
            Button("ExportZip").Click += (s,e) => Save(true);
            Check("Confirm").Click += (s,e) => Button("Continue").IsEnabled = CanContinue();
            Box("Expected").TextChanged += (s,e) => Button("Continue").IsEnabled = CanContinue();
            Button("Continue").Click += (s,e) => {
                if (editing || !CanContinue()) return;
                try {
                    Loaded.Accept();
                    Engine.Select(Loaded);
                    Window.DialogResult=true;
                } catch (Exception ex) { Reset(); Status(ex.Message,true); }
            };
            Window.PreviewDragOver += (s,e) => {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled=true;
            };
            Window.PreviewDrop += (s,e) => {
                e.Handled=true;
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length==1) Load(files[0]);
                else { if (!editing) Reset(); Status("設定を 1 ファイルだけ選択してください。",true); }
            };
            Mode(false);
        }
        void Status(string text,bool error=false)
        {
            Label("Status").Text = text;
            Label("Status").Foreground = error ? Brushes.DarkRed : Brushes.DarkSlateGray;
        }
        internal void Mode(bool edit)
        {
            editing=edit;
            foreach (string name in new[]{"Join","JoinActions","Admin","AdminActions"})
                Get<FrameworkElement>(name).Visibility = (name.StartsWith("Admin")==edit) ? Visibility.Visible : Visibility.Collapsed;
            Button("Mode").Content=edit ? "参加画面へ戻る" : "管理者用　設定を作る";
            Label("TitleText").Text = edit ? "プロジェクトを管理する" : "共同制作に参加する";
            Get<ScrollViewer>("Scroll").ScrollToTop();
            Status(edit ? "設定と ZIP は PC 内にだけ保存します。既存のファイルは上書きしません。" :
                "設定の読み込み中に通信は行いません。");
        }
        string pickerFolder;
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("shell32.dll", ExactSpelling=true)]
        static extern int SHGetKnownFolderPath(ref Guid id,uint flags,IntPtr user,out IntPtr path);

        internal static string Downloads()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr path = IntPtr.Zero;
            try {
                // Resolve the user's redirected known folder, without creating it.
                if (SHGetKnownFolderPath(ref id,0x4000,IntPtr.Zero,out path)==0 && path!=IntPtr.Zero)
                    return Marshal.PtrToStringUni(path);
                return null;
            } finally { Marshal.FreeCoTaskMem(path); }
        }
        static string[] FindFiles(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return Array.Empty<string>();
            return Directory.EnumerateFiles(folder,"*.vrcsetup",SearchOption.TopDirectoryOnly)
                .Where(f=>Path.GetExtension(f).Equals(".vrcsetup",StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
        }
        internal void Discover(string[] args) => Discover(args, AppDomain.CurrentDomain.BaseDirectory, Downloads());
        internal void Discover(string[] args,string beside,string downloads)
        {
            Reset();
            pickerFolder=downloads;
            try {
                var paths=args;
                string origin="";
                if (paths.Length==0) {
                    paths=FindFiles(beside);
                    if (paths.Length>0) {
                        origin="EXE と同じフォルダー";
                        pickerFolder=beside;
                    } else if (!Engine.SamePath(beside,downloads)) {
                        origin="ダウンロード";
                        paths=FindFiles(downloads);
                    }
                }
                if (paths.Length==1) {
                    Load(paths[0]);
                    if (Loaded!=null && origin!="") Label("FileLabel").Text=origin+"　/　"+Path.GetFileName(paths[0]);
                } else if (paths.Length>1) {
                    Status("設定が複数あります。「設定ファイルを選択」から使うファイルを選んでください。",true);
                } else {
                    Status("EXE の隣とダウンロードに設定がありません。ZIP を展開するか「設定ファイルを選択」で指定してください。");
                }
            } catch (Exception) { Status("設定を自動検出できません。「設定ファイルを選択」で指定してください。",true); }
        }
        void Pick()
        {
            var dialog = new OpenFileDialog { Filter="プロジェクト設定 (*.vrcsetup)|*.vrcsetup",Multiselect=false };
            if (!string.IsNullOrEmpty(pickerFolder) && Directory.Exists(pickerFolder)) dialog.InitialDirectory=pickerFolder;
            if (dialog.ShowDialog(Window)==true) Load(dialog.FileName);
        }
        void Reset()
        {
            Loaded=null;
            Button("CopyTarget").IsEnabled=false;
            Label("ConfigHeading").Text="プロジェクト設定";
            Label("DropHint").Visibility=Visibility.Visible;
            Button("Browse").Content="設定ファイルを選択";
            needFingerprint=false;
            Box("Expected").Clear();
            Box("Expected").Visibility=Visibility.Collapsed;
            Check("Confirm").IsChecked=false;
            Check("Confirm").IsEnabled=Button("Continue").IsEnabled=false;
            foreach (string name in new[]{"FileLabel","Target","Info","Signature","Fingerprint"}) Label(name).Text="";
            Label("ProjectName").Text="接続先の確認";
        }
        internal void Load(string file)
        {
            if (!editing) Reset();
            try {
                var p=Project.Load(file);
                bool pinned=p.CheckPin();
                if (editing) {
                    if (Box("DisplayName").Text!="" && MessageBox.Show(Window,"入力内容を読み込んだ設定で置き換えますか？","編集の確認",
                        MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
                    originalKey=p.Fingerprint;
                    Box("DisplayName").Text=p.ProjectName;
                    Box("Owner").Text=p.GitHub.Owner;
                    Box("Repository").Text=p.GitHub.Repository;
                    Box("Branch").Text=p.GitHub.Branch;
                    Box("Unity").Text=p.UnityVersion;
                    Box("Revision").Text=p.UnityRevision;
                    Box("Message").Text=p.Message;
                    Check("Vcc").IsChecked=p.UseVcc;
                    Check("Lfs").IsChecked=p.UseGitLfs;
                    Check("Sign").IsChecked=p.Fingerprint!=null;
                    Status("編集用に読み込みました。保存時に新しいファイルを作成します。");
                    return;
                }
                Label("FileLabel").Text=Path.GetFileName(file);
                Label("ProjectName").Text=p.ProjectName;
                Label("Target").Text="github.com/" + p.Slug + "\n" + p.GitHub.Branch;
                Label("Info").Text="Unity " + p.UnityVersion + (p.UseVcc ? "    /    VCC" : "    /    Unity Hub") + (p.UseGitLfs ? "    /    Git LFS" : "");
                Label("Signature").Text=pinned ? "設定の署名を確認済み。登録した鍵と一致しています。" :
                    p.Fingerprint==null ? "設定は未署名です。管理者に接続先とブランチを確認してください。" :
                    "初めての署名鍵です。別経路で管理者から受け取った指紋と照合してください。";
                needFingerprint=p.Fingerprint!=null && !pinned;
                Label("Consent").Text=p.Fingerprint==null ? "未署名の設定です。管理者に取得先を確認しました" : "配布元と接続先を確認しました";
                Box("Expected").Visibility=needFingerprint ? Visibility.Visible : Visibility.Collapsed;
                Label("Fingerprint").Text=needFingerprint ? "管理者から届いた SHA-256 指紋を下に貼り付けてください。" : p.Fingerprint ?? "";
                Loaded=p;
                Button("CopyTarget").IsEnabled=true;
                Label("ConfigHeading").Text="設定を読み込みました";
                Label("DropHint").Visibility=Visibility.Collapsed;
                Button("Browse").Content="別の設定を選択";
                Check("Confirm").IsEnabled=true;
                Status(needFingerprint ? "指紋が一致してから先へ進めます。" : "接続先を確認してチェックを入れてください。");
            } catch (InvalidDataException ex) { Status(ex.Message,true); }
            catch (Exception) { Status("設定を読み込めません。形式、署名、ファイルの場所を確認してください。",true); }
        }
        internal Project Form() => new Project {
            ProjectName=Box("DisplayName").Text.Trim(),
            GitHub=new Target {Owner=Box("Owner").Text.Trim(),Repository=Box("Repository").Text.Trim(),Branch=Box("Branch").Text.Trim()},
            UnityVersion=Box("Unity").Text.Trim(),UnityRevision=Box("Revision").Text.Trim(),
            UseGitLfs=Check("Lfs").IsChecked==true, UseVcc=Check("Vcc").IsChecked==true, Message=Box("Message").Text.Trim()
        };
        void Save(bool zip)
        {
            try {
                var p = Form();
                p.Validate();
                var dest=new SaveFileDialog { Filter=zip ? "参加者用 ZIP|*.zip" : "プロジェクト設定|*.vrcsetup",
                    FileName=zip ? "Project-Setup.zip" : "Project.vrcsetup", AddExtension=true,OverwritePrompt=false };
                if (dest.ShowDialog(Window)!=true) return;
                if (File.Exists(dest.FileName)) throw new IOException("別の名前を選んでください。既存ファイルは上書きできません。");
                if (Check("Sign").IsChecked==true) {
                    if (MessageBox.Show(Window,"この Windows ユーザーの設定署名用の鍵を使います。初回は書き出し不可の鍵を作成します。秘密鍵は配布されません。続行しますか？",
                        "設定の署名",MessageBoxButton.OKCancel,MessageBoxImage.Information,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
                    p.SignLocal();
                }
                if (originalKey!=null && p.Fingerprint!=originalKey) throw new InvalidDataException("元の署名鍵と異なります。元の管理者に更新を依頼してください。");
                p.CheckPin();
                Distribution.Write(dest.FileName,p,zip);
                Status("保存しました　"+dest.FileName);
                string exe=Project.Hash(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location));
                MessageBox.Show(Window,"以下を ZIP とは別の経路で参加者に伝えてください。Ctrl+C でこの画面の内容をコピーできます。\n\nEXE SHA-256\n"+exe+
                    (p.Fingerprint!=null ? "\n\n設定署名鍵 SHA-256\n"+p.Fingerprint : "\n\n設定は未署名です。取得先の確認をお願いします。"),"配布時の照合情報");
            } catch (Exception ex) { Status(ex.Message,true); }
        }
    }
}
