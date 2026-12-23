using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using UnityEngine;

namespace CarrierOperations.Runtime.Models
{
    // This component belongs to a spawned model, never to an AssetBundle prefab.
    public sealed class CarrierMountRegistry : MonoBehaviour
    {
        public string HullName;
        // Unity serializes these lists when the game clones a ship for a UI view.
        // A Dictionary-only cache would be empty on that cloned component.
        public List<int> NoseSlotIndices = new List<int>();
        public List<int> HullSlotIndices = new List<int>();

        public int Resolve(int slot, Mount mount)
        {
            List<int> map;
            switch (mount)
            {
                case Mount.OneNose:
                case Mount.TwoNoseHoriz:
                case Mount.TwoNoseVert:
                case Mount.ThreeNoseAngle:
                case Mount.FourNose:
                    map = NoseSlotIndices;
                    break;
                case Mount.OneHull:
                case Mount.TwoHullHoriz:
                case Mount.TwoHullVert:
                case Mount.ThreeHullHoriz:
                case Mount.FourHull:
                    map = HullSlotIndices;
                    break;
                default:
                    throw new InvalidOperationException("Unsupported carrier mount type: " + mount);
            }
            int index = map.IndexOf(slot);
            if (index < 0)
                throw new InvalidOperationException(
                    "No independent weapon mount for " + HullName + " slot " + slot + " / " + mount);
            return index;
        }
    }

    internal static class CarrierModelAdapters
    {

        internal static bool IsOwned(TIShipHullTemplate hull)
        {
            return CarrierHullIdentity.IsCarrier(hull) || AircraftIdentity.Tier(hull) != 0;
        }

        internal static bool Uses(TIShipHullTemplate hull, string resource)
        {
            if (hull == null || hull.modelResource == null) return false;
            foreach (string item in hull.modelResource)
                if (String.Equals(item, resource, StringComparison.Ordinal)) return true;
            return false;
        }

        // One shipped, non-DLC appearance per hull keeps existing appearance-0
        // designs valid. Each aviation warship uses its tier's alternate model.
        internal static TIShipHullTemplate SourceCarrierHull(TIShipHullTemplate hull, out int appearance)
        {
            appearance = 0;
            if (hull == null) return null;
            string source;
            switch (hull.dataName)
            {
                case "CO_LightCarrier": source = "Battleship"; break;
                case "CO_LightAviationWarship": source = "Battleship"; appearance = 1; break;
                case "CO_FleetCarrier": source = "Dreadnought"; break;
                case "CO_AviationBattleship": source = "Dreadnought"; appearance = 1; break;
                case "CO_Supercarrier": source = "AlienMothership"; break;
                case "CO_AviationCapitalShip": source = "Titan"; appearance = 1; break;
                default: return null;
            }
            TIShipHullTemplate original = TemplateManager.Find<TIShipHullTemplate>(source);
            return original != null && original.modelResource != null &&
                original.modelResource.Length > appearance && Uses(hull, original.modelResource[appearance])
                ? original : null;
        }

