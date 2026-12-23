using System;
using System.Collections.Generic;
using CarrierOperations.Core;

public static class FactionAviationRulesTests
{
    public static int Run()
    {
        int checks = 0;
        string[] factions = { "DestroyCouncil", "ResistCouncil", "CooperateCouncil", "EscapeCouncil",
            "ExploitCouncil", "AppeaseCouncil", "SubmitCouncil" };
        foreach (string owner in factions)
            foreach (string requester in factions)
            {
                if (FactionAviationRules.OwnerAllowed(requester, new List<string> { owner }) != (owner == requester))
                    throw new Exception("Faction permission leaked: " + owner + " -> " + requester);
                checks++;
            }
        if (FactionAviationRules.OwnerAllowed(null, new List<string> { "ResistCouncil" }))
            throw new Exception("Unknown faction obtained exclusive equipment.");
        checks++;
        foreach (string requester in factions)
        {
            if (!FactionAviationRules.OwnerAllowed(requester, new List<string>()))
                throw new Exception("Common equipment was restricted.");
            if (FactionAviationRules.ConstructionMultiplier(true, requester, false) != 1.0)
                throw new Exception("Discount without research.");
            if (FactionAviationRules.ConstructionMultiplier(false, requester, true) != 1.0)
                throw new Exception("Ordinary ship discount.");
            double expected = requester == "ExploitCouncil" ? 0.9 : 1.0;
            if (FactionAviationRules.ConstructionMultiplier(true, requester, true) != expected)
                throw new Exception("Discount leaked to other faction.");
            checks += 4;
        }
        if (!FactionAviationRules.PowerPairAllowed(FactionAviationRules.ExodusDrive, FactionAviationRules.ExodusReactor) ||
            FactionAviationRules.PowerPairAllowed(FactionAviationRules.ExodusDrive, "CO_FighterFuelCellI") ||
            !FactionAviationRules.PowerPairAllowed("CO_FighterMinimagDrivex1", "CO_FighterFuelCellI"))
            throw new Exception("Exodus power-pair restriction.");
        return checks + 3;
    }
}
