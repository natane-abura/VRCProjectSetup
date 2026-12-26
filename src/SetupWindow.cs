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
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("1.1.0.0")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace VRCProjectSetup
{
    internal sealed partial class Wizard
    {
        static readonly string[] Names = { "GitHub アカウント", "Git の導入", "SSH 鍵の準備", "公開鍵の登録", "招待とアクセス", "プロジェクトの取得", "VCC に追加", "Unity で開く" };
        static readonly string[] Titles = { "GitHub アカウントを用意する", "Git をインストールする", "この PC で使う SSH 鍵を用意する",
            "公開鍵を GitHub に登録する", "プロジェクトの招待を承認する", "制作データをダウンロードする", "VCC にプロジェクトを追加する", "VCC から Unity を開く" };
        readonly string[] Intro = {
            "GitHub のユーザー名が分かれば、Git と SSH の準備までまとめて進められます。",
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
        bool checkOnReturn;
        Task<string> installTask;
        TaskCompletionSource<bool> stopWaiting;
        T Get<T>(string id) where T : class => Window.FindName(id) as T;
        internal Wizard(bool design = false)
        {
            preview = design;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Shell.xaml"))
                Window = (Window)XamlReader.Load(stream);
            var projectLabel = Get<TextBlock>("ProjectLabel");
            projectLabel.ToolTip = projectLabel.Text = Current.ProjectName + "   /   " + PathOnGitHub + "   ·   " + Branch;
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
                    checkOnReturn=false;
                    await Execute("登録した鍵で SSH 接続を確認しています…",ContinueAfterRegistration);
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
            state.Connected=done[3]=false;
            if (step == 4) state.Allowed=done[4]=false;
            try
            {
                await Authenticate(ssh, state.Key, state.User);
                state.Connected=done[3]=true;
            }
            catch { state.Allowed=done[4]=false; throw; }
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
                if (changed && !busy && watching == step) await Execute("新しい状態を確認しています…", Scan);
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
            checkOnReturn=false;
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
            Get<TextBlock>("Headline").Text = !Current.UseVcc && step>=6 ? (step==6 ? "VCC は使用しません" : "Unity Hub から開く") : Titles[step];
            Get<TextBlock>("Description").Text = !Current.UseVcc && step==6 ? "" : Intro[step];
            Get<TextBlock>("Hint").Text = "";
            Get<StackPanel>("Card").Children.Clear();
            Get<WrapPanel>("Help").Children.Clear();
            Get<Button>("Next").Content = step == 7 ? (total == 8 ? "完了して閉じる" : "未完了の手順へ") : "次へ　→";
            Get<ScrollViewer>("Scroll").ScrollToTop();
            Notice(done[step] ? "確認できました。「次へ」で進みます。" : "上から順に進めてください。", done[step] ? 1 : 0);
            Page();
            if (PendingEdit()) Notice(step==0 ? "入力後に自動セットアップを開始するか、アカウントを確認します。" : "入力後に確認ボタンを押してください。", 0);
            SetBusy(busy);
        }
        void Add(UIElement item) => Get<StackPanel>("Card").Children.Add(item);
        void Note(string text, bool title=false)
        {
            var line = Text(text,title ? 15 : 14,title ? "#162E4C" : "#445D79",title);
            line.Margin = Top(4);
            Add(line);
        }
        void Hint(string text) => Get<TextBlock>("Hint").Text = text;
        TextBox Input(string value, Action<string> edit)
        {
            var box = new TextBox { Text = value, Margin = Top(8) };
            box.TextChanged += (o,e) => {
                edit(box.Text);
                Get<Button>("Next").IsEnabled = done[step] && !PendingEdit();
                Notice(PendingEdit() ? (step==0 ? "ユーザー名を確認して、自動セットアップを開始できます。" : "入力後に確認ボタンを押してください。") : "保存済みの入力に戻りました。",0);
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
            ActionButton(container, title+"  ↗", () => Launch(url),primary);
        }
        void Help(string title,string url)
        {
            var b = ActionButton(Get<WrapPanel>("Help"),title+"  ↗",()=>Launch(url));
            b.Background = b.BorderBrush = Brushes.Transparent; b.Foreground=Paint("#145DB4");
            b.Padding = new Thickness(1,3,10,3); b.FontSize=14; b.MinHeight=26;
        }
        static void Launch(string file) => Process.Start(new ProcessStartInfo(file) { UseShellExecute=true });
        void Copy(string value,string message)
        {
            Clipboard.SetText(value); Notice(message,0);
        }

        async Task ConfirmProfile()
        {
            var login=await VerifyProfile(NormalizeUser(userInput));
            state.SetUser(login);
            userInput=login;
            state.Profile=true;
            await Scan();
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
            if (keyLine==null || PublicLine(state.Key)!=keyLine)
                throw new Exception("公開鍵が変更されました。再チェックしてください。");
            if (MessageBox.Show(Window,"GitHub に @" + state.User + " でサインインしていますか？\n\nこのアカウントに追加する公開鍵をクリップボードにコピーし、GitHub の登録ページを開きます。別のアカウントの場合は先に切り替えてください。",
                "公開鍵の登録先を確認", MessageBoxButton.OKCancel, MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
            Copy(keyLine,"公開鍵をコピーしました。GitHub に登録してからアプリに戻ってください。");
            checkOnReturn=true;
            try { Launch(KeyPage); }
            catch { checkOnReturn=false; throw; }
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

        async Task PrepareAutomatically()
        {
            checkOnReturn=false;
            if (step==0) await ConfirmProfile();
            else await Scan();
            if (!done[0]) { step=0; throw new Exception("先に GitHub のユーザー名を確認してください。"); }
            string plan="GitHub　@" + state.User + "\n取得先　" + PathOnGitHub + "  /  " + Branch + "\n\n" +
                (git==null ? "• WinGet で Git for Windows を導入します。Git と配布元の利用条件に同意して進みます。Windows が許可を求める場合があります。\n" :
                    "• インストール済みの Git を使います。\n") +
                (keyLine==null ? "• 専用の SSH 鍵をパスフレーズなしで作ります。共用アカウントでは中止し、手動で暗号化済みの鍵を選んでください。\n" :
                    "• 選択済みの SSH 鍵を使います。既存の鍵は上書きしません。\n") +
                "• GitHub への SSH 接続と招待状況を確認します。必要なら GitHub CLI のユーザー名を照合します。公開鍵の登録前に確認があります。";
            if (MessageBox.Show(Window,plan,"Git と SSH を自動で準備しますか？",MessageBoxButton.OKCancel,
                MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;

            await RunPreparation();
        }

        async Task InstallGitIfNeeded()
        {
            if (git!=null) return;
            if (installTask==null || installTask.IsCompleted) {
                installTask=EnsureGit(git,winget,FindGit);
                // Observe any error even if the user has stopped waiting.
                _ = installTask.ContinueWith(t=>{var ignored=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
            }
            stopWaiting=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Get<Button>("StopWaiting").Visibility=Visibility.Visible;
            try {
                if (await Task.WhenAny(installTask,stopWaiting.Task)!=installTask)
                    throw new Exception("自動処理を停止しました。WinGet はバックグラウンドで続く場合があります。導入後に再チェックしてください。");
                await installTask;
            } finally {
                Get<Button>("StopWaiting").Visibility=Visibility.Collapsed;
                stopWaiting=null;
            }
        }

        async Task RunPreparation()
        {
            Stage(1,git==null ? "WinGet で Git をインストールしています。Windows の確認画面があれば対応してください…" : "Git を確認しています…");
            await InstallGitIfNeeded();
            await Scan();
            if (!done[1]) throw new Exception("Git または Git LFS の状態を確認してください。");
            Stage(2,"SSH クライアントを確認し、接続用の鍵を準備しています…");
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
                        "\n\n「はい」で GitHub CLI を使って登録します。\n「いいえ」で公開鍵をコピーしてブラウザーを開きます。",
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

        void AutoButton(Panel row) =>
            TaskButton(row,"Git・SSH を自動セットアップ","アカウントと PC の状態を確認しています…",PrepareAutomatically);

        void Page()
        {
            switch (step)
            {
                case 0:
                    Note("1　自分の GitHub プロフィールを開きます。",true);
                    var start=Row();
                    Link(start,"GitHub に新規登録","https://github.com/signup");
                    Link(start,"サインインしてプロフィールを開く",ProfilePage);
                    Add(new Border { Height=1, Background=Paint("#E3E9F2"), Margin=new Thickness(0,12,0,6) });
                    Note("2　GitHub のユーザー名",true);
                    Note("例　example、@example または https://github.com/example");
                    Input(userInput, value => userInput=value);
                    var actions=Row();
                    AutoButton(actions);
                    ActionButton(actions,"アカウント確認のみ",async () => await Execute("GitHub に公開プロフィールを確認しています…",ConfirmProfile));
                    Hint("既存の暗号化鍵を選ぶ場合は「アカウント確認のみ」で個別に進めます。パスワードや認証コードは GitHub 上で入力してください。");
                    Notice(done[0] ? "@" + state.User + " のプロフィールを確認済みです。" : "自動セットアップでは変更内容を確認してから処理を始めます。",done[0]?1:0);
                    break;
                case 1:
                    if ((done[1] || (git==null && winget!=null)) && !done[3]) AutoButton(Row());
                    if (!string.IsNullOrEmpty(gitVersion) && !done[1]) {
                        Note("Git LFS が必要です。Git LFS をインストールして、初期設定を行ってから再チェックしてください。",true);
                        Link(Row(),"Git LFS の導入手順","https://git-lfs.com/",true);
                    } else InstallCard(true);
                    Hint("Git for Windows に同梱されている SSH も使用できます。導入済みの Git は更新しません。");
                    break;
                case 2:
                    if (ssh!=null && !done[3]) AutoButton(Row());
                    Note(ssh == null ? "SSH が見つかりません" : "SSH を利用できます",true);
                    if (ssh != null) Note(ssh);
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
                        if (!File.Exists(NewKey) && !File.Exists(NewKey+".pub"))
                            ActionButton(keyRow,"専用の鍵を作る",async () => {
                                if (MessageBox.Show(Window,"この PC の自分専用のユーザーフォルダーに、パスフレーズなしの専用 SSH 鍵を作ります。\n\n" +
                                    NewKey + "\n\nこのファイルを読み取れる人はあなたとして接続できます。共用アカウントでは作成せず、暗号化した既存の鍵を使ってください。",
                                    "SSH 鍵を作成しますか？",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
                                await Execute("SSH 鍵を作成しています…",async ()=>{
                                    await CreateKey(ssh); state.SetKey(NewKey,PublicLine(NewKey));await Scan();
                                });
                            },true);
                        else if (PublicLine(NewKey)!=null && state.Key!=NewKey)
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
                        if(!done[2])Notice(File.Exists(NewKey) || File.Exists(NewKey+".pub") ? "既存の鍵を上書きしません。利用可能な公開鍵を選んでください。" : "個人用 PC で初めて使う方は「専用の鍵を作る」を選択します。",0);
                    }
                    Hint("既存の鍵は上書きしません。暗号化した鍵は、この SSH と同じ環境の ssh-agent に登録してから選びます。");
                    Help("暗号化した鍵を作る手順",SshHelp);
                    break;
                case 3:
                    if (!done[3] && !checkOnReturn && SamePath(state.Key,NewKey) && FindGitHubCli()!=null)
                        AutoButton(Row());
                    Note(checkOnReturn ? "1　コピー済みの公開鍵を GitHub の Key 欄に貼り付けます。" : "1　公開鍵を GitHub に登録します。",true);
                    var keys=Row();
                    ActionButton(keys,"公開鍵をコピー",()=>Copy(keyLine,"公開鍵をコピーしました。GitHub の「Key」欄に貼り付けてください。"));
                    ActionButton(keys,"コピーして登録ページを開く　↗",OpenRegistration);
                    Note("Title に「VRC Setup PC」、Key type に「Authentication Key」を指定し、Key に貼り付けて「Add SSH key」を押します。");
                    Note("2　登録したらアプリに戻ります。自動確認が始まらない場合は下のボタンを押します。",true);
                    TaskButton(Row(),"SSH 接続と招待を確認","GitHub と SSH で接続しています…", ContinueAfterRegistration);
                    Hint("登録済みの鍵を使う場合は、接続確認から進められます。同じ鍵を何度も登録する必要はありません。");
                    Help("登録した鍵の一覧","https://github.com/settings/keys");
                    Notice(done[3] ? "@"+state.User+" での SSH 認証を確認済みです。" :
                        "GitHub に @" + state.User + " でサインインしていることを確認してください。",done[3]?1:0);
                    break;
                case 4:
                    Note("招待してもらう名前　@" + state.User,true);
                    var invite = Row();
                    ActionButton(invite,"招待の依頼文をコピー",()=>Copy("GitHub のユーザー名は「"+state.User+"」です。プロジェクトへの招待をお願いします。","依頼文をコピーしました。統合担当に送ってください。"));
                    Link(invite,"招待を開く",Engine.Page+"/invitations");
                    Note("招待画面で「Accept invitation」を押したら、この画面に戻ります。");
                    TaskButton(Row(),"アクセスを確認","プロジェクトの "+Branch+" を読み取れるか確認しています…",async()=>{
                        await CheckConnection();
                        step=done[5] ? (done[6] ? 7 : 6) : 5;
                    });
                    Hint("ページが見つからない場合はログイン中のアカウントを確認してください。招待がまだ届いていなければ統合担当に連絡し、あとでここから再開できます。");
                    Help("リポジトリを開く",Engine.Page);
                    if(done[4]) Notice("SSH で "+Branch+" を読み取れることを確認済みです。",1);
                    break;
                case 5:
                    Note(PathOnGitHub + "  /  " + Branch, true);
                    Note("保存先",true);
                    Note("親フォルダーを選ぶと、自動で「"+Repo+"」を追加します。");
                    var path=Input(destinationInput,value=>destinationInput=value);
                    var dest=Row();
                    ActionButton(dest,"場所を選ぶ",()=>{
                        using (var pick=new Forms.FolderBrowserDialog { Description="保存先の親フォルダー、または取得済みのプロジェクトを選択", SelectedPath=Directory.Exists(destinationInput)?destinationInput:"" })
                            if (pick.ShowDialog()==Forms.DialogResult.OK) path.Text=Destination(pick.SelectedPath);
                    });
                    TaskButton(dest,"保存先を確認して取得","初回は数分かかります。ダウンロードしています…",async ()=>{
                        string dir=Destination(destinationInput);
                        bool existing=await IsClone(git,dir);
                        if (!existing)
                        {
                            if(MessageBox.Show(Window,"取得元　"+Engine.Page+"\nブランチ　"+Branch+"\n保存先　"+dir+"\n\nUnity で開くとプロジェクトのコードが実行されます。信頼できる場合のみ続行してください。",
                                "保存先の確認",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
                            await Authenticate(ssh,state.Key,state.User);
                            await Clone(git,dir,SshCommand(ssh,state.Key));
                        }
                        destinationInput=dir;state.SetDestination(dir);await Scan();
                    });
                    Hint("日本語が入る場所や OneDrive などの同期フォルダーは避けます。取得済みのプロジェクトの内容や接続設定は変更しません。");
                    if (done[5]) Notice("このプロジェクトの Git と Unity "+Engine.Version+" の設定を確認しました。",1);
                    break;
                case 6:
                    if (!Current.UseVcc) {
                        Note("VCC への追加は不要です。次へ進んでください。",true); break;
                    }
                    if(vcc==null) {InstallCard(false);Hint("インストールが終わると、この画面に VCC への追加手順が表示されます。");break;}
                    Note("VCC の Projects に次のフォルダーを追加します。",true);
                    Note(state.Destination);
                    var add=Row();
                    if(vpm!=null && !registered)
                        TaskButton(add,"VCC に追加する","VPM で登録しています…",async ()=>{
                            var result=await Run(vpm,new[]{"add","project",state.Destination},60);
                            if(result.Code!=0)throw new Exception("自動で追加できませんでした。VCC を開いて手動で追加してください。");
                            await Scan();
                        });
                    ActionButton(add,"場所をコピーして VCC を開く",()=>{Copy(state.Destination,"フォルダーの場所をコピーしました。VCC の選択画面に貼り付けてください。");Launch(vcc);},vpm==null);
                    Note("「Create New Project」の横の ▼ または「Add」から「Add Existing Project」を選びます。");
                    Note("フォルダー選択画面のアドレス欄に Ctrl + V で貼り付け、Enter を押して選択します。");
                    if (!registered)
                    {
                        var confirm = new CheckBox { Content="VCC の一覧でプロジェクトを確認した",IsChecked=state.ConfirmedVcc,Margin=Top(13),FontSize=14 };
                        confirm.Click+=async(o,e)=>await Execute("一覧の状態を保存しています…",async()=>{state.ConfirmedVcc=confirm.IsChecked==true;await Scan();});
                        Add(confirm);
                    }
                    Hint("登録を検出すると自動で完了になります。検出できないときだけ、一覧を確認してチェックを入れてください。");
                    Help("VCC の使い方","https://vcc.docs.vrchat.com/guides/getting-started/");
                    Notice(registered?"VCC の登録一覧で確認できました。":done[6]?"一覧を確認済みとして保存しました。":"VCC の登録待ちです。",done[6]?1:0);
                    break;
                case 7:
                    if (Current.UseVcc) {
                    Note("Projects　→　"+Repo,true);
                    Note("「Open Project」を押してください。初回はパッケージの読み込みに時間がかかります。");
                    ActionButton(Row(),"VCC を開く",()=>Launch(vcc),true);
                    } else {
                        Note("Unity Hub の「追加」から次のフォルダーを選んで開いてください。",true);
                        Note(state.Destination);
                        ActionButton(Row(),"場所をコピー",()=>Copy(state.Destination,"コピーしました。"));
                    }
                    Note("Unity "+Engine.Version+" がない場合",true);
                    Note("Unity Hub から指定のバージョンを入れてください。");
                    var links=Row();
                    if (!string.IsNullOrEmpty(Revision)) Link(links,"指定版を Unity Hub で開く","unityhub://"+Engine.Version+"/"+Revision);
                    Link(links,"Unity Hub を入手","https://unity.com/ja/download");
                    Hint(string.IsNullOrEmpty(Current.Message) ? "起動した後はチームの案内に従ってください。" : "設定作成者からの案内　" + Current.Message);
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
                    Note(isGit ? "自動セットアップでは WinGet で Git を導入し、続けて SSH を準備します。" : "Windows のインストール機能を使います。管理者の許可を求められたら発行元を確認してください。");
                    ActionButton(Row(),isGit ? "WinGet で Git だけを導入" : product+" を入れる", async () => {
                        if (MessageBox.Show(Window,product+" と WinGet 配布元の利用条件に同意して、インストールを開始しますか？",
                            "インストールの確認",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
                        await Execute("インストールしています…",async()=>{if (isGit) await InstallGitIfNeeded(); else await InstallVcc(); await Scan();});
                    },!isGit);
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
