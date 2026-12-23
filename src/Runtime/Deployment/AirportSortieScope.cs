using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Deployment
{
    // Coverage is an orbit-state identity, never an approximate altitude or a
    // nation inventory. Only the two actual combat factions contribute aircraft.
    internal static class AirportSortieScope
    {
        internal static bool InRange(TIHabModuleState module, TIOrbitState orbit)
        {
            if (!StationHangars.IsBuilding(module) || orbit == null) return false;
            TIHabState hab = module.ref_hab;
            return AirportCombatRules.Covers(hab.IsBase, hab.ref_spaceBody == null ? null : hab.ref_spaceBody.ID.ToString(),
                orbit.barycenter == null ? null : orbit.barycenter.ID.ToString(), orbit.interfaceOrbit,
                hab.ref_orbit == null ? null : hab.ref_orbit.ID.ToString(), orbit.ID.ToString());
        }

        internal static bool CanSupport(TISpaceCombatState combat, TIHabModuleState module, TIFactionState owner)
        {
            return combat != null && module != null && owner != null && module.ref_faction == owner &&
                combat.factions != null && combat.factions.Contains(owner) && InRange(module, combat.ref_orbit);
        }

        internal static List<TIHabModuleState> InRangeModules(TIOrbitState orbit, TIFactionState faction)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || orbit == null || faction == null)
                return new List<TIHabModuleState>();
            return GameStateManager.IterateByClass<TIHabState>().Where(h => TIGameState.Valid(h) && h.faction == faction)
                .SelectMany(h => StationHangars.Modules(h)).Where(m => InRange(m, orbit))
                .OrderBy(m => m.ID).ToList();
        }

        internal static bool Ready(TIHabModuleState module)
        {
            CarrierComplement stock = module == null ? null : CarrierInventory.PeekComplement(module.ID.ToString());
            return StationHangars.SortieReady(module, stock) && !AirportCombatStatus.IsEngaged(module.ref_hab) &&
                stock.hangars.Any(h => StationHangars.Operational(module, h) && h.aircraft.Any(a => a.Ready));
        }

        internal static List<TIHabModuleState> BattleModules(TISpaceCombatState combat)
        {
            if (combat == null || combat.factions == null) return new List<TIHabModuleState>();
            // Keep reserved participants visible to validation and settlement;
            // readiness is checked separately before creating a new reservation.
            return combat.factions.Where(f => f != null).Distinct()
                .SelectMany(f => InRangeModules(combat.ref_orbit, f)).Where(m => m.active &&
                    StationHangars.Matches(m, CarrierInventory.PeekComplement(m.ID.ToString()))).Distinct().ToList();
        }

        internal static List<TIGameState> Targets(TIFactionState faction, TINaturalSpaceObjectState body)
        {
            List<TIGameState> result = new List<TIGameState>();
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || faction == null || body == null) return result;
            foreach (TIOrbitState orbit in GameStateManager.AllOrbits().Where(o => o.barycenter == body))
            {
                if (!InRangeModules(orbit, faction).Any(Ready)) continue;
                foreach (TISpaceAssetState asset in orbit.assetsInOrbit.ToList())
                {
                    if (!TIGameState.Valid(asset) || asset.faction == null || asset.faction.permanentAlly(faction) ||
                        asset.ref_orbit != orbit || !asset.VisibleToFaction(faction)) continue;
                    TISpaceFleetState fleet = asset.ref_fleet;
                    TIHabState hab = asset.ref_hab;
                    if (fleet != null && (fleet.inCombat || fleet.inTransfer || fleet.dummyFleet || fleet.ships.Count == 0)) continue;
                    if (hab != null && (hab.IsBase || AirportCombatStatus.IsEngaged(hab) || hab.dockedFleets.Any(f => f.faction != hab.faction))) continue;
                    if (fleet != null || hab != null) result.Add(asset);
                }
            }
            return result.Distinct().ToList();
        }

        internal static bool ActionAvailable(TIGameState actor, TIGameState target)
        {
            return Main.Active && CarrierSaveIntegration.IsCampaignReady && actor != null && actor.ref_faction != null &&
                target != null && target.ref_naturalSpaceObject != null &&
                !GameStateManager.IterateByClass<TISpaceCombatState>().Any(c => !c.archived) &&
                !GameControl.spaceCombat.HasActiveState() && Targets(actor.ref_faction, target.ref_naturalSpaceObject).Count > 0;
        }

        internal static List<TIGameState> NationalTargets(TIFactionState faction, TINaturalSpaceObjectState body)
        {
            if (faction == null || body == null || !body.isEarth || !faction.CanLaunchSTOFighters ||
                faction.GetCurrentResourceAmount(FactionResource.Boost) < faction.cachedSTOFighterMinimumBoost)
                return new List<TIGameState>();
            return faction.TargetsForSTOFighters.Where(t => TIGameState.Valid(t) && t.ref_orbit != null &&
                t.ref_orbit.barycenter == body &&
                (t.ref_hab == null || !AirportCombatStatus.IsEngaged(t.ref_hab)) &&
                (t.ref_fleet == null || (!t.ref_fleet.inCombat && !t.ref_fleet.inTransfer && !t.ref_fleet.dummyFleet)))
                .Select(t => t.ref_gameState).ToList();
        }

        internal static bool PlayerActionAvailable(TIGameState actor, TIGameState target)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || actor == null || target == null ||
                actor.ref_faction == null || target.ref_naturalSpaceObject == null ||
                GameStateManager.IterateByClass<TISpaceCombatState>().Any(c => !c.archived) ||
                GameControl.spaceCombat.HasActiveState()) return false;
            TINaturalSpaceObjectState body = target.ref_naturalSpaceObject;
            return NationalTargets(actor.ref_faction, body).Count > 0 || Targets(actor.ref_faction, body).Count > 0;
        }
    }

    // Expand the native body operations button. All nation STO code remains in
    // place; native empty-fleet InitiateCombat handles pursuit and battle prompts.
    [HarmonyPatch(typeof(LaunchSTOInterceptorsOperation), "ActorCanPerformOperation")]
    internal static class AirportBodyOperationAvailable
    {
        private static void Postfix(TIGameState actorState, TIGameState target, ref bool __result)
        {
            if (Main.Active && actorState != null && actorState.ref_faction == GameControl.control.activePlayer && target != null)
                __result = AirportSortieScope.PlayerActionAvailable(actorState, target);
            else if (!__result) __result = AirportSortieScope.ActionAvailable(actorState, target);
        }
    }
    [HarmonyPatch(typeof(LaunchSTOInterceptorsOperation), "OpVisibleToActor")]
    internal static class AirportBodyOperationVisible
    {
        private static void Postfix(TIGameState actorState, TIGameState targetState, ref bool __result)
        {
            if (Main.Active && actorState != null && actorState.ref_faction == GameControl.control.activePlayer && targetState != null)
                __result = AirportSortieScope.PlayerActionAvailable(actorState, targetState);
            else if (!__result) __result = AirportSortieScope.ActionAvailable(actorState, targetState);
        }
    }
    [HarmonyPatch(typeof(LaunchSTOInterceptorsOperation), "GetPossibleTargets")]
    internal static class AirportBodyOperationTargets
    {
        private static void Postfix(TIGameState actorState, TIGameState defaultTarget, ref List<TIGameState> __result)
        {
            if (!Main.Active || actorState == null) return;
            TINaturalSpaceObjectState body = defaultTarget == null ?
                AirportSortieSelection.BodyFor(actorState.ref_faction) : defaultTarget.ref_naturalSpaceObject;
            if (body == null)
            {
                if (actorState.ref_faction == GameControl.control.activePlayer) __result = new List<TIGameState>();
                return;
            }
            // The original target getter always returns Earth targets, even when
            // invoked from another body's panel. Keep those only on Earth.
            TIFactionState faction = actorState.ref_faction;
            __result = AirportSortieScope.NationalTargets(faction, body)
                .Concat(AirportSortieScope.Targets(faction, body)).Distinct().ToList();
        }
    }
    [HarmonyPatch(typeof(LaunchSTOInterceptorsOperation), "ExecuteOperation")]
    internal static class AirportBodyOperationRevalidate
    {
        private static bool Prefix(TIGameState actorState, TIGameState target)
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady) return true;
            TIFactionState faction = actorState == null ? null : actorState.ref_faction;
            if (faction == GameControl.control.activePlayer)
            {
                // The native operation's empty host exists only AFTER the player
                // confirms airport/count selection, never on opening this panel.
                AirportSortieSelection.Open(actorState, target);
                return false;
            }
            if (faction != null && target != null && faction.CanLaunchSTOFighters &&
                faction.GetCurrentResourceAmount(FactionResource.Boost) >= faction.cachedSTOFighterMinimumBoost &&
                faction.TargetsForSTOFighters.Any(t => t == target)) return true;
            bool valid = faction != null && target != null && target.ref_orbit != null &&
                AirportSortieScope.Targets(faction, target.ref_orbit.barycenter).Contains(target);
            if (!valid) Main.Log("[Airport sortie] Target or ready airport stock changed; empty attack cancelled.");
            return valid;
        }
    }

    [HarmonyPatch(typeof(TIOperationTargeting), "Init")]
    internal static class AirportTargetingRetainsSelectedBody
    {
        private static void Prefix(IOperation operationType, TIGameState actorState, TIGameState defaultTarget)
        {
            // Native Init receives defaultTarget but calls GetPossibleTargets(actor)
            // without forwarding it. Retain the selected planet BEFORE that call.
            if (Main.Active && operationType is LaunchSTOInterceptorsOperation)
                AirportSortieSelection.SetBody(actorState == null ? null : actorState.ref_faction,
                    defaultTarget == null ? null : defaultTarget.ref_naturalSpaceObject);
        }
    }
    [HarmonyPatch(typeof(LaunchSTOInterceptorsOperation), "GetDescription")]
    internal static class AirportBodyOperationDescription
    {
        private static void Postfix(TIGameState actorState, TIGameState target, ref string __result)
        {
            if (!AirportSortieScope.ActionAvailable(actorState, target)) return;
            __result = UI.AviationText.T("派遣已建造的机场飞机攻击敌对轨道目标。地面机场可向本天体的交互轨道出击；轨道航空港只能向所在轨道出击。") +
                UI.AviationText.T("选择目标后指定机场和飞机数量。战后幸存飞机需七个正常运行日完成整备。地球上的国家空天战机可另行选择，出击消耗运载力。");
        }
    }
}