        internal static void Prepare(ShipModelController model, TISpaceShipTemplate design)
        {
            if (design == null || !IsOwned(design.hullTemplate)) return;
            TIShipHullTemplate hull = design.hullTemplate;
            bool fighter = model is STOFighterController && Uses(hull, "ships/STOFighter");
            int appearance;
            bool carrier = (model is HumanShipController || model is AlienMothershipController) &&
                SourceCarrierHull(hull, out appearance) != null;
            if (!fighter && !carrier) return;

            CarrierMountRegistry existing = model.GetComponent<CarrierMountRegistry>();
            if (existing != null)
            {
                if (!String.Equals(existing.HullName, hull.dataName, StringComparison.Ordinal))
                    throw new InvalidOperationException("A carrier model instance cannot change hull type.");
                return;
            }
            if (!model.gameObject.scene.IsValid())
                throw new InvalidOperationException("Refusing to adapt an AssetBundle prefab asset.");

            List<int> noseSlots = FindSlots(hull, ShipModuleSlotType.NoseHardPoint);
            List<int> hullSlots = FindSlots(hull, ShipModuleSlotType.HullHardPoint);
            if (fighter && (noseSlots.Count != 1 || hullSlots.Count < 1 || hullSlots.Count > 3))
                throw new InvalidOperationException("Carrier fighter layout must have N1 and H1-H3.");
            if (carrier && (noseSlots.Count > 3 || hullSlots.Count < 2 || hullSlots.Count > 6))
                throw new InvalidOperationException("Carrier layouts require N0-N3 and H2-H6.");

            // Build all replacements before changing the working model's lists.
            GameObject container = new GameObject("CO_IndependentWeaponMounts");
            container.transform.SetParent(model.transform, false);
            container.SetActive(false);
            List<ShipWeaponVisController> nose;
            List<ShipWeaponVisController> dorsal;
            List<ShipWeaponVisController> ventral;
            try
            {
                nose = CloneMounts(model, model.noseWeaponControllers, noseSlots.Count, container, "Nose");
                dorsal = CloneMounts(model, model.dorsalHullWeaponControllers, hullSlots.Count, container, "Dorsal");
                ventral = CloneMounts(model, model.ventralHullWeaponControllers, hullSlots.Count, container, "Ventral");
                ValidateDistinct(nose, dorsal, ventral);
            }
            catch
            {
                UnityEngine.Object.Destroy(container);
                throw;
            }

            RetireOriginals(model.noseWeaponControllers);
            RetireOriginals(model.dorsalHullWeaponControllers);
            RetireOriginals(model.ventralHullWeaponControllers);
            model.noseWeaponControllers = nose;
            model.dorsalHullWeaponControllers = dorsal;
            model.ventralHullWeaponControllers = ventral;
            CarrierMountRegistry registry = model.gameObject.AddComponent<CarrierMountRegistry>();
            registry.HullName = hull.dataName;
            registry.NoseSlotIndices.AddRange(noseSlots);
            registry.HullSlotIndices.AddRange(hullSlots);
            ScaleOwnedModel(model, hull, fighter);
            container.SetActive(true);
            UI.AviationPerformance.Count("model.mount-mapping");
        }

        private static void ScaleOwnedModel(ShipModelController model, TIShipHullTemplate hull, bool fighter)
        {
            // The native battle controller scales the parent ShipVisController
            // by modelScalingFactor, but does not resize the child prefab to the
            // new hull dimensions. Resize the owned instance once, including
            // its original colliders, weapons and thruster locations. Never edit
            // a shared prefab/mesh, or the strategic/combat parent transform.
            if (fighter)
            {
                // The original jet's actual mesh is about 25.95 m wide, even
                // though the STOFighter template says 8 m. Template ratios
                // alone would therefore leave our aircraft over three times
                // as wide as their declared hull. Measure only the original
                // physical meshes, excluding the large selection trigger and
                // the weapon models. All corners are transformed into model
                // local space without reading world position/rotation or the
                // parent battle display scale.
                Bounds bounds = MeasurePhysicsMeshBounds(model);
                if (!PositiveFinite(bounds.size.x) || !PositiveFinite(bounds.size.z) ||
                    !PositiveFinite(hull.width_m) || !PositiveFinite(hull.length_m))
                    throw new InvalidOperationException("Cannot scale aircraft without finite physical mesh dimensions.");
                float widthScale = hull.width_m / bounds.size.x;
                float lengthScale = hull.length_m / bounds.size.z;
                // Bounds exclude the model root transform itself, so this is
                // the absolute local scale, not an additional scale multiplier.
                // Y preserves the jet's original height-to-width proportion.
                model.transform.localScale = new Vector3(widthScale, widthScale, lengthScale);
                return;
            }

            // Preserve each chosen model's proportions relative to its own
            // native hull dimensions, including the expeditionary mothership.
            int appearance;
            TIShipHullTemplate original = SourceCarrierHull(hull, out appearance);
            if (original == null || original.length_m <= 0f || original.width_m <= 0f ||
                hull.length_m <= 0f || hull.width_m <= 0f)
                throw new InvalidOperationException("Cannot scale carrier model without valid native hull dimensions.");
            float lateral = hull.width_m / original.width_m;
            float longitudinal = hull.length_m / original.length_m;
            // The verified human prefabs point down local Z; X/Y span their section.
            model.transform.localScale = Vector3.Scale(model.transform.localScale,
                new Vector3(lateral, lateral, longitudinal));
        }

        private static bool PositiveFinite(float value)
        {
            return value > 0f && !Single.IsNaN(value) && !Single.IsInfinity(value);
        }

