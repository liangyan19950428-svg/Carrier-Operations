// Build for x64 using this game's Steamworks.NET. This tool cannot create Workshop items.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Steamworks;

internal static class WorkshopUpdate
{
    static readonly AppId_t App = new AppId_t(1176470u);
    static readonly PublishedFileId_t Item = new PublishedFileId_t(3832204754ul);
    const string Title = "Carrier Operations - 航母与舰载机";
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static T Poll<T>(SteamAPICall_t handle, int timeout, Action progress) where T:struct
    {
        Require(handle != SteamAPICall_t.Invalid, "Invalid Steam call");
        bool done = false, failed = false;
        T value = default(T);
        using (var result = CallResult<T>.Create((data, io) => { value = data; failed = io; done = true; }))
        {
            result.Set(handle);
            var clock = Stopwatch.StartNew();
            long next = 1500;
            while (!done)
            {
                SteamAPI.RunCallbacks();
                if (done) break;
                if (clock.Elapsed.TotalSeconds > timeout) throw new TimeoutException("Steam callback timed out. Check remote state before any retry.");
                if (progress != null && clock.ElapsedMilliseconds >= next) { progress(); next += 5000; }
                Thread.Sleep(80);
            }
        }
        Require(!failed, "Steam reported an I/O failure");
        return value;
    }
    static SteamUGCDetails_t Query()
    {
        var q = SteamUGC.CreateQueryUGCDetailsRequest(new[] {Item}, 1);
        Require(q != UGCQueryHandle_t.Invalid, "Cannot create item query");
        try
        {
            Require(SteamUGC.SetReturnLongDescription(q, true), "Cannot request description");
            SteamUGC.SetAllowCachedResponse(q, 0);
            var result = Poll<SteamUGCQueryCompleted_t>(SteamUGC.SendQueryUGCRequest(q), 35, null);
            Require(result.m_eResult == EResult.k_EResultOK && result.m_unNumResultsReturned == 1,
                "Item query: " + result.m_eResult + ", count " + result.m_unNumResultsReturned);
            SteamUGCDetails_t d;
            Require(SteamUGC.GetQueryUGCResult(q, 0, out d) && d.m_eResult == EResult.k_EResultOK, "No result for item");
            Require(d.m_nConsumerAppID == App && d.m_nPublishedFileId == Item && d.m_rgchTitle == Title,
                "Unexpected Workshop target");
            Require(d.m_ulSteamIDOwner == SteamUser.GetSteamID().m_SteamID, "Active Steam account does not own this item");
            Require(!d.m_bBanned && d.m_eVisibility == ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPublic,
                "Workshop item status changed");
            Console.WriteLine("Verified item={0}, app={1}, owner=active, visibility=public, updated={2}, content={3}, size={4}, tags={5}, cached={6}",
                Item, App, d.m_rtimeUpdated, d.m_hFile, d.m_ulTotalFilesSize, d.m_rgchTags, result.m_bCachedData);
            return d;
        }
        finally { SteamUGC.ReleaseQueryUGCRequest(q); }
    }
    static string Normalize(string text) { return text.Replace("\r\n", "\n").Trim(); }
    static int Run(string[] args)
    {
        var d = Query();
        string root = Path.GetFullPath(args[1]);
        if (args[0] == "inspect")
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "description.txt"), d.m_rgchDescription, Utf8);
            File.WriteAllText(Path.Combine(root, "stamp.txt"), d.m_rtimeUpdated + "/" + d.m_hFile, Utf8);
            File.WriteAllText(Path.Combine(root, "tags.txt"), d.m_rgchTags, Utf8);
            return 0;
        }
        Require(args[0] == "publish" && args.Length == 3, "Invalid action");
        Require(File.ReadAllText(Path.Combine(root, "stamp.txt")) == d.m_rtimeUpdated + "/" + d.m_hFile &&
            Normalize(File.ReadAllText(Path.Combine(root, "description.txt"))) == Normalize(d.m_rgchDescription),
            "The remote item has changed. Review before updating.");
        string folder = Path.GetFullPath(args[2]);
        string content = Path.Combine(folder,"content");
        string description = File.ReadAllText(Path.Combine(folder,"new-description.txt"), Utf8);
        string note = File.ReadAllText(Path.Combine(folder,"changes.txt"), Utf8);
        Require(Utf8.GetByteCount(description) < 8000 && description.Length > 0 && note.Length > 0 &&
            Normalize(description) != Normalize(d.m_rgchDescription) && File.Exists(Path.Combine(content,"CarrierOperations.dll")) &&
            File.Exists(Path.Combine(content,"WorkshopItemInfo.xml")), "Invalid staged release");
        var u = SteamUGC.StartItemUpdate(App,Item);
        Require(u != UGCUpdateHandle_t.Invalid, "Invalid update handle");
        Require(SteamUGC.SetItemContent(u,content), "Failed to set item files");
        Require(SteamUGC.SetItemDescription(u,description), "Failed to set item description");
        string receipt = Path.Combine(folder, "receipt.txt");
        using (var log = new StreamWriter(new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.Read), Utf8))
        {
            log.AutoFlush = true;
            log.WriteLine("Submitting {0:u} item {1} baseline {2}/{3}", DateTime.UtcNow, Item, d.m_rtimeUpdated, d.m_hFile);
            var res = Poll<SubmitItemUpdateResult_t>(SteamUGC.SubmitItemUpdate(u,note), 360, () => {
                ulong sent,total;
                var status=SteamUGC.GetItemUpdateProgress(u,out sent,out total);
                Console.WriteLine("{0} {1}/{2}",status,sent,total);
            });
            string line = String.Format("Steam result={0}, item={1}, needsAgreement={2}",res.m_eResult,res.m_nPublishedFileId,res.m_bUserNeedsToAcceptWorkshopLegalAgreement);
            Console.WriteLine(line);
            log.WriteLine(line);
            Require(res.m_eResult == EResult.k_EResultOK && res.m_nPublishedFileId == Item &&
                !res.m_bUserNeedsToAcceptWorkshopLegalAgreement, "Update not confirmed");
        }
        return 0;
    }
    static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Utf8;
            Require(args.Length >= 2 && (args[0]=="inspect" || args[0]=="publish"), "Use inspect or publish");
            string error;
            var init = SteamAPI.InitEx(out error);
            Require(init == ESteamAPIInitResult.k_ESteamAPIInitResult_OK, "Steam init: " + init + " " + error);
            try
            {
                CallbackDispatcher.ExceptionHandler = e => Console.Error.WriteLine(e.Message);
                Require(SteamUser.BLoggedOn() && SteamUtils.GetAppID() == App, "Steam is offline or AppID is incorrect");
                return Run(args);
            }
            finally { SteamAPI.Shutdown(); }
        }
        catch (Exception e) { Console.Error.WriteLine(e.ToString()); return 1; }
    }
}
