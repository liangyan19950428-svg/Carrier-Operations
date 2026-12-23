using System;
using System.Collections.Generic;

namespace CarrierOperations.Runtime.Hangars
{
    // Deliberately independent of Unity. New hangars occupy one ordinary utility
    // slot; the old adjacent service placeholders remain readable in saved designs.
    public sealed class HangarLayoutEntry
    {
        public int Slot;
        public string Module;
        public HangarLayoutEntry(int slot, string module) { Slot = slot; Module = module; }
    }

    public static class HangarPairLayout
    {
        public static int Tier(string name, out bool service)
        {
            service = false;
            if (String.IsNullOrEmpty(name)) return 0;
            string prefix = "CO_HangarT";
            if (name.StartsWith("CO_HangarServiceT", StringComparison.Ordinal))
            {
                prefix = "CO_HangarServiceT";
                service = true;
            }
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.Length != prefix.Length + 1)
                return 0;
            char digit = name[name.Length - 1];
            return digit >= '1' && digit <= '4' ? digit - '0' : 0;
        }

        public static bool IsHangar(string name)
        {
            bool service;
            return Tier(name, out service) != 0;
        }

        public static bool IsService(string name)
        {
            bool service;
            return Tier(name, out service) != 0 && service;
        }

        public static bool ContainsHangar(IList<HangarLayoutEntry> entries)
        {
            foreach (HangarLayoutEntry entry in entries)
                if (IsHangar(entry.Module)) return true;
            return false;
        }

        public static int Mate(IList<int> utilitySlots, int slot)
        {
            int index = utilitySlots.IndexOf(slot);
            if (index < 0) return -1;
            int mate = index ^ 1;
            return mate < utilitySlots.Count ? utilitySlots[mate] : -1;
        }

        public static string PairLabel(IList<int> utilitySlots, int slot)
        {
            int index = utilitySlots.IndexOf(slot);
            int mate = Mate(utilitySlots, slot);
            if (index < 0 || mate < 0) return UI.AviationText.T("该设备格没有配对格");
            int first = (index / 2) * 2 + 1;
            return UI.AviationText.T("设备格 #") + first + UI.AviationText.T(" 与 #") + (first + 1);
        }

        // Only an actual old service module creates a mate. Adjacent new hangars
        // are independent and must never be deleted or charged as a pair.
        public static int LegacyServiceSlot(IList<int> utilitySlots,
            IList<HangarLayoutEntry> entries, int mainSlot)
        {
            HangarLayoutEntry main = Find(entries, mainSlot);
            bool service;
            int tier = main == null ? 0 : Tier(main.Module, out service);
            if (tier == 0 || IsService(main.Module)) return -1;
            int mate = Mate(utilitySlots, mainSlot);
            HangarLayoutEntry other = Find(entries, mate);
            return other != null && other.Module == "CO_HangarServiceT" + tier ? mate : -1;
        }

        public static bool Validate(IList<int> utilitySlots, IList<HangarLayoutEntry> entries, out string reason)
        {
            reason = null;
            if (!ContainsHangar(entries)) return true;
            Dictionary<int, HangarLayoutEntry> occupied = new Dictionary<int, HangarLayoutEntry>();
            foreach (HangarLayoutEntry entry in entries)
            {
                if (IsEmpty(entry.Module)) continue;
                if (!utilitySlots.Contains(entry.Slot))
                {
                    reason = UI.AviationText.T("机库配置无效：机库必须安装在设备格中。");
                    return false;
                }
                if (occupied.ContainsKey(entry.Slot))
                {
                    reason = UI.AviationText.T("多个模块占用了同一设备格，请移除冲突的模块后保存。");
                    return false;
                }
                occupied.Add(entry.Slot, entry);
            }
            foreach (HangarLayoutEntry entry in occupied.Values)
            {
                bool service;
                int tier = Tier(entry.Module, out service);
                if (tier == 0 || !service) continue;
                int mate = Mate(utilitySlots, entry.Slot);
                HangarLayoutEntry other;
                if (mate < 0 || !occupied.TryGetValue(mate, out other))
                {
                    reason = UI.AviationText.T("此整备舱已停用，请移除后保存设计。");
                    return false;
                }
                bool otherService;
                int otherTier = Tier(other.Module, out otherService);
                if (tier != otherTier || service == otherService)
                {
                    reason = UI.AviationText.T("此整备舱与机库不匹配，请移除整备舱并保留机库。");
                    return false;
                }
            }
            return true;
        }

        public static bool CanInstall(IList<int> utilitySlots, IList<HangarLayoutEntry> entries,
            int slot, string module, out string reason)
        {
            bool service;
            int tier = Tier(module, out service);
            if (tier == 0 || service)
            {
                reason = UI.AviationText.T("此整备舱已停用，不能新装；请选择机库模块。");
                return false;
            }
            if (!utilitySlots.Contains(slot))
            {
                reason = UI.AviationText.T("机库需要一个普通设备格。");
                return false;
            }
            if (!Validate(utilitySlots, entries, out reason)) return false;
            foreach (HangarLayoutEntry entry in entries)
                if (entry.Slot == slot &&
                    !IsEmpty(entry.Module) && !IsHangar(entry.Module))
                {
                    reason = UI.AviationText.T("此设备格已有普通模块，请先移除后再安装机库。");
                    return false;
                }
            reason = null;
            return true;
        }

        public static bool TryInstall(IList<int> utilitySlots, IList<HangarLayoutEntry> entries,
            int slot, string module, out List<HangarLayoutEntry> result, out string reason)
        {
            result = null;
            if (!CanInstall(utilitySlots, entries, slot, module, out reason)) return false;
            int mate = LegacyServiceSlot(utilitySlots, entries, slot);
            result = WithoutSlots(entries, slot, mate);
            result.Add(new HangarLayoutEntry(slot, module));
            return Validate(utilitySlots, result, out reason);
        }

        public static bool TryRemove(IList<int> utilitySlots, IList<HangarLayoutEntry> entries,
            int slot, out List<HangarLayoutEntry> result, out string reason)
        {
            result = null;
            reason = null;
            HangarLayoutEntry target = Find(entries, slot);
            if (target == null || !IsHangar(target.Module))
            {
                reason = UI.AviationText.T("所选设备格中没有机库。");
                return false;
            }
            // Removing a legacy service placeholder frees only that slot. Removing
            // its main also removes the now-useless placeholder, never another main.
            int mate = IsService(target.Module) ? -1 : LegacyServiceSlot(utilitySlots, entries, slot);
            result = WithoutSlots(entries, slot, mate);
            return true;
        }

        public static HangarLayoutEntry Find(IList<HangarLayoutEntry> entries, int slot)
        {
            foreach (HangarLayoutEntry entry in entries)
                if (entry.Slot == slot && !IsEmpty(entry.Module)) return entry;
            return null;
        }

        public static bool IsEmpty(string name) { return String.IsNullOrEmpty(name) || name == "Empty"; }

        private static List<HangarLayoutEntry> WithoutSlots(IList<HangarLayoutEntry> entries, int a, int b)
        {
            List<HangarLayoutEntry> result = new List<HangarLayoutEntry>();
            foreach (HangarLayoutEntry entry in entries)
                if (entry.Slot != a && entry.Slot != b)
                    result.Add(new HangarLayoutEntry(entry.Slot, entry.Module));
            return result;
        }
    }
}
