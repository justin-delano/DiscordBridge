using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Playnite.SDK;

namespace System.Runtime.CompilerServices
{
    // net462 has no ModuleInitializerAttribute; the C# 9+ compiler only needs the type to exist by this name.
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    internal sealed class ModuleInitializerAttribute : Attribute { }
}

namespace DiscordBridge.Tests
{
    /// <summary>
    /// Outside Playnite nothing merges Localization\en_US.xaml, so ResourceProvider.GetString answers "&lt;!key!&gt;" for everything. Like
    /// PlayniteAchievements' test suite, install a provider over the SDK's internal SetGlobalProvider that serves en_US.xaml and keeps
    /// the SDK's not-found shape for unknown keys.
    /// </summary>
    internal static class EnglishResources
    {
        public static readonly string Dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Localization");
        public static readonly string EnUs = Path.Combine(Dir, "en_US.xaml");
        private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

        public static Dictionary<string, string> Load(string xaml) =>
            XDocument.Load(xaml).Root.Elements().ToDictionary(e => (string)e.Attribute(X + "Key"), e => e.Value);

        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void Install()
        {
            if (!File.Exists(EnUs)) return;                                   // the localization tests report that themselves
            var set = typeof(ResourceProvider).GetMethod("SetGlobalProvider", BindingFlags.Static | BindingFlags.NonPublic);
            if (set == null) throw new InvalidOperationException("PlayniteSDK.ResourceProvider.SetGlobalProvider is gone; the test provider needs another hook");
            set.Invoke(null, new object[] { new Provider(Load(EnUs)) });
        }

        private sealed class Provider : IResourceProvider
        {
            private readonly Dictionary<string, string> _strings;
            public Provider(Dictionary<string, string> strings) { _strings = strings; }
            public string GetString(string key) { string v; return _strings.TryGetValue(key, out v) ? v : "<!" + key + "!>"; }
            public object GetResource(string key) => GetString(key);
        }
    }
}
