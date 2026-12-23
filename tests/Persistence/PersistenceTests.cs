using System;
using System.IO;
using CarrierOperations.Runtime.Persistence;

public static class PersistenceTests
{
    private const string Empty = "{\"schemaVersion\":1,\"blueprints\":[],\"carriers\":[]}";
    private static int passed;
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }
    private static void Reject(Action operation)
    {
        try { operation(); }
        catch (Exception) { return; }
        throw new Exception("Expected rejection.");
    }
    private static string Save(string envelope)
    {
        return "{\"currentID\":{\"value\":17},\"gamestates\":{},\"" +
            InventoryEnvelope.PropertyName + "\":" + envelope + "}";
    }
    private static void Test(string name, Action body)
    {
        body(); passed++; Console.WriteLine("PASS " + name);
    }
    private static void WithDirectory(Action<string> test)
    {
        string directory = Path.Combine(Path.GetDirectoryName(typeof(PersistenceTests).Assembly.Location),
            "persistence-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { test(directory); }
        finally
        {
            foreach (string file in Directory.GetFiles(directory)) File.Delete(file);
            Directory.Delete(directory); // No recursive deletion or player save paths.
        }
    }
    public static int Main()
    {
        Test("nested native fields are skipped; payload round trips", delegate
        {
            bool present;
            string packed = InventoryEnvelope.Pack(Empty);
            string decoded = InventoryEnvelope.ReadFromNativeSave(Save(packed), out present);
            Check(present && decoded == Empty, "Envelope round trip changed the inventory.");
        });
        Test("old save absence is distinct from explicit null", delegate
        {
            bool present;
            Check(InventoryEnvelope.ReadFromNativeSave("{\"gamestates\":{}}", out present) == null &&
                !present, "Legacy save should be absent.");
            Reject(delegate { InventoryEnvelope.ReadFromNativeSave(Save("null"), out present); });
        });
        Test("unknown schema and unknown envelope fields are rejected", delegate
        {
            bool present;
            Reject(delegate { InventoryEnvelope.ReadFromNativeSave(Save("{\"schema\":2,\"payload\":{}}"), out present); });
            Reject(delegate { InventoryEnvelope.ReadFromNativeSave(Save("{\"schema\":1,\"payload\":{},\"future\":1}"), out present); });
        });
        Test("duplicate extension and nested DTO keys are rejected", delegate
        {
            bool present;
            Reject(delegate { InventoryEnvelope.ReadFromNativeSave(
                "{\"CarrierOperationsInventory\":{\"schema\":1,\"payload\":{}}," +
                "\"CarrierOperationsInventory\":{\"schema\":1,\"payload\":{}}}", out present); });
            Reject(delegate { InventoryEnvelope.Pack("{\"aircraft\":{\"id\":\"A\",\"id\":\"B\"}}"); });
        });
        Test("non-finite numbers are rejected before native serialization", delegate
        {
            Reject(delegate { InventoryEnvelope.Pack("{\"hours\":NaN}"); });
            Reject(delegate { InventoryEnvelope.Pack("{\"hours\":Infinity}"); });
            Reject(delegate { InventoryEnvelope.Pack("{\"hours\":1e400}"); });
        });
        Test("native failure preserves existing inventory and blocks save", delegate
        {
            string retained = "prior-campaign";
            int resets = 0;
            InventoryPersistenceSession session = new InventoryPersistenceSession(
                delegate { return Empty; }, delegate(string x) { retained = x; }, delegate { resets++; }, null);
            session.BeginTransition();
            session.Capture(Save(InventoryEnvelope.Pack(Empty)));
            session.CompleteLoad(false, true);
            Check(retained == "prior-campaign" && resets == 0, "Failed load touched retained state.");
            Reject(delegate { session.PrepareSave(true); });
        });
        Test("bad schema never reaches atomic import or reset", delegate
        {
            int imports = 0, resets = 0;
            InventoryPersistenceSession session = new InventoryPersistenceSession(
                delegate { return Empty; }, delegate(string x) { imports++; }, delegate { resets++; }, null);
            session.BeginTransition();
            session.Capture(Save("{\"schema\":77,\"payload\":{}}"));
            session.CompleteLoad(true, true);
            Check(imports == 0 && resets == 0 && session.Failure != null, "Corrupt data was replaced.");
            Reject(delegate { session.CompleteInitialization(true, true); });
        });
        Test("atomic importer failure keeps old data and blocks save", delegate
        {
            string retained = "old-good-data";
            InventoryPersistenceSession session = new InventoryPersistenceSession(
                delegate { return Empty; }, delegate(string x) { throw new InvalidDataException("invalid IDs"); },
                delegate { retained = null; }, null);
            session.BeginTransition();
            session.Capture(Save(InventoryEnvelope.Pack(Empty)));
            session.CompleteLoad(true, true);
            Check(retained == "old-good-data" && session.Failure.Contains("invalid IDs"), "Import failure was hidden.");
            Reject(delegate { session.PrepareSave(true); });
        });
        Test("early import precedes reconciliation; save waits for both", delegate
        {
            int stage = 0;
            InventoryPersistenceSession session = new InventoryPersistenceSession(
                delegate { Check(stage == 2, "Premature export."); return Empty; },
                delegate(string x) { Check(x == Empty, "Wrong imported document."); stage = 1; },
                delegate { throw new Exception("Unexpected reset."); },
                delegate { Check(stage == 1, "Reconciled before import."); stage = 2; });
            session.BeginTransition();
            session.Capture(Save(InventoryEnvelope.Pack(Empty)));
            session.CompleteLoad(true, true);
            Check(session.IsInventoryLoaded && !session.IsCampaignReady, "Early load status is wrong.");
            Reject(delegate { session.PrepareSave(true); });
            session.CompleteInitialization(true, true);
            Check(session.IsCampaignReady && session.PrepareSave(true) != null, "Ready inventory was not saved.");
        });
        Test("legacy save imports null only after native success", delegate
        {
            bool importedNull = false;
            InventoryPersistenceSession session = new InventoryPersistenceSession(
                delegate { return Empty; }, delegate(string x) { importedNull = x == null; }, delegate { }, null);
            session.BeginTransition();
            session.Capture("{\"gamestates\":{}}");
            Check(!importedNull, "Capture committed state.");
            session.CompleteLoad(true, true);
            Check(importedNull, "Legacy save was not initialized empty.");
        });
        Test("confirmed new campaign clears stale bindings", delegate
        {
            int resets = 0;
            InventoryPersistenceSession session = new InventoryPersistenceSession(
                delegate { return Empty; }, delegate(string x) { }, delegate { resets++; }, null);
            session.BeginTransition();
            Check(resets == 0, "Beginning a transition cleared data.");
            session.CompleteInitialization(false, true);
            Check(resets == 1 && session.IsCampaignReady, "New campaign was not reset.");
        });
        Test("reconcile failure retains data and forbids write", delegate
        {
            int imports = 0;
            InventoryPersistenceSession session = new InventoryPersistenceSession(
                delegate { return Empty; }, delegate(string x) { imports++; }, delegate { },
                delegate { throw new InvalidDataException("missing carrier ship"); });
            session.BeginTransition();
            session.Capture(Save(InventoryEnvelope.Pack(Empty)));
            session.CompleteLoad(true, true);
            Reject(delegate { session.CompleteInitialization(true, true); });
            Check(imports == 1 && session.Failure.Contains("missing carrier"), "Reconcile error was lost.");
            Reject(delegate { session.PrepareSave(true); });
        });
        Test("disabled mod cannot drop embedded inventory", delegate
        {
            int imports = 0;
            InventoryPersistenceSession session = new InventoryPersistenceSession(
                delegate { return Empty; }, delegate(string x) { imports++; }, delegate { }, null);
            session.BeginTransition();
            session.Capture(Save(InventoryEnvelope.Pack(Empty)));
            session.CompleteLoad(true, false);
            Check(imports == 0, "Disabled mod imported extension.");
            Reject(delegate { session.PrepareSave(false); });
        });
        Test("disabling mid-campaign cannot drop newly created inventory", delegate
        {
            InventoryPersistenceSession session = new InventoryPersistenceSession(
                delegate { return Empty; }, delegate(string x) { }, delegate { }, null);
            session.BeginTransition();
            session.CompleteInitialization(false, true);
            Reject(delegate { session.PrepareSave(false); });
        });
        Test("failed native output preserves prior target and exact suffix", delegate
        {
            WithDirectory(delegate(string directory)
            {
                string target = Path.Combine(directory, "campaign.json.gz");
                File.WriteAllText(target, "previous-save");
                AtomicNativeSave attempt = AtomicNativeSave.Begin(target);
                Check(Path.GetDirectoryName(attempt.TemporaryPath) == directory &&
                    attempt.TemporaryPath.EndsWith(".json.gz", StringComparison.Ordinal), "Unsafe temporary save path.");
                File.WriteAllText(attempt.TemporaryPath, "partial-output");
                attempt.Discard();
                Check(File.ReadAllText(target) == "previous-save" && !File.Exists(attempt.TemporaryPath),
                    "A failed save touched the original.");
            });
        });
        Test("completed output atomically replaces the old target", delegate
        {
            WithDirectory(delegate(string directory)
            {
                string target = Path.Combine(directory, "campaign.json");
                File.WriteAllText(target, "previous-save");
                AtomicNativeSave attempt = AtomicNativeSave.Begin(target);
                File.WriteAllText(attempt.TemporaryPath, "complete-save");
                attempt.Commit();
                attempt.Discard();
                Check(File.ReadAllText(target) == "complete-save" && !File.Exists(attempt.TemporaryPath),
                    "Completed save did not commit to the requested path.");
                Reject(delegate { attempt.Commit(); });
            });
        });
        Test("new save commits without a delete-old fallback", delegate
        {
            WithDirectory(delegate(string directory)
            {
                string target = Path.Combine(directory, "new-campaign.json");
                AtomicNativeSave attempt = AtomicNativeSave.Begin(target);
                File.WriteAllText(attempt.TemporaryPath, "complete-save");
                attempt.Commit();
                Check(File.ReadAllText(target) == "complete-save", "New save was not moved into place.");
            });
        });
        Test("empty native output cannot replace a valid save", delegate
        {
            WithDirectory(delegate(string directory)
            {
                string target = Path.Combine(directory, "campaign.json");
                File.WriteAllText(target, "previous-save");
                AtomicNativeSave attempt = AtomicNativeSave.Begin(target);
                Reject(delegate { attempt.Commit(); });
                Check(File.ReadAllText(target) == "previous-save", "Empty output replaced the old save.");
                attempt.Discard();
                Check(!File.Exists(attempt.TemporaryPath), "Owned empty output was not discarded.");
            });
        });
        Console.WriteLine(passed + " tests passed.");
        return 0;
    }
}
