using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

internal static class HarmonyProbe
{
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    public static int Main(string[] args)
    {
        string managed = args[0];
        var loaded = new Dictionary<string,Assembly>(StringComparer.OrdinalIgnoreCase);
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request)
        {
            string name = new AssemblyName(request.Name).Name;
            Assembly assembly;
            if (loaded.TryGetValue(name,out assembly)) return assembly;
            foreach (string folder in new[] { managed, Path.Combine(managed,"UnityModManager") })
            {
                string path = Path.Combine(folder, name+".dll");
                if (File.Exists(path)) return loaded[name] = Assembly.Load(File.ReadAllBytes(path));
            }
            return null;
        };
        try
        {
            Run(Assembly.Load(File.ReadAllBytes(args[1])), args[2]);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckOldPatch(MethodInfo target, MethodInfo prefix)
    {
        var smoke=new Harmony("local.carrieroperations.landing-probe-old");
        try
        {
            var stop = new HarmonyMethod(typeof(TestStop).GetMethod("Skip", Static));
            stop.priority=Priority.Last;
            smoke.Patch(target, prefix:stop);
            Console.WriteLine("Old patch: installing original mod prefix before guard");
            smoke.Patch(target, prefix:new HarmonyMethod(prefix));
            var instance=(LandOnSurfaceOperation)FormatterServices.GetUninitializedObject(typeof(LandOnSurfaceOperation));
            target.Invoke(instance,new object[]{null,null});
            throw new InvalidOperationException("old Harmony path failed to reproduce missing method");
        }
        catch (Exception e)
        {
            var cause=e.GetBaseException();
            if(!(cause is MissingMethodException) || !cause.Message.Contains("AllowsResupply")) throw;
            Console.WriteLine("Old Harmony path: "+cause);
            Console.WriteLine("PASS reproduced MissingMethodException via actual Harmony patch");
        }
        finally
        {
            smoke.UnpatchAll(smoke.Id);
            Console.WriteLine("Old patch removed");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(Assembly mod, string mode)
    {
        Type patch = mod.GetType("CarrierOperations.Runtime.Stations.GroundAirportLandingReserve",true);
        MethodInfo target = typeof(LandOnSurfaceOperation).GetMethod("GetPossibleTargets");
        Console.WriteLine("CLR "+Environment.Version+" / Harmony "+typeof(Harmony).Assembly.GetName().Version+" / "+mode);
        Console.WriteLine("Game MVID "+target.Module.ModuleVersionId);
        Console.WriteLine("Mod MVID "+patch.Module.ModuleVersionId);
        if (mode=="old")
        {
            var prefix=patch.GetMethod("Prefix",Static);
            if(prefix==null) throw new InvalidDataException("missing old Prefix");
            try
            {
                RuntimeHelpers.PrepareMethod(prefix.MethodHandle);
                prefix.Invoke(null,new object[]{null,null});
            }
            catch (Exception e)
            {
                var root=e.GetBaseException();
                Console.WriteLine("Old Prefix JIT: "+root);
                if(root is MissingMethodException && root.Message.Contains("AllowsResupply"))
                {
                    Console.WriteLine("PASS reproduced obsolete AllowsResupply");
                    CheckOldPatch(target, prefix);
                    return;
                }
                throw;
            }
            throw new InvalidOperationException("did not reproduce expected MissingMethodException");
        }
        var transpiler=patch.GetMethod("Transpiler",Static);
        var helper=patch.GetMethod("AdjustReserve",Static);
        RuntimeHelpers.PrepareMethod(transpiler.MethodHandle);
        RuntimeHelpers.PrepareMethod(helper.MethodHandle);
        var smoke=new Harmony("local.carrieroperations.landing-probe");
        try
        {
            var replacement = smoke.Patch(target, transpiler:new HarmonyMethod(transpiler));
            Console.WriteLine("Real Harmony.Patch replacement: "+replacement);
            var patchInfo=Harmony.GetPatchInfo(target);
            if(!patchInfo.Transpilers.Any(p=>p.PatchMethod==transpiler)) throw new InvalidOperationException("transpiler not installed");
            var il=PatchProcessor.GetCurrentInstructions(target);
            if(il.Count(i=>i.Calls(helper))!=1) throw new InvalidOperationException("expected one adjusted reserve");
            Console.WriteLine("Patched target contains one AdjustReserve call, instruction count "+il.Count);
            var testPrefix=typeof(TestStop).GetMethod("Skip", Static);
            smoke.Patch(target,prefix:new HarmonyMethod(testPrefix));
            var instance=(LandOnSurfaceOperation)FormatterServices.GetUninitializedObject(typeof(LandOnSurfaceOperation));
            object result=target.Invoke(instance,new object[]{null,null});
            if(TestStop.Calls!=1 || !Object.ReferenceEquals(result,TestStop.Marker)) throw new InvalidOperationException("test prefix not reached");
            Console.WriteLine("Actual patched target invoked with test prefix. Normal game logic suppressed.");
        }
        finally
        {
            smoke.UnpatchAll(smoke.Id);
            var info=Harmony.GetPatchInfo(target);
            if(info!=null && info.Owners.Contains(smoke.Id)) throw new InvalidOperationException("test patch still active");
            Console.WriteLine("Removed local patches");
        }
        Console.WriteLine("PASS real Harmony.Patch, JIT, guarded invocation, cleanup");
    }
}
public static class TestStop
{
    public static readonly List<TIGameState> Marker=new List<TIGameState>();
    public static int Calls;
    public static bool Skip(ref List<TIGameState> __result)
    {
        Calls++;
        __result=Marker;
        return false;
    }
}

