using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace JunctionMarkings
{
    /// <summary>
    /// Interface localization following the CS2-TrafficToolbox architecture.
    /// Source strings are the Simplified Chinese text written in code/UI; every other language is an
    /// embedded JSON table (lang/*.json) mapping source text (including {0}/{1} templates) to its
    /// translation. Built-in tables cover all 12 CS2 game languages; players can also drop
    /// &lt;locale&gt;.json into ModsSettings/JunctionMarkings/lang/ to override or add any language.
    /// </summary>
    internal static class L
    {
        private static readonly Dictionary<string, Dictionary<string, string>> s_BuiltIn =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        private static Dictionary<string, string> s_Active = new Dictionary<string, string>();
        private static Dictionary<string, string> s_English = new Dictionary<string, string>();
        private static string s_Loaded;

        internal static string Folder;
        internal static int Revision;
        internal static string Locale { get; private set; } = "zh-HANS";

        internal static string GameLocale() =>
            Game.SceneFlow.GameManager.instance?.localizationManager?.activeLocaleId ?? "en-US";

        internal static bool IsSource(string locale)
        {
            string id = (locale ?? "").ToLowerInvariant();
            return id == "zh-hans" || id == "zh-cn" || id == "zh-sg";
        }

        private static Dictionary<string, string> Embedded(string locale)
        {
            if (string.IsNullOrEmpty(locale))
                return new Dictionary<string, string>();
            if (s_BuiltIn.TryGetValue(locale, out var table))
                return table;
            table = new Dictionary<string, string>();
            try
            {
                using (var stream = typeof(L).Assembly.GetManifestResourceStream("lang-" + locale))
                {
                    if (stream != null)
                    {
                        using (var reader = new StreamReader(stream))
                        {
                            table = JsonConvert.DeserializeObject<Dictionary<string, string>>(reader.ReadToEnd()) ?? table;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Mod.Log.Warn("内置语言表读取失败 " + locale + "：" + ex.Message);
            }
            s_BuiltIn[locale] = table;
            return table;
        }

        private static Dictionary<string, string> PlayerFile(string locale)
        {
            if (string.IsNullOrEmpty(Folder) || string.IsNullOrEmpty(locale))
                return null;
            try
            {
                string path = Path.Combine(Folder, locale + ".json");
                if (!File.Exists(path))
                    return null;
                return JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Mod.Log.Warn("语言文件读取失败 " + locale + "：" + ex.Message);
                return null;
            }
        }

        private static string Builtin(string locale)
        {
            string id = (locale ?? "").ToLowerInvariant();
            if (id == "zh-hant" || id == "zh-tw" || id == "zh-hk" || id == "zh-mo") return "zh-HANT";
            if (id.StartsWith("en")) return "en-US";
            if (id.StartsWith("ja")) return "ja-JP";
            if (id.StartsWith("ko")) return "ko-KR";
            if (id.StartsWith("de")) return "de-DE";
            if (id.StartsWith("fr")) return "fr-FR";
            if (id.StartsWith("es")) return "es-ES";
            if (id.StartsWith("it")) return "it-IT";
            if (id.StartsWith("pt")) return "pt-BR";
            if (id.StartsWith("pl")) return "pl-PL";
            if (id.StartsWith("ru")) return "ru-RU";
            return locale;
        }

        /// <summary>
        /// Merged translation table for a locale: English base, then built-in table for that locale,
        /// then optional player override file.
        /// </summary>
        internal static Dictionary<string, string> TableFor(string locale)
        {
            var table = new Dictionary<string, string>(Embedded("en-US"));
            string builtin = Builtin(locale);
            if (!string.Equals(builtin, "en-US", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var p in Embedded(builtin))
                    if (!string.IsNullOrEmpty(p.Value))
                        table[p.Key] = p.Value;
            }
            var file = PlayerFile(locale);
            if (file != null)
            {
                foreach (var p in file)
                    if (!string.IsNullOrEmpty(p.Value))
                        table[p.Key] = p.Value;
            }
            return table;
        }

        /// <summary>
        /// Called every UI update frame; reloads immediately when the game language changes.
        /// </summary>
        internal static bool Refresh(bool force = false)
        {
            string locale = GameLocale();
            if (!force && locale == s_Loaded)
                return false;
            s_Loaded = locale;
            Locale = locale;
            s_English = TableFor("en-US");
            s_Active = IsSource(locale)
                ? (PlayerFile(locale) ?? new Dictionary<string, string>())
                : TableFor(locale);
            Revision++;
            return true;
        }

        internal static string T(string source)
        {
            if (string.IsNullOrEmpty(source))
                return source;
            if (s_Loaded == null)
                Refresh();
            if (s_Active.TryGetValue(source, out var text) && !string.IsNullOrEmpty(text))
                return text;
            if (IsSource(Locale))
                return source;
            if (s_English.TryGetValue(source, out var en) && !string.IsNullOrEmpty(en))
                return en;
            return source;
        }

        internal static string F(string source, params object[] args)
        {
            try { return string.Format(T(source), args); }
            catch (FormatException) { return string.Format(source, args); }
        }

        /// <summary>
        /// Serialized locale &amp; string table pushed to the React UI via ValueBinding.
        /// </summary>
        internal static string UiJson() => JsonConvert.SerializeObject(new { Locale, Table = s_Active });

        /// <summary>
        /// Export a player translation template containing every source key with its English text.
        /// </summary>
        internal static string ExportTemplate()
        {
            if (string.IsNullOrEmpty(Folder))
                return null;
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, "template.json");
            var sorted = new SortedDictionary<string, string>(Embedded("en-US"), StringComparer.Ordinal);
            File.WriteAllText(path, JsonConvert.SerializeObject(sorted, Formatting.Indented));
            File.WriteAllText(Path.Combine(Folder, "README.txt"),
                "Translate Traffic Marking Painter / 交通标线画家\r\n\r\n" +
                "1. Copy template.json and rename it to your game language id, e.g. en-US.json, ja-JP.json, ko-KR.json, de-DE.json.\r\n" +
                "2. Keep every key (the left side). Replace each value (the right side) with your translation.\r\n" +
                "   Keep {0}, {1} ... placeholders. Leave a value empty to fall back to English.\r\n" +
                "3. Restart the game or switch the game language once. Your file overrides the built-in text.\r\n");
            return path;
        }

        internal static void OpenFolder()
        {
            if (string.IsNullOrEmpty(Folder))
                return;
            try
            {
                Directory.CreateDirectory(Folder);
                System.Diagnostics.Process.Start(Folder);
            }
            catch (Exception ex)
            {
                Mod.Log.Warn("打开语言文件夹失败：" + ex.Message);
            }
        }
    }
}
