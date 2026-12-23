using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CarrierOperations.Core
{
    // Names are data; allocation and numbering never depend on the current UI language.
    public static class SquadronCallsigns
    {
        public static IList<string> ReadAirAnimals(TextReader reader)
        {
            if (reader == null) throw new ArgumentNullException("reader");
            List<string> result = new List<string>();
            HashSet<string> unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] row in ReadCsv(reader))
            {
                if (row.Length < 3 || row[0].Trim('\uFEFF', ' ') != "AirAnimals") continue;
                string name = row[2].Trim();
                if (ValidName(name) && unique.Add(name)) result.Add(name);
            }
            return result;
        }

        // Supports quoted fields, embedded commas/newlines and escaped double quotes.
        private static IEnumerable<string[]> ReadCsv(TextReader reader)
        {
            List<string> row = new List<string>();
            StringBuilder field = new StringBuilder();
            bool quoted = false;
            int code;
            while ((code = reader.Read()) >= 0)
            {
                char c = (char)code;
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (reader.Peek() == '"') { reader.Read(); field.Append('"'); }
                        else quoted = false;
                    }
                    else field.Append(c);
                    continue;
                }
                if (c == '"' && field.Length == 0) { quoted = true; continue; }
                if (c == ',') { row.Add(field.ToString()); field.Length = 0; continue; }
                if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && reader.Peek() == '\n') reader.Read();
                    row.Add(field.ToString()); field.Length = 0;
                    yield return row.ToArray(); row.Clear();
                    continue;
                }
                field.Append(c);
            }
            if (quoted) throw new InvalidDataException("Unterminated callsign CSV field.");
            if (field.Length != 0 || row.Count != 0)
            { row.Add(field.ToString()); yield return row.ToArray(); }
        }

        public static bool ValidName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 96) return false;
            foreach (char c in name)
                if (Char.IsControl(c) || c == '<' || c == '>') return false;
            return true;
        }

        public static string Allocate(IList<string> names, ISet<string> reserved)
        {
            if (names == null || names.Count == 0 || reserved == null)
                throw new ArgumentException("A callsign catalog and reservation set are required.");
            for (int batch = 1; batch <= reserved.Count + 1; batch++)
                foreach (string stem in names)
                {
                    if (!ValidName(stem) || stem.Length > 64) continue;
                    string candidate = stem + (batch == 1 ? "" : " " + BatchNumber(batch));
                    if (reserved.Add(candidate)) return candidate;
                }
            throw new InvalidOperationException("No valid squadron callsign is available.");
        }

        private static string BatchNumber(int number)
        {
            // Decimal continuation keeps huge campaigns readable and names bounded.
            if (number > 3999) return number.ToString(CultureInfo.InvariantCulture);
            int[] values = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
            string[] symbols = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
            StringBuilder result = new StringBuilder();
            for (int i = 0; i < values.Length; i++)
                while (number >= values[i]) { result.Append(symbols[i]); number -= values[i]; }
            return result.ToString();
        }

        public static string AircraftName(string squadron, int number)
        {
            if (!ValidName(squadron) || number < 1 || number > HangarState.Capacity)
                throw new ArgumentException("Invalid aircraft callsign identity.");
            return squadron + "-" + number.ToString(CultureInfo.InvariantCulture);
        }
    }
}
