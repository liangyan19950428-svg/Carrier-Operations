using System;
using FullSerializer;
using HarmonyLib;
using PavonisInteractive.TerraInvicta;

namespace CarrierOperations.Runtime.Persistence
{
    /// <summary>Embeds inventory in the original JSON/GZip save; never writes a sidecar.</summary>
    public static class CarrierSaveIntegration
    {
        internal static InventoryPersistenceSession Session;
        [ThreadStatic] internal static bool ReadingNativeSave;
        [ThreadStatic] internal static fsData PreparedSave;
        [ThreadStatic] internal static bool PreparingNativeSave;

        public static bool IsInventoryLoaded { get { return Session != null && Session.IsInventoryLoaded; } }
        public static bool IsCampaignReady { get { return Session != null && Session.IsCampaignReady; } }
        public static string Failure { get { return Session == null ? "Persistence is not initialized." : Session.Failure; } }

        public static void Initialize(Func<string> export, Action<string> import, Action reset, Action reconcile = null)
        {
            Session = new InventoryPersistenceSession(export, import, reset, reconcile);
        }

        internal static bool Enabled { get { return Main.Active; } }

        internal static void BeginTransition()
        {
            if (Session != null) Session.BeginTransition();
            Deployment.CarrierDeployment.DiscardRuntimeForCampaignLoad();
            CombatAircraftRegistry.ClearAll();
        }

        internal static void SaveFailure(string reason, bool suppressDialog)
        {
            string message = "Carrier Operations: " + reason +
                CarrierOperations.Runtime.UI.AviationText.Choose("\n本次保存未完成，原目标存档已保留。", "\nThe save did not complete. The existing target save has been preserved.");
            Main.Log(message);
            if (!suppressDialog)
            {
                try { SaveMenuController.Singleton.DisplaySavingFailedDialog(message); }
                catch (Exception error) { Main.Log("Could not display save failure: " + error.Message); }
            }
        }

        internal static void LoadFailure(string reason)
        {
            string message = "Carrier Operations: " + reason +
                CarrierOperations.Runtime.UI.AviationText.Choose("\n舰载机库存未载入；未清空原数据。请保留原存档并查看日志。", "\nAircraft inventory could not be loaded. Existing data has not been cleared. Keep the original save and check the log.");
            Main.Log(message);
            try
            {
                GameControl.control.viewMgr.GotoView(ViewType.MainMenu);
                GameControl.control.StartCoroutine(GameControl.PassErrorToStartScreen(
                    CarrierOperations.Runtime.UI.AviationText.Choose("舰载机库存载入失败 / Carrier inventory load failed", "Carrier inventory load failed"), message));
            }
            catch (Exception error) { Main.Log("Could not display load failure: " + error.Message); }
        }
    }

    [HarmonyPatch(typeof(GameStateManager), "ClearAllGameStates")]
    internal static class CarrierBeginCampaignTransition
    {
        private static void Prefix()
        {
            CarrierSaveIntegration.BeginTransition();
        }
    }

