using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using CarrierOperations.Core;

namespace CarrierOperations.Runtime.Stations
{
    internal static class GroundAirportEconomy
    {
        internal sealed class LaunchContext
        {
            internal TIHabSiteState Site;
            internal TIFactionState Faction;
        }
        [ThreadStatic] internal static LaunchContext CurrentLaunch;

        internal static int Tier(TIHabModuleTemplate template)
        {
            if (template == null) return 0;
            switch (template.dataName)
            {
                case "CO_SurfaceAirbaseT1": return 1;
                case "CO_SurfaceAirbaseT2": return 2;
                case "CO_SurfaceAirbaseT3": return 3;
                default: return 0;
            }
        }

        internal static int ActiveTier(TIHabState hab, TIFactionState faction)
        {
            if (!Main.Active || hab == null || !hab.IsBase || hab.faction != faction) return 0;
            return hab.ActiveModules().Select(m => Tier(m.moduleTemplate)).DefaultIfEmpty(0).Max();
        }
    }

    [HarmonyPatch(typeof(TIHabModuleState), "ModulePower")]
    internal static class GroundAirportPower
    {
        static void Postfix(TIHabModuleState __instance, ref int __result)
        {
            if (!Main.Active || __instance.hab == null) return;
            int tier = GroundAirportEconomy.Tier(__instance.moduleTemplate);
            if (tier > 0 && __instance.hab.IsBase)
                __result = -GroundAirportRules.PowerMW(tier, __instance.hab.habSite.surfaceGravity_g);
        }
    }

