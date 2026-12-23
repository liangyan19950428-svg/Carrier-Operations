using System;
using System.Collections.Generic;
using System.IO;
using CarrierOperations.Core;
using UnityEngine;

namespace CarrierOperations.Runtime.Inventory
{
    internal static class NativeCallsignCatalog
    {
        private static IList<string> names;
        internal static IList<string> Names
        {
            get
            {
                if (names != null) return names;
                try
                {
                    string path = Path.Combine(Application.streamingAssetsPath, "Namelists", "SpaceAssetName.csv");
                    using (StreamReader reader = new StreamReader(path)) names = SquadronCallsigns.ReadAirAnimals(reader);
                    if (names.Count == 0) throw new InvalidDataException("Native AirAnimals catalog is empty.");
                    Main.Log("[Callsigns] Loaded " + names.Count + " native AirAnimals names.");
                }
                catch (Exception error)
                {
                    names = new[] { "Eagle", "Falcon", "Kestrel", "Osprey", "Raven", "Owl", "Albatross", "Condor" };
                    Main.Log("[Callsigns] Native name catalog unavailable; using expandable fallback: " + error.Message);
                }
                return names;
            }
        }
    }
}