    [HarmonyPatch(typeof(GameStateManager), "LoadAllGameStates")]
    internal static class CarrierBeginNativeLoad
    {
        private static void Prefix()
        {
            if (CarrierSaveIntegration.Session == null) return;
            CarrierSaveIntegration.BeginTransition();
            CarrierSaveIntegration.ReadingNativeSave = true;
        }
        private static void Postfix(bool __result)
        {
            if (CarrierSaveIntegration.Session != null)
                CarrierSaveIntegration.Session.CompleteLoad(__result, CarrierSaveIntegration.Enabled);
        }
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception)
        {
            CarrierSaveIntegration.ReadingNativeSave = false;
            if (__exception != null && CarrierSaveIntegration.Session != null)
                CarrierSaveIntegration.Session.Block("Native load failed: " + __exception.Message);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(StringSerializationAPI), "Deserialize")]
    internal static class CarrierReadNativeExtension
    {
        private static void Prefix(Type type, string serializedState)
        {
            if (type == typeof(SaveStructure) && CarrierSaveIntegration.ReadingNativeSave &&
                CarrierSaveIntegration.Session != null)
                CarrierSaveIntegration.Session.Capture(serializedState);
        }
    }

    // Bootstrap calls this after every PostGlobal/Canvas/Initialization/AllStartup pass.
    [HarmonyPatch(typeof(GameControl), "Initialize")]
    internal static class CarrierFinishCampaignInitialization
    {
        private static bool Prefix(bool loadingSave)
        {
            if (CarrierSaveIntegration.Session == null) return true;
            try
            {
                CarrierSaveIntegration.Session.CompleteInitialization(loadingSave, CarrierSaveIntegration.Enabled);
                return true;
            }
            catch (Exception error)
            {
                CarrierSaveIntegration.Session.Block(error.Message);
                CarrierSaveIntegration.LoadFailure(error.Message);
                return false;
            }
        }
    }

    // Native code opens/truncates filepath BEFORE Serialize; all mod validation is preflighted here.
    [HarmonyPatch(typeof(GameStateManager), "SaveAllGameStates")]
    internal static class CarrierPreflightNativeSave
    {
        internal sealed class SaveAttempt
        {
            public AtomicNativeSave Files;
            public bool SuppressDialog;
        }
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(ref string filepath, ref bool doNotOpenSaveMenu, ref bool __result,
            out SaveAttempt __state)
        {
            __state = null;
            if (CarrierSaveIntegration.Session == null ||
                (GameControl.control != null && GameControl.control.skirmishMode)) return true;
            try
            {
                string envelope = CarrierSaveIntegration.Session.PrepareSave(CarrierSaveIntegration.Enabled);
                CarrierSaveIntegration.PreparedSave = envelope == null ? null : fsJsonParser.Parse(envelope);
                __state = new SaveAttempt { Files = AtomicNativeSave.Begin(filepath), SuppressDialog = doNotOpenSaveMenu };
                filepath = __state.Files.TemporaryPath;
                // Report through our finalizer so UI errors refer to the requested save,
                // never the private temporary output name.
                doNotOpenSaveMenu = true;
                CarrierSaveIntegration.PreparingNativeSave = true;
                return true;
            }
            catch (Exception error)
            {
                CarrierSaveIntegration.SaveFailure(error.Message, doNotOpenSaveMenu);
                __result = false;
                return false;
            }
        }
        [HarmonyFinalizer]
        [HarmonyPriority(Priority.Last)]
        private static Exception Finalizer(ref string filepath, ref bool doNotOpenSaveMenu, SaveAttempt __state,
            ref bool __result, Exception __exception)
        {
            CarrierSaveIntegration.PreparedSave = null;
            CarrierSaveIntegration.PreparingNativeSave = false;
            if (__state == null) return __exception;
            filepath = __state.Files.OriginalPath;
            doNotOpenSaveMenu = __state.SuppressDialog;
            try
            {
                if (__exception != null)
                {
                    __result = false;
                    CarrierSaveIntegration.SaveFailure(__exception.Message, __state.SuppressDialog);
                }
                else if (__result)
                {
                    __state.Files.Commit();
                    // The native notification ran while output still had its temporary name.
                    // Refresh once more only after the final file is in place.
                    try { GameControl.eventManager.TriggerEvent(new SaveFilesChangedEvent(), null); }
                    catch (Exception notificationError) { Main.Log("Saved successfully; save-list refresh failed: " + notificationError.Message); }
                }
                else CarrierSaveIntegration.SaveFailure(
                    "The native game could not finish serialization or disk writing. See the game log for the cause.",
                    __state.SuppressDialog);
            }
            catch (Exception error)
            {
                __result = false;
                CarrierSaveIntegration.SaveFailure(error.Message, __state.SuppressDialog);
            }
            finally
            {
                try { __state.Files.Discard(); }
                catch (Exception cleanupError)
                {
                    // Native plain-save failure can retain an open StreamWriter. Never
                    // delete the destination or pretend that cleanup succeeded.
                    Main.Log("Incomplete temporary save retained at " + __state.Files.TemporaryPath +
                        ": " + cleanupError.Message);
                }
            }
            // SaveAllGameStates normally catches exceptions itself. If another save
            // patch throws, report false instead of propagating after preserving the file.
            return null;
        }
    }

    [HarmonyPatch(typeof(StringSerializationAPI), "Serialize")]
    internal static class CarrierWriteNativeExtension
    {
        private static void Postfix(Type type, ref fsData __result)
        {
            if (type != typeof(SaveStructure) || CarrierSaveIntegration.Session == null) return;
            fsData extension = CarrierSaveIntegration.PreparedSave;
            if (!CarrierSaveIntegration.PreparingNativeSave)
            {
                string json = CarrierSaveIntegration.Session.PrepareSave(CarrierSaveIntegration.Enabled);
                extension = json == null ? null : fsJsonParser.Parse(json);
            }
            if (extension == null) return;
            if (__result == null || !__result.IsDictionary ||
                __result.AsDictionary.ContainsKey(InventoryEnvelope.PropertyName))
                throw new InvalidOperationException("Carrier inventory save root is missing or its extension key is already owned.");
            __result.AsDictionary.Add(InventoryEnvelope.PropertyName, extension);
        }
    }
}
