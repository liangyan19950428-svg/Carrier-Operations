using System;
using System.Collections.Generic;

namespace CarrierOperations.Core
{
    public static class FactionAviationRules
    {
        public const string EconomiesProject = "CO_Project_AviationEconomiesOfScale";
        public const string ExodusDrive = "CO_FighterExodusPulseDrivex1";
        public const string ExodusReactor = "CO_FighterExodusAuxiliaryReactor";

        public static bool OwnerAllowed(string faction, IList<string> owners)
        {
            if (owners == null || owners.Count == 0) return true;
            return !String.IsNullOrEmpty(faction) && owners.Contains(faction);
        }

        public static double ConstructionMultiplier(bool aircraft, string faction, bool completed)
        {
            return aircraft && faction == "ExploitCouncil" && completed ? 0.9 : 1.0;
        }

        public static bool PowerPairAllowed(string drive, string plant)
        {
            return drive != ExodusDrive || plant == ExodusReactor;
        }
    }
}
