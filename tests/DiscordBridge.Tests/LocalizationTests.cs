using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;
using Xunit.Abstractions;

namespace DiscordBridge.Tests
{
    /// <summary>
    /// Localization\en_US.xaml must hold every key the plugin asks for: Playnite shows "&lt;!key!&gt;" for a missing one and nothing else
    /// guards against it. The generated language files must be string-only ResourceDictionaries of known keys under Playnite's own
    /// language ids, or Playnite logs "Failed to parse localization file" and skips them.
    /// </summary>
    public class LocalizationTests
    {
        private readonly ITestOutputHelper _out;
        public LocalizationTests(ITestOutputHelper o) { _out = o; }

        // source/Playnite/Localization/*.xaml at 10.63 (LocSource.xaml is English)
        private static readonly HashSet<string> PlayniteLanguages = new HashSet<string>
        {
            "en_US", "ar_SA", "bg_BG", "ca_ES", "cs_CZ", "da_DK", "de_DE", "el_GR", "es_ES", "et_EE", "fa_IR", "fi_FI", "fr_FR", "gl_ES", "he_IL", "hr_HR", "hu_HU",
            "id_ID", "it_IT", "ja_JP", "ko_KR", "lt_LT", "mr_IN", "nl_NL", "no_NO", "pl_PL", "pt_BR", "pt_PT", "ro_RO", "ru_RU", "sk_SK", "sr_SP", "sv_SE", "tr_TR", "uk_UA", "vi_VN", "zh_CN", "zh_TW",
        };

        private static string RepoRoot()
        {
            for (var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "DiscordBridge.sln"))) return d.FullName;
            return null;
        }

        [Fact]
        public void Catalog_text_resolves_through_the_test_provider()
        {
            Assert.True(File.Exists(EnglishResources.EnUs), "en_US.xaml not copied next to the tests");
            Assert.Equal("Mute", ElementCatalog.Find("Mute").Text);
            var vm = new BridgeViewModel(null, null, null, null);
            Assert.Equal("Mute", vm.MuteLabel); Assert.Equal("Undeafen", ResourceProviderText("LOCDiscordBridge_DeafenOff")); Assert.Equal("Share screen", vm.ShareLabel);   // toggle faces name the next action
            Assert.Equal("Start Voice Call", ElementCatalog.Find("Call").LongText);
            Assert.StartsWith("<!", ElementCatalog.Find("Refresh").LongText);     // no Discord phrase for it: the tooltip shows the Doc only
        }

        private static string ResourceProviderText(string key) => Playnite.SDK.ResourceProvider.GetString(key);

        [Fact]
        public void En_US_has_every_key_used_in_code()
        {
            var en = EnglishResources.Load(EnglishResources.EnUs);
            var used = new HashSet<string>();
            foreach (var e in ElementCatalog.All.Where(x => x.Kind == ElementCatalog.Kind.Button)) used.Add(e.Key);
            foreach (var e in ElementCatalog.All.Where(x => x.Kind == ElementCatalog.Kind.Toggle)) { used.Add(e.Key); used.Add(e.Key + "On"); used.Add(e.Key + "Off"); }
            var root = RepoRoot();
            Assert.True(root != null, "DiscordBridge.sln not found above the test directory");
            foreach (var f in Directory.GetFiles(Path.Combine(root, "DiscordBridge", "Themes"), "*.xaml"))   // the built-in view's captions
                foreach (Match m in Regex.Matches(File.ReadAllText(f), "(LOCDiscordBridge_[A-Za-z0-9_]*[A-Za-z0-9])")) used.Add(m.Groups[1].Value);
            foreach (var f in Directory.GetFiles(Path.Combine(root, "DiscordBridge", "Plugin"), "*.cs"))
                foreach (Match m in Regex.Matches(File.ReadAllText(f), "\"(LOCDiscordBridge_[A-Za-z0-9_]*[A-Za-z0-9])\"")) used.Add(m.Groups[1].Value);   // "…Noun_" prefixes end in '_' and are covered below
            // keys built from a prefix + name: F("LOCDiscordBridge_Noun_" + noun), S("…Settings_" + name)
            foreach (var noun in new[] { "Server", "Channel", "VoiceChannel", "Dm", "Friend", "Post", "Member", "Message", "Conversation", "InputDevice", "OutputDevice", "Camera", "Input", "Output" }) used.Add("LOCDiscordBridge_Noun_" + noun);
            var settings = File.ReadAllText(Path.Combine(root, "DiscordBridge", "Plugin", "DiscordBridgeSettings.cs"));
            foreach (Match m in Regex.Matches(settings, "(?:Text|Btn|Check|S)\\(\"([A-Za-z]+)\"")) used.Add("LOCDiscordBridge_Settings_" + m.Groups[1].Value);
            var missing = used.Where(k => !en.ContainsKey(k) || string.IsNullOrWhiteSpace(en[k])).OrderBy(k => k).ToList();
            Assert.True(missing.Count == 0, "missing from en_US.xaml: " + string.Join(", ", missing));
            _out.WriteLine(used.Count + " keys used, " + en.Count + " in en_US.xaml");
        }

        [Fact]
        public void Language_files_are_resource_dictionaries_of_known_keys()
        {
            var en = EnglishResources.Load(EnglishResources.EnUs);
            XNamespace pres = "http://schemas.microsoft.com/winfx/2006/xaml/presentation", sys = "clr-namespace:System;assembly=mscorlib", x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var files = Directory.GetFiles(EnglishResources.Dir, "*.xaml");
            Assert.True(files.Length > 1, "only en_US.xaml present; run tools/gen-localization-xaml.py");
            foreach (var f in files)
            {
                var code = Path.GetFileNameWithoutExtension(f);
                Assert.True(PlayniteLanguages.Contains(code), code + ".xaml is not a Playnite language id; it would never load");
                var doc = XDocument.Load(f);
                Assert.Equal(pres + "ResourceDictionary", doc.Root.Name);
                foreach (var e in doc.Root.Elements())
                {
                    Assert.Equal(sys + "String", e.Name);
                    var key = (string)e.Attribute(x + "Key");
                    Assert.True(key != null && en.ContainsKey(key), code + ": unknown key " + key);
                    Assert.False(string.IsNullOrWhiteSpace(e.Value), code + ": empty " + key);
                }
            }
            _out.WriteLine(files.Length + " language files");
        }
    }
}
