using System;
using System.IO;
using System.Reflection;

internal static class FreshTestMarkerTests
{
    private static int checks;
    private static Type target;
    private static MethodInfo clear;
    private static MethodInfo capture;
    private static FieldInfo request;
    private static void Check(bool condition, string name)
    { if (!condition) throw new Exception(name); checks++; }
    private static void Read(string json) { capture.Invoke(null, new object[] { json }); }
    private static void Reject(string json)
    {
        clear.Invoke(null, null);
        bool rejected = false;
        try { Read(json); }
        catch (TargetInvocationException ex) { rejected = ex.InnerException is InvalidDataException; }
        Check(rejected, "Malformed marker accepted");
    }
    public static void Main(string[] args)
    {
        string managed = args[1];
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e) {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string folder in new string[] { managed, Path.Combine(managed,"UnityModManager") })
            {
                string path = Path.Combine(folder,name);
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        Assembly mod = Assembly.LoadFrom(args[0]);
        target = mod.GetType("CarrierOperations.Runtime.Testing.FreshTestSetup", true);
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        clear = target.GetMethod("Clear",flags);
        capture = target.GetMethod("Capture",flags);
        request = target.GetField("request",flags);
        clear.Invoke(null,null);
        Read("{\"gamestates\":{\"plain\":[]},\"currentID\":{\"value\":123}}");
        Check(request.GetValue(null)==null,"Ordinary save acquired a marker");
        string marker = "{\"schema\":1,\"testId\":\"CO_TEST_FRESH_0100\",\"sourceSha256\":\"f140871d7abf108d8168d8b3da36e2a23ad7b0782940c83ce77b7c9829cc1d9b\",\"factionId\":4712,\"stationId\":106475,\"techsToGrant\":[\"Accelerando\"]}";
        string valid = "{\"CarrierOperationsFreshTest\":" + marker + "}";
        Read(valid);
        Check(request.GetValue(null)!=null,"Valid marker was not captured");
        clear.Invoke(null,null);
        Check(request.GetValue(null)==null,"Transition retained pending setup");
        Reject(valid.Replace("4712","4713"));
        Reject(valid.Replace("106475","106476"));
        Reject(valid.Replace("CO_TEST_FRESH_0100","CO_TEST_FRESH_0101"));
        Reject(valid.Replace("f140871d","00000000"));
        Reject(valid.Replace("Accelerando","UnknownTech"));
        Reject(valid.Replace("[\"Accelerando\"]","[\"Accelerando\",\"Accelerando\"]"));
        Reject("{\"CarrierOperationsFreshTest\":"+marker+",\"CarrierOperationsFreshTest\":"+marker+"}");
        Console.WriteLine("Fresh test marker: " + checks + " checks passed against compiled runtime.");
    }
}

