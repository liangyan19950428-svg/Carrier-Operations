using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Maintenance
{
    // A detached, read-only view. Looking at supplies must not request a yard
    // quote, initialize legacy stock, restock reserves, or create repair work.
    internal sealed class FleetSupplyStatus
    {
        internal int Carriers, Remaining, Capacity, Unknown;
        internal readonly List<string> Ships = new List<string>();

        internal string Summary
        {
            get
            {
                if (Carriers == 0) return "";
                string known = CarrierService.Text("舰载机补给储备 ", "Aircraft supply reserves ") + Remaining + "/" + Capacity +
                    CarrierService.Text(" 架次", " cycles");
                return Unknown == 0 ? known : known + CarrierService.Text("（数据未就绪：", " (data unavailable: ") + Unknown +
                    CarrierService.Text("）", ")");
            }
        }

        // Compact native fleet rows must retain room for repair/arrival dates.
        // Detailed names and the meaning of a cycle stay in the service panel.
        internal string CompactSummary
        {
            get
            {
                if (Carriers == 0) return "";
                return CarrierService.Text("载机补给 ", "Air supply ") + Remaining + "/" + Capacity +
                    (Unknown == 0 ? "" : CarrierService.Text("（数据未就绪）", " (data unavailable)"));
            }
        }

        internal string Detail(int maximumShips)
        {
            if (Carriers == 0) return "";
            int count = Math.Max(0, maximumShips);
            string detail = Summary + "\n" + String.Join("\n", Ships.Take(count).ToArray());
            if (Ships.Count > count)
                detail += "\n" + CarrierService.Text("另有 ", "Plus ") + (Ships.Count - count) +
                    CarrierService.Text(" 艘母舰（已计入总量）。", " carriers (included in total).");
            return detail;
        }
    }

    internal static class CarrierSupplyStatus
    {
        internal static FleetSupplyStatus Read(TISpaceFleetState fleet)
        {
            FleetSupplyStatus result = new FleetSupplyStatus();
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || !TIGameState.Valid(fleet) ||
                GameControl.control == null || fleet.faction != GameControl.control.activePlayer) return result;
            foreach (TISpaceShipState ship in fleet.ships.Where(x => TIGameState.Valid(x) && !x.ShipDestroyed())
                .Distinct().OrderBy(x => x.ID.ToString(), StringComparer.Ordinal))
            {
                CarrierComplement stock = CarrierInventory.PeekComplement(ship.ID.ToString());
                if (stock == null) continue;
                result.Carriers++;
                string name = ship.displayName ?? "";
                if (name.Length > 28) name = name.Substring(0, 27) + "…";
                if (stock.supplySchema != CarrierSupply.Schema)
                {
                    result.Unknown++;
                    result.Ships.Add(name + CarrierService.Text("：补给储备尚未就绪，请重新载入存档。", ": supply reserves are unavailable; reload your save."));
                    continue;
                }
                result.Remaining += stock.resupplyRemaining;
                result.Capacity += stock.resupplyCapacity;
                result.Ships.Add(name + ": " + stock.resupplyRemaining + "/" + stock.resupplyCapacity +
                    CarrierService.Text(" 架次", " cycles"));
            }
            return result;
        }
    }
}
