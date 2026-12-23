// Exercise the released DLL's IL transform against the installed game, without
// patching or invoking game methods, touching saves, or loading a Unity scene.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

internal static class LandingReserveContracts
{
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private static int checks;

    public static int Main(string[] args)
    {
        string managed = args[0];
        var loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs request)
        {
            string name = new AssemblyName(request.Name).Name;
            Assembly assembly;
            if (loaded.TryGetValue(name, out assembly)) return assembly;
            foreach (string folder in new[] { managed, Path.Combine(managed, "UnityModManager") })
            {
                string path = Path.Combine(folder, name + ".dll");
                if (File.Exists(path)) return loaded[name] = Assembly.Load(File.ReadAllBytes(path));
            }
            return null;
        };
        try
        {
            Run(Assembly.Load(File.ReadAllBytes(args[1])));
            Console.WriteLine("PASS: {0} offline checks", checks);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Check(bool valid, string name)
    {
        if (!valid) throw new InvalidOperationException("Failed: " + name);
        checks++;
    }

    private static List<CodeInstruction> Read(MethodBase method)
    {
        var generator = new DynamicMethod("Inspect", typeof(void), Type.EmptyTypes).GetILGenerator();
        return PatchProcessor.GetOriginalInstructions(method, generator);
    }

    private static bool Same(CodeInstruction a, CodeInstruction b)
    {
        return a.opcode == b.opcode && Object.Equals(a.operand, b.operand) &&
            a.labels.SequenceEqual(b.labels) && a.blocks.SequenceEqual(b.blocks);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(Assembly dll)
    {
        const string root = "CarrierOperations.Runtime.";
        Type patch = dll.GetType(root + "Stations.GroundAirportLandingReserve", true);
        MethodInfo transpiler = patch.GetMethod("Transpiler", Static);
        MethodInfo adjust = patch.GetMethod("AdjustReserve", Static);
        MethodInfo target = typeof(LandOnSurfaceOperation).GetMethod("GetPossibleTargets");
        Check(patch.GetMethod("Prefix", Static) == null && transpiler != null, "native filter is no longer replaced");
        var original = Read(target);
        int ascent = original.FindIndex(x => x.Calls(typeof(TIOrbitState).GetMethod(
            "DeltaVToReachFromSurface_kps", new[] { typeof(float), typeof(double) })));
        int latitude = original.FindIndex(x => x.LoadsField(typeof(TIHabSiteState).GetField("latitude")));
        int landing = original.FindIndex(x => x.Calls(typeof(TIHabSiteState).GetMethod("DeltaVToLandFromInterface_kps",
            new[] { typeof(TIOrbitState), typeof(double), typeof(bool), typeof(bool) })));
        Check(landing >= 0 && latitude > landing && ascent > latitude, "native landing then ascent");
        Func<List<CodeInstruction>, List<CodeInstruction>> apply = code =>
            ((IEnumerable<CodeInstruction>)transpiler.Invoke(null, new object[] { code, target })).ToList();
        var result = apply(original.Select(x => new CodeInstruction(x)).ToList());
        Check(result.Count == original.Count + 4, "exactly four new instructions");
        Check(original.Select((op, i) => Same(op, result[i <= ascent ? i : i + 4])).All(x => x),
            "all original instructions, operands, branch labels and exception blocks preserved");
        Check(Same(original[latitude - 2], result[ascent + 1]) && Same(original[latitude - 1], result[ascent + 2]),
            "reload same site and local used for latitude");
        Check(result[ascent + 3].opcode == OpCodes.Ldarg_1 && result[ascent + 4].Calls(adjust),
            "adjust reserve for acting fleet immediately after native ascent");
        var resupply = typeof(TIHabState).GetMethod("AllowsResupply", new[] { typeof(TIFactionState), typeof(bool) });
        int supply = result.FindIndex(x => x.Calls(resupply));
        Check(supply > ascent + 4 && result.Count(x => x.Calls(resupply)) == 1 &&
            result[supply - 1].opcode == OpCodes.Ldc_I4_0 && resupply.GetParameters()[1].Name == "checkInactives",
            "keep 1.0.65 native AllowsResupply(faction, false) exactly once");
        Console.WriteLine("Landing IL: {0} -> {1}, original instructions intact, checkInactives=false", original.Count, result.Count);

        Action<string, Action<List<CodeInstruction>>> fallback = (name, change) =>
        {
            var altered = original.Select(x => new CodeInstruction(x)).ToList();
            change(altered);
            var expected = altered.Select(x => new CodeInstruction(x)).ToList();
            var unchanged = apply(altered);
            Check(unchanged.Count == expected.Count && expected.Select((op, i) => Same(op, unchanged[i])).All(x => x), name);
        };
        fallback("missing ascent", x => x.RemoveAt(ascent));
        fallback("duplicate ascent", x => x.Add(new CodeInstruction(x[ascent])));
        fallback("missing latitude", x => x.RemoveAt(latitude));
        fallback("duplicate latitude", x => x.Add(new CodeInstruction(x[latitude])));
        fallback("unrecognized site", x => x[latitude - 1] = new CodeInstruction(OpCodes.Nop));
        fallback("address instead of site reference", x => x[latitude - 2].opcode = OpCodes.Ldloca_S);
        fallback("branch target in expression", x => x[ascent].labels.Add(default(Label)));
        fallback("branch in expression", x => x.Insert(ascent, new CodeInstruction(OpCodes.Br_S, default(Label))));
        fallback("exception boundary", x => x[ascent].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock)));
        Check(!(bool)dll.GetType(root + "Main").GetProperty("Active", Static).GetValue(null, null), "mod inactive");
        foreach (double value in new[] { 4.25, 0.0, -1.0, Double.PositiveInfinity, Double.NaN })
            Check(value.Equals(adjust.Invoke(null, new object[] { value, null, null })), "inactive reserve unchanged");
        Console.WriteLine("Fallback: 9 altered method bodies unchanged, 5 inactive reserve values preserved");

        // Bind but never invoke the designer callback. Inspect the wrapper to ensure
        // it uses the saved hull appearance (autoDesign=false).
        var loader = dll.GetType(root + "Designer.AircraftDesignerUi", true).GetMethod("BindTemplateLoader", Static);
        var callback = loader.Invoke(null, null) as Action<FleetsScreenController, TISpaceShipTemplate>;
        Check(callback != null, "designer callback binds");
        var wrapper = Read(callback.Method);
        Type action = typeof(Action<FleetsScreenController, TISpaceShipTemplate, bool>);
        int invoke = wrapper.FindIndex(x => x.Calls(action.GetMethod("Invoke")));
        Check(invoke > 0 && wrapper[invoke - 1].opcode == OpCodes.Ldc_I4_0, "autoDesign=false");
        var field = wrapper.Select(x => x.operand).OfType<FieldInfo>().Single(x => x.FieldType == action);
        var bound = (Delegate)field.GetValue(callback.Target);
        Check(bound.Method == typeof(FleetsScreenController).GetMethod("LoadShipTemplateIntoUI",
            new[] { typeof(TISpaceShipTemplate), typeof(bool) }), "bound to current native designer method");
        Console.WriteLine("Designer: LoadShipTemplateIntoUI(ship, false) bound, UI not invoked");
    }
}
