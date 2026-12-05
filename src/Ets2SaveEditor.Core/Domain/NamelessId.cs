using System;
using System.Globalization;
using Ets2SaveEditor.Core.Sii.Model;

namespace Ets2SaveEditor.Core.Domain
{
    /// <summary>
    /// Allocates fresh ids in the game's nameless format
    /// (<c>_nameless.250.c690.b078</c>).
    /// <para>
    /// The three hexadecimal groups are treated as one 48-bit big-endian
    /// number. A new id is derived from the highest existing nameless id and
    /// checked against the document index, so it can never collide with an
    /// existing unit — including units created earlier in the same operation.
    /// </para>
    /// </summary>
    public static class NamelessId
    {
        private const string Prefix = "_nameless.";
        private const ulong Step = 0x10UL;
        private const ulong MaxValue = 0xFFFFFFFFFFFFUL;
        private const ulong FirstValue = 0x000100000000UL;

        /// <summary>
        /// Returns the next unused nameless id in <paramref name="doc"/>.
        /// </summary>
        /// <param name="doc">Document whose units must not collide with the new id.</param>
        /// <returns>A fresh id formatted as <c>_nameless.x.yyyy.zzzz</c>.</returns>
        /// <exception cref="ArgumentNullException">When <paramref name="doc"/> is null.</exception>
        /// <exception cref="InvalidOperationException">When the 48-bit id space is exhausted.</exception>
        public static string Next(SiiDocument doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            ulong highest = 0;
            bool found = false;

            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                ulong value;
                if (!TryParse(unit.Id, out value)) continue;

                found = true;
                if (value > highest) highest = value;
            }

            ulong candidate = found ? highest : FirstValue;

            while (true)
            {
                if (candidate > MaxValue - Step)
                {
                    throw new InvalidOperationException("No more nameless unit ids are available.");
                }

                candidate += Step;
                string id = Format(candidate);
                if (doc.GetUnitById(id) == null) return id;
            }
        }

        /// <summary>
        /// Parses the three hexadecimal groups of a nameless id into a single
        /// 48-bit number.
        /// </summary>
        /// <summary>
        /// Parses a nameless id into its 48-bit number, or null when the id is
        /// not a nameless id. Used to tell which of two units is older.
        /// </summary>
        public static ulong? ParseValue(string id)
        {
            ulong value;
            return TryParse(id, out value) ? value : (ulong?)null;
        }

        private static bool TryParse(string id, out ulong value)
        {
            value = 0;
            if (string.IsNullOrEmpty(id) || !id.StartsWith(Prefix, StringComparison.Ordinal)) return false;

            string[] parts = id.Substring(Prefix.Length).Split('.');
            if (parts.Length != 3) return false;

            ulong[] groups = new ulong[3];
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length < 1 || part.Length > 4) return false;

                ulong group;
                if (!ulong.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out group)) return false;
                if (group > 0xFFFFUL) return false;
                groups[i] = group;
            }

            value = (groups[0] << 32) | (groups[1] << 16) | groups[2];
            return true;
        }

        /// <summary>Formats a 48-bit number in the game's nameless id format.</summary>
        private static string Format(ulong value)
        {
            ulong high = (value >> 32) & 0xFFFFUL;
            ulong mid = (value >> 16) & 0xFFFFUL;
            ulong low = value & 0xFFFFUL;

            return Prefix +
                   high.ToString("x", CultureInfo.InvariantCulture) + "." +
                   mid.ToString("x4", CultureInfo.InvariantCulture) + "." +
                   low.ToString("x4", CultureInfo.InvariantCulture);
        }
    }
}