    [HarmonyPatch]
    internal static class GroundAirportProspectivePower
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            return typeof(TIHabModuleTemplate).GetMethods().Where(m => m.Name == "ProspectivePower");
        }
        static void Postfix(TIHabModuleTemplate __instance, object[] __args, ref int __result)
        {
            int tier = GroundAirportEconomy.Tier(__instance);
            if (!Main.Active || tier == 0 || __args.Length == 0) return;
            TIGameState location = __args[0] as TIGameState;
            if (location == null || location.ref_spaceBody == null) return;
            __result = -GroundAirportRules.PowerMW(tier, location.ref_spaceBody.surfaceGravity_g);
        }
    }

    [HarmonyPatch(typeof(TIHabModuleTemplate), "GetMiningIncome_Day")]
    internal static class GroundAirportMining
    {
        static void Postfix(TIHabModuleTemplate __instance, TIFactionState faction,
            TIHabSiteState habSite, ref float __result)
        {
            if (!Main.Active || !__instance.mine || habSite == null) return;
            __result *= GroundAirportRules.MiningMultiplier(GroundAirportEconomy.ActiveTier(habSite.ref_hab, faction));
        }
    }

    // Scope only native launch validation, target listing and fuel expenditure. The
    // orbit's generic cost and all cruise/combat/landing calculations stay native.
    [HarmonyPatch]
    internal static class GroundAirportLaunchScope
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            return typeof(LaunchFromSurfaceOperation).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Where(m => m.Name == "ActorCanPerformOperation" || m.Name == "GetPossibleTargets" || m.Name == "ExecuteOperation");
        }
        static void Prefix(TIGameState actorState, out GroundAirportEconomy.LaunchContext __state)
        {
            __state = GroundAirportEconomy.CurrentLaunch;
            TISpaceFleetState fleet = actorState == null ? null : actorState.ref_fleet;
            GroundAirportEconomy.CurrentLaunch = fleet != null && fleet.landed && fleet.dockedLocation != null
                ? new GroundAirportEconomy.LaunchContext { Site = fleet.dockedLocation.ref_habSite, Faction = fleet.faction } : null;
        }
        static void Postfix(GroundAirportEconomy.LaunchContext __state) { GroundAirportEconomy.CurrentLaunch = __state; }
        static Exception Finalizer(Exception __exception, GroundAirportEconomy.LaunchContext __state)
        { GroundAirportEconomy.CurrentLaunch = __state; return __exception; }
    }

    [HarmonyPatch(typeof(TISpaceFleetState), "AI_LegsToUseSiteForResupply")]
    internal static class GroundAirportAILaunchReserveScope
    {
        static void Prefix(TISpaceFleetState __instance, TIHabSiteState site, out GroundAirportEconomy.LaunchContext __state)
        {
            __state = GroundAirportEconomy.CurrentLaunch;
            GroundAirportEconomy.CurrentLaunch = new GroundAirportEconomy.LaunchContext { Site = site, Faction = __instance.faction };
        }
        static void Postfix(GroundAirportEconomy.LaunchContext __state) { GroundAirportEconomy.CurrentLaunch = __state; }
        static Exception Finalizer(Exception __exception, GroundAirportEconomy.LaunchContext __state)
        { GroundAirportEconomy.CurrentLaunch = __state; return __exception; }
    }

    [HarmonyPatch(typeof(TIOrbitState), "DeltaVToReachFromSurface_kps", new Type[] { typeof(float), typeof(double) })]
    internal static class GroundAirportScopedLaunchCost
    {
        static void Postfix(TIOrbitState __instance, float latitude_deg, ref double __result)
        {
            GroundAirportEconomy.LaunchContext context = GroundAirportEconomy.CurrentLaunch;
            if (!Main.Active || context == null || context.Site == null ||
                context.Site.parentBody != __instance.ref_spaceBody ||
                Math.Abs(context.Site.latitude - latitude_deg) > 0.00001) return;
            __result = GroundAirportRules.LaunchDeltaV(__result,
                GroundAirportEconomy.ActiveTier(context.Site.ref_hab, context.Faction));
        }
    }

    [HarmonyPatch(typeof(LandOnSurfaceOperation), "GetPossibleTargets")]
    internal static class GroundAirportLandingReserve
    {
        // Preserve the game's entire site filter, including its version-specific
        // resupply rules. Only adjust the return-trip reserve, never the landing cost.
        public static double AdjustReserve(double native, TIHabSiteState site, TIGameState actor)
        {
            if (!Main.Active || site == null || actor == null || GroundAirportEconomy.CurrentLaunch != null)
                return native;
            TIHabState hab = site.ref_hab;
            if (hab == null) return native;
            return GroundAirportRules.LaunchDeltaV(native, GroundAirportEconomy.ActiveTier(hab, actor.ref_faction));
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            List<CodeInstruction> code = instructions.ToList();
            FieldInfo latitude = typeof(TIHabSiteState).GetField("latitude");
            MethodInfo ascent = typeof(TIOrbitState).GetMethod("DeltaVToReachFromSurface_kps",
                new[] { typeof(float), typeof(double) });
            int field = code.FindIndex(i => i.opcode == OpCodes.Ldfld && Equals(i.operand, latitude));
            int call = ascent == null ? -1 : code.FindIndex(i => i.Calls(ascent));
            ParameterInfo[] args = __originalMethod.GetParameters();

            // The site used for site.latitude is captured by the native fuel checks.
            // Reload that same object instead of guessing a site by latitude. Do not
            // depend on compiler-generated closure names or fixed local numbers.
            FieldInfo siteField = field >= 2 ? code[field - 1].operand as FieldInfo : null;
            if (__originalMethod.IsStatic || args.Length == 0 || args[0].ParameterType != typeof(TIGameState) ||
                latitude == null || ascent == null || ascent.ReturnType != typeof(double) ||
                field < 2 || call <= field || !code[field - 2].IsLdloc() ||
                code[field - 2].opcode == OpCodes.Ldloca || code[field - 2].opcode == OpCodes.Ldloca_S ||
                code[field - 1].opcode != OpCodes.Ldfld || siteField == null || siteField.FieldType != typeof(TIHabSiteState) ||
                code.FindLastIndex(i => i.opcode == OpCodes.Ldfld && Equals(i.operand, latitude)) != field ||
                code.FindLastIndex(i => i.Calls(ascent)) != call ||
                code.Skip(field - 1).Take(call - field + 2).Any(i => i.blocks.Count > 0 || i.labels.Count > 0 ||
                    i.opcode.FlowControl == FlowControl.Branch || i.opcode.FlowControl == FlowControl.Cond_Branch))
            {
                Main.Log("Landing reserve pattern changed. Keeping native landing targets without the airfield discount.");
                return code;
            }

            code.InsertRange(call + 1, new[] {
                new CodeInstruction(code[field - 2].opcode, code[field - 2].operand),
                new CodeInstruction(OpCodes.Ldfld, siteField),
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, typeof(GroundAirportLandingReserve).GetMethod("AdjustReserve"))
            });
            return code;
        }
    }
}
