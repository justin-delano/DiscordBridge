using System;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace DiscordBridge
{
    /// <summary>
    /// The account's language as Discord stores it and renders in: PreloadedUserSettings field 12 (localization) → 1 (StringValue locale),
    /// read from Local Storage `UserSettingsProtoStore-Cache` like <see cref="GuildFolders"/> (read-only, no UI). "en-US", "fr", "zh-CN"…,
    /// the names of the packs. `%AppData%\discord\settings.json` holds no `locale` key on current installs.
    /// </summary>
    internal static class UserLocale
    {
        /// <summary>The stored locale, null when the store or the field is absent or unreadable.</summary>
        public static string Read(string dir)
        {
            try { return Parse(LocalStorage.Read(dir, "https://discord.com", "UserSettingsProtoStore-Cache")); }
            catch (Exception) { return null; }
        }

        public static string Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                var b64 = (string)JObject.Parse(json)["_state"]?["1"]?["proto"]; if (string.IsNullOrEmpty(b64)) return null;
                return FromSettings(Convert.FromBase64String(b64));
            }
            catch (Exception e) when (e is FormatException || e is Newtonsoft.Json.JsonException || e is ArgumentOutOfRangeException || e is IndexOutOfRangeException) { return null; }
        }

        internal static string FromSettings(byte[] settings)
        {
            var localization = GuildFolders.Fields(settings).Where(f => f.No == 12 && f.Bytes != null).Select(f => f.Bytes).LastOrDefault(); if (localization == null) return null;
            var locale = GuildFolders.Fields(localization).Where(f => f.No == 1 && f.Bytes != null).Select(f => f.Bytes).LastOrDefault(); if (locale == null) return null;
            var s = GuildFolders.Fields(locale).Where(f => f.No == 1 && f.Bytes != null).Select(f => Encoding.UTF8.GetString(f.Bytes)).LastOrDefault();
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }
    }
}
