using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace VRCProjectSetup
{
    [DataContract]
    internal sealed class Progress
    {
        [DataMember] public string User = "";
        [DataMember] public string Destination = "";
        [DataMember] public string Key = "";
        [DataMember] public bool Profile;
        [DataMember] public bool Connected;
        [DataMember] public bool Allowed;
        [DataMember] public bool Opened;
        [DataMember] public string PublicId;
        [DataMember] public bool ConfirmedVcc;

        public static Progress Load(string path)
        {
            try
            {
                using (var read = File.OpenRead(path))
                    return (Progress)new DataContractJsonSerializer(typeof(Progress)).ReadObject(read);
            }
            catch { return new Progress(); }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var write = File.Create(temp))
                new DataContractJsonSerializer(typeof(Progress)).WriteObject(write, this);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        public void SetUser(string user)
        {
            if (string.Equals(User, user, StringComparison.OrdinalIgnoreCase)) return;
            User = user;
            Profile = Connected = Allowed = false;
        }

        public void SetDestination(string path)
        {
            if (string.Equals(Destination, path, StringComparison.OrdinalIgnoreCase)) return;
            Destination = path;
            ConfirmedVcc = Opened = false;
        }

        public void SetKey(string path, string id)
        {
            if (Key == path && PublicId == id) return;
            Key = path;
            PublicId = id;
            Connected = Allowed = false;
        }
    }

    internal sealed class Result
    {
        public int Code;
        public string Output;
    }

    internal static class Engine
    {
        public static Project Current { get; private set; }
        public static void Select(Project project) { project.Validate(); Current = project; }
        public static string Repo => Current.GitHub.Repository;
        public static string Branch => Current.GitHub.Branch;
        public static string PathOnGitHub => Current.GitHub.Owner + "/" + Repo;
        public static string Page => "https://github.com/" + PathOnGitHub;
        public static string Origin => "git@github.com:" + PathOnGitHub + ".git";
        public static string Version => Current.UnityVersion;
        public static string Revision => Current.UnityRevision;
        public const string ProfilePage = "https://github.com/settings/profile";
        public const string KeyPage = "https://github.com/settings/ssh/new";
        public const string VccSite = "https://vrchat.com/home/download";
        public const string GitSite = "https://git-scm.com/download/win";
        public const string SshHelp = "https://docs.github.com/ja/authentication/connecting-to-github-with-ssh/generating-a-new-ssh-key-and-adding-it-to-the-ssh-agent";
        // Public host key, not a user's identity. Source and rotation procedure in README.md.
        public const string GithubHost = "github.com ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl";
#if SETUP_TEST
        public static readonly string Home = Path.Combine(Path.GetTempPath(), "VRC Setup Tests", "mock user's home", Guid.NewGuid().ToString("N"));
        public static readonly string Local = Home;
#else
        public static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#endif
        public static readonly string Data = Path.Combine(Local, "VRCProjectSetup");
        public static string State => Path.Combine(Data, Current.Id, "progress.json");
        public static readonly string NewKey = Path.Combine(Home, ".ssh", "id_ed25519_vrcsetup");
        public static readonly string Hosts = Path.Combine(Data, "github_ed25519");
        static readonly string VccSettings = Path.Combine(Local, "VRChatCreatorCompanion", "settings.json");
        public static string DefaultPath => @"C:\UnityProjects\" + Repo;

        public static bool Username(string input) => input != null &&
            Regex.IsMatch(input, @"\A(?!.*--)[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?\z");

        public static string NormalizeUser(string input) =>
            Regex.Replace(input.Trim(), @"^(?:https://github\.com/|@)", "", RegexOptions.IgnoreCase).TrimEnd('/');

        public static string Destination(string raw)
        {
            string path = raw.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
            if (!Regex.IsMatch(path, @"\A[A-Za-z]:\\[a-zA-Z0-9 _.\-\\]+\z") || path.Length > 155 ||
                path.Substring(3).Split('\\').Any(part => part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ")))
                throw new Exception(@"保存先は C:\UnityProjects のような短い半角英数字のパスで指定してください。");
            path = Path.GetFullPath(path);
            if (Path.GetFileName(path).Equals(Repo, StringComparison.OrdinalIgnoreCase) ||
                Directory.Exists(Path.Combine(path, ".git"))) return path;
            return Path.Combine(path, Repo);
        }

        // Do not start executables from the download folder or from the clone.
        static string Tool(string name, params string[] known)
        {
            foreach (var path in known) if (File.Exists(path)) return Path.GetFullPath(path);
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    string clean = dir.Trim().Trim('"');
                    if (!Regex.IsMatch(clean, @"^[A-Za-z]:\\")) continue;
                    string file = Path.Combine(clean, name);
                    if (File.Exists(file)) return Path.GetFullPath(file);
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        static string InstallFolder(string app)
        {
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var list = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                {
                    if (list == null) continue;
                    foreach (string key in list.GetSubKeyNames())
                    using (var item = list.OpenSubKey(key))
                    {
                        string name = item?.GetValue("DisplayName") as string;
                        string folder = item?.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(folder) && name != null && name.StartsWith(app, StringComparison.OrdinalIgnoreCase))
                            return folder;
                    }
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            return "";
        }

        public static string FindGit()
        {
            string git = Registry.GetValue(@"HKEY_CURRENT_USER\Software\GitForWindows", "InstallPath", "") as string;
            if (string.IsNullOrEmpty(git))
                git = Registry.GetValue(@"HKEY_LOCAL_MACHINE\Software\GitForWindows", "InstallPath", "") as string;
            return Tool("git.exe", string.IsNullOrEmpty(git) ? null : Path.Combine(git, @"cmd\git.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Git\cmd\git.exe"),
                Path.Combine(Local, @"Programs\Git\cmd\git.exe"));
        }

        public static string FindSsh(string git)
        {
            string windows = Path.Combine(Environment.SystemDirectory, @"OpenSSH\ssh.exe");
            string bundled = git == null ? null : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(git), @"..\usr\bin\ssh.exe"));
            foreach (var path in new[] { windows, bundled })
                if (File.Exists(path) && File.Exists(Path.Combine(Path.GetDirectoryName(path), "ssh-keygen.exe"))) return path;
            return null;
        }

        public static string FindVcc()
        {
            var installed = InstallFolder("VRChat Creator Companion");
            return Tool("CreatorCompanion.exe", installed == "" ? null : Path.Combine(installed, "CreatorCompanion.exe"),
                Path.Combine(Local, @"Programs\VRChat Creator Companion\CreatorCompanion.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"VRChat Creator Companion\CreatorCompanion.exe"));
        }
        public static string FindVpm() => Tool("vpm.exe", Path.Combine(Home, @".dotnet\tools\vpm.exe"));
        // Only use GitHub CLI from its standard installation, never from the project or download folder.
        internal static string FindGitHubCli()
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"GitHub CLI\gh.exe");
            return File.Exists(path) ? path : null;
        }

        public static string FindWinget() => Tool("winget.exe", Path.Combine(Local, @"Microsoft\WindowsApps\winget.exe"));

        [DataContract]
        sealed class VccConfig
        {
            [DataMember(Name = "userProjects")] public string[] Projects = null;
            [DataMember(Name = "pathToUnityExe")] public string Unity = null;
        }
        static VccConfig Settings()
        {
            try
            {
                using (var stream = File.Open(VccSettings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    return (VccConfig)new DataContractJsonSerializer(typeof(VccConfig)).ReadObject(stream);
            }
            catch { return null; }
        }

        internal static bool SamePath(string a, string b) => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
            string.Equals(a.Replace('/', '\\').TrimEnd('\\'), b.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        public static bool Registered(string project) => Settings()?.Projects?.Any(p => SamePath(p, project)) == true;
        public static bool UnityInstalled()
        {
            var app = Settings()?.Unity;
            if (File.Exists(app) && app.Replace('/','\\').IndexOf("\\"+Version+"\\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"Unity\Hub\Editor", Version, @"Editor\Unity.exe"));
        }

        public static bool UnityOpen(string project)
        {
            if (string.IsNullOrEmpty(project)) return false;
            string file = Path.Combine(project, "Temp", "UnityLockfile");
            if (!File.Exists(file)) return false;
            try { using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
            catch (IOException e) when ((e.HResult & 65535) == 32) { return true; }
            catch (Exception) { }
            try
            {
                using (var search = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE Name='Unity.exe'"))
                using (var rows = search.Get())
                    foreach (ManagementObject row in rows)
                    {
                        var m = Regex.Match(row["CommandLine"] as string ?? "", "-projectPath\\s+(?:\"([^\"]+)\"|(\\S+))", RegexOptions.IgnoreCase);
                        if (m.Success && SamePath(m.Groups[1].Value + m.Groups[2].Value, project)) return true;
                    }
            }
            catch (Exception) { }
            return false;
        }

        public static string PublicLine(string key)
        {
            if (string.IsNullOrEmpty(key) || !File.Exists(key) || !File.Exists(key + ".pub")) return null;
            var pub = new FileInfo(key + ".pub");
            if (pub.Length > 16384) return null;
            var line = File.ReadAllText(pub.FullName).Trim();
            if (!Regex.IsMatch(line, @"\A(ssh-ed25519|ssh-rsa|ecdsa-sha2-nistp(?:256|384|521)) [a-zA-Z0-9+/]+=*(?: [^\r\n]*)?\z")) return null;
            return line;
        }

        // Windows command-line escaping. No cmd.exe, PowerShell or untrusted code.
        internal static string Quote(string value) =>
            "\"" + Regex.Replace(Regex.Replace(value, "(\\\\*)\"", "$1$1\\\""), @"(\\+)$", "$1$1") + "\"";
        static string ShellQuote(string value) => "'" + value.Replace('\\', '/').Replace("'", "'\\''") + "'";
        internal static string[] SshArgs(string key) => new[] {
            "-F", "none", "-i", key.Replace('\\','/'), "-o", "IdentitiesOnly=yes",
            "-o", "HostName=github.com", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "HostKeyAlgorithms=ssh-ed25519",
            "-o", "UserKnownHostsFile=\"" + Hosts.Replace('\\','/') + "\"", "-o", "GlobalKnownHostsFile=none",
            "-o", "ConnectTimeout=12" };
        internal static string SshCommand(string ssh, string key) =>
            string.Join(" ", new[] { ssh }.Concat(SshArgs(key)).Select(ShellQuote));

#if SETUP_TEST
        internal static Func<string,string[],string,Result> CommandStub;
#endif
        public static async Task<Result> Run(string exe, string[] arguments, int seconds = 20, string cwd = null, string input = null)
        {
#if SETUP_TEST
            if (CommandStub != null) return CommandStub(exe,arguments,input);
#endif
            if (string.IsNullOrEmpty(exe)) throw new Exception("必要なアプリが見つかりません。再チェックしてください。");
            var start = new ProcessStartInfo(exe, string.Join(" ", arguments.Select(Quote)))
            {
                UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = cwd ?? Environment.SystemDirectory,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (string key in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_SSH", "GIT_SSH_COMMAND", "GIT_CONFIG_COUNT", "GIT_INDEX_FILE" })
                start.EnvironmentVariables.Remove(key);
#if !SETUP_TEST
            if (arguments.Contains("clone") || arguments.Contains("ls-remote"))
                start.EnvironmentVariables["GIT_ALLOW_PROTOCOL"] = "ssh";
#endif
            start.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            start.EnvironmentVariables["LC_ALL"] = "C";
            if (string.Equals(Path.GetFileName(exe),"gh.exe",StringComparison.OrdinalIgnoreCase)) {
                foreach (string variable in new[] {"GH_TOKEN","GITHUB_TOKEN","GH_ENTERPRISE_TOKEN","GITHUB_ENTERPRISE_TOKEN","GH_DEBUG"})
                    start.EnvironmentVariables.Remove(variable);
                start.EnvironmentVariables["GH_HOST"]="github.com";
                start.EnvironmentVariables["GH_PROMPT_DISABLED"]="1";
                start.EnvironmentVariables["GH_NO_UPDATE_NOTIFIER"]="1";
            }
            using (var p = Process.Start(start))
            {
                var output = p.StandardOutput.ReadToEndAsync();
                var error = p.StandardError.ReadToEndAsync();
                using (var stdin=p.StandardInput) {
                    if (input!=null) await stdin.WriteLineAsync(input).ConfigureAwait(false);
                }
                if (!await Task.Run(() => p.WaitForExit(seconds * 1000)).ConfigureAwait(false))
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    throw new Exception("応答がありません。関連する処理が続いている可能性があります。終了を確認してから再チェックしてください。");
                }
                // A detached installer may keep a redirected handle open after its parent exits.
                var drains = Task.WhenAll(output,error);
                if (await Task.WhenAny(drains,Task.Delay(5000)).ConfigureAwait(false)!=drains)
                    throw new Exception("コマンドの終了を確認できません。処理が続いている場合は完了後に再チェックしてください。");
                await drains.ConfigureAwait(false);
                return new Result { Code = p.ExitCode, Output = (output.Result + "\n" + error.Result).Trim() };
            }
        }

        [DataContract]
        class ProfileResult
        {
            [DataMember(Name = "login")] public string Login = null;
            [DataMember(Name = "type")] public string Type = null;
        }

        public static async Task<string> VerifyProfile(string user)
        {
            if (!Username(user)) throw new Exception("表示名やメールアドレスではなく、プロフィールの @ の後ろにあるユーザー名を入力してください。");
            var request = WebRequest.CreateHttp("https://api.github.com/users/" + user);
            request.UserAgent = "VRCProjectSetup/1.0";
            request.AllowAutoRedirect = false;
            request.Timeout = 15000;
            try
            {
                using (var response = await Task.Run(() => request.GetResponse()))
                using (var stream = response.GetResponseStream())
                {
                    var info = (ProfileResult)new DataContractJsonSerializer(typeof(ProfileResult)).ReadObject(stream);
                    if (info.Type != "User" || !string.Equals(info.Login, user, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("個人アカウントのユーザー名を入力してください。");
                    return info.Login;
                }
            }
            catch (WebException e)
            {
                if ((e.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound)
                    throw new Exception("この名前のアカウントが見つかりません。綴りと登録状況を確認してください。");
                throw new Exception("GitHub の確認に失敗しました。通信を確認してから再試行してください。");
            }
        }

        public static async Task CreateKey(string ssh)
        {
            if (File.Exists(NewKey) || File.Exists(NewKey + ".pub"))
                throw new Exception("同名の鍵があるため、上書きしません。公開鍵を選択してください。");
            Directory.CreateDirectory(Path.GetDirectoryName(NewKey));
            var result = await Run(Path.Combine(Path.GetDirectoryName(ssh), "ssh-keygen.exe"),
                new[] { "-q", "-t", "ed25519", "-C", "VRCProjectSetup", "-f", NewKey, "-N", "" });
            if (result.Code != 0 || PublicLine(NewKey) == null)
                throw new Exception("鍵を作れませんでした。保存先の権限と SSH の導入状況を確認してください。");
        }

        internal static async Task<string> PrepareKey(string ssh, string chosen)
        {
            if (string.IsNullOrEmpty(ssh)) throw new Exception("SSH クライアントを確認できません。Git for Windows の標準構成を確認してください。");
            Pin();
            if (!string.IsNullOrEmpty(chosen) && !SamePath(chosen,NewKey)) {
                if (PublicLine(chosen)==null) throw new Exception("選択済みの鍵が見つかりません。使用する公開鍵を選び直してください。");
                return chosen;
            }
            if (!File.Exists(NewKey) && !File.Exists(NewKey+".pub")) await CreateKey(ssh);
            if (PublicLine(NewKey)==null) throw new Exception("既存の専用鍵が不完全です。上書きせず停止しました。使用する .pub を選んでください。");
            return NewKey;
        }

        static string KeyBody(string line)
        {
            string[] fields=(line ?? "").Trim().Split(' ');
            if (fields.Length<2 || fields[0]!="ssh-ed25519" ||
                !Regex.IsMatch(fields[1],@"\A[A-Za-z0-9+/]{68}\z"))
                throw new Exception("専用の Ed25519 公開鍵を確認できません。");
            return fields[0]+" "+fields[1];
        }

        // Only the public value from this wizard's dedicated pair can be sent to the GitHub API.
        // Match it against the private half locally before offering registration.
        internal static async Task<string> CheckDedicatedPair(string ssh, string publicLine)
        {
            string keygen=Path.Combine(Path.GetDirectoryName(ssh),"ssh-keygen.exe");
            var read=await Run(keygen,new[]{"-y","-P","","-f",NewKey});
            if (read.Code!=0 || KeyBody(read.Output)!=KeyBody(publicLine) || PublicLine(NewKey)!=publicLine)
                throw new Exception("専用鍵の組が一致しません。登録を中止しました。別の公開鍵を選んでください。");
            var fp=await Run(keygen,new[]{"-l","-E","sha256","-f",NewKey+".pub"});
            var fingerprint=Regex.Match(fp.Output,@"\bSHA256:[a-zA-Z0-9+/]{43}");
            if(fp.Code!=0 || !fingerprint.Success) throw new Exception("公開鍵の指紋を確認できません。");
            return fingerprint.Value;
        }

        internal static async Task<bool> CliMatches(string cli,string user)
        {
            if (string.IsNullOrEmpty(cli) || !Username(user)) return false;
            var result=await Run(cli,new[]{"api","--hostname","github.com","user","--jq",".login"});
            return result.Code==0 && string.Equals(result.Output,user,StringComparison.OrdinalIgnoreCase);
        }

        internal static async Task<bool> RegisterDedicatedKey(string cli,string ssh,string user,string publicLine,string fingerprint)
        {
            if (await CheckDedicatedPair(ssh,publicLine)!=fingerprint || !await CliMatches(cli,user))
                throw new Exception("アカウントまたは鍵が変わりました。公開鍵は登録していません。");
            // The public key body contains only the validated algorithm and Base64 data. Do not send comments.
            string payload="{\"title\":\"VRC Setup PC\",\"key\":\""+KeyBody(publicLine)+"\"}";
            var result=await Run(cli,new[]{"api","--hostname","github.com","--method","POST","user/keys","--input","-","--silent"},input:payload);
            return result.Code==0;
        }

        static void Pin()
        {
            Directory.CreateDirectory(Data);
            if (File.Exists(Hosts))
            {
                if (File.ReadAllText(Hosts).Trim() != GithubHost)
                    throw new Exception("接続先の確認用ファイルに変更があります。統合担当に確認してください。");
                return;
            }
            string temp = Hosts + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp,GithubHost + Environment.NewLine,Encoding.ASCII);
                File.Move(temp,Hosts);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        internal sealed class KeyNotAcceptedException : Exception
        {
            public KeyNotAcceptedException() : base("公開鍵の登録が未確認です。GitHub に登録して再確認してください。暗号化した鍵には ssh-agent が必要です。") { }
        }

        internal sealed class WrongAccountException : Exception
        {
            internal WrongAccountException(string message) : base(message) {}
        }

        internal static string Login(Result result)
        {
            // GitHub uses exit code 1 even for a successful SSH greeting.
            var m = Regex.Match(result.Output, @"(?m)^Hi ([a-zA-Z0-9-]+)! You've successfully authenticated,");
            if (result.Code == 1 && m.Success) return m.Groups[1].Value;
            if (result.Output.IndexOf("host key", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new Exception("GitHub のホスト鍵を照合できません。接続を中止しました。統合担当に相談してください。");
            if (result.Code==255 && result.Output.IndexOf("Permission denied (publickey", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new KeyNotAcceptedException();
            throw new Exception("SSH で GitHub に接続できません。ネットワークや SSH の通信制限を確認してください。");
        }
        public static async Task Authenticate(string ssh, string key, string user)
        {
            if (PublicLine(key) == null) throw new Exception("利用する鍵を選んでください。");
            Pin();
            string actual = Login(await Run(ssh, SshArgs(key).Concat(new[] { "-T", "git@github.com" }).ToArray()));
            if (!actual.Equals(user, StringComparison.OrdinalIgnoreCase))
                throw new WrongAccountException("選択中の鍵は @" + actual + " に登録されています。手順 1 でユーザー名を直すか、手順 3 で @" + user + " の鍵を選んでください。");
        }

        // Resolve global Git aliases without contacting the server or loading project-local configuration.
        static bool MatchesAlias(string value) => Regex.IsMatch(value,
            @"\Agit@github-[A-Za-z0-9_-]+:" + Regex.Escape(PathOnGitHub) + @"\.git\z",RegexOptions.IgnoreCase);

        internal static async Task<bool> KnownOrigin(string git,string remote)
        {
            if (OurRemote(remote)) return true;
            if (!MatchesAlias(remote)) return false;
            var resolved = await Run(git,new[]{"ls-remote","--get-url",Origin});
            return resolved.Code==0 && string.Equals(resolved.Output,remote,StringComparison.OrdinalIgnoreCase);
        }

        internal static async Task CheckRoute(string git)
        {
            var r = await Run(git,new[]{"ls-remote","--get-url",Origin});
            if (r.Code==0 && (r.Output==Origin || MatchesAlias(r.Output))) return;
#if SETUP_TEST
            if (r.Code==0 && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL")=="file" &&
                SamePath(r.Output,Path.Combine(Home,"fixture"))) return;
#endif
            throw new Exception("Git の設定で取得先が別の場所に変わります。管理者に Git の接続設定を確認してください。");
        }

        public static async Task Access(string git, string command)
        {
            await CheckRoute(git);
            Pin();
            var r = await Run(git, new[] { "-c", "core.sshCommand=" + command, "ls-remote", "--exit-code", Origin, "refs/heads/" + Branch }, 35);
            if (r.Code != 0 || !Regex.IsMatch(r.Output, @"(?m)^[0-9a-f]{40,64}\s+refs/heads/" + Regex.Escape(Branch) + @"\s*$"))
                throw new Exception(Branch + " を読み取れません。招待を承認してから「アクセスを再確認して次へ」を押してください。");
        }

        public static bool OurRemote(string remote)
        {
            string url = remote.Trim().TrimEnd('/');
            if (url.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) url = url.Substring(0, url.Length - 4);
            return Regex.IsMatch(url, @"\A(?:git@github\.com:|https://github\.com/|ssh://git@github\.com/)" +
                Regex.Escape(PathOnGitHub) + @"\z", RegexOptions.IgnoreCase);
        }

        public static bool ProjectFiles(string dir) =>
            Directory.Exists(Path.Combine(dir, ".git")) &&
            File.Exists(Path.Combine(dir, "ProjectSettings", "ProjectVersion.txt")) &&
            Directory.Exists(Path.Combine(dir, "Assets")) &&
            File.Exists(Path.Combine(dir, "Packages", Current.UseVcc ? "vpm-manifest.json" : "manifest.json"));

        public static async Task<bool> IsClone(string git, string dir)
        {
            if (!File.Exists(git) || !ProjectFiles(dir)) return false;
            var r = await Run(git, new[] { "-C", dir, "config", "--local", "--get", "remote.origin.url" });
            if (r.Code != 0 || !await KnownOrigin(git,r.Output)) return false;
            var branch = await Run(git, new[] { "-C", dir, "symbolic-ref", "--short", "HEAD" });
            return branch.Code == 0 && branch.Output == Branch &&
                File.ReadAllLines(Path.Combine(dir, "ProjectSettings", "ProjectVersion.txt")).Any(l => l.Trim() == "m_EditorVersion: " + Version);
        }

        public static async Task<bool> LfsReady(string git)
        {
            if (!Current.UseGitLfs) return true;
            var r = await Run(git, new[] { "lfs", "version" });
            if (r.Code != 0) return false;
            r = await Run(git, new[] { "config", "--get", "filter.lfs.process" });
            return r.Code == 0 && r.Output.Contains("git-lfs");
        }

        public static async Task Clone(string git, string path, string command)
        {
            if (!await LfsReady(git)) throw new Exception("Git LFS を有効にしてください。");
            if (await IsClone(git, path)) return;
            if (Directory.Exists(Path.Combine(path, ".git"))) throw new Exception(await Diagnose(git,path));
            if (File.Exists(path) || Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                throw new Exception("保存先に別のファイルがあります。上書きしません。空の場所か、このプロジェクトのフォルダーを選び直してください。");
            for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
                if (Directory.Exists(Path.Combine(parent.FullName, ".git")) || File.Exists(Path.Combine(parent.FullName, ".git")))
                    throw new Exception("別の Git プロジェクトの中には保存できません。別の場所を選んでください。");
            await CheckRoute(git);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Pin();
            // Keep the final target free for a retry when the transfer is interrupted.
            bool stage = !Directory.Exists(path);
            string working = stage ? path + ".partial-" + Guid.NewGuid().ToString("N").Substring(0,8) : path;
            try {
                var r = await Run(git, new[] { "clone", "--branch", Branch, "--config", "core.sshCommand=" + command,
                    "--", Origin, working }, 7200);
                if (r.Code != 0) throw new Exception("取得を完了できませんでした。通信と空き容量を確認してください。");
                if (!await IsClone(git, working)) throw new Exception(await Diagnose(git,working));
                if (stage) Directory.Move(working,path);
            } catch (Exception ex) {
                if (stage && Directory.Exists(working))
                    throw new Exception(ex.Message + " 作業データを残しました。保存先は再指定できます。 " + working);
                throw;
            }
        }

        static async Task<string> Diagnose(string git,string path)
        {
            var remote=await Run(git,new[] { "-C",path,"config","--local","--get","remote.origin.url" });
            if (remote.Code!=0 || !await KnownOrigin(git,remote.Output)) return "取得元が違います。別の空の保存先を選んでください。";
            var branch=await Run(git,new[] { "-C",path,"symbolic-ref","--short","HEAD" });
            if (branch.Code!=0 || branch.Output!=Branch) return "対象のブランチは " + Branch + " です。既存の作業は変更しません。";
            if (!ProjectFiles(path)) return "必要な Unity またはパッケージのファイルが見つかりません。管理者に設定の確認を依頼してください。";
            return "設定の Unity " + Version + " とプロジェクトの版が一致しません。管理者から新しい設定を受け取ってください。";
        }

        internal static string[] InstallArguments(bool git)
        {
            var args = new[] { "install", "--id", git ? "Git.Git" : "VRChat.CreatorCompanion", "--exact",
                "--source", "winget", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity" };
            return git ? args.Concat(new[] {"--silent","--no-upgrade"}).ToArray() : args;
        }

        internal static async Task<string> EnsureGit(string git, string winget, Func<string> detect)
        {
            if (!string.IsNullOrEmpty(git)) return git;
            if (string.IsNullOrEmpty(winget)) throw new Exception("WinGet が見つかりません。Git の公式ページから導入し、再チェックしてください。");
            var result=await Run(winget,InstallArguments(true),1200);
            // A second installer may have completed concurrently. Always verify the actual executable.
            var path=detect();
            if (path==null) throw new Exception("Git を確認できません。WinGet の終了コード 0x"+result.Code.ToString("X8")+"。公式ページから導入するか再試行してください。");
            return path;
        }

        public static async Task InstallVcc()
        {
            var result = await Run(FindWinget(), InstallArguments(false), 1200);
            if (result.Code != 0 && FindVcc() == null)
                throw new Exception("自動インストールを完了できません。公式ページから入れて、再チェックしてください。");
        }
    }
}
