using System.Collections.Generic;
using Colossal;
using Colossal.IO.AssetDatabase;
using Game.Modding;
using Game.Settings;

namespace JunctionMarkings
{
    [FileLocation("ModsSettings/JunctionMarkings/JunctionMarkings")]
    public sealed class Setting : ModSetting
    {
        public const string Section = "Main";
        public const string LanguageGroup = "Language";

        public Setting(IMod mod) : base(mod) { }

        [SettingsUIButton, SettingsUISection(Section, LanguageGroup)]
        public bool ExportTranslation
        {
            set
            {
                string path = L.ExportTemplate();
                if (path != null)
                {
                    Mod.Log.Info("翻译模板已导出：" + path);
                    L.OpenFolder();
                }
            }
        }

        [SettingsUIButton, SettingsUISection(Section, LanguageGroup)]
        public bool OpenLanguageFolder
        {
            set
            {
                L.OpenFolder();
                L.Refresh(true);
            }
        }

        public override void SetDefaults() { }
    }

    /// <summary>
    /// Options UI localization for every game language, reusing the same tables as the in-game panel.
    /// </summary>
    internal sealed class SettingLocale : IDictionarySource
    {
        private readonly Setting m_Setting;
        private readonly string m_Locale;

        public SettingLocale(Setting setting, string locale)
        {
            m_Setting = setting;
            m_Locale = locale;
        }

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
        {
            var table = L.IsSource(m_Locale) ? new Dictionary<string, string>() : L.TableFor(m_Locale);
            string T(string source) => table.TryGetValue(source, out var text) && !string.IsNullOrEmpty(text) ? text : source;
            return new Dictionary<string, string>
            {
                { m_Setting.GetSettingsLocaleID(), T("交通标线画家") },
                { m_Setting.GetOptionTabLocaleID(Setting.Section), T("通用") },
                { m_Setting.GetOptionGroupLocaleID(Setting.LanguageGroup), T("语言") },
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.ExportTranslation)), T("导出翻译模板") },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.ExportTranslation)), T("把全部界面文字和英文原文写到语言文件夹的 template.json，照着翻译后另存为「语言代码.json」（如 ja-JP.json）即可。") },
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.OpenLanguageFolder)), T("打开语言文件夹") },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.OpenLanguageFolder)), T("放在这里的「语言代码.json」会覆盖或补充内置文字；没翻译的条目显示英文。") },
            };
        }

        public void Unload() { }
    }
}
