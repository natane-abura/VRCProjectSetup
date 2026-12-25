using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace VRCProjectSetup
{
    [DataContract]
    internal sealed class Target
    {
        [DataMember(Name="owner", Order=0)] public string Owner;
        [DataMember(Name="repository", Order=1)] public string Repository;
        [DataMember(Name="branch", Order=2)] public string Branch;
    }

    [DataContract]
    internal sealed class Project
    {
        [DataMember(Name="formatVersion", Order=0)] public int FormatVersion = 1;
        [DataMember(Name="projectName", Order=1)] public string ProjectName;
        [DataMember(Name="github", Order=2)] public Target GitHub;
        [DataMember(Name="unityVersion", Order=3)] public string UnityVersion;
        [DataMember(Name="unityRevision", Order=4)] public string UnityRevision = "";
        [DataMember(Name="useGitLfs", Order=5)] public bool UseGitLfs;
        [DataMember(Name="useVcc", Order=6)] public bool UseVcc = true;
        [DataMember(Name="message", Order=7)] public string Message = "";
        [DataMember(Name="publicKey", Order=8, EmitDefaultValue=false)] string publicKey;
        [DataMember(Name="signature", Order=9, EmitDefaultValue=false)] string signature;

        public const string KeyName = "VRCProjectSetup.Configuration.v1";
        public const int MaxBytes = 16384;
        public string Slug => GitHub.Owner + "/" + GitHub.Repository;
        public string Id => Hash(Encoding.UTF8.GetBytes(Slug.ToLowerInvariant() + "\n" + GitHub.Branch + "\n" +
            UnityVersion + "\n" + UnityRevision + "\n" + UseGitLfs + "\n" + UseVcc));
        internal string PinPath => Path.Combine(Engine.Data, "publishers", Hash(Encoding.UTF8.GetBytes(Slug.ToLowerInvariant())) + ".txt");
        public string Fingerprint => publicKey == null ? null : Hash(Convert.FromBase64String(publicKey));
        public static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        static void Require(bool ok, string field)
        {
            if (!ok) throw new InvalidDataException("設定を確認してください　" + field);
        }
        static bool Match(string s, string expression) =>
            Regex.IsMatch(s ?? "", @"\A(?:" + expression + @")\z", RegexOptions.CultureInvariant);
        static bool Plain(string text, int limit) => text != null && text.Length <= limit &&
            !Regex.IsMatch(text, @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]");
        public void Validate()
        {
            Require(FormatVersion == 1, "対応形式はバージョン 1 です。");
            Require(Plain(ProjectName, 64) && !string.IsNullOrWhiteSpace(ProjectName), "プロジェクト名（1～64 文字）");
            Require(GitHub != null && Engine.Username(GitHub.Owner), "GitHub の所有者名");
            string repo = GitHub.Repository;
            Require(Match(repo, @"[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,99}") &&
                !repo.Contains("..") && !repo.EndsWith(".") && !repo.EndsWith(".git",StringComparison.OrdinalIgnoreCase) &&
                !Regex.IsMatch(repo, @"^(?:CON|NUL|PRN|AUX|COM[0-9]|LPT[0-9])(?:\.|$)",RegexOptions.IgnoreCase), "リポジトリ名（URL と .git は不要）");
            string branch = GitHub.Branch;
            Require(!string.IsNullOrEmpty(branch) && branch.Length <= 120 && !branch.Contains("..") && branch != "HEAD" &&
                branch.Split('/').All(p => Match(p, @"[A-Za-z0-9_][A-Za-z0-9_.-]*") &&
                    !p.EndsWith(".") && !p.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)), "ブランチ名");
            Require(Match(UnityVersion, @"[1-9][0-9]{0,3}\.[0-9]{1,3}\.[0-9]{1,4}[abfp][0-9]{1,3}"), "Unity のバージョン");
            Require(UnityRevision == "" || Match(UnityRevision, "[0-9a-fA-F]{12}"), "Unity のリビジョン（12 桁の英数字）");
            Require(Plain(Message, 250), "案内文（改行なし・250 文字以内）");
            Require((signature == null) == (publicKey == null), "署名と公開鍵の組み合わせが不正です。");
        }

        // Read only the fixed schema. No type hints, custom paths, executable actions or extension data.
        static Dictionary<string,XElement> Fields(XElement element, params string[] allowed)
        {
            Require((string)element.Attribute("type") == "object" && element.Attributes().Count() == 1, "オブジェクト形式");
            var found = new Dictionary<string,XElement>(StringComparer.Ordinal);
            foreach (var field in element.Elements()) {
                string name = field.Name.LocalName;
                Require(field.Name.Namespace == XNamespace.None && allowed.Contains(name) && !found.ContainsKey(name),
                    "未対応または重複する項目があります。");
                found.Add(name, field);
            }
            return found;
        }
        static string Read(Dictionary<string,XElement> map, string key, string type = "string", string fallback = null)
        {
            if (!map.TryGetValue(key, out var node)) { Require(fallback != null, key); return fallback; }
            Require(!node.HasElements && node.Attributes().Count() == 1 && (string)node.Attribute("type") == type, key);
            if (type == "boolean") Require(node.Value == "true" || node.Value == "false",key);
            return node.Value;
        }
        public static Project Parse(byte[] bytes)
        {
            Require(bytes != null && bytes.Length > 0 && bytes.Length <= MaxBytes, "ファイルは 16 KB 以内です。");
            var input = new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
            var quotas = new XmlDictionaryReaderQuotas { MaxDepth=5, MaxStringContentLength=2048, MaxNameTableCharCount=2048 };
            XElement root;
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(input), quotas))
                root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root;
            var fields = Fields(root, "formatVersion","projectName","github","unityVersion","unityRevision",
                "useGitLfs","useVcc","message","publicKey","signature");
            Require(Read(fields,"formatVersion","number")=="1" && fields.ContainsKey("github"), "formatVersion / github");
            var git = Fields(fields["github"], "owner","repository","branch");
            var p = new Project {
                ProjectName=Read(fields,"projectName"),
                GitHub=new Target { Owner=Read(git,"owner"), Repository=Read(git,"repository"), Branch=Read(git,"branch") },
                UnityVersion=Read(fields,"unityVersion"), UnityRevision=Read(fields,"unityRevision",fallback:""),
                UseGitLfs=Read(fields,"useGitLfs","boolean")=="true", UseVcc=Read(fields,"useVcc","boolean")=="true",
                Message=Read(fields,"message",fallback:""),
                publicKey=fields.ContainsKey("publicKey") ? Read(fields,"publicKey") : null,
                signature=fields.ContainsKey("signature") ? Read(fields,"signature") : null
            };
            p.Validate();
            p.Verify();
            return p;
        }

        public static Project Load(string path)
        {
            Require(string.Equals(Path.GetExtension(path),".vrcsetup",StringComparison.OrdinalIgnoreCase), ".vrcsetup を選んでください。");
            using (var file = File.OpenRead(path)) {
                Require(file.Length <= MaxBytes, "16 KB を超えています。");
                using (var reader = new BinaryReader(file)) return Parse(reader.ReadBytes(MaxBytes));
            }
        }
        byte[] Encode()
        {
            using (var data = new MemoryStream()) {
                new DataContractJsonSerializer(typeof(Project)).WriteObject(data, this);
                return data.ToArray();
            }
        }
        public byte[] Export()
        {
            Validate(); Verify();
            return Encode();
        }

        // This key is for configuration provenance only. It never changes any Windows trust store.
        public void SignLocal()
        {
            var provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;
            using (var key = CngKey.Exists(KeyName, provider)
                ? CngKey.Open(KeyName, provider)
                : CngKey.Create(CngAlgorithm.Rsa, KeyName, new CngKeyCreationParameters {
                    Provider = provider, KeyUsage = CngKeyUsages.Signing, ExportPolicy = CngExportPolicies.None,
                    Parameters = { new CngProperty("Length", BitConverter.GetBytes(3072), CngPropertyOptions.None) }
                }))
            using (var rsa = new RSACng(key)) Sign(rsa);
        }
        byte[] Payload()
        {
            var copy = (Project)MemberwiseClone();
            copy.signature = null;
            return copy.Encode();
        }
        internal void Sign(RSA rsa)
        {
            Validate();
            var key = rsa.ExportParameters(false);
            Require(key.Modulus.Length == 384 && key.Exponent.SequenceEqual(new byte[] { 1,0,1 }), "RSA-3072 公開鍵");
            publicKey = Convert.ToBase64String(key.Modulus);
            signature = Convert.ToBase64String(rsa.SignData(Payload(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            Verify();
        }
        void Verify()
        {
            if (signature == null) return;
            Require(Match(publicKey,"[a-zA-Z0-9+/]{512}") && Match(signature,"[a-zA-Z0-9+/]{512}"), "署名の形式が不正です。");
            using (var rsa = new RSACng()) {
                rsa.ImportParameters(new RSAParameters { Modulus=Convert.FromBase64String(publicKey), Exponent=new byte[] { 1,0,1 } });
                Require(rsa.VerifyData(Payload(), Convert.FromBase64String(signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                    "署名の検証に失敗しました。作成者から再取得してください。");
            }
        }
        public bool CheckPin()
        {
            Validate(); Verify();
            if (!File.Exists(PinPath)) return false;
            Require(Fingerprint != null && File.ReadAllText(PinPath) == Fingerprint,
                "以前に確認した署名鍵と一致しません。管理者に確認してください。");
            return true;
        }
        public void Accept()
        {
            if (CheckPin() || Fingerprint == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(PinPath));
            string temp = PinPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp,Fingerprint,Encoding.ASCII);
                File.Move(temp,PinPath);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
