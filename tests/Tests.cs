#if SETUP_TEST
using System;
using System.Text;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static VRCProjectSetup.Engine;

namespace VRCProjectSetup
{
    internal sealed partial class Wizard
    {
        internal async Task ExerciseAutomation()
        {
            initial=false;
            state.SetUser("sample-member"); userInput=state.User; state.Profile=true;
            bool authorized=true, invited=true;
            string account="sample-member";
            int connections=0,checks=0;
            await CreateKey(FindSsh(FindGit()));
            try {
                CommandStub=(exe,args,input)=>{
                    if (args.SequenceEqual(new[]{"--version"})) return new Result { Output="git version 2.50.0" };
                    if (args.Contains("-T")) {
                        connections++;
                        return authorized ? new Result { Code=1, Output="Hi "+account+"! You've successfully authenticated," } :
                            new Result { Code=255,Output="Permission denied (publickey)." };
                    }
                    if (args.Contains("--get-url")) return new Result { Output=Origin };
                    if (args.Contains("ls-remote")) {
                        checks++;
                        return new Result { Code=invited ? 0 : 2, Output=new string('a',40)+"\trefs/heads/"+Branch };
                    }
                    throw new Exception("Unexpected setup command");
                };
                await Scan();
                await RunPreparation();
                if (step!=5 || !done.Take(5).All(x=>x) || connections!=1 || checks!=1)
                    throw new Exception("Expected automatic advance to clone confirmation");
                Console.WriteLine("PASS Registered and invited user stops at the project download step");
                step=3; authorized=false; checkOnReturn=true;
                try { await ContinueAfterRegistration(); } catch(KeyNotAcceptedException) { }
                if (step!=3 || !checkOnReturn || done[3] || done[4] || checks!=1)
                    throw new Exception("Early return to wizard did not rearm");
                Console.WriteLine("PASS Returning early from the browser keeps a follow-up check pending");
                authorized=true; invited=false;
                try { await ContinueAfterRegistration(); } catch(Exception ex) when (ex.Message.Contains(Branch)) { }
                if (step!=4 || !done[3] || done[4] || checks!=2) throw new Exception("Expected invite step");
                Console.WriteLine("PASS SSH success and missing invite leave the correct step active");
                step=3; account="other-member"; bool rejected=false;
                try { await ContinueAfterRegistration(); } catch(Exception ex) { rejected=ex.Message.Contains("@other-member"); }
                if (!rejected || done[3] || done[4] || checks!=2) throw new Exception("Wrong login was not stopped");
                Console.WriteLine("PASS Different SSH identity stops before querying the project");
            } finally {
                CommandStub=null;
                File.Delete(NewKey); File.Delete(NewKey+".pub");
            }
        }