        private static Bounds MeasurePhysicsMeshBounds(ShipModelController model)
        {
            bool found = false;
            Bounds result = new Bounds();
            if (model._shipModalPhysicsColliders == null)
                throw new InvalidOperationException("Aircraft has no original physical collider list.");
            foreach (Collider original in model._shipModalPhysicsColliders)
            {
                MeshCollider meshCollider = original as MeshCollider;
                if (meshCollider == null || meshCollider.sharedMesh == null) continue;
                if (!meshCollider.transform.IsChildOf(model.transform))
                    throw new InvalidOperationException("Aircraft physical mesh lies outside its model instance.");
                Bounds meshBounds = meshCollider.sharedMesh.bounds;
                Matrix4x4 localToModel = Matrix4x4.identity;
                for (Transform current = meshCollider.transform; current != model.transform; current = current.parent)
                {
                    // Compose only descendants of the model root, avoiding
                    // world-coordinate precision loss in distant fleet views.
                    localToModel = Matrix4x4.TRS(current.localPosition, current.localRotation,
                        current.localScale) * localToModel;
                }
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 offset = new Vector3(
                        (corner & 1) == 0 ? -meshBounds.extents.x : meshBounds.extents.x,
                        (corner & 2) == 0 ? -meshBounds.extents.y : meshBounds.extents.y,
                        (corner & 4) == 0 ? -meshBounds.extents.z : meshBounds.extents.z);
                    Vector3 localPoint = localToModel.MultiplyPoint3x4(meshBounds.center + offset);
                    if (!found)
                    {
                        result = new Bounds(localPoint, Vector3.zero);
                        found = true;
                    }
                    else result.Encapsulate(localPoint);
                }
            }
            if (!found)
                throw new InvalidOperationException("Aircraft has no measurable original physical mesh.");
            return result;
        }

        private static List<int> FindSlots(TIShipHullTemplate hull, ShipModuleSlotType type)
        {
            List<int> result = new List<int>();
            for (int i = 0; i < hull.shipModuleSlots.Count; i++)
                if (hull.shipModuleSlots[i].moduleSlotType == type) result.Add(i);
            return result;
        }

        private static List<ShipWeaponVisController> CloneMounts(
            ShipModelController model, List<ShipWeaponVisController> seeds,
            int count, GameObject container, string facing)
        {
            List<ShipWeaponVisController> result = new List<ShipWeaponVisController>();
            if (count == 0) return result;
            if (seeds == null || seeds.Count == 0)
                throw new InvalidOperationException("Missing vanilla " + facing + " mount.");

            for (int i = 0; i < count; i++)
            {
                ShipWeaponVisController source = seeds[i % seeds.Count];
                // Verified on the supported installed prefabs: controller and baseObject are
                // the same child GameObject, with weapon and FirePoint beneath it.
                // Refuse other shapes rather than clone the entire ship by accident.
                ValidateSeed(model, source);
                GameObject clone = UnityEngine.Object.Instantiate(source.gameObject);
                clone.name = "CO_" + facing + "_" + i;
                clone.SetActive(false);
                clone.transform.SetParent(source.transform.parent, false);
                clone.transform.localPosition = source.transform.localPosition;
                clone.transform.localRotation = source.transform.localRotation;
                clone.transform.localScale = source.transform.localScale;
                clone.transform.SetParent(container.transform, true);
                ShipWeaponVisController controller = clone.GetComponent<ShipWeaponVisController>();
                if (controller == null || controller.baseObject != clone ||
                    controller.weaponObject == source.weaponObject || controller.firePoint == source.firePoint)
                {
                    UnityEngine.Object.Destroy(clone);
                    throw new InvalidOperationException("Unity did not remap cloned weapon references.");
                }
                controller.enabled = true;
                // Vanilla SetWeapon initializes this instance and activates its base.
                // Repeated fighter mounts may overlap visually in this prototype.
                result.Add(controller);
            }
            return result;
        }

        private static void ValidateSeed(ShipModelController model, ShipWeaponVisController source)
        {
            if (source == null || source.gameObject == model.gameObject ||
                source.baseObject != source.gameObject ||
                source.weaponObject == null || source.firePoint == null ||
                !source.transform.IsChildOf(model.transform) ||
                !source.weaponObject.transform.IsChildOf(source.transform) ||
                !source.firePoint.transform.IsChildOf(source.transform) ||
                source.GetComponentsInChildren<ShipWeaponVisController>(true).Length != 1)
                throw new InvalidOperationException("Unexpected vanilla weapon hierarchy; adaptation stopped.");
            if (source.weaponTemplate != null || source.shipVisController != null)
                throw new InvalidOperationException("Weapon mounts must be cloned before vanilla initialization.");
        }

