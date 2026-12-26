using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using static VRCProjectSetup.Engine;
using Forms = System.Windows.Forms;
using Color = System.Windows.Media.Color;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("VRCProjectSetup")]
[assembly: AssemblyProduct("VRCProjectSetup")]
[assembly: AssemblyFileVersion("1.1.1.0")]
[assembly: AssemblyInformationalVersion("1.1.1.0")]
[assembly: AssemblyVersion("1.1.1.0")]

namespace VRCProjectSetup
{
    internal sealed partial class Wizard
    {
        static readonly string[] Names = { "GitHub アカウント", "Git の導入", "SSH 鍵の準備", "公開鍵の登録", "招待とアクセス", "プロジェクトの取得", "VCC に追加", "Unity で開く" };
        static readonly string[] Titles = { "GitHub アカウントを用意する", "Git をインストールする", "この PC で使う SSH 鍵を用意する",
            "公開鍵を GitHub に登録する", "プロジェクトの招待を承認する", "制作データをダウンロードする", "VCC にプロジェクトを追加する", "VCC から Unity を開く" };
        readonly string[] Intro = {
            "参加に使う GitHub アカウントのユーザー名を確認します。",
            "Git は、ほかのメンバーの変更を受け取り、自分の作品を提出するために使います。",
            "SSH 鍵は、GitHub がこの PC からの接続を確認するために使います。既存の鍵も選べます。",
            "登録するのは公開鍵だけです。末尾に .pub が付かない秘密鍵は、この PC から持ち出さないでください。",
            "チームの招待を受け取ると、非公開の制作データにアクセスできます。すでにメンバーの方はアクセス確認へ進めます。",
            "Git で共同制作プロジェクトを PC に複製します。すでに取得した方は、そのフォルダーを選ぶと確認だけ行います。",
            "VRChat Creator Companion（VCC）にダウンロードしたプロジェクトを登録します。",
            "プロジェクト専用の Unity " + Engine.Version + " を使用します。別バージョンへの更新は行わないでください。" };
        internal readonly Window Window;
        readonly Progress state;
        readonly bool preview;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        readonly bool[] done = new bool[8];
        string git, ssh, vcc, vpm, winget, gitVersion, keyLine;
        string userInput, destinationInput;
        bool registered, opened, installed, busy, initial = true, observing;
        int step;
        bool checkOnReturn, checkInviteOnReturn, registrationOpened, inviteCopied;
        static string InvitePage => Engine.Page+"/invitations";
        static string UnityPage => "https://unity.com/releases/editor/whats-new/"+Engine.Version;
        const string KeyTitle="VRC Setup PC";
        Task installTask, vccTask, cloneTask;
        TaskCompletionSource<bool> stopWaiting;
        T Get<T>(string id) where T : class => Window.FindName(id) as T;
        internal Wizard(bool design = false)
        {
            preview = design;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Shell.xaml"))
                Window = (Window)XamlReader.Load(stream);
            var projectLabel = Get<TextBlock>("ProjectLabel");
            projectLabel.ToolTip = projectLabel.Text = Current.ProjectName + "   /   " + PathOnGitHub + "   ·   " + Branch;
            Get<Button>("CopyMenu").Click += (o,e) => {
                var menu=BuildCopyMenu();
                menu.PlacementTarget=Get<Button>("CopyMenu");
                menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen=true;
            };
            foreach (var id in new[]{"ProjectLabel","Headline","Description","Hint","Status"}) AllowTextCopy(Get<TextBlock>(id));
            var desktop = SystemParameters.WorkArea;
            Window.MinWidth = Math.Min(Window.MinWidth, desktop.Width);
            Window.MinHeight = Math.Min(Window.MinHeight, desktop.Height);
            Window.Width = Math.Min(desktop.Width, Window.Width);
            Window.Height = Math.Min(desktop.Height, Window.Height);
            state = design ? new Progress() : Progress.Load(State);
            if (string.IsNullOrEmpty(state.Destination)) state.SetDestination(DefaultPath);
            if (state.User == null) state.SetUser("");
            userInput = state.User;
            destinationInput = state.Destination;
            Get<Button>("Refresh").Click += async (o, e) => await Execute("この PC を再チェックしています…", async () => {
                await Scan();
                // Only contact GitHub for an explicit check of the relevant online step.
                if (step == 0 && done[0] && !PendingEdit()) await VerifyProfile(state.User);
                if ((step == 3 || step == 4) && done[0] && done[2]) await CheckConnection();
            });
            Get<Button>("Back").Click += (o,e) => Go(step - 1);
            Get<Button>("StopWaiting").Click += (o,e) => stopWaiting?.TrySetResult(true);
            Get<Button>("Next").Click += (o,e) => {
                if (step == 7 && done.All(x => x)) { Window.Close(); return; }
                Go(step == 7 ? Array.IndexOf(done, false) : step + 1);
            };
            Window.Closing += (o,e) => {
                if (busy) {
                    e.Cancel = true;
                    if (stopWaiting!=null) stopWaiting.TrySetResult(true);
                    else Notice("処理中です。完了まで少しお待ちください。", 0);
                }
                else timer.Stop();
            };
            Window.Loaded += async (o,e) => {
                if (design) return;
                await Execute("Git、SSH、VCC とプロジェクトを確認しています…", Scan);
                timer.Start();
            };
            timer.Tick += async (o,e) => await Observe();
            Window.Activated += async (o,e) => {
                if (design || initial || busy) return;
                if (checkOnReturn && step==3) {
                    await Execute("登録した鍵で SSH 接続を確認しています…",ContinueAfterRegistration);
                } else if (checkInviteOnReturn && step==4) {
                    await Execute("招待の承認を確認しています…",CheckInvite);
                } else await Observe();
            };
            Draw();
        }

