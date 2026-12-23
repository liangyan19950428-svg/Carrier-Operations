using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Designer
{
    // Native DesignShip/DesignRefit select propulsion and support equipment from
    // faction-wide catalogs before they call the part-placement validators.
    // Filtering only ValidPartForDesign would leave miniature parts in the
    // scoring pool and could turn an otherwise valid ordinary design invalid.
    internal static class AircraftAutoDesignPowertrain
    {
        [ThreadStatic]
        private static bool ordinaryDesign;

        internal static bool Enter(TIShipHullTemplate hull)
        {
            bool previous = ordinaryDesign;
            ordinaryDesign = Main.Active && AircraftIdentity.Tier(hull) == 0;
            return previous;
        }

        internal static void Leave(bool previous)
        {
            ordinaryDesign = previous;
        }

        internal static IEnumerable<T> Filter<T>(IEnumerable<T> candidates) where T : TIShipPartTemplate
        {
            if (!Main.Active || !ordinaryDesign || candidates == null) return candidates;
            List<T> result = new List<T>();
            foreach (T candidate in candidates)
            {
                // Preserve the native catalog ordering and objects. In
                // particular, never remove anything from faction caches.
                if (candidate == null || candidate.dataName == null ||
                    !candidate.dataName.StartsWith("CO_Fighter", StringComparison.Ordinal))
                    result.Add(candidate);
            }
            return result;
        }
    }

    [HarmonyPatch]
    internal static class AircraftOrdinaryAutodesignScope
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(TIFactionState), "DesignShip");
            yield return AccessTools.Method(typeof(TIFactionState), "DesignAlienShip");
        }

        private static void Prefix(TIShipHullTemplate forceHull, out bool __state)
        {
            __state = AircraftAutoDesignPowertrain.Enter(forceHull);
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            // A finalizer also runs on native failure. Restore the enclosing
            // context on every path, including nested human/alien design calls.
            AircraftAutoDesignPowertrain.Leave(__state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "DesignRefit")]
    internal static class AircraftOrdinaryRefitScope
    {
        private static void Prefix(TISpaceShipTemplate original, out bool __state)
        {
            __state = AircraftAutoDesignPowertrain.Enter(original == null ? null : original.hullTemplate);
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            AircraftAutoDesignPowertrain.Leave(__state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "DesignSTOFighter")]
    internal static class AircraftNativeExofighterDesignScope
    {
        private static void Prefix(out bool __state)
        {
            // Native national exofighters are not carrier aircraft.
            __state = AircraftAutoDesignPowertrain.Enter(null);
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            AircraftAutoDesignPowertrain.Leave(__state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "get_allowedDrives")]
    internal static class AircraftAutoDesignDriveCatalog
    {
        private static void Postfix(ref IEnumerable<TIDriveTemplate> __result)
        {
            __result = AircraftAutoDesignPowertrain.Filter(__result);
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "get_allowedPowerPlants")]
    internal static class AircraftAutoDesignPowerPlantCatalog
    {
        private static void Postfix(ref IEnumerable<TIPowerPlantTemplate> __result)
        {
            __result = AircraftAutoDesignPowertrain.Filter(__result);
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "get_allowedBatteries")]
    internal static class AircraftAutoDesignBatteryCatalog
    {
        private static void Postfix(ref IEnumerable<TIBatteryTemplate> __result)
        {
            __result = AircraftAutoDesignPowertrain.Filter(__result);
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "get_allowedHeatSinks")]
    internal static class AircraftAutoDesignHeatSinkCatalog
    {
        private static void Postfix(ref IEnumerable<TIHeatSinkTemplate> __result)
        {
            __result = AircraftAutoDesignPowertrain.Filter(__result);
        }
    }

    [HarmonyPatch(typeof(TIFactionState), "get_allowedUtilityModules")]
    internal static class AircraftAutoDesignUtilityCatalog
    {
        private static void Postfix(ref IEnumerable<TIUtilityModuleTemplate> __result)
        {
            __result = AircraftAutoDesignPowertrain.Filter(__result);
        }
    }
}