        internal void Render(int number, bool complete, int width=1000, int height=700)
        {
            initial=false;step=number;
            state.User=userInput="sample-member";
            state.Key=@"C:\Users\Member\.ssh\id_ed25519_vrcsetup";
            ssh=@"C:\Windows\System32\OpenSSH\ssh.exe";
            git=@"C:\Program Files\Git\cmd\git.exe";gitVersion="2.50.0.windows.1";
            if (number==1 && !complete) { git=null; gitVersion=""; }
            winget="example"; vpm=null; vcc=number==6 && complete?null:"VCC";
            registered=number==7;
            opened=complete && number==7;
            for (int i=0;i<done.Length;i++) done[i]=i<number || (complete && i==number);
            Draw();
            var root=(FrameworkElement)Window.Content;
            root.Measure(new Size(width,height));
            root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
            var surface=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            surface.Render(root);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(surface));
            string name="Step"+(number+1)+(complete?"b":"")+(width==1000?"":"-small");
            using (var stream=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".png"))) encoder.Save(stream);
            var view=Get<ScrollViewer>("Scroll");
            if(view.ScrollableWidth>0)throw new Exception("horizontal overflow "+name);
            if(view.ScrollableHeight>1)Console.WriteLine("Scrollable "+name+" "+view.ScrollableHeight);
            if(Get<Button>("Next").IsEnabled!=complete)throw new Exception("advance "+name);
        }
    }

    internal static class Tests
    {
        static void Assert(bool value, string name)
        {
            if(!value)throw new Exception(name);
            Console.WriteLine("PASS "+name);
        }
        static string SamplePath => Path.GetFullPath(@"..\sample\Example.vrcsetup");
        static Project Sample() => Project.Load(SamplePath);
        static void Refuse(Action action, string label)
        {
            try { action(); }
            catch (Exception) { Assert(true,label); return; }
            throw new Exception("Unexpected acceptance: "+label);
        }
        static void ConfigTests()
        {
            var p=Sample();
            Assert(p.Slug=="example/SampleWorld" && p.UseVcc && !p.UseGitLfs,"Sample loaded");
            var json=Encoding.UTF8.GetString(p.Export());
            foreach(var edit in new[] {
                json.Replace("SampleWorld","../another"),json.Replace("SampleWorld","NUL.txt"),
                json.Replace("SampleWorld","example.git"),json.Replace("example","example.org"),
                json.Replace("main","-invalid"),json.Replace("main","feature/../test"),
                json.Replace("main","wrong;branch"),json.Replace("main","branch.lock"),
                json.Replace("true","\"true\""),json.Replace("false","0"),
                json.Replace("\"formatVersion\":1","\"formatVersion\":2"),
                "{\"formatVersion\":1," + json.Substring(1),"{\"script\":\"disabled\"," + json.Substring(1),
                json.Replace("example","name\\u000a"),json.Replace("SampleWorld","https://example.com/"),
                json.Replace("main","main\\u202e"),json.Replace("main","branch?") })
                Refuse(()=>Project.Parse(Encoding.UTF8.GetBytes(edit)), "Reject unsupported or unsafe field");
            Refuse(()=>Project.Parse(new byte[Project.MaxBytes+1]),"Oversized data");
            var a=Sample();
            var b=Sample(); b.GitHub.Owner="other";
            var c=Sample(); c.GitHub.Branch="work/foo.2";
            Assert(a.Id!=b.Id && a.Id!=c.Id,"Owner and branch isolation");
            Engine.Select(a);
            new Progress { User="member",Allowed=true }.Save(State);
            Engine.Select(b); Assert(!Progress.Load(State).Allowed,"Independent progress");
            Engine.Select(a); Assert(Progress.Load(State).User=="member","Resume first project");
            using(var rsa=new System.Security.Cryptography.RSACng(3072)) {
                var signed=Sample(); signed.GitHub.Owner="example-signed"; signed.Message="サンプル";
                signed.Sign(rsa);
                var verified=Project.Parse(signed.Export());
                Assert(!verified.CheckPin() && verified.Fingerprint.Length==64,"First signature requires confirmation");
                verified.Accept();
                Assert(signed.CheckPin(),"Publisher pin remembered");
                var changed=Encoding.UTF8.GetString(signed.Export()).Replace("SampleWorld","SampleOther");
                Refuse(()=>Project.Parse(Encoding.UTF8.GetBytes(changed)),"Signed configuration modified");
                var unsigned=Sample(); unsigned.GitHub.Owner=signed.GitHub.Owner;
                Refuse(()=>unsigned.CheckPin(),"Signature removal");
                using(var other=new System.Security.Cryptography.RSACng(3072)) {
                    unsigned.Sign(other);
                    Refuse(()=>unsigned.CheckPin(),"Publisher substitution");
                }
            }
            var zip=Path.Combine(Home,"test.zip");
            Distribution.Write(zip,p,true);
            Refuse(()=>Distribution.Write(zip,p,true),"Never overwrite an existing package");
            using(var file=File.OpenRead(zip))
            using(var z=new System.IO.Compression.ZipArchive(file,System.IO.Compression.ZipArchiveMode.Read)) {
                Assert(z.Entries.Count==4 && z.GetEntry("VRCProjectSetup.exe")!=null &&
                    z.GetEntry("LICENSE.txt")!=null && z.GetEntry("00_はじめに.txt")!=null,"Private ZIP allowlist");
                using(var entry=z.GetEntry("Project.vrcsetup").Open())
                using(var data=new MemoryStream()) {
                    entry.CopyTo(data);
                    Assert(Project.Parse(data.ToArray()).Id==p.Id,"ZIP config round trip");
                }
            }
        }
        static void StartTests()
        {
            var screen=new StartWindow();
            var beside=Path.Combine(Home,"app");
            var downloads=Path.Combine(Home,"Redirected downloads");
            Directory.CreateDirectory(beside);
            Directory.CreateDirectory(downloads);
            var first=Path.Combine(downloads,"member.VRCSETUP");
            var second=Path.Combine(downloads,"other.vrcsetup");
            var local=Path.Combine(beside,"Project.vrcsetup");
            var another=Sample(); another.GitHub.Owner="another";
            Directory.CreateDirectory(Path.Combine(downloads,"nested"));
            Distribution.Write(Path.Combine(downloads,"nested","nested.vrcsetup"),another,false);
            screen.Discover(Array.Empty<string>(),beside,downloads);
            Assert(screen.Loaded==null,"No recursive search; allow manual selection");
            Distribution.Write(first,another,false);
            screen.Discover(Array.Empty<string>(),beside,downloads);
            Assert(screen.Loaded.GitHub.Owner=="another","Single file in redirected Downloads");
            Distribution.Write(second,Sample(),false);
            screen.Discover(Array.Empty<string>(),beside,downloads);
            Assert(screen.Loaded==null,"Multiple downloads require selection");
            screen.Load(second);
            Assert(screen.Loaded.GitHub.Owner=="example","Manual file selection after ambiguity");
            Distribution.Write(local,Sample(),false);
            screen.Discover(Array.Empty<string>(),beside,downloads);
            Assert(screen.Loaded.GitHub.Owner=="example","Bundled config wins");
            screen.Discover(new[]{first},beside,downloads);
            Assert(screen.Loaded.GitHub.Owner=="another","Explicit path wins");
            File.WriteAllText(local,"invalid");
            screen.Discover(Array.Empty<string>(),beside,downloads);
            Assert(screen.Loaded==null,"Do not silently replace broken bundled settings");
            screen.Discover(new[]{SamplePath},beside,downloads);
            Assert(screen.Loaded!=null && !((Button)screen.Window.FindName("Continue")).IsEnabled,"Explicit confirmation required");
            screen.Load("bad.exe");
            Assert(screen.Loaded==null,"No stale target after invalid file");
            var signed=Sample(); signed.GitHub.Owner="another";
            using (var key=new System.Security.Cryptography.RSACng(3072)) signed.Sign(key);
            string conf=Path.Combine(Home,"signed.vrcsetup");
            Distribution.Write(conf,signed,false);
            screen.Load(conf);
            ((CheckBox)screen.Window.FindName("Confirm")).IsChecked=true;
            Assert(!screen.CanContinue(),"First signer needs a separate fingerprint");
            ((TextBox)screen.Window.FindName("Expected")).Text=signed.Fingerprint;
            Assert(screen.CanContinue(),"Fingerprint accepted");
            screen.Mode(true);
            screen.Load(SamplePath);
            var p=screen.Form(); p.Validate();
            Assert(p.Id==Sample().Id,"Administrator form round trip");
            foreach(bool edit in new[]{false,true}) {
                screen.Mode(edit);
                if(!edit) screen.Load(SamplePath);
                var root=(FrameworkElement)screen.Window.Content;
                root.Measure(new Size(784,736));
                root.Arrange(new Rect(0,0,784,736)); root.UpdateLayout();
                var surface=new RenderTargetBitmap(784,736,96,96,PixelFormats.Pbgra32);
                surface.Render(root);
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(surface));
                using(var stream=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,edit?"Admin.png":"Join.png"))) encoder.Save(stream);
            }
        }

        static async Task CommandTests()
        {
            Assert(ProfilePage=="https://github.com/settings/profile" && NormalizeUser(" @member-demo ")=="member-demo",
                "Account button returns to profile and accepts handle");
            Assert(!Username(NormalizeUser("https://github.com/settings/profile")) && !Username(NormalizeUser("https://example.com/member")),
                "Do not treat settings or external URL as username");
            int installs=0;
            try {
                CommandStub=(exe,args,input)=>{
                    Assert(exe=="winget.exe" && args.SequenceEqual(new[]{"install","--id","Git.Git","--exact","--source","winget",
                        "--accept-package-agreements","--accept-source-agreements","--disable-interactivity","--silent","--no-upgrade"}) && input==null,
                        "WinGet installs exact Git silently without upgrades");
                    installs++;
                    return new Result { Code=0, Output="" };
                };
                Assert(await EnsureGit("existing",null,()=>null)=="existing" && installs==0,"Existing Git skips WinGet");
                bool missing=false;
                try { await EnsureGit(null,null,()=>null); } catch(Exception ex) { missing=ex.Message.Contains("WinGet"); }
                Assert(missing && installs==0,"Manual fallback if WinGet unavailable");
                Assert(await EnsureGit(null,"winget.exe",()=>"installed")=="installed" && installs==1,"Fresh installation is detected");
                bool absent=false;
                try { await EnsureGit(null,"winget.exe",()=>null); } catch(Exception ex) { absent=ex.Message.Contains("0x00000000"); }
                Assert(absent,"Exit code alone never marks Git ready");
                CommandStub=(exe,args,input)=>new Result { Code=unchecked((int)0x80070005),Output="" };
                bool failed=false;
                try { await EnsureGit(null,"winget.exe",()=>null); } catch(Exception ex) { failed=ex.Message.Contains("0x80070005"); }
                Assert(failed,"Installer failure is actionable");
                Assert(!InstallArguments(false).Contains("--silent"),"No silent VCC change");
                Assert(!await CliMatches(null,"example"),"Browser registration when CLI missing");
                bool unregistered=false;
                try { Login(new Result {Code=255,Output="git@github.com: Permission denied (publickey)."}); }
                catch (KeyNotAcceptedException) { unregistered=true; }
                Assert(unregistered,"Only an explicit key denial prompts registration");
                bool refuse=false;
                try { Login(new Result {Code=255,Output="Host key verification failed. Permission denied (publickey)."}); }
                catch (KeyNotAcceptedException) { throw; }
                catch { refuse=true; }
                Assert(refuse,"Host key failures never trigger registration");
            } finally { CommandStub=null; }
        }

        static async Task RegistrationTests(string ssh,string pub)
        {
            string fingerprint=await CheckDedicatedPair(ssh,pub);
            Assert(fingerprint.StartsWith("SHA256:") && fingerprint.Length==50,"Local key pair and fingerprint confirmed");
            Assert(await PrepareKey(ssh,NewKey)==NewKey && PublicLine(NewKey)==pub,"Retry keeps dedicated key");
            bool mismatch=false;
            try { await CheckDedicatedPair(ssh,"ssh-ed25519 "+new string('A',68)); }
            catch { mismatch=true; }
            Assert(mismatch,"Mismatched public key rejected before registration");
            string derived=(await Run(Path.Combine(Path.GetDirectoryName(ssh),"ssh-keygen.exe"),new[]{"-y","-P","","-f",NewKey})).Output;
            int posts=0;
            bool granted=true;
            string login="second-user";
            try {
                CommandStub=(exe,args,input)=>{
                    if (exe.EndsWith("ssh-keygen.exe")) return new Result{ Code=0, Output=args[0]=="-y" ? derived : "256 "+fingerprint };
                    if (exe!="gh.exe" || !args.Contains("github.com")) throw new Exception("Unexpected command");
                    if (args.Contains("user")) return new Result {Code=0,Output=login};
                    if (!args.Contains("user/keys") || !args.Contains("POST") || !args.Contains("--input")) throw new Exception("Wrong registration request");
                    Assert(input=="{\"title\":\"VRC Setup PC\",\"key\":\""+string.Join(" ",pub.Split(' ').Take(2))+"\"}",
                        "Only the validated public body and fixed title are submitted");
                    posts++;
                    return new Result {Code=granted?0:1,Output=""};
                };
                Assert(!await CliMatches("gh.exe","first-user"),"Different CLI account is not accepted");
                bool blocked=false;
                try { await RegisterDedicatedKey("gh.exe",ssh,"first-user",pub,fingerprint); } catch { blocked=true; }
                Assert(blocked && posts==0,"Wrong account cannot receive a key");
                login="first-user";
                blocked=false;
                try { await RegisterDedicatedKey("gh.exe",ssh,login,pub,"other"); } catch { blocked=true; }
                Assert(blocked && posts==0,"Changed key cannot be registered");
                Assert(await RegisterDedicatedKey("gh.exe",ssh,login,pub,fingerprint) && posts==1,
                    "Single confirmed registration via simulated CLI");
                granted=false;
                Assert(!await RegisterDedicatedKey("gh.exe",ssh,login,pub,fingerprint) && posts==2,
                    "Insufficient CLI permissions allow browser fallback, no retries");
            } finally { CommandStub=null; }
        }

        static async Task Check()
        {
            await CommandTests();
            ConfigTests();
            Engine.Select(Sample());
            Assert(Username("member-demo") && !Username("a--x") && !Username("a/../b") && !Username("a;b") && !Username("a@b"), "GitHub names");
            Assert(NormalizeUser(" https://github.com/Example-1/ ")=="Example-1", "Profile URL");
            Assert(Destination(@"C:\UnityProjects")==DefaultPath && Destination(DefaultPath)==DefaultPath, "Destination normalization");
            bool bad=false;
            try {Destination(@"C:\テスト");} catch {bad=true;}
            Assert(bad, "Non-ASCII workspace warning");
            Assert(OurRemote(Origin) && OurRemote(Engine.Page+".git") && !OurRemote("git@github-fake:"+PathOnGitHub+".git") &&
                !OurRemote(Origin+"2") && !OurRemote("https://example.com/"+PathOnGitHub), "Origin allowlist");
            var state=new Progress{User="a",Profile=true,Connected=true,Allowed=true,Opened=true,ConfirmedVcc=true};
            state.Save(State); state=Progress.Load(State);
            Assert(state.Profile && state.User=="a" && state.Allowed, "Resume");
            state.SetKey("b","different");
            Assert(!state.Allowed && !state.Connected, "Invalidate changed key");
            state.SetUser("b");state.SetDestination(DefaultPath);
            Assert(!state.Profile && !state.ConfirmedVcc && !state.Opened,"Invalidate account and folder");
            Assert(Login(new Result{Code=1, Output="Hi Example-1! You've successfully authenticated, but GitHub does not provide shell access."})=="Example-1","GitHub SSH success exit 1");
            bool denied=false;try {Login(new Result{Code=255, Output="Permission denied (publickey)."});} catch{denied=true;}
            Assert(denied,"Reject unauthenticated client");
            string git=FindGit(),ssh=FindSsh(git);
            Assert(git!=null && File.Exists(ssh),"Detect Git and SSH");
            string test=Path.Combine(Home,"Local folder");
            Directory.CreateDirectory(test);
            File.WriteAllText(Path.Combine(test,"mine.txt"),"keep");
            bool blocked=false;
            try { await Clone(git,test,""); }catch { blocked=true; }
            Assert(blocked && File.ReadAllText(Path.Combine(test,"mine.txt"))=="keep","Reject non-empty folder");
            var dir=Path.Combine(Local,"VRChatCreatorCompanion"); Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir,"settings.json"),"{\"userProjects\":[\"C:/UnityProjects/SampleWorld/\"]}");
            Assert(Registered(DefaultPath) && !Registered(test),"VCC exact path detection");
            // Isolate Git configuration. Redirect only the fixture repository to disk, never to the network.
            string config=Path.Combine(Home,"gitconfig");
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL",config);
            Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM","1");
            Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL","file");
            string fixture=Path.Combine(Home,"fixture");
            var custom=Sample(); custom.GitHub.Branch="work/demo.2";
            Engine.Select(custom);
            var src=await Run(git,new[]{"init","-q","--initial-branch="+Branch,fixture});
            Assert(src.Code==0,"Local test repository");
            foreach(var f in new[]{"ProjectSettings/ProjectVersion.txt","Packages/vpm-manifest.json","Assets/Fixture.asset"})
            {
                string file=Path.Combine(fixture,f);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file,"m_EditorVersion: "+Engine.Version);
            }
            await Run(git,new[]{"-C",fixture,"add","."});
            await Run(git,new[]{"-C",fixture,"-c","user.name=Test","-c","user.email=test@example.invalid","commit","-qm","fixture"});
            string alias="git@github-team:"+PathOnGitHub+".git";
            Assert(!await KnownOrigin(git,alias),"Reject unconfigured SSH alias");
            await Run(git,new[]{"config","--file",config,"url."+alias+".insteadOf",Origin});
            await CheckRoute(git);
            Assert(await KnownOrigin(git,alias),"Accept configured GitHub alias for same project");
            await Run(git,new[]{"config","--file",config,"--remove-section","url."+alias});
            string other="https://example.invalid/other.git";
            await Run(git,new[]{"config","--file",config,"url."+other+".insteadOf",Origin});
            bool rerouted=false;
            try { await CheckRoute(git); } catch { rerouted=true; }
            Assert(rerouted,"Block redirect outside configured GitHub project");
            await Run(git,new[]{"config","--file",config,"--remove-section","url."+other});
            var configResult=await Run(git,new[]{"config","--file",config,"url."+fixture.Replace((char)92, (char)47)+".insteadOf",Origin});
            Assert(configResult.Code==0,"Local Git redirection");
            string target=Path.Combine(Home,"clone");
            string sshCommand=SshCommand(ssh,NewKey);
            await Access(git,sshCommand);
            await Clone(git,target,sshCommand);
            Assert(await IsClone(git,target),"Full clone and project verification");
            string saved=(await Run(git,new[]{"-C",target,"config","--local","--get","core.sshCommand"})).Output;
            Assert(saved==sshCommand,"Only target .git/config uses chosen SSH command");
            string hooks=(await Run(git,new[]{"-C",target,"config","--local","--get","core.hooksPath"})).Output;
            Assert(hooks=="","No automatic activation of repository hooks");
            File.WriteAllText(Path.Combine(target,"work.txt"),"keep");
            await Clone(git,target,"ignored");
            Assert(File.Exists(Path.Combine(target,"work.txt")),"Resume without overwriting clone");
            Engine.Select(Sample());
            Assert(!await IsClone(git,target),"Reject another branch of same project");
            string missing=Path.Combine(Home,"retry");
            bool failed=false;
            try { await Clone(git,missing,sshCommand); } catch { failed=true; }
            Assert(failed && !Directory.Exists(missing),"Failed transfer leaves new destination free");
            var wrong=Sample(); wrong.UnityVersion="2021.1.0f1"; wrong.GitHub.Branch=custom.GitHub.Branch;
            Engine.Select(wrong);
            string error="";
            try { await Clone(git,target,sshCommand); } catch (Exception ex) { error=ex.Message; }
            Assert(error.Contains(wrong.UnityVersion),"Specific Unity mismatch message");
            Engine.Select(Sample());
            Assert(await PrepareKey(ssh,"")==NewKey,"Prepare SSH using installed OpenSSH");
            var pub=PublicLine(NewKey);
            Assert(pub!=null && pub.StartsWith("ssh-ed25519 "),"Dedicated ephemeral SSH key");
            bool refused=false;
            try {await CreateKey(ssh);} catch {refused=true;}
            Assert(refused && PublicLine(NewKey)==pub,"Never overwrite an existing key");
            try
            {
                await RegistrationTests(ssh,pub);
                File.WriteAllText(Hosts,GithubHost+Environment.NewLine,Encoding.ASCII);
                var check=await Run(Path.Combine(Path.GetDirectoryName(ssh),"ssh-keygen.exe"),new[]{"-lf",Hosts});
                Assert(check.Code==0 && check.Output.Contains("SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU"), "Published GitHub host fingerprint");
                var options=SshArgs(NewKey);
                var inspect=await Run(ssh,options.Concat(new[]{"-G","git@github.com"}).ToArray());
                if(inspect.Code!=0)Console.WriteLine(inspect.Output);
                Assert(inspect.Code==0 && inspect.Output.Contains("github_ed25519") && inspect.Output.Contains("strictHostKeyChecking true".ToLowerInvariant()),"OpenSSH arguments");
                var shell=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(git),@"..\bin\sh.exe"));
                var parsed=await Run(shell,new[]{"-c",SshCommand(ssh,NewKey)+" -G git@github.com"});
                Assert(parsed.Code==0 && parsed.Output.Contains("github_ed25519"),"Git shell quoting with spaces and apostrophe");
            }
            finally
            {
                File.Delete(NewKey);
                File.Delete(NewKey+".pub");
            }
        }
        [STAThread]
        public static int Main()
        {
            try
            {
                Task.Run(Check).GetAwaiter().GetResult();
                var app=new Application();
                StartTests();
                var frame=new System.Windows.Threading.DispatcherFrame();
                Exception failure=null;
                app.Dispatcher.BeginInvoke(new Action(async ()=>{
                    try { await new Wizard(true).ExerciseAutomation(); }
                    catch(Exception ex) { failure=ex; }
                    finally { frame.Continue=false; }
                }));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                if(failure!=null) throw failure;
                var wizard=new Wizard(true);
                for (int i=0;i<8;i++) wizard.Render(i,false);
                wizard.Render(7,true);wizard.Render(0,false,840,570);wizard.Render(6,false,840,570);
                Console.WriteLine("PASS WPF render and navigation");
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e.ToString());return 1;}
        }
    }
}
#endif
