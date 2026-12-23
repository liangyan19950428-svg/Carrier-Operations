using System;
using System.Collections.Generic;
using CarrierOperations.Runtime.Stations;
using PavonisInteractive.TerraInvicta;

// Compile only this harness and AirportCombatStatus.cs. These stubs model the
// relevant native lifecycle, including queued encounters with active=false.
public static class AirportCombatStatusTests
{
    private static int checks;
    private static void Check(bool condition, string message)
    { checks++; if (!condition) throw new Exception(message); }
    public static int Main()
    {
        TIHabState station = new TIHabState { ID = 10, inCombat = true };
        TIHabState other = new TIHabState { ID = 11, inCombat = true };
        Check(!AirportCombatStatus.IsEngaged(station), "Orphan flag cannot lock airport");
        Check(station.inCombat, "Read-only availability must not mutate native state");
        TISpaceCombatState queued = new TISpaceCombatState { cachedHab = station, active = false };
        GameStateManager.Combats.Add(queued);
        Check(AirportCombatStatus.IsEngaged(station), "Queued encounter blocks despite active=false");
        Check(!AirportCombatStatus.IsEngaged(other), "Unrelated station remains available");
        queued.hab = station; queued.cachedHab = null; queued.active = true;
        station.inCombat = false;
        Check(AirportCombatStatus.IsEngaged(station), "Real active reference blocks despite false native flag");
        station.inCombat = true;
        AirportCombatStatus.AfterCompletion(queued);
        Check(station.inCombat, "Completion cleanup never releases a live encounter");
        GameStateManager.Combats.Clear();
        queued.cachedHab = station; queued.hab = null; queued.active = false;
        AirportCombatStatus.AfterCompletion(queued);
        Check(!station.inCombat, "Cancel completion clears cached source station");
        Check(other.inCombat, "Completion leaves unrelated flags untouched");
        station.inCombat = true;
        GameStateManager.Combats.Add(new TISpaceCombatState { cachedHab = station });
        AirportCombatStatus.AfterCompletion(queued);
        Check(station.inCombat, "Second queued encounter retains station lock");
        GameStateManager.Combats[0].archived = true;
        Check(!AirportCombatStatus.IsEngaged(station), "Archived history does not block");
        AirportCombatStatus.AfterCompletion(queued);
        Check(!station.inCombat, "Archived-only history permits exact flag cleanup");
        station.inCombat = true;
        CarrierOperations.Runtime.Persistence.CarrierSaveIntegration.IsCampaignReady = false;
        Check(AirportCombatStatus.IsEngaged(station), "Loading campaign preserves native guard");
        AirportCombatStatus.AfterCompletion(queued);
        Check(station.inCombat, "Loading campaign cannot mutate flags");
        CarrierOperations.Runtime.Persistence.CarrierSaveIntegration.IsCampaignReady = true;
        CarrierOperations.Runtime.Main.Active = false;
        Check(AirportCombatStatus.IsEngaged(station), "Disabled mod preserves native guard");
        Check(!AirportCombatStatus.IsEngaged(null), "Null station safe");
        Console.WriteLine("Airport combat status tests: " + checks + " passed");
        return 0;
    }
}

namespace PavonisInteractive.TerraInvicta
{
    public class TIGameState
    {
        public int ID;
        public bool archived;
        public static bool Valid(TIGameState value) { return value != null; }
    }
    public sealed class TIHabState : TIGameState { public bool inCombat; }
    public sealed class TISpaceCombatState : TIGameState
    { public TIHabState hab, cachedHab; public bool active; }
    public static class GameStateManager
    {
        public static readonly List<TISpaceCombatState> Combats = new List<TISpaceCombatState>();
        public static IEnumerable<T> IterateByClass<T>() where T : TIGameState
        { foreach (TISpaceCombatState combat in Combats) yield return combat as T; }
    }
}
namespace CarrierOperations.Runtime
{
    public static class Main { public static bool Active = true; public static void Log(string message) {} }
}
namespace CarrierOperations.Runtime.Persistence
{
    public static class CarrierSaveIntegration { public static bool IsCampaignReady = true; }
}
namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarmonyPatch : Attribute { public HarmonyPatch(Type type, string name) {} }
    [AttributeUsage(AttributeTargets.Method)] public sealed class HarmonyPostfix : Attribute {}
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class HarmonyPriority : Attribute { public HarmonyPriority(int priority) {} }
    public static class Priority { public const int Last = 0; }
}
