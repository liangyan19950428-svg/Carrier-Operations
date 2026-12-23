using HarmonyLib;
using PavonisInteractive.TerraInvicta;
using PavonisInteractive.TerraInvicta.SpaceCombat.UI;
using UnityEngine;

namespace CarrierOperations.Runtime.Models
{
    // Damage-control grid coordinates are an illustration overlay, not the
    // designer layout or physical hit locations. The native jet artwork uses
    // only x=344..772 of its 1024-pixel canvas. Human designer coordinates put
    // our engine/reactor markers in that canvas's empty left third.
    // Keep the original native controllers, click handlers, tooltips and damage
    // bindings; select separate, non-overlapping cells over the jet silhouette.
    internal static class AircraftDamageSchematic
    {
        private static readonly Vector2Int[] HullWeapons = {
            new Vector2Int(11, 2), new Vector2Int(12, 3), new Vector2Int(11, 4)
        };

        private static readonly Vector2Int[] Utilities = {
            new Vector2Int(9, 0), new Vector2Int(10, 1),
            new Vector2Int(9, 6), new Vector2Int(10, 5)
        };

        internal static bool UsesAircraftArt(TISpaceShipState ship)
        {
            return ship != null && AircraftIdentity.Tier(ship.hull) != 0 &&
                CarrierSchematicArt.UsesIntegratedArt(ship.hull);
        }

        internal static bool ModulePosition(TISpaceShipState ship, ModuleDataEntry module,
            out Vector2Int position)
        {
            position = default(Vector2Int);
            if (!UsesAircraftArt(ship) || module == null || module.slotIndex < 0 ||
                module.slotIndex >= ship.hull.shipModuleSlots.Count) return false;

            ShipModuleSlotType type = ship.hull.shipModuleSlots[module.slotIndex].moduleSlotType;
            if (type == ShipModuleSlotType.NoseHardPoint)
            {
                position = new Vector2Int(13, 3);
                return true;
            }
            Vector2Int[] locations = type == ShipModuleSlotType.HullHardPoint ? HullWeapons :
                type == ShipModuleSlotType.Utility ? Utilities : null;
            if (locations == null) return false;

            // Number by the immutable hull's slot list, including empty slots.
            // Removing a weapon therefore does not move the surviving markers.
            int ordinal = 0;
            for (int i = 0; i < module.slotIndex; i++)
                if (ship.hull.shipModuleSlots[i].moduleSlotType == type) ordinal++;
            if (ordinal >= locations.Length) return false;
            position = locations[ordinal];
            return true;
        }

        internal static bool SystemPosition(TISpaceShipState ship, ShipSystem system,
            out Vector2Int position)
        {
            position = default(Vector2Int);
            if (!UsesAircraftArt(ship)) return false;
            switch (system)
            {
                case ShipSystem.Drive: position = new Vector2Int(7, 3); break;
                case ShipSystem.DriveCoupling: position = new Vector2Int(8, 3); break;
                case ShipSystem.Propellant: position = new Vector2Int(8, 2); break;
                case ShipSystem.VectorThrusters: position = new Vector2Int(8, 4); break;
                case ShipSystem.PowerPlant: position = new Vector2Int(9, 3); break;
                case ShipSystem.PowerCoupling: position = new Vector2Int(10, 2); break;
                case ShipSystem.Radiators: position = new Vector2Int(8, 6); break;
                case ShipSystem.SystemsReactor: position = new Vector2Int(10, 3); break;
                case ShipSystem.Bridge: position = new Vector2Int(12, 2); break;
                case ShipSystem.DamageControl: position = new Vector2Int(10, 4); break;
                case ShipSystem.FireControl: position = new Vector2Int(12, 4); break;
                case ShipSystem.LifeSupportBackup: position = new Vector2Int(9, 4); break;
                case ShipSystem.LifeSupportMain: position = new Vector2Int(9, 2); break;
                case ShipSystem.Sensors: position = new Vector2Int(11, 3); break;
                // Native structure controls sit below the illustration. Keep
                // that convention, aligned with this jet's tail/centre/nose.
                case ShipSystem.TailStructure: position = new Vector2Int(7, 7); break;
                case ShipSystem.CentralStructure: position = new Vector2Int(10, 7); break;
                case ShipSystem.NoseStructure: position = new Vector2Int(14, 7); break;
                default: return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SpaceCombatCanvasController), "GetModuleDamageControllerPosition")]
    internal static class AircraftModuleDamagePosition
    {
        private static bool Prefix(TISpaceShipState ship, ModuleDataEntry module, ref Vector2Int __result)
        {
            Vector2Int mapped;
            if (!AircraftDamageSchematic.ModulePosition(ship, module, out mapped)) return true;
            __result = mapped;
            return false;
        }
    }

    [HarmonyPatch(typeof(SpaceCombatCanvasController), "GetSystemDamageControllerPosition")]
    internal static class AircraftSystemDamagePosition
    {
        private static bool Prefix(TISpaceShipState ship, ShipSystem shipSystem, ref Vector2Int __result)
        {
            Vector2Int mapped;
            if (!AircraftDamageSchematic.SystemPosition(ship, shipSystem, out mapped)) return true;
            __result = mapped;
            return false;
        }
    }
}
