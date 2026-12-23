using System;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Designer
{
    [HarmonyPatch(typeof(TISpaceShipTemplate), "fullClassName", MethodType.Getter)]
    internal static class AircraftClassName
    {
        private static bool Prefix(TISpaceShipTemplate __instance, ref string __result)
        {
            if (!Main.Active) return true;
            int tier = AircraftDesignLibrary.Tier(__instance);
            if (tier == 0) return true;
            string type = UI.AviationText.Fighter(tier);
            string design = __instance.displayName;
            __result = String.IsNullOrEmpty(design) || design == type ? type :
                String.Format(UI.AviationText.Choose("{0}型{1}", "{0}-class {1}"), design, type);
            return false;
        }
    }
}

