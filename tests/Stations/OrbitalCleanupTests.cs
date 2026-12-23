using System;
using System.IO;
using CarrierOperations.Core;
using CarrierOperations.Runtime.Inventory;
using Newtonsoft.Json;

internal static class OrbitalCleanupTests
{
    private static int checks;
    private static void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
    private static void Reject(AirportCleanupState state, string name)
    { bool rejected=false; try { state.Validate(); } catch (InvalidDataException) { rejected=true; } Check(rejected,name); }
    public static void Main()
    {
        Check(OrbitalCleanupRules.WaterCost(1)==0 && OrbitalCleanupRules.CooldownDays(1)==0,"T1 unsupported");
        Check(OrbitalCleanupRules.WaterCost(2)==40 && OrbitalCleanupRules.CooldownDays(2)==21,"T2 economics");
        Check(OrbitalCleanupRules.WaterCost(3)==30 && OrbitalCleanupRules.CooldownDays(3)==14,"T3 economics");
        Check(OrbitalCleanupRules.NextDate(new DateTime(2045,1,22),2)==20450212,"calendar month rollover");
        Check(OrbitalCleanupRules.NextDate(new DateTime(2044,2,20),3)==20440305,"leap day cooldown");
        Check(OrbitalCleanupRules.NextDate(new DateTime(2045,12,25),3)==20460108,"calendar year rollover");
        Check(!OrbitalCleanupRules.ValidDate(20450229) && OrbitalCleanupRules.ValidDate(20440229),"date validation");
        Check(OrbitalCleanupRules.SalvageAmount(2,false)==50 && OrbitalCleanupRules.SalvageAmount(2,true)==5,"nanofactory rewards");
        Check(OrbitalCleanupRules.SalvageAmount(3,false)==100 && OrbitalCleanupRules.SalvageAmount(3,true)==10,"complex rewards");
        Check(OrbitalCleanupRules.SalvageAmount(0,true)==0,"no factory no materials");
        Check(OrbitalCleanupRules.PropagandaTenths(true,true,4)==1,"fifth monthly action");
        Check(OrbitalCleanupRules.PropagandaTenths(true,true,5)==0,"sixth action capped");
        Check(OrbitalCleanupRules.PropagandaTenths(false,true,0)==0,"non-Earth no publicity");
        Check(OrbitalCleanupRules.PropagandaTenths(true,false,0)==0,"no active broadcast no publicity");
        Check(OrbitalCleanupRules.FirstEligible(true,true,false,1),"first valid interface clear");
        Check(!OrbitalCleanupRules.FirstEligible(true,false,false,1),"high orbit not first achievement");
        Check(!OrbitalCleanupRules.FirstEligible(false,true,false,1),"other body not first achievement");
        Check(!OrbitalCleanupRules.FirstEligible(true,true,true,1),"global winner cannot recur");
        Check(!OrbitalCleanupRules.FirstEligible(true,true,false,0),"zero actual debris cannot win");
        AirportCleanupState state=new AirportCleanupState(); state.Validate(); checks++;
        state.nextDates["4712/101"]=20450801;
        state.publicity["4712"]=new CleanupMonthlyPublicity { month=204507,tenths=5 };
        state.firstFactionId="4712"; state.firstDate=20450708; state.firstRewarded=true; state.firstEventQueued=true;
        state.Validate(); checks++;
        AirportCleanupState copy=JsonConvert.DeserializeObject<AirportCleanupState>(JsonConvert.SerializeObject(state));
        copy.Validate();
        Check(copy.nextDates["4712/101"]==20450801 && copy.publicity["4712"].tenths==5 && copy.firstEventQueued,"save round trip retains all guards");
        copy.publicity["4712"].tenths=6; Reject(copy,"reject monthly over-cap");
        copy.publicity["4712"].tenths=5; copy.nextDates["4712/101"]=20450230; Reject(copy,"reject invalid cooldown date");
        copy.nextDates["4712/101"]=20450801; copy.firstRewarded=false; Reject(copy,"reject winner with unpaid flag");
        copy=new AirportCleanupState { firstEventQueued=true }; Reject(copy,"reject event without winner");
        copy=new AirportCleanupState(); copy.nextDates["04712/101"]=20450801; Reject(copy,"reject ambiguous key spelling");
        Console.WriteLine("Orbital cleanup tests passed: "+checks);
    }
}