        static SolidColorBrush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        static Thickness Top(int n) => new Thickness(0,n,0,0);
        static TextBlock Text(string text, int size = 15, string color = "#233B57", bool bold = false)
        {
            return new TextBlock { Text = text, Foreground = Paint(color), FontSize = size, TextWrapping = TextWrapping.Wrap,
                LineHeight = size + 8, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        }

        void Save()
        {
            if (!preview) state.Save(State);
        }
        void SetBusy(bool value)
        {
            busy = value;
            foreach (string id in new[] { "Card", "Help", "Refresh", "Steps" }) Get<UIElement>(id).IsEnabled = !busy;
            Get<Button>("Next").IsEnabled = !busy && done[step] && !PendingEdit();
            Get<Button>("Back").IsEnabled = !busy && step > 0;
            Get<ProgressBar>("Busy").Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task Execute(string label, Func<Task> work)
        {
            if (busy) return;
            SetBusy(true);
            Notice(label, 0);
            try
            {
                await work();
                Save();
                if (initial) { step = done.All(x=>x) ? 7 : Array.IndexOf(done,false); initial = false; }
                else if (Array.IndexOf(done,false) >= 0 && Array.IndexOf(done,false) < step)
                    step = Array.IndexOf(done,false);
                Draw();
            }
            catch (Exception ex)
            {
                initial = false;
                try { Save(); } catch { }
                Draw();
                Notice(ex.Message, 2);
            }
            finally { SetBusy(false); }
        }

        async Task CheckConnection()
        {
            if (step==4) state.Allowed=done[4]=false;
            try
            {
                await Authenticate(ssh, state.Key, state.User);
                state.Connected=done[3]=true;
            }
            catch (Exception ex) when (ex is KeyNotAcceptedException || ex is WrongAccountException) {
                state.Connected=done[3]=state.Allowed=done[4]=false;
                step=3;
                throw;
            }
            if (step == 4)
            {
                await Access(git, SshCommand(ssh,state.Key));
                state.Allowed=done[4]=true;
            }
        }

        async Task Scan()
        {
            await Task.Run(async () => {
                git = FindGit(); ssh = FindSsh(git); winget = FindWinget();
                vcc = FindVcc(); vpm = FindVpm();
                var r = git == null ? null : await Run(git, new[] { "--version" });
                done[1] = r != null && r.Code == 0 && r.Output.StartsWith("git version ");
                gitVersion = done[1] ? r.Output.Substring(12) : "";
                if (done[1] && !await LfsReady(git)) done[1] = false;
                if (string.IsNullOrEmpty(state.Key) && File.Exists(NewKey + ".pub")) state.Key = NewKey;
                keyLine = PublicLine(state.Key);
                state.SetKey(state.Key, keyLine);
                done[0] = state.Profile && Username(state.User);
                done[2] = done[1] && ssh != null && keyLine != null;
                done[3] = done[0] && done[2] && state.Connected;
                done[4] = done[3] && state.Allowed;
                done[5] = done[1] && await IsClone(git, state.Destination);
                if (!done[5]) { state.Opened = state.ConfirmedVcc = false; }
                registered = done[5] && Registered(state.Destination);
                installed = UnityInstalled();
                opened = done[5] && UnityOpen(state.Destination);
                if (opened && (registered || state.ConfirmedVcc)) state.Opened = true;
                if (!Current.UseVcc && opened) state.Opened = true;
                done[6] = done[5] && (!Current.UseVcc || vcc != null && (registered || state.ConfirmedVcc));
                done[7] = done[6] && state.Opened;
            });
        }

        async Task Observe()
        {
            if (initial || observing || busy || preview) return;
            observing = true;
            try
            {
                int watching = step;
                string folder = state.Destination;
                bool changed = await Task.Run(() => {
                    if (watching == 1 && !done[1]) return git == null && FindGit() != null;
                    if (watching == 2 && !done[2]) return ssh == null ? FindSsh(git) != null :
                        !string.IsNullOrEmpty(state.Key) && PublicLine(state.Key) != null;
                    if (watching < 6) return false;
                    if (Current.UseVcc && vcc == null) return FindVcc() != null;
                    return (Current.UseVcc && !registered && Registered(folder)) || (!opened && UnityOpen(folder)) || (!installed && UnityInstalled());
                });
                if (changed && !busy && watching == step) await Execute("新しい状態を確認しています…",async()=>{
                    await Scan();
                    if (watching==1 && done[1]) step=NextRequired(2);
                    if (watching==6 && done[6]) step=7;
                });
            }
            catch { /* The explicit check reports errors with context. */ }
            finally { observing = false; }
        }

        bool PendingEdit() =>
            (step == 0 && userInput != state.User) || (step == 5 && destinationInput != state.Destination);

        void Go(int to)
        {
            if (busy || to < 0 || to >= done.Length) return;
            if (PendingEdit())
            {
                if (to >= step)
                {
                    Notice("入力した内容を先に確認してください。",0);
                    return;
                }
                userInput = state.User; destinationInput = state.Destination;
            }
            int missing = Array.IndexOf(done, false);
            checkOnReturn=checkInviteOnReturn=registrationOpened=false;
            step = missing >= 0 && to > missing ? missing : to;
            Draw();
        }

        void Notice(string message, int mode)
        {
            Get<Border>("Notice").Background = Paint(new[] { "#E7EFFB","#DDF4EB","#FFF0D9" }[mode]);
            var text = Get<TextBlock>("Status");
            text.Foreground = Paint(new[] { "#254F7F","#08624B","#904315" }[mode]);
            text.Text = message;
        }
        void Draw()
        {
            var nav = Get<StackPanel>("Steps");
            nav.Children.Clear();
            int total = done.Count(ok => ok);
            int current = Array.IndexOf(done, false);
            Get<TextBlock>("Count").Text = total + " / 8 完了";
            Get<Border>("Bar").Width = 219 * total / 8d;
            for (int i=0; i<8; i++)
            {
                int target=i;
                var panel=new Grid { Width = 210 };
                panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                panel.ColumnDefinitions.Add(new ColumnDefinition());
                panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var number = Text(done[i] ? "✓" : (i+1).ToString(), 13, done[i] || i == step ? "#102642" : "#CEE1F6", true);
                number.TextAlignment = TextAlignment.Center;
                var circle = new Border { Child=number, CornerRadius=new CornerRadius(13), Width=25, Height=25, HorizontalAlignment=HorizontalAlignment.Left,
                    Background=Paint(done[i] ? "#75DEC5" : i == step ? "#B0DCFF" : "#344B68") };
                var text = Text(!Current.UseVcc && i==6 ? "VCC は不要" : Names[i], 14, "#F4F8FF", i==step);
                var badge=Text(done[i] ? "完了" : current==i ? "現在" : "",12,done[i] ? "#81E3C6" : "#C0E4FF",true);
                Grid.SetColumn(text,1); Grid.SetColumn(badge,2);
                panel.Children.Add(circle); panel.Children.Add(text); panel.Children.Add(badge);
                var b = new Button { Content=panel, Padding=new Thickness(8,9,8,9), Margin = Top(3),
                    Background=Paint(step==i ? "#2B496F" : "#00142136"), BorderBrush=Brushes.Transparent,
                    IsEnabled=current<0 || i<=current };
                b.Click += (o,e)=>Go(target);
                nav.Children.Add(b);
            }
            Get<TextBlock>("Section").Text = "STEP   0" + (step+1) + "    /    08";
            Get<Border>("Badge").Background=Paint(done[step] ? "#DAF4E9" : "#E3ECFA");
            var badgeText=Get<TextBlock>("BadgeText");
            badgeText.Text = done[step] ? "✓　完了" : "確認待ち";
            badgeText.Foreground=Paint(done[step] ? "#03604C" : "#295896");
            Get<TextBlock>("Headline").Text = step==1 && done[1] ? "Git の導入を確認しました" : !Current.UseVcc && step>=6 ? (step==6 ? "VCC は使用しません" : "Unity Hub から開く") : Titles[step];
            Get<TextBlock>("Description").Text = !Current.UseVcc && step==6 ? "" : Intro[step];
            Get<TextBlock>("Hint").Text = "";
            Get<StackPanel>("Card").Children.Clear();
            Get<WrapPanel>("Help").Children.Clear();
            Get<Button>("Next").Content = step == 7 ? (total == 8 ? "完了して閉じる" : "未完了の手順へ") : "次へ　→";
            Get<ScrollViewer>("Scroll").ScrollToTop();
            Notice(done[step] ? "確認できました。「次へ」で進みます。" : "上から順に進めてください。", done[step] ? 1 : 0);
            Page();
            if (PendingEdit()) Notice(step==0 ? "「アカウントを確認して次へ」を押してください。" : "入力後に確認ボタンを押してください。", 0);
            SetBusy(busy);
        }
        void Add(UIElement item) => Get<StackPanel>("Card").Children.Add(item);
        void Note(string text, bool title=false)
        {
            var line = Text(text,title ? 15 : 14,title ? "#162E4C" : "#445D79",title);
            line.Margin = Top(4);
            AllowTextCopy(line);
            Add(line);
        }
        void Hint(string text) => Get<TextBlock>("Hint").Text = text;
        TextBox Input(string value, Action<string> edit)
        {
            var box = new TextBox { Text = value, Margin = Top(8) };
            box.TextChanged += (o,e) => {
                edit(box.Text);
                Get<Button>("Next").IsEnabled = done[step] && !PendingEdit();
                Notice(PendingEdit() ? (step==0 ? "「アカウントを確認して次へ」を押してください。" : "入力後に確認ボタンを押してください。") : "保存済みの入力に戻りました。",0);
            };
            Add(box);
            return box;
        }
        WrapPanel Row()
        {
            var row = new WrapPanel { Margin = Top(6) };
            Add(row); return row;
        }
        Button ActionButton(Panel row, string label, Action click, bool main=false)
        {
            var b = new Button { Content=label, Margin=new Thickness(0,7,9,0) };
            if (main) { b.Background=b.BorderBrush=Paint("#145CCE"); b.Foreground=Brushes.White; }
            b.Click += (o,e)=>{ try { click(); } catch (Exception ex) { Notice(ex.Message,2); } };
            row.Children.Add(b);return b;
        }
        Button TaskButton(Panel row, string label, string wait, Func<Task> work)
            => ActionButton(row, label, async () => await Execute(wait, work), true);
        void Link(Panel container,string title,string url,bool primary=false)
        {
            SetLink(ActionButton(container,title+"  ↗",()=>Launch(url),primary),url);
        }
        void SetLink(Button button,string url)
        {
            button.ToolTip=url;
            if (!url.StartsWith("https://",StringComparison.Ordinal)) return;
            var menu=new ContextMenu();
            var copy=new MenuItem { Header="リンク先の URL をコピー" };
            copy.Click+=(o,e)=>{
                try { Copy(url,"リンク先の URL をコピーしました。ブラウザーのアドレス欄に貼り付けられます。"); }
                catch(Exception ex) { Notice(ex.Message,2); }
            };
            menu.Items.Add(copy);
            button.ContextMenu=menu;
        }
        void Help(string title,string url)
        {
            var b = ActionButton(Get<WrapPanel>("Help"),title+"  ↗",()=>Launch(url));
            SetLink(b,url);
            b.Background = b.BorderBrush = Brushes.Transparent; b.Foreground=Paint("#145DB4");
            b.Padding = new Thickness(1,3,10,3); b.FontSize=14; b.MinHeight=26;
        }
        void Launch(string file)
        {
#if SETUP_TEST
            openedTarget=file;
#else
            Process.Start(new ProcessStartInfo(file) { UseShellExecute=true });
#endif
        }
        void Copy(string value,string message)
        {
#if SETUP_TEST
            copiedValue=value;
#else
            Clipboard.SetText(value);
#endif
            Notice(message,0);
        }

        void AllowTextCopy(TextBlock label)
        {
            var menu=new ContextMenu();
            var item=new MenuItem { Header="この文をコピー" };
            item.Click+=(o,e)=>{
                try { if (!string.IsNullOrWhiteSpace(label.Text)) Copy(label.Text,"案内をコピーしました。"); }
                catch (Exception) { Notice("コピーできません。少し待ってもう一度お試しください。",2); }
            };
            menu.Items.Add(item);
            label.ContextMenu=menu;
        }

        static string InviteText(string username) =>
            "共同制作プロジェクトへの招待をお願いします。\nGitHub ユーザー名　"+username+
            "\nプロフィール　https://github.com/"+username;

        string PublicKeyText()
        {
            if (keyLine==null || PublicLine(state.Key)!=keyLine)
                throw new Exception("公開鍵が変わりました。状態を再チェックしてください。");
            // Omit the optional comment, which may include an e-mail address or computer name.
            return string.Join(" ",keyLine.Split(' ').Take(2));
        }

        void CopyPublicKey()
        {
            Copy(PublicKeyText(),"公開鍵をコピーしました。Key に貼り付け、Add SSH key を押して戻ってください。");
            if (step==3 && !done[3]) { registrationOpened=checkOnReturn=true; Draw(); }
        }

        ContextMenu BuildCopyMenu()
        {
            var menu=new ContextMenu();
            void Item(string label,Action copy)
            {
                var item=new MenuItem { Header=label };
                item.Click+=(o,e)=>{ try { copy(); } catch(Exception ex){ Notice(ex.Message,2); } };
                menu.Items.Add(item);
            }
            void Value(string label,string value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    Item(label,()=>Copy(value,label+"をコピーしました。"));
            }
            Value("サインイン・プロフィール設定 URL",ProfilePage);
            if (done[0] && (step!=0 || !PendingEdit())) {
                Value("GitHub ユーザー名",state.User);
                Value("プロフィール URL","https://github.com/"+state.User);
                Value("招待の依頼文",InviteText(state.User));
            }
            if (step>=2 && done[0] && done[1] && done[2] && keyLine!=null) {
                Value("公開鍵の登録ページ URL",KeyPage);
                Value("SSH 登録用のタイトル",KeyTitle);
                Item("SSH 公開鍵",CopyPublicKey);
            }
            Value("プロジェクト名",Current.ProjectName);
            Value("リポジトリ URL",Engine.Page);
            Value("ブランチ名",Branch);
            Value("招待ページ URL",InvitePage);
            Value("保存先フォルダー",state.Destination);
            Value("Unity バージョン",Engine.Version);
            Value("Unity 指定版の配布ページ URL",UnityPage);
            Value("管理者の案内文",Current.Message);
            Value("画面下のメッセージ",Get<TextBlock>("Status").Text);
            return menu;
        }

        async Task ConfirmProfile()
        {
            var login=await VerifyProfile(NormalizeUser(userInput));
            if (state.User!=login) inviteCopied=checkInviteOnReturn=registrationOpened=checkOnReturn=false;
            state.SetUser(login);
            userInput=login;
            state.Profile=true;
            await Scan();
            // Already installed and verified requirements do not need another click.
            step=NextRequired(1);
        }

        int NextRequired(int start)
        {
            for (int i=start;i<done.Length;i++)
                if (!done[i]) return i;
            return done.Length-1;
        }

        // A keyboard shortcut or a stale page must not bypass either prerequisite.
        void RequireSshStage()
        {
            if (!done[0]) {
                step=0;
                throw new Exception("手順 1 で GitHub アカウントを確認してください。");
            }
            if (!done[1] || string.IsNullOrEmpty(git)) {
                step=1;
                throw new Exception("手順 2 で Git の導入と必要な設定を確認してください。");
            }
            if (step!=2 && step!=3) throw new InvalidOperationException("手順 3 で SSH の準備を開始してください。");
        }

        void Stage(int number,string message)
        {
            step=number;
            Draw();
            Notice(message,0);
            Save();
        }

        void OpenRegistration()
        {
            PublicKeyText();
            if (MessageBox.Show(Window,"GitHub に @" + state.User + " でサインインしていますか？\n\n登録用タイトルをコピーし、GitHub を開きます。Title に貼り付けたら、アプリに戻って公開鍵をコピーしてください。",
                "公開鍵の登録先を確認", MessageBoxButton.OKCancel, MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
            OpenKeyForm();
        }

        void OpenKeyForm()
        {
            checkOnReturn=false;
            Copy(KeyTitle,"タイトルをコピーしました。GitHub の Title に貼り付けてください。");
            Launch(KeyPage);
            registrationOpened=true;
            Draw();
        }

        async Task CheckInvite()
        {
            checkInviteOnReturn=false;
            await Scan();
            if (!done[0] || !done[1] || !done[2] || !done[3]) {
                step=NextRequired(0);
                throw new Exception("接続の前提が変わりました。表示された手順を再確認してください。");
            }
            await CheckConnection();
            step=NextRequired(5);
        }

        async Task CheckAccessAndAdvance()
        {
            Stage(4,"招待済みかどうか確認しています…");
            state.Allowed=done[4]=false;
            await Access(git,SshCommand(ssh,state.Key));
            state.Allowed=done[4]=true;
            int next=Array.IndexOf(done,false);
            step=next<0 ? 7 : next;
        }

        async Task ContinueAfterRegistration()
        {
            bool fromBrowser=checkOnReturn;
            checkOnReturn=false;
            await Scan();
            if (!done[0] || !done[1] || !done[2]) {
                step=Array.IndexOf(done,false);
                throw new Exception("設定が変更されました。表示された手順をもう一度確認してください。");
            }
            try { await CheckConnection(); }
            catch (KeyNotAcceptedException) {
                checkOnReturn=fromBrowser;
                throw;
            }
            await CheckAccessAndAdvance();
        }

        async Task PrepareSsh()
        {
            checkOnReturn=registrationOpened=false;
            RequireSshStage();
            await Scan();
            RequireSshStage();
            if (!string.IsNullOrEmpty(state.Key) && !SamePath(state.Key,NewKey) && keyLine==null)
                throw new Exception("選んだ鍵が見つかりません。公開鍵を選び直すか「専用の鍵を使う」を押してください。");
            string plan="GitHub　@" + state.User + "\n取得先　" + PathOnGitHub + "  /  " + Branch + "\n\n" +
                (keyLine==null ? "• このアプリ専用の SSH 鍵を使います。なければパスフレーズなしで作ります。共用アカウントでは中止し、手動で暗号化済みの鍵を選んでください。\n" :
                    "• 選択済みの SSH 鍵を使います。既存の鍵は上書きしません。\n") +
                "• GitHub への SSH 接続と招待状況を確認します。必要なら GitHub CLI のユーザー名を照合します。公開鍵の登録前に確認があります。";
            if (MessageBox.Show(Window,plan,"SSH を自動で準備しますか？",MessageBoxButton.OKCancel,
                MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;

            await RunSshPreparation();
        }

        async Task InstallGitIfNeeded()
        {
            if (step!=1 || !done[0]) throw new InvalidOperationException("アカウントの確認後、手順 2 で Git を導入してください。");
            if (git!=null) return;
            if (installTask==null || installTask.IsCompleted) installTask=EnsureGit(git,winget,FindGit);
            await WaitForWork(installTask,"WinGet");
        }

        async Task WaitForWork(Task work,string name)
        {
            // Stopping a wait must not kill an installer or interrupt a Git write.
            _ = work.ContinueWith(t=>{var ignored=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
            stopWaiting=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var button=Get<Button>("StopWaiting");
            button.Content=name+" の待機をやめる";
            button.Visibility=Visibility.Visible;
            try {
                if (await Task.WhenAny(work,stopWaiting.Task)!=work)
                    throw new Exception("待機をやめました。"+name+" はバックグラウンドで続く場合があります。終了後に再チェックしてください。");
                await work;
            } finally {
                button.Visibility=Visibility.Collapsed;
                stopWaiting=null;
            }
        }

        async Task InstallGitAndAdvance()
        {
            await InstallGitIfNeeded();
            await Scan();
            if (!done[1]) throw new Exception("Git または Git LFS の状態を確認して再チェックしてください。");
            step=NextRequired(2);
        }

        async Task RunSshPreparation()
        {
            RequireSshStage();
            await Scan();
            RequireSshStage();
            Stage(step,"SSH クライアントを確認し、接続用の鍵を準備しています…");
            var key=await PrepareKey(ssh,state.Key);
            state.SetKey(key,PublicLine(key));
            await Scan();
            if (!done[2]) throw new Exception("SSH 鍵を確認できません。鍵を選択してください。");

            Stage(3,"GitHub に登録済みかどうか確認しています…");
            try { await CheckConnection(); }
            catch (KeyNotAcceptedException) {
                if (!SamePath(state.Key,NewKey))
                    throw new Exception("既存鍵が未登録の場合は下のボタンで登録できます。登録済みの暗号化鍵は ssh-agent へ追加し、接続を再確認してください。");
                string fingerprint=await CheckDedicatedPair(ssh,keyLine);
                string cli=FindGitHubCli();
                bool canRegister=false;
                if (cli!=null) {
                    Notice("GitHub CLI でアカウントを照合しています…",0);
                    try { canRegister=await CliMatches(cli,state.User); }
                    catch (Exception) { /* Registration in the browser remains available. */ }
                }
                if (canRegister) {
                    var answer=MessageBox.Show(Window,"@" + state.User + " にこの PC の公開鍵を追加しますか？\n\n"+fingerprint+
                        "\n\n「はい」で GitHub CLI を使って登録します。\n「いいえ」でタイトルをコピーして登録ページを開きます。",
                        "SSH 公開鍵を登録",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
                    if (answer==MessageBoxResult.Cancel) return;
                    if (answer==MessageBoxResult.Yes) {
                        Notice("GitHub CLI で公開鍵を登録しています…",0);
                        bool submitted=await RegisterDedicatedKey(cli,ssh,state.User,keyLine,fingerprint);
                        // Recheck the SSH greeting even on an ambiguous CLI failure. Never repeat a POST here.
                        try { await ContinueAfterRegistration(); }
                        catch (KeyNotAcceptedException) when (!submitted) {
                            Notice("GitHub CLI で登録を確認できません。ブラウザーで登録できます。",2);
                            OpenRegistration();
                        }
                        return;
                    }
                }
                OpenRegistration();
                return;
            }
            await CheckAccessAndAdvance();
        }

        void Page()
        {
            switch (step)
            {
                case 0:
                    Note("1　GitHub で自分のユーザー名を選択して Ctrl + C でコピーします。",true);
                    var start=Row();
                    Link(start,"サインインしてプロフィールを開く",ProfilePage,string.IsNullOrWhiteSpace(userInput));
                    Link(start,"初めての方は新規登録","https://github.com/signup");
                    Add(new Border { Height=1, Background=Paint("#E3E9F2"), Margin=new Thickness(0,12,0,6) });
                    Note("2　このアプリに戻り、下の欄にユーザー名を貼り付けます。",true);
                    Note("例　@example または https://github.com/example（公開プロフィールの URL）");
                    var nameInput=Input(userInput, value => userInput=value);
                    var paste=Row();
                    ActionButton(paste,"ユーザー名を貼り付け",()=>{
                        var name=NormalizeUser(Clipboard.GetText());
                        if (!Username(name)) throw new Exception("GitHub のユーザー名または公開プロフィールの URL をコピーしてください。");
                        nameInput.Text=name;
                        nameInput.CaretIndex=name.Length;
                    });
                    var verify=TaskButton(paste,"アカウントを確認して次へ","GitHub の公開プロフィールを確認しています…",ConfirmProfile);
                    verify.IsEnabled=Username(NormalizeUser(nameInput.Text));
                    nameInput.TextChanged+=(o,e)=>verify.IsEnabled=Username(NormalizeUser(nameInput.Text));
                    Hint("パスワードや認証コードは GitHub の公式ページでのみ入力してください。");
                    Notice(done[0] ? "@" + state.User + " のプロフィールを確認済みです。" : "GitHub の表示名、メールアドレス、設定画面の URL は使えません。",done[0]?1:0);
                    break;
                case 1:
                    if (!string.IsNullOrEmpty(gitVersion) && !done[1]) {
                        Note("1　Git LFS が未導入の場合は、公式ページからインストールします。",true);
                        Link(Row(),"Git LFS の配布ページを開く","https://git-lfs.com/",true);
                        Note("2　Windows のスタートから PowerShell を開き、次のコマンドを貼り付けて Enter を押します。",true);
                        Note("git lfs install　（この Windows ユーザーの Git 設定が変わります）");
                        ActionButton(Row(),"git lfs install をコピー",()=>Copy("git lfs install","PowerShell に Ctrl + V で貼り付けて Enter を押してください。"));
                        TaskButton(Row(),"Git LFS を確認して次へ","Git LFS を確認しています…",InstallGitAndAdvance);
                    } else InstallCard(true);
                    Hint(done[1] ? "導入済みの Git をそのまま使います。「次へ」で進んでください。" :
                        "導入後に Git のバージョンを確認します。手動でインストールした場合は「状態を再チェック」を押してください。");
                    break;
                case 2:
                    if (!done[0] || !done[1]) {
                        Notice("先にアカウントと Git の導入を確認してください。",2);
                        break;
                    }
                    Note(ssh == null ? "SSH が見つかりません" : "SSH を利用できます",true);
                    if (ssh != null) Note("専用の鍵を準備して、GitHub への接続と招待の状態を確認します。");
                    if (ssh == null) {
                        Note("Windows の「オプション機能」で「OpenSSH クライアント」を追加してください。サーバーの追加は不要です。");
                        var setup=Row();
                        Link(setup,"オプション機能を開く","ms-settings:optionalfeatures",true);
                        Link(setup,"Git for Windows の導入",GitSite);
                        Notice("Windows で追加するか、Git for Windows を標準構成でインストールし、再チェックしてください。",2);
                    }
                    else
                    {
                        if (done[2]) { Note("選択中の公開鍵",true); Note(state.Key + ".pub"); }
                        var keyRow=Row();
                        if (!done[3]) TaskButton(keyRow,"SSH を自動セットアップ","SSH の状態を確認しています…",PrepareSsh);
                        if (state.Key!=NewKey && (PublicLine(NewKey)!=null || (!string.IsNullOrEmpty(state.Key) && keyLine==null)))
                            TaskButton(keyRow,"専用の鍵を使う","鍵を確認しています…",async () => {state.SetKey(NewKey,PublicLine(NewKey)); await Scan();});
                        ActionButton(keyRow,"既存の .pub を選ぶ",async () => {
                            var dialog = new Microsoft.Win32.OpenFileDialog { Filter="SSH 公開鍵 (*.pub)|*.pub", InitialDirectory=Path.Combine(Home,".ssh") };
                            if (dialog.ShowDialog(Window)!=true || !dialog.FileName.EndsWith(".pub",StringComparison.OrdinalIgnoreCase)) return;
                            string key=dialog.FileName.Substring(0,dialog.FileName.Length-4);
                            await Execute("公開鍵を確認しています…",async ()=>{
                                string pub=PublicLine(key);
                                if (pub==null) throw new Exception("対応する秘密鍵と公開鍵の組を確認してください。");
                                state.SetKey(key,pub);
                                await Scan();
                            });
                        });
                        if(!done[2])Notice(File.Exists(NewKey) || File.Exists(NewKey+".pub") ? "既存の鍵を上書きしません。利用可能な公開鍵を選んでください。" : "個人用 PC で初めて使う方は「SSH を自動セットアップ」を選択します。",0);
                    }
                    Hint("既存の鍵は上書きしません。暗号化した鍵は、この SSH と同じ環境の ssh-agent に登録してから選びます。");
                    Help("暗号化した鍵を作る手順",SshHelp);
                    break;
                case 3:
                    if (done[3]) {
                        Note("@"+state.User+" として SSH に接続できました。",true);
                        ActionButton(Row(),"公開鍵をコピー",CopyPublicKey);
                    } else {
                        Note("1　Title 欄に「"+KeyTitle+"」を貼り付ける",true);
                        Note("GitHub が開いたら Title 欄をクリックし、Ctrl + V を押してからこのアプリに戻ります。");
                        var titles=Row();
                        SetLink(ActionButton(titles,"タイトルをコピーして登録ページを開く　↗",OpenRegistration,!registrationOpened),KeyPage);
                        ActionButton(titles,"タイトルだけコピー",()=>{
                            Copy(KeyTitle,"GitHub の Title 欄に Ctrl + V で貼り付けてください。");
                            registrationOpened=true;
                            checkOnReturn=false;
                            Draw();
                        });
                        Note("2　同じページの Key 欄に公開鍵を貼り付ける",true);
                        Note("Key type は Authentication Key のまま、Key 欄に Ctrl + V で貼り付けます。");
                        var keys=Row();
                        ActionButton(keys,"公開鍵をコピー",CopyPublicKey,registrationOpened && !checkOnReturn);
                        Link(keys,"登録ページを開き直す",KeyPage);
                        Note("3　GitHub の「Add SSH key」を押し、このアプリに戻る",true);
                        ActionButton(Row(),"SSH 接続と招待を再確認",async()=>await Execute("SSH と招待を確認しています…",ContinueAfterRegistration),checkOnReturn);
                        if (done[0] && done[1] && done[2] && !checkOnReturn && SamePath(state.Key,NewKey) && FindGitHubCli()!=null) {
                            ActionButton(Get<WrapPanel>("Help"),"GitHub CLI で登録を試す",async()=>await Execute("SSH の状態を確認しています…",PrepareSsh));
                        }
                    }
                    Hint(done[3] ? "登録済みの鍵は GitHub で確認できます。" : "アプリに戻ると接続を自動で確認します。すでに登録済みの方は 3 の再確認だけで進めます。");
                    Help("登録した鍵の一覧","https://github.com/settings/keys");
                    Notice(done[3] ? "@"+state.User+" での SSH 認証を確認済みです。" :
                        checkOnReturn ? "公開鍵をコピーしました。元のタブの Key 欄に貼り付け、Add SSH key を押してください。" :
                        registrationOpened ? "タイトルをコピー済みです。Title に貼り付けたら、次は公開鍵をコピーしてください。" :
                        "GitHub に @"+state.User+" でサインインしていることを確認してください。",done[3]?1:0);
                    break;
                case 4:
                    if (done[4]) {
                        Note("@" + state.User + " で " + PathOnGitHub + " を取得できます。",true);
                        Notice("SSH で "+Branch+" を読み取れることを確認済みです。",1);
                        break;
                    }
                    Note("1　招待がまだの方は、ZIP を受け取ったチャットに依頼文を貼り付ける",true);
                    Note(InviteText(state.User));
                    var invite=Row();
                    ActionButton(invite,"招待の依頼文をコピー",()=>{
                        Copy(InviteText(state.User),"コピーしました。ZIP を受け取ったチャットの入力欄に貼り付けてください。");
                        inviteCopied=true;
                        Draw();
                        Notice("ZIP を受け取ったチャットに Ctrl + V で貼り付け、内容を確認して送ってください。",0);
                    },!inviteCopied && !checkInviteOnReturn);
                    ActionButton(invite,"ユーザー名だけコピー",()=>Copy(state.User,"ユーザー名をコピーしました。"));
                    Note("2　招待が届いたら GitHub で「Accept invitation」を押す",true);
                    SetLink(ActionButton(Row(),"GitHub の招待を開く　↗",()=>{
                        Launch(InvitePage);
                        checkInviteOnReturn=true;
                        Draw();
                    },inviteCopied && !checkInviteOnReturn),InvitePage);
                    Note("3　このアプリに戻ると自動確認します。進まない場合は再確認します。",true);
                    ActionButton(Row(),"アクセスを再確認して次へ",async()=>await Execute("アクセスを確認しています…",CheckInvite),checkInviteOnReturn);
                    Hint("依頼文は自動送信されません。招待を待つ間はアプリを閉じても再開できます。");
                    Help("リポジトリを開く",Engine.Page);
                    break;
                case 5:
                    Note("1　取得先を確認します。",true);
                    Note(PathOnGitHub + "  /  " + Branch);
                    Help("GitHub で取得先を確認",Engine.Page);
                    Note("2　保存先を確認します。通常はそのまま進めます。",true);
                    Note("親フォルダーを選ぶと、自動で「"+Repo+"」を追加します。");
                    var path=Input(destinationInput,value=>destinationInput=value);
                    var dest=Row();
                    ActionButton(dest,"場所を選ぶ",()=>{
                        using (var pick=new Forms.FolderBrowserDialog { Description="保存先の親フォルダー、または取得済みのプロジェクトを選択", SelectedPath=Directory.Exists(destinationInput)?destinationInput:"" })
                            if (pick.ShowDialog()==Forms.DialogResult.OK) path.Text=Destination(pick.SelectedPath);
                    });
                    ActionButton(dest,"保存先をコピー",()=>Copy(Destination(destinationInput),"保存先をコピーしました。"));
                    TaskButton(Row(),"保存先を確認して取得","初回は数分かかります。ダウンロードしています…",async ()=>{
                        if (cloneTask!=null && !cloneTask.IsCompleted)
                            throw new Exception("前のダウンロードが続いています。完了後に保存先を確認してください。");
                        string dir=Destination(destinationInput);
                        bool existing=await IsClone(git,dir);
                        if (!existing)
                        {
                            if(MessageBox.Show(Window,"取得元　"+Engine.Page+"\nブランチ　"+Branch+"\n保存先　"+dir+"\n\nUnity で開くとプロジェクトのコードが実行されます。信頼できる場合のみ続行してください。",
                                "保存先の確認",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
                            await Authenticate(ssh,state.Key,state.User);
                            cloneTask=Clone(git,dir,SshCommand(ssh,state.Key));
                            await WaitForWork(cloneTask,"ダウンロード");
                        }
                        destinationInput=dir;state.SetDestination(dir);await Scan();
                        if (done[5]) step=NextRequired(6);
                    });
                    Hint("日本語が入る場所や OneDrive などの同期フォルダーは避けます。取得済みのプロジェクトの内容や接続設定は変更しません。");
                    if (done[5]) Notice("このプロジェクトの Git と Unity "+Engine.Version+" の設定を確認しました。",1);
                    break;
                case 6:
                    if (!Current.UseVcc) {
                        Note("VCC への追加は不要です。次へ進んでください。",true); break;
                    }
                    if(vcc==null) {InstallCard(false);Hint("インストールが終わると、この画面に VCC への追加手順が表示されます。");break;}
                    if (done[6]) {
                        Note("VCC にプロジェクトを追加済みです。",true);
                        Note(state.Destination);
                        Notice("「次へ」で Unity の起動に進みます。",1);
                        break;
                    }
                    Note("VCC の Projects にこのフォルダーを追加します。",true);
                    Note(state.Destination);
                    var add=Row();
                    if(vpm!=null && !registered)
                        TaskButton(add,"VCC に追加する","VPM で登録しています…",async ()=>{
                            var result=await Run(vpm,new[]{"add","project",state.Destination},60);
                            if(result.Code!=0)throw new Exception("自動で追加できませんでした。VCC を開いて手動で追加してください。");
                            await Scan();
                            if (done[6]) step=7;
                        });
                    const string folderHint="フォルダー選択画面で Alt + D を押し、アドレス欄に Ctrl + V で貼り付けて Enter を押します。";
                    ActionButton(add,"場所をコピーして VCC を開く",()=>{Copy(state.Destination,folderHint);Launch(vcc);},vpm==null);
                    ActionButton(add,"保存先だけコピー",()=>Copy(state.Destination,folderHint));
                    Note("1　VCC の Projects で「Create New Project」横の ▼ または「Add」から「Add Existing Project」を選びます。");
                    Note("2　"+folderHint);
                    Note("3　「フォルダーの選択」を押し、このアプリに戻ります。");
                    if (!registered)
                    {
                        var confirm = new CheckBox { Content="VCC の一覧でプロジェクトを確認した",IsChecked=state.ConfirmedVcc,Margin=Top(13),FontSize=14 };
                        confirm.Click+=async(o,e)=>await Execute("一覧の状態を保存しています…",async()=>{state.ConfirmedVcc=confirm.IsChecked==true;await Scan(); if(done[6]) step=7;});
                        Add(confirm);
                    }
                    Hint("登録を検出すると自動で完了になります。検出できないときだけ、一覧を確認してチェックを入れてください。");
                    Help("VCC の使い方","https://vcc.docs.vrchat.com/guides/getting-started/");
                    Notice(registered?"VCC の登録一覧で確認できました。":done[6]?"一覧を確認済みとして保存しました。":"VCC の登録待ちです。",done[6]?1:0);
                    break;
                case 7:
                    if (!installed && !done[7]) {
                        Note("1　Unity "+Engine.Version+" が未導入の場合は先に準備します。",true);
                        var links=Row();
                        if (!string.IsNullOrEmpty(Revision)) Link(links,"指定版を Unity Hub で開く","unityhub://"+Engine.Version+"/"+Revision,true);
                        Link(links,"指定版の配布ページを開く",UnityPage,string.IsNullOrEmpty(Revision));
                        ActionButton(links,"バージョンをコピー",()=>Copy(Engine.Version,"Unity のバージョンをコピーしました。指定版のページで番号を照合できます。"));
                        Help("Unity の配布一覧","https://unity.com/releases/editor/archive");
                        Help("Unity Hub を入手","https://unity.com/ja/download");
                    }
                    string prefix=installed || done[7] ? "" : "2　";
                    if (Current.UseVcc) {
                        Note(prefix+"VCC の Projects で「"+Path.GetFileName(state.Destination)+"」を選び、Open Project を押します。",true);
                        var launch=Row();
                        ActionButton(launch,"VCC を開く",()=>Launch(vcc),installed && !done[7]);
                        ActionButton(launch,"フォルダー名をコピー",()=>Copy(Path.GetFileName(state.Destination),"VCC の Projects でこの名前を探します。検索欄があれば Ctrl + V で貼り付けてください。"));
                    } else {
                        Note(prefix+"Unity Hub の「追加」から次のフォルダーを選んで開いてください。",true);
                        Note(state.Destination);
                        Note("フォルダー選択画面のアドレス欄に Ctrl + V で貼り付け、Enter を押します。");
                        ActionButton(Row(),"保存先をコピー",()=>Copy(state.Destination,"Unity Hub で「追加」を選び、フォルダー選択画面のアドレス欄に貼り付けてください。"),true);
                    }
                    if (!string.IsNullOrEmpty(Current.Message)) {
                        Note("開いた後の案内（設定の作成者より）",true);
                        Note(Current.Message);
                        ActionButton(Row(),"案内文をコピー",()=>Copy(Current.Message,"案内文をコピーしました。"));
                    }
                    Hint("初回は読み込みに時間がかかります。Unity が開くと自動で確認します。");
                    if(done[7]) Notice("セットアップ完了　このプロジェクトの起動を確認しました。",1);
                    else Notice(installed ? "Unity "+Engine.Version+" を検出しました。プロジェクトが開くと自動で完了します。" : "このプロジェクトが Unity で開くと自動で完了します。",0);
                    break;
            }
        }
        void InstallCard(bool isGit)
        {
            bool found=isGit ? done[1] : vcc!=null;
            string product=isGit ? "Git for Windows" : "VRChat Creator Companion";
            Note(found ? product+"　"+(isGit ? gitVersion : "") : product+" が見つかりません",true);
            if(found) Note(isGit?git:vcc);
            else
            {
                if(winget!=null)
                {
                    Note(isGit ? "WinGet で Git をインストールします。Windows が管理者の許可を求める場合があります。" : "Windows のインストール機能を使います。管理者の許可を求められたら発行元を確認してください。");
                    ActionButton(Row(),isGit ? "WinGet で Git をインストール" : product+" を入れる", async () => {
                        if (MessageBox.Show(Window,product+" と WinGet 配布元の利用条件に同意して、インストールを開始しますか？",
                            "インストールの確認",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
                        if (isGit) await Execute("WinGet で Git をインストールしています…",InstallGitAndAdvance);
                        else await Execute("インストールしています…",async()=>{
                            if (vccTask==null || vccTask.IsCompleted) vccTask=InstallVcc();
                            await WaitForWork(vccTask,"WinGet");
                            await Scan();
                        });
                    },true);
                }
                else Note("公式ページからダウンロードし、インストーラーを実行してください。");
                Notice("インストールが終わったら、この画面で検出結果を確認します。",0);
            }
            Link(Row(),"公式ダウンロードページ",isGit?GitSite:VccSite,winget==null&&!found);
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool first;
            using (var mutex=new Mutex(true,@"Local\VRCProjectSetup.Wizard",out first))
            {
                if(!first){MessageBox.Show("すでにセットアップを開いています。","VRCProjectSetup");return;}
                try
                {
                    System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.SystemDefault;
                    var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
                    var start = new StartWindow();
                    start.Discover(args);
                    if (start.Window.ShowDialog()==true) {
                        var wizard=new Wizard();
                        app.MainWindow=wizard.Window;
                        app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                        app.Run(wizard.Window);
                    } else app.Shutdown();
                }
                catch(Exception ex){MessageBox.Show(ex.GetBaseException().Message,"VRCProjectSetup");}
            }
        }
    }
}
