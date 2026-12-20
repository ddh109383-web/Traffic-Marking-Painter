using System.IO;
using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Colossal.UI;
using Game;
using Game.Modding;
using Game.SceneFlow;
using UnityEngine;

namespace JunctionMarkings
{
    public sealed class Mod : IMod
    {
        // Internal id kept as "JunctionMarkings" for 100% compatibility with existing ModsData saves & UI bindings.
        public const string kModName = "JunctionMarkings";
        public const string kDisplayName = "Traffic Marking Painter";
        public const string kDisplayNameZh = "交通标线画家";
        public const string kVersion = "0.4.0";

        public static readonly ILog Log = LogManager.GetLogger($"{kModName}.{nameof(Mod)}").SetShowsErrorsInUI(false);
        internal static string ModDirectory { get; private set; }
        internal static Setting Settings { get; private set; }

        public void OnLoad(UpdateSystem updateSystem)
        {
            Log.Info($"{kDisplayName} ({kDisplayNameZh} / {kModName}) {kVersion} loading");

            if (GameManager.instance.modManager.TryGetExecutableAsset(this, out ExecutableAsset asset))
            {
                ModDirectory = Path.GetDirectoryName(asset.path);
            }
            else
            {
                var fallbackAsset = AssetDatabase.global.GetAsset<ExecutableAsset>(
                    SearchFilter<ExecutableAsset>.ByCondition(
                        a => a.definition != null && a.definition.FullName == typeof(Mod).Assembly.FullName, false));
                ModDirectory = fallbackAsset != null
                    ? Path.GetDirectoryName(fallbackAsset.GetMeta().path)
                    : Path.GetDirectoryName(typeof(Mod).Assembly.Location);
            }

            if (!string.IsNullOrEmpty(ModDirectory))
                UIManager.defaultUISystem.AddHostLocation("junctionmarkings", ModDirectory, false);

            // Player translations live in ModsSettings so they survive mod updates.
            L.Folder = Path.Combine(Application.persistentDataPath, "ModsSettings", kModName, "lang");
            Settings = new Setting(this);
            Settings.RegisterInOptionsUI();
            var localization = GameManager.instance?.localizationManager;
            if (localization != null)
            {
                foreach (string id in localization.GetSupportedLocales())
                    localization.AddSource(id, new SettingLocale(Settings, id));
            }
            AssetDatabase.global.LoadSettings(kModName, Settings, new Setting(this));
            L.Refresh(true);

            // Render & state hub
            updateSystem.UpdateAt<JunctionRenderSystem>(SystemUpdatePhase.MainLoop);

            // External save/load (writes only to ModsData/JunctionMarkings/Saves; never pollutes CS2 save file)
            updateSystem.UpdateAt<ExternalSaveSystem>(SystemUpdatePhase.MainLoop);
            updateSystem.UpdateBefore<SaveStripSystem, Game.Serialization.BeginPrefabSerializationSystem>(SystemUpdatePhase.Serialize);
            updateSystem.UpdateAfter<SaveRestoreSystem, Game.Serialization.WriteSystem>(SystemUpdatePhase.Serialize);

            // Vanilla junction/roundabout marking clearing (Modification4B + late re-tag at end of ModificationEnd for Anarchy/Move It)
            updateSystem.UpdateAfter<VanillaClearSystem>(SystemUpdatePhase.Modification4B);
            updateSystem.UpdateAfter<VanillaClearLateSystem>(SystemUpdatePhase.ModificationEnd);
            updateSystem.UpdateAfter<RoadWatchSystem>(SystemUpdatePhase.ModificationEnd);
            updateSystem.UpdateAt<VanillaRoadRefreshSystem>(SystemUpdatePhase.Modification1);

            // Interactive tool & UI
            updateSystem.UpdateAt<JunctionMarkingTool>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<JunctionMarkingUISystem>(SystemUpdatePhase.UIUpdate);
        }

        public void OnDispose()
        {
            Log.Info($"{kDisplayName} ({kModName}) disposing");
            Settings?.UnregisterInOptionsUI();
            if (!string.IsNullOrEmpty(ModDirectory))
                UIManager.defaultUISystem?.RemoveHostLocation("junctionmarkings", ModDirectory);
            MarkingMaterials.DisposeAll();
        }
    }
}
