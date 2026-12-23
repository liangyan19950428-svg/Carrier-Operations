using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using CarrierOperations.Runtime.UI;
using TMPro;

namespace UnityEngine
{
    public class GameObject { public T AddComponent<T>() { return default(T); } }
    public class MonoBehaviour { public GameObject gameObject = new GameObject(); public T GetComponent<T>() { return default(T); } }
}
namespace TMPro
{
    public class TMP_FontAsset { }
    public class TMP_Text : UnityEngine.MonoBehaviour { public string text; public TMP_FontAsset font; }
}
namespace PavonisInteractive.TerraInvicta
{
    public static class Loc
    {
        public static string CurrentLanguage = "en";
        public static string OverrideName;
        public static TMP_FontAsset CurrentBodyFont { get { return new TMP_FontAsset(); } }
        public static event Action OnLanguageChangedEvent;
        public static string T(string key) { return OverrideName ?? key; }
        public static void Change(string language) { CurrentLanguage = language; if (OnLanguageChangedEvent != null) OnLanguageChangedEvent(); }
    }
}
class LocalizationHarness
{
    static int checks;
    static void Equal(string actual, string expected) { checks++; if (actual != expected) throw new Exception(actual + " != " + expected); }
    static void Main()
    {
        var table = (Dictionary<string, string>)typeof(AviationText).GetField("English", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        foreach (var row in table)
        {
            PavonisInteractive.TerraInvicta.Loc.Change("chs"); Equal(AviationText.T(row.Key), row.Key);
            PavonisInteractive.TerraInvicta.Loc.Change("en"); Equal(AviationText.T(row.Key), row.Value);
            checks++; if (Regex.IsMatch(row.Value, "[一-龥]")) throw new Exception("Chinese in English text: " + row.Value);
            checks++; if (String.IsNullOrWhiteSpace(row.Value)) throw new Exception("Empty English translation");
            PavonisInteractive.TerraInvicta.Loc.Change("deu"); Equal(AviationText.T(row.Key), row.Value);
        }
        PavonisInteractive.TerraInvicta.Loc.Change("chs"); Equal(AviationText.Fighter(4), "自主舰载突击机");
        PavonisInteractive.TerraInvicta.Loc.Change("en"); Equal(AviationText.Fighter(4), "Autonomous Carrier Strike Craft");
        Equal(AviationText.FighterShort(3), "Neural craft");
        PavonisInteractive.TerraInvicta.Loc.Change("chs"); Equal(AviationText.FighterShort(3), "神经协同突击机");
        PavonisInteractive.TerraInvicta.Loc.OverrideName = "Native localized hull name";
        Equal(AviationText.Fighter(2), "Native localized hull name");
        Equal(AviationText.Choose("中", "English"), "中");
        PavonisInteractive.TerraInvicta.Loc.Change("en"); Equal(AviationText.Choose("中", "English"), "English");
        Console.WriteLine("PASS: " + checks + " language-switch, fallback and translation checks across " + table.Count + " runtime strings.");
    }
}