        private static void ValidateDistinct(params List<ShipWeaponVisController>[] lists)
        {
            HashSet<ShipWeaponVisController> controllers = new HashSet<ShipWeaponVisController>();
            HashSet<GameObject> bases = new HashSet<GameObject>();
            HashSet<GameObject> weapons = new HashSet<GameObject>();
            HashSet<GameObject> firePoints = new HashSet<GameObject>();
            foreach (List<ShipWeaponVisController> list in lists)
                foreach (ShipWeaponVisController controller in list)
                    if (!controllers.Add(controller) || !bases.Add(controller.baseObject) ||
                        !weapons.Add(controller.weaponObject) || !firePoints.Add(controller.firePoint))
                        throw new InvalidOperationException("Carrier weapon mounts share mutable objects.");
        }

        private static void RetireOriginals(List<ShipWeaponVisController> originals)
        {
            if (originals == null) return;
            foreach (ShipWeaponVisController controller in originals)
            {
                if (controller == null) continue;
                controller.enabled = false;
                if (controller.baseObject != null) controller.baseObject.SetActive(false);
            }
        }

        internal static bool ApplyMap(ShipModelController model, int slot, Mount mount, ref int result)
        {
            CarrierMountRegistry registry = model.GetComponent<CarrierMountRegistry>();
            if (registry == null) return false;
            result = registry.Resolve(slot, mount);
            return true;
        }
    }

    [HarmonyPatch(typeof(ShipModelController), "BuildShip")]
    internal static class CarrierBuildModelPatch
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(ShipModelController __instance, TISpaceShipTemplate ship)
        {
            if (!CarrierOperations.Runtime.Main.Active) return;
            try
            {
                using (UI.AviationPerformance.Measure("model.prepare"))
                    CarrierModelAdapters.Prepare(__instance, ship);
            }
            catch (Exception error)
            {
                Debug.LogError("[CarrierOperations.Models] Model preparation failed: " + error);
                throw;
            }
        }
    }

    [HarmonyPatch(typeof(STOFighterController), "SlotToWeaponMountIndex")]
    internal static class CarrierFighterMountPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(STOFighterController __instance, int slot, Mount mount, ref int __result)
        {
            return !CarrierModelAdapters.ApplyMap(__instance, slot, mount, ref __result);
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(STOFighterController __instance, int slot, Mount mount, ref int __result)
        {
            CarrierModelAdapters.ApplyMap(__instance, slot, mount, ref __result);
        }
    }

    [HarmonyPatch]
    internal static class CarrierHumanMountPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(BattleshipController), "SlotToWeaponMountIndex");
            yield return AccessTools.Method(typeof(DreadnoughtController), "SlotToWeaponMountIndex");
            yield return AccessTools.Method(typeof(TitanController), "SlotToWeaponMountIndex");
            yield return AccessTools.Method(typeof(AlienMothershipController), "SlotToWeaponMountIndex");
        }

        [HarmonyPrefix]
        private static bool Prefix(ShipModelController __instance, int slot, Mount mount, ref int __result)
        {
            return !CarrierModelAdapters.ApplyMap(__instance, slot, mount, ref __result);
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ShipModelController __instance, int slot, Mount mount, ref int __result)
        {
            CarrierModelAdapters.ApplyMap(__instance, slot, mount, ref __result);
        }
    }

    [HarmonyPatch(typeof(TIDriveTemplate), "modelResource")]
    internal static class CarrierDriveVisualPatch
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(TIDriveTemplate __instance, TIShipHullTemplate hull, ref string __result)
        {
            if (!CarrierOperations.Runtime.Main.Active) return;
            int appearance;
            TIShipHullTemplate original = CarrierModelAdapters.SourceCarrierHull(hull, out appearance);
            if (original == null) return;
            if (original.dataName == "AlienMothership")
            {
                // Human drive classifications otherwise invent Earth_AlienMothership
                // assets. All six native mothership thruster variants are shipped.
                if (__instance.thrusters < 1 || __instance.thrusters > 6)
                    throw new InvalidOperationException("No verified mothership thruster count: " + __instance.thrusters);
                __result = "ships/Thruster_AlienMothershipx" + __instance.thrusters;
                return;
            }
            // Native appearance zero composes a path from hull.dataName, which
            // would invent Earth_CO_... assets. Resolve against the real source
            // hull and its appearance, retaining nozzle type and engine count.
            // This re-enters the postfix once; native hulls return null above.
            __result = __instance.modelResource(original, appearance);
        }
    }
}
