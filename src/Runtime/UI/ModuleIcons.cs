using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.UI;
using PavonisInteractive.TerraInvicta.UI.Canvas_Prefabs.FleetsScreen;
using PavonisInteractive.TerraInvicta.SpaceCombat.UI;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace CarrierOperations.Runtime.UI
{
    public static class ModuleIcons
    {
        private sealed class IconAsset
        {
            public Texture2D Texture;
            public Sprite Sprite;
        }

        private sealed class ImageRestore
        {
            public Sprite Original;
            public Sprite Replacement;
        }

        private static readonly Dictionary<string, IconAsset> Cache =
            new Dictionary<string, IconAsset>(StringComparer.Ordinal);
        private static readonly HashSet<string> Failed =
            new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<Image, ImageRestore> Replacements =
            new Dictionary<Image, ImageRestore>();
        private static readonly Dictionary<Image, TextMeshProUGUI> GradeBadges =
            new Dictionary<Image, TextMeshProUGUI>();
        private static string iconDirectory;
        private static bool initialized;
        private static int assignments;

        // Call once from Main.Load with Path.Combine(modEntry.Path, "Icons").
        // This stores a path; PNG decoding happens only when a supported module is shown.
        public static void Initialize(string directory)
        {
            if (String.IsNullOrEmpty(directory))
                throw new ArgumentException("An icon directory is required.", "directory");
            string absolute = Path.GetFullPath(directory);
            if (initialized && String.Equals(absolute, iconDirectory, StringComparison.OrdinalIgnoreCase))
                return;
            Shutdown();
            iconDirectory = absolute;
            initialized = true;
            Application.quitting += Shutdown;
        }

        // Call when unloading the mod after UI callbacks have been unpatched.
        // Existing Images regain their last original sprite before ours are destroyed.
        public static void Shutdown()
        {
            Application.quitting -= Shutdown;
            foreach (TextMeshProUGUI badge in GradeBadges.Values)
                if (badge != null) UnityEngine.Object.Destroy(badge.gameObject);
            GradeBadges.Clear();
            foreach (KeyValuePair<Image, ImageRestore> item in Replacements)
            {
                Image image = item.Key;
                if (image != null && image.sprite == item.Value.Replacement)
                    image.sprite = item.Value.Original;
            }
            Replacements.Clear();
            foreach (IconAsset asset in Cache.Values)
            {
                if (asset.Sprite != null) UnityEngine.Object.Destroy(asset.Sprite);
                if (asset.Texture != null) UnityEngine.Object.Destroy(asset.Texture);
            }
            Cache.Clear();
            Failed.Clear();
            iconDirectory = null;
            initialized = false;
            assignments = 0;
        }

        internal static void Apply(TIShipPartTemplate part, Image image)
        {
            Apply(part == null ? null : part.dataName, image);
        }

        internal static void Apply(TIHabModuleTemplate part, Image image)
        {
            Apply(part == null ? null : part.dataName, image);
        }

        private static void Apply(string dataName, Image image)
        {
            UpdateGradeBadge(dataName, image);
            ApplyIcon(FilenameFor(dataName), image);
        }

        // Physical facilities in the habitat layout are separate from the teal
        // catalog badges. Native cells retain their tier scale, rotation and connectors.
        internal static void ApplyLayout(TIHabModuleTemplate part, Image image)
        {
            HideGrade(image);
            ApplyIcon(LayoutFilenameFor(part == null ? null : part.dataName), image);
        }

        // Grid cells are reused for upgrades, construction and empty slots. Reset
        // before the native loader runs, including its early-return (blank) paths.
        internal static void RestoreLayout(Image image)
        {
            HideGrade(image);
            if (image == null) return;
            ImageRestore restore;
            if (!Replacements.TryGetValue(image, out restore)) return;
            if (image.sprite == restore.Replacement) image.sprite = restore.Original;
            Replacements.Remove(image);
        }

        private static void ApplyIcon(string filename, Image image)
        {
            if (!initialized || !CarrierOperations.Runtime.Main.Active || image == null)
                return;
            if (filename == null) return;
            IconAsset icon = GetOrLoad(filename);
            if (icon == null) return; // Keep the vanilla icon if the optional PNG is absent or invalid.

            ImageRestore restore;
            if (!Replacements.TryGetValue(image, out restore))
            {
                restore = new ImageRestore();
                restore.Original = image.sprite;
                Replacements.Add(image, restore);
            }
            else if (image.sprite != restore.Replacement)
            {
                // UI objects are recycled for other modules; remember their current fallback.
                restore.Original = image.sprite;
            }
            restore.Replacement = icon.Sprite;
            image.sprite = icon.Sprite;
            // Leave Image size, alpha, material, raycast and native aspect behavior intact.
            assignments++;
            if (assignments % 64 == 0) PruneDestroyedImages();
        }

        // A UI label preserves the original artwork and native scaling at every
        // icon size. It is independent of weapon mode and module corner icons.
        internal static void HideGrade(Image image)
        {
            TextMeshProUGUI badge;
            if (image != null && GradeBadges.TryGetValue(image, out badge) && badge != null)
                badge.gameObject.SetActive(false);
        }

        private static void UpdateGradeBadge(string dataName, Image image)
        {
            if (image == null) return;
            int grade = 0;
            if (!String.IsNullOrEmpty(dataName) &&
                (dataName.StartsWith("CO_HangarT", StringComparison.Ordinal) ||
                 dataName.StartsWith("CO_OrbitalAirbaseT", StringComparison.Ordinal) ||
                 dataName.StartsWith("CO_SurfaceAirbaseT", StringComparison.Ordinal)))
                Int32.TryParse(dataName.Substring(dataName.Length - 1), out grade);
            bool show = initialized && Main.Active && grade >= 1 && grade <= 4;
            TextMeshProUGUI badge;
            if (!GradeBadges.TryGetValue(image, out badge) || badge == null)
            {
                if (!show) return;
                GameObject obj = new GameObject("CO_AviationGrade", typeof(RectTransform));
                obj.hideFlags = HideFlags.DontSave;
                obj.transform.SetParent(image.transform, false);
                badge = obj.AddComponent<TextMeshProUGUI>();
                AviationGradeVisibility visibility = obj.AddComponent<AviationGradeVisibility>();
                visibility.Owner = image;
                visibility.Label = badge;
                badge.raycastTarget = false;
                badge.alignment = TextAlignmentOptions.BottomRight;
                badge.fontStyle = FontStyles.Bold;
                badge.color = new Color(0.90f, 0.99f, 1f, 1f);
                badge.enableAutoSizing = true;
                badge.fontSizeMin = 6f;
                badge.fontSizeMax = 64f;
                badge.textWrappingMode = TextWrappingModes.NoWrap;
                RectTransform rect = badge.rectTransform;
                rect.anchorMin = new Vector2(0.54f, 0.015f);
                rect.anchorMax = new Vector2(0.96f, 0.27f);
                rect.offsetMin = Vector2.zero;
                rect.offsetMax = Vector2.zero;
                GradeBadges[image] = badge;
            }
            badge.gameObject.SetActive(show);
            if (show)
            {
                badge.enabled = image.enabled;
                badge.font = Loc.CurrentBodyFont;
                badge.text = new string('I', grade);
                if (grade == 4) badge.text = "IV";
                badge.transform.SetAsLastSibling();
            }
        }

        private static string FilenameFor(string dataName)
        {
            switch (dataName)
            {
                case "CO_Fighter40mmNoseAutocannon":
                    return "co_fighter_nose_autocannon.png";
                case "CO_HangarT1":
                case "CO_HangarT2":
                case "CO_HangarT3":
                case "CO_HangarT4":
                case "CO_HangarServiceT1":
                case "CO_HangarServiceT2":
                case "CO_HangarServiceT3":
                case "CO_HangarServiceT4":
                    return "co_hangar.png";
                case "CO_AviationCommandBridge":
                    return "co_aviation_command.png";
                case "CO_SurfaceAirbaseT1":
                case "CO_SurfaceAirbaseT2":
                case "CO_SurfaceAirbaseT3":
                case "CO_OrbitalAirbaseT1":
                case "CO_OrbitalAirbaseT2":
                case "CO_OrbitalAirbaseT3":
                    return "co_orbital_airbase.png";
                default:
                    return null;
            }
        }

        private static string LayoutFilenameFor(string dataName)
        {
            switch (dataName)
            {
                case "CO_OrbitalAirbaseT1": return "co_orbital_airbase_layout_1.png";
                case "CO_OrbitalAirbaseT2": return "co_orbital_airbase_layout_2.png";
                case "CO_OrbitalAirbaseT3": return "co_orbital_airbase_layout_3.png";
                case "CO_SurfaceAirbaseT1": return "co_surface_airbase_layout_1.png";
                case "CO_SurfaceAirbaseT2": return "co_surface_airbase_layout_2.png";
                case "CO_SurfaceAirbaseT3": return "co_surface_airbase_layout_3.png";
                default: return null;
            }
        }

        private static IconAsset GetOrLoad(string filename)
        {
            IconAsset cached;
            if (Cache.TryGetValue(filename, out cached)) return cached;
            if (Failed.Contains(filename)) return null;
            Texture2D texture = null;
            Sprite sprite = null;
            try
            {
                string path = Path.Combine(iconDirectory, filename);
                FileInfo file = new FileInfo(path);
                if (!file.Exists || file.Length < 33 || file.Length > 32 * 1024 * 1024)
                    throw new InvalidDataException("PNG is missing or has an invalid size: " + path);
                byte[] bytes = File.ReadAllBytes(path);
                int width;
                int height;
                ReadPngDimensions(bytes, out width, out height);
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                texture.name = "CO_IconTexture_" + Path.GetFileNameWithoutExtension(filename);
                texture.hideFlags = HideFlags.DontSave;
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Bilinear;
                texture.anisoLevel = 0;
                if (!ImageConversion.LoadImage(texture, bytes, true))
                    throw new InvalidDataException("Unity could not decode PNG: " + path);
                if (texture.width != width || texture.height != height)
                    throw new InvalidDataException("Decoded PNG size differs from its header.");

                // Ship part icons use a 256 logical rect; station facility icons use 512.
                // High-resolution art keeps the original logical size and center pivot.
                int logicalSize = filename == "co_orbital_airbase.png" ||
                    filename.StartsWith("co_orbital_airbase_layout_", StringComparison.Ordinal) ||
                    filename.StartsWith("co_surface_airbase_layout_", StringComparison.Ordinal) ? 512 : 256;
                float pixelsPerUnit = 100f * width / logicalSize;
                sprite = Sprite.Create(texture, new Rect(0, 0, width, height),
                    new Vector2(0.5f, 0.5f), pixelsPerUnit, 0, SpriteMeshType.FullRect);
                sprite.name = "CO_Icon_" + Path.GetFileNameWithoutExtension(filename);
                sprite.hideFlags = HideFlags.DontSave;
                cached = new IconAsset { Texture = texture, Sprite = sprite };
                Cache.Add(filename, cached);
                CarrierOperations.Runtime.Main.Log("Loaded module icon " + filename + " (" +
                    width + "x" + height + ", logical " + logicalSize + "x" + logicalSize + ").");
                return cached;
            }
            catch (Exception error)
            {
                if (sprite != null) UnityEngine.Object.Destroy(sprite);
                if (texture != null) UnityEngine.Object.Destroy(texture);
                Failed.Add(filename);
                CarrierOperations.Runtime.Main.Log("Optional module icon unavailable; using the original: " +
                    filename + ". " + error.Message);
                return null;
            }
        }

        private static void ReadPngDimensions(byte[] bytes, out int width, out int height)
        {
            byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
            if (bytes.Length < 33) throw new InvalidDataException("PNG header is incomplete.");
            for (int i = 0; i < signature.Length; i++)
                if (bytes[i] != signature[i]) throw new InvalidDataException("Expected a PNG file.");
            if (bytes[12] != 73 || bytes[13] != 72 || bytes[14] != 68 || bytes[15] != 82)
                throw new InvalidDataException("PNG IHDR is missing.");
            uint w = ReadUInt32(bytes, 16);
            uint h = ReadUInt32(bytes, 20);
            if (w != h || w < 256 || w > 2048)
                throw new InvalidDataException("Module icons must be square, from 256 to 2048 pixels.");
            // New artwork is exported with a real alpha channel, not a painted checkerboard.
            if (bytes[25] != 4 && bytes[25] != 6)
                throw new InvalidDataException("Module icons must have a PNG alpha channel.");
            width = (int)w;
            height = (int)h;
        }

        private static uint ReadUInt32(byte[] bytes, int offset)
        {
            return ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16) |
                ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];
        }

        private static void PruneDestroyedImages()
        {
            List<Image> dead = new List<Image>();
            foreach (Image image in Replacements.Keys)
                if (image == null) dead.Add(image);
            foreach (Image image in dead) Replacements.Remove(image);
            dead.Clear();
            foreach (Image image in GradeBadges.Keys)
                if (image == null) dead.Add(image);
            foreach (Image image in dead) GradeBadges.Remove(image);
        }
    }

    // Native blocked/disabled slots can hide only the Image component rather
    // than its GameObject. A child label must follow that visibility too.
    internal sealed class AviationGradeVisibility : MonoBehaviour
    {
        internal Image Owner;
        internal TMP_Text Label;
        private void LateUpdate()
        {
            if (Label != null)
            {
                Label.enabled = Owner != null && Owner.enabled;
                if (Owner != null) Label.alpha = Owner.color.a;
            }
        }
    }

    // Installed-game UI paths call AssetLoader.LoadAssetForImageAssignment.
    // Patching their outputs preserves that loader's original cache and fallback resources.
    // No original template iconResource or global AssetBundle lookup is changed.
    [HarmonyPatch(typeof(ShipModuleListItem), "UpdateItem")]
    internal static class CarrierModuleListIconPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ShipModuleListItem __instance)
        {
            ModuleIcons.Apply(__instance.GetModuleTemplate(), __instance.moduleIcon);
        }
    }

    [HarmonyPatch(typeof(ShipModuleDragDestination), "SetImage")]
    internal static class CarrierModuleSlotIconPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ShipModuleDragDestination __instance, string iconPath, Image ___slotImage)
        {
            ModuleIcons.HideGrade(___slotImage);
            TIShipPartTemplate part = __instance.currentPart;
            if (part != null && String.Equals(iconPath, part.iconResource, StringComparison.Ordinal))
                ModuleIcons.Apply(part, ___slotImage);
        }
    }

    [HarmonyPatch(typeof(ShipDetailModuleListItemController), "UpdateListItem")]
    internal static class CarrierShipDetailIconPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ShipDetailModuleListItemController __instance, TIShipPartTemplate part)
        {
            ModuleIcons.Apply(part, __instance.moduleIcon);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "UpdateModuleDataPanel")]
    internal static class CarrierModulePanelIconPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(FleetsScreenController __instance, bool isSelected, TIShipPartTemplate partTemplate)
        {
            ModuleIcons.Apply(partTemplate,
                isSelected ? __instance.selectedModuleDataIcon : __instance.installedModuleDataIcon);
        }
    }

    [HarmonyPatch(typeof(ShipWeaponUIController), "Initialize")]
    internal static class CarrierCombatWeaponIconPatch
    {
        [HarmonyPostfix]
        private static void Postfix(ShipWeaponUIController __instance,
            PavonisInteractive.TerraInvicta.Ship.Weapon weapon)
        {
            if (weapon != null) ModuleIcons.Apply(weapon.weaponTemplate, __instance.weaponIcon);
        }
    }

    [HarmonyPatch(typeof(ShipWeaponUIController), "UpdateStatus", new Type[] { })]
    internal static class CarrierCombatWeaponStatusIconPatch
    {
        [HarmonyPostfix]
        private static void Postfix(ShipWeaponUIController __instance,
            PavonisInteractive.TerraInvicta.Ship.Weapon ___weapon, bool ____showingBollixed)
        {
            // The native blue/jammed placeholder must remain visible. Reapply
            // our icon only after native status has restored the normal image.
            if (____showingBollixed || ___weapon == null) return;
            ModuleIcons.Apply(___weapon.weaponTemplate, __instance.weaponIcon);
        }
    }

    [HarmonyPatch(typeof(HabModuleListItem), "UpdateItem")]
    internal static class CarrierAirbaseListIconPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(HabModuleListItem __instance, Image ___moduleIcon)
        {
            ModuleIcons.Apply(__instance.GetModuleTemplate(), ___moduleIcon);
        }
    }

    [HarmonyPatch(typeof(HabitatsScreenController), "UpdateModulePreviewText")]
    internal static class CarrierAirbasePreviewIconPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(HabitatsScreenController __instance, bool viewProspectiveModule,
            bool clear, int ___displayModuleSector, int ___displayModuleSlot)
        {
            ModuleIcons.HideGrade(__instance.moduleIcon);
            if (clear || __instance.moduleIcon == null || !__instance.moduleIcon.gameObject.activeSelf)
                return;
            TIHabModuleTemplate template = __instance.prospectiveModule;
            if (!viewProspectiveModule)
            {
                TIHabState hab = __instance.habToDisplay;
                if (hab == null || ___displayModuleSector < 0 || ___displayModuleSector >= hab.sectors.Count)
                    return;
                var modules = hab.sectors[___displayModuleSector].habModules;
                if (___displayModuleSlot < 0 || ___displayModuleSlot >= modules.Count) return;
                TIHabModuleState module = modules[___displayModuleSlot];
                template = module != null ? module.moduleTemplate : null;
            }
            ModuleIcons.Apply(template, __instance.moduleIcon);
        }
    }

    [HarmonyPatch(typeof(StationGridCell), "SetModule")]
    internal static class CarrierAirbaseGridIconPatch
    {
        [HarmonyPrefix]
        private static void Prefix(Image ___moduleImage)
        {
            ModuleIcons.RestoreLayout(___moduleImage);
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(string imageName, TIHabModuleState module, Image ___moduleImage)
        {
            ModuleIcons.HideGrade(___moduleImage);
            if (module == null || module.underConstruction || module.moduleTemplate == null) return;
            // Keep native construction and empty-cell images; replace only a finished facility.
            if (String.Equals(imageName, module.moduleTemplate.stationIconResource, StringComparison.Ordinal))
                ModuleIcons.ApplyLayout(module.moduleTemplate, ___moduleImage);
        }
    }

    [HarmonyPatch(typeof(BaseGridCell), "SetModule")]
    internal static class CarrierSurfaceAirbaseGridIconPatch
    {
        [HarmonyPrefix]
        private static void Prefix(Image ___moduleImage)
        {
            ModuleIcons.RestoreLayout(___moduleImage);
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(BaseGridCell __instance, string imageName,
            TIHabModuleState moduleState, Image ___moduleImage)
        {
            ModuleIcons.HideGrade(___moduleImage);
            if (__instance.connectionSectorOnly || moduleState == null ||
                moduleState.underConstruction || moduleState.moduleTemplate == null) return;
            if (String.Equals(imageName, moduleState.moduleTemplate.baseIconResource, StringComparison.Ordinal))
                ModuleIcons.ApplyLayout(moduleState.moduleTemplate, ___moduleImage);
        }
    }

    // This is only the displayed benefit category. Native AllowedModules,
    // project/tier checks, location rules and construction prices still run.
    [HarmonyPatch(typeof(HabitatsScreenController), "ModuleFilterConditionMet")]
    internal static class CarrierAirbaseDefenseCategoryPatch
    {
        [HarmonyPostfix]
        private static void Postfix(TIHabModuleTemplate module, HabitatsScreenController.AvailableModuleFilters moduleFilter,
            ref bool __result)
        {
            if (!CarrierOperations.Runtime.Main.Active || module == null ||
                moduleFilter != HabitatsScreenController.AvailableModuleFilters.SpaceCombat) return;
            if (module.dataName == "CO_OrbitalAirbaseT1" || module.dataName == "CO_OrbitalAirbaseT2" ||
                module.dataName == "CO_OrbitalAirbaseT3" || module.dataName == "CO_SurfaceAirbaseT1" ||
                module.dataName == "CO_SurfaceAirbaseT2" || module.dataName == "CO_SurfaceAirbaseT3") __result = true;
        }
    }
}
