using System;
using System.Collections.Generic;
using PavonisInteractive.TerraInvicta;
using TMPro;
using UnityEngine;

namespace CarrierOperations.Runtime.UI
{
    public static partial class AviationText
    {
        public static bool IsChinese { get { return String.Equals(Loc.CurrentLanguage, "chs", StringComparison.OrdinalIgnoreCase); } }
        public static string Choose(string chinese, string english) { return IsChinese ? chinese : english; }
        public static string T(string chinese)
        {
            if (IsChinese || String.IsNullOrEmpty(chinese)) return chinese;
            string translated;
            return English.TryGetValue(chinese, out translated) ? translated : chinese;
        }
        public static string Fighter(int tier)
        {
            string[] zh = { "舰载机", "舰载突击机", "先进舰载突击机", "神经协同舰载突击机", "自主舰载突击机" };
            string[] en = { "Carrier aircraft", "Carrier Strike Craft", "Advanced Carrier Strike Craft", "Neurally Integrated Carrier Strike Craft", "Autonomous Carrier Strike Craft" };
            if (tier < 1 || tier > 4) return Choose(zh[0], en[0]);
            string key = "TIShipHullTemplate.displayName.CO_FighterT" + tier;
            string name = Loc.T(key);
            return String.IsNullOrEmpty(name) || name == key ? Choose(zh[tier], en[tier]) : name;
        }
        public static string FighterShort(int tier)
        {
            string[] zh = { "舰载机", "舰载突击机", "先进突击机", "神经协同突击机", "自主突击机" };
            string[] en = { "Aircraft", "Strike craft", "Advanced craft", "Neural craft", "Autonomous craft" };
            return Choose(zh[Math.Max(0, Math.Min(tier, 4))], en[Math.Max(0, Math.Min(tier, 4))]);
        }
        public static void TrackFont(TMP_Text label)
        {
            if (label != null && label.GetComponent<AviationLocalizedCaption>() == null)
                label.gameObject.AddComponent<AviationLocalizedCaption>();
        }
        public static void Bind(TMP_Text label, string caption)
        {
            if (label == null) return;
            TrackFont(label);
            string chinese = null;
            if (English.ContainsKey(caption)) chinese = caption;
            else foreach (KeyValuePair<string, string> pair in English)
                if (pair.Value == caption) { chinese = pair.Key; break; }
            label.GetComponent<AviationLocalizedCaption>().Configure(chinese, caption);
        }
        public static string Hangar(int tier)
        { return Loc.T("TIUtilityModuleTemplate.displayName.CO_HangarT" + tier); }
    }
    // Captions are rebuilt when the native language changes, including on hidden
    // panels. Dynamic labels keep their value and only update the body font.
    internal sealed class AviationLocalizedCaption : MonoBehaviour
    {
        private TMP_Text label;
        private string key;
        private string previous;
        private void Awake() { label = GetComponent<TMP_Text>(); Loc.OnLanguageChangedEvent += Changed; }
        internal void Configure(string chinese, string current) { key = chinese; previous = current; }
        private void Changed()
        {
            if (label == null) return;
            label.font = Loc.CurrentBodyFont;
            if (key != null && label.text == previous) { previous = AviationText.T(key); label.text = previous; }
        }
        private void OnDestroy() { Loc.OnLanguageChangedEvent -= Changed; }
    }
}
