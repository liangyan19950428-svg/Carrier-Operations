using System;
using System.Collections.Generic;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using TMPro;

namespace CarrierOperations.Runtime.Designer
{
    // Carrier Strike is an aircraft-only strategy, not a new native ShipRole enum
    // value. Keep a valid combatant role in the save and in the native simulator.
    // The combat registry routes these aircraft to AircraftFlightAI when the
    // native combatAIControl switch is enabled, including already-built aircraft.
    internal static class AircraftRoleUi
    {
        internal static bool Applies(TISpaceShipTemplate design)
        {
            return Main.Active && AircraftDesignLibrary.Tier(design) != 0;
        }

        internal static string Title
        {
            get { return AircraftDesignerUi.Text("舰载突击", "Carrier Strike"); }
        }

        internal static string Description
        {
            get
            {
                return AircraftDesignerUi.Text(
                    "舰载机专用作战职责。战斗中启用“AI 托管”，飞机会随母舰接敌（有母舰时），在预计进入敌舰 1000 公里范围时发起突击，抵近至 600 公里内以进攻模式开火，随后向侧方撤离。能够安全滑行时，飞机会关闭主推并让舰首朝向威胁。机动效果取决于加速度、转向能力和剩余燃料。\n\n设置职责后仍需在战斗中开启托管。关闭托管，或手动修改航点、目标、武器模式，即可接管飞机。",
                    "A strike role for carrier aircraft. Enable AI control in combat to accompany the carrier if present, begin an attack when the next leg is expected to enter 1,000 km of an enemy, fire in offensive mode within 600 km, then withdraw to the side. When safe to coast, the aircraft cuts thrust and faces its nose toward the threat. Maneuvers depend on acceleration, turn capability and remaining fuel.\n\nAssigning this role does not enable AI control. Turn AI control off, or manually change a waypoint, target or weapon mode, to take over.");
            }
        }

        internal static void Select(FleetsScreenController controller)
        {
            controller.newShipTemplate.role = ShipRole.SS_Interceptor;
            controller.roleSelectionDropdown.SetValueWithoutNotify(0);
            controller.roleSelectionDropdown.RefreshShownValue();
            controller.roleSelectionDropdown.captionText.SetText(Title);
            controller.designerSaveDesignButton.interactable = controller.CanSaveCurrentDesign;
            // Index zero is our valid single strategy, not vanilla's NoRole entry.
            controller.designerAutoDesignButton.interactable = true;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "PopulateRoleDropdown")]
    internal static class AircraftRoleDropdown
    {
        private static bool Prefix(FleetsScreenController __instance,
            Dictionary<ShipRole, int> ___roleOptions, Dictionary<int, ShipRole> ___reverseRoleOptions,
            ref ShipRole ___previousRole)
        {
            if (!AircraftRoleUi.Applies(__instance.newShipTemplate)) return true;
            ___roleOptions.Clear();
            ___reverseRoleOptions.Clear();
            // Native LoadShipTemplateIntoUI indexes the source's historic role
            // before repopulating the dropdown. Accept every known native value
            // there, but map the one visible choice back to a legal interceptor.
            foreach (ShipRole role in Enum.GetValues(typeof(ShipRole))) ___roleOptions.Add(role, 0);
            ___reverseRoleOptions.Add(0, ShipRole.SS_Interceptor);
            __instance.roleSelectionDropdown.ClearOptions();
            __instance.roleSelectionDropdown.options.Add(new TMP_Dropdown.OptionData(AircraftRoleUi.Title));
            ___previousRole = ShipRole.SS_Interceptor;
            AircraftRoleUi.Select(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "UpdateRoleSelection")]
    internal static class AircraftRoleSelection
    {
        private static bool Prefix(FleetsScreenController __instance)
        {
            if (!AircraftRoleUi.Applies(__instance.newShipTemplate)) return true;
            AircraftRoleUi.Select(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "OnAutomateRoleClicked")]
    internal static class AircraftRoleAutoAssignment
    {
        private static bool Prefix(FleetsScreenController __instance)
        {
            if (!AircraftRoleUi.Applies(__instance.newShipTemplate)) return true;
            AircraftRoleUi.Select(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "OnRoleSelectionDropdownChanged")]
    internal static class AircraftRoleSelectionState
    {
        private static void Postfix(FleetsScreenController __instance)
        {
            if (AircraftRoleUi.Applies(__instance.newShipTemplate)) AircraftRoleUi.Select(__instance);
        }
    }

    [HarmonyPatch(typeof(FleetsScreenController), "SetAutomateButtonTip")]
    internal static class AircraftRoleAssignmentTip
    {
        private static void Postfix(FleetsScreenController __instance, ref string __result)
        {
            if (AircraftRoleUi.Applies(__instance.newShipTemplate))
                __result = AircraftDesignerUi.Text(
                    "“舰载突击”让飞机自动接敌、抵近开火和撤离。在战斗中开启“AI 托管”即可使用；手动下达指令可随时接管。",
                    "Carrier Strike automates the approach, close-range attack and withdrawal. Enable AI control in combat to use it; issue a manual order to take over.");
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "get_roleStr")]
    internal static class AircraftRoleName
    {
        private static void Postfix(TISpaceShipTemplate __instance, ref string __result)
        {
            if (AircraftRoleUi.Applies(__instance)) __result = AircraftRoleUi.Title;
        }
    }

    [HarmonyPatch(typeof(TISpaceShipTemplate), "get_roleDescription")]
    internal static class AircraftRoleDescription
    {
        private static void Postfix(TISpaceShipTemplate __instance, ref string __result)
        {
            if (AircraftRoleUi.Applies(__instance)) __result = AircraftRoleUi.Description;
        }
    }
}
