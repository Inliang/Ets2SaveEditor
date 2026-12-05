using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Ets2SaveEditor.Core.Common;
using Ets2SaveEditor.Core.Sii.Model;

namespace Ets2SaveEditor.Core.Domain
{
    /// <summary>
    /// Result of <see cref="FleetDuplicator.RepairMissingVehicleWrappers"/>.
    /// </summary>
    public sealed class WrapperRepairReport
    {
        /// <summary>Number of trucks that got a new player_vehicles wrapper.</summary>
        public int TrucksRepaired { get; internal set; }

        /// <summary>Number of trailers that got a new player_vehicles wrapper.</summary>
        public int TrailersRepaired { get; internal set; }

        /// <summary>Number of license plate placeholders that were rebuilt.</summary>
        public int LicensePlatesRepaired { get; internal set; }

        /// <summary>Human-readable summary for the UI.</summary>
        public string Summary
        {
            get
            {
                string text = "已为 " + TrucksRepaired.ToString(CultureInfo.InvariantCulture) +
                             " 辆卡车、" + TrailersRepaired.ToString(CultureInfo.InvariantCulture) +
                             " 辆挂车补齐游戏所需的车库记录。";
                if (LicensePlatesRepaired > 0)
                {
                    text += "同时修复了 " + LicensePlatesRepaired.ToString(CultureInfo.InvariantCulture) +
                            " 个被写坏的车牌占位文本。";
                }
                return text;
            }
        }
    }

    /// <summary>
    /// Helpers for repairing copies made by older versions of the tool.
    /// <para>
    /// A copy produced by the editor is a deep clone of its source, so it can be
    /// recognised by two facts: it shares the configuration of another unit
    /// (same accessory set / same trailer definition) and its license plate
    /// differs from that unit's plate by exactly one character — the character
    /// the editor used to make the plate unique. Copies of stock vehicles keep
    /// an empty plate, which no game-created vehicle has.
    /// </para>
    /// <para>
    /// Ordinary vehicles deliberately have no player_vehicles wrapper: a real
    /// save keeps only a handful of wrappers (the ones the game itself tracks),
    /// so creating wrappers for every vehicle would be wrong.
    /// </para>
    /// </summary>
    public static class FleetWrapperRepair
    {
        /// <summary>Placeholder for the readable text inside a license plate.</summary>
        private const string TextPlaceholder = "{T}";

        /// <summary>
        /// Finds the units in <paramref name="ids"/> that look like copies made
        /// by the editor and are not referenced by any player_vehicles wrapper.
        /// </summary>
        /// <param name="doc">Document holding the units.</param>
        /// <param name="ids">Unit ids taken from player.trucks / player.trailers.</param>
        /// <param name="covered">Ids already referenced by a wrapper.</param>
        /// <param name="isTrailer">True for trailers, false for trucks.</param>
        public static List<string> DetectCopyCandidates(
            SiiDocument doc, List<string> ids, HashSet<string> covered, bool isTrailer)
        {
            var result = new List<string>();
            if (doc == null || ids == null || ids.Count == 0) return result;

            var plates = new Dictionary<string, string>(StringComparer.Ordinal);
            var signatures = new Dictionary<string, string>(StringComparer.Ordinal);
            int emptyPlateCount = 0;

            foreach (string id in ids)
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;

                string plate = unit.GetString("license_plate") ?? string.Empty;
                plates[id] = plate;
                if (string.IsNullOrEmpty(plate)) emptyPlateCount++;

                signatures[id] = ConfigurationSignature(doc, unit, isTrailer);
            }

            foreach (string id in ids)
            {
                if (covered.Contains(id)) continue;
                if (!plates.ContainsKey(id)) continue;

                string plate = plates[id];
                bool isCopy = false;

                if (string.IsNullOrEmpty(plate))
                {
                    // 游戏自己创建的车牌从不为空；整队只有它没牌 → 工具复制的库存车。
                    isCopy = emptyPlateCount == 1;
                }
                else
                {
                    foreach (string other in ids)
                    {
                        if (other == id) continue;
                        if (!signatures.ContainsKey(other) || !plates.ContainsKey(other)) continue;
                        if (signatures[other] != signatures[id]) continue;

                        string otherPlate = plates[other];
                        if (string.IsNullOrEmpty(otherPlate)) continue;
                        if (!IsSinglePlateMutation(plate, otherPlate)) continue;

                        isCopy = true;
                        break;
                    }
                }

                if (isCopy) result.Add(id);
            }

            return result;
        }

        /// <summary>
        /// Rebuilds license plates whose HTML placeholder markup was broken by
        /// the editor's one-character plate mutation (e.g. <c>&lt;/align&gt;</c>
        /// turned into <c>&lt;/aligo&gt;</c>). The game fails to parse such a
        /// plate, which is what the last line of the game log complains about.
        /// </summary>
        /// <returns>Number of plates that were rebuilt.</returns>
        internal static int RepairLicensePlates(SiiDocument doc, List<string> candidates)
        {
            int repaired = 0;
            if (doc == null || candidates == null || candidates.Count == 0) return repaired;

            // 收集所有含 HTML 的车牌，按「族」分组：国家 + 长度 + 标签数。
            var families = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var plates = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != Constants.VehicleType && unit.Type != Constants.TrailerType) continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate) || plate.IndexOf('<') < 0) continue;

                plates[unit.Id] = plate;
                string key = PlateFamilyKey(plate);
                if (!families.ContainsKey(key)) families[key] = new List<string>();
                families[key].Add(plate);
            }

            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != Constants.VehicleType && unit.Type != Constants.TrailerType) continue;

                string plate = unit.GetString("license_plate");
                if (!string.IsNullOrEmpty(plate)) used.Add(plate);
            }

            foreach (string id in candidates)
            {
                if (!plates.ContainsKey(id)) continue;
                string plate = plates[id];
                string key = PlateFamilyKey(plate);

                List<string> family;
                if (!families.TryGetValue(key, out family) || family.Count == 0) continue;

                string canonical = MostFrequentMaskedTemplate(family);
                if (string.IsNullOrEmpty(canonical)) continue;

                int pipe = plate.IndexOf('|');
                string body = pipe >= 0 ? plate.Substring(0, pipe) : plate;
                string suffix = pipe >= 0 ? plate.Substring(pipe) : string.Empty;

                if (MaskPlateBody(body) == canonical) continue; // 车牌本身是好的

                string text = ExtractVisibleText(body);
                if (string.IsNullOrEmpty(text)) continue; // 图片车牌没有可改文字

                string rebuiltText = MutateText(text, used, suffix);
                if (rebuiltText == null) continue;

                string rebuilt = ApplyTextToTemplate(canonical, rebuiltText) + suffix;
                if (rebuilt == plate) continue;

                var unit = doc.GetUnitById(id);
                if (unit == null) continue;

                unit.SetScalarPreserveStyle("license_plate", rebuilt);
                used.Add(rebuilt);
                plates[id] = rebuilt;
                repaired++;
            }

            return repaired;
        }

        /// <summary>
        /// Signature of a unit's configuration: the accessory set (and the
        /// trailer definition for trailers). Two copies of the same vehicle
        /// share it, while their accessory unit ids differ.
        /// </summary>
        private static string ConfigurationSignature(SiiDocument doc, SiiUnit unit, bool isTrailer)
        {
            var parts = new List<string>();

            if (isTrailer)
            {
                string definition = unit.GetReference("trailer_definition");
                if (!string.IsNullOrEmpty(definition))
                {
                    var defUnit = doc.GetUnitById(definition);
                    string sourceName = defUnit != null ? defUnit.GetString("source_name") : string.Empty;
                    parts.Add("def=" + (string.IsNullOrEmpty(sourceName) ? definition : sourceName));
                }
            }

            var paths = new List<string>();
            foreach (var item in unit.GetArrayItems("accessories"))
            {
                string accessoryId = item.AsReferenceId();
                if (string.IsNullOrEmpty(accessoryId)) continue;

                var accessory = doc.GetUnitById(accessoryId);
                if (accessory == null) continue;

                string path = accessory.GetString("data_path");
                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }
            paths.Sort(StringComparer.Ordinal);
            parts.AddRange(paths);

            return string.Join("|", parts);
        }

        /// <summary>
        /// Returns whether <paramref name="candidate"/> is the plate the editor
        /// produced from <paramref name="source"/>: exactly one character
        /// differs, and it is the last letter or digit of the plate body,
        /// advanced by one step (the editor's uniqueness tweak).
        /// </summary>
        public static bool IsSinglePlateMutation(string candidate, string source)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(source)) return false;

            int candidatePipe = candidate.IndexOf('|');
            int sourcePipe = source.IndexOf('|');
            string candidateBody = candidatePipe >= 0 ? candidate.Substring(0, candidatePipe) : candidate;
            string sourceBody = sourcePipe >= 0 ? source.Substring(0, sourcePipe) : source;
            string candidateSuffix = candidatePipe >= 0 ? candidate.Substring(candidatePipe) : string.Empty;
            string sourceSuffix = sourcePipe >= 0 ? source.Substring(sourcePipe) : string.Empty;

            if (!string.Equals(candidateSuffix, sourceSuffix, StringComparison.Ordinal)) return false;
            if (candidateBody.Length != sourceBody.Length) return false;

            int index = -1;
            for (int i = 0; i < candidateBody.Length; i++)
            {
                if (candidateBody[i] == sourceBody[i]) continue;
                if (index >= 0) return false;
                index = i;
            }
            if (index < 0) return false;

            int lastAlnum = LastAlphanumericIndex(sourceBody);
            if (lastAlnum < 0 || lastAlnum != index) return false;

            return NextAlphanumeric(sourceBody[index]) == candidateBody[index];
        }

        /// <summary>Index of the last ASCII letter or digit, or -1.</summary>
        private static int LastAlphanumericIndex(string text)
        {
            for (int i = text.Length - 1; i >= 0; i--)
            {
                if (IsAsciiAlphaNumeric(text[i])) return i;
            }
            return -1;
        }

        /// <summary>Next letter or digit in the editor's ordering, or the same character.</summary>
        private static char NextAlphanumeric(char c)
        {
            if (c >= '0' && c <= '9') return (char)('0' + ((c - '0' + 1) % 10));
            if (c >= 'a' && c <= 'z') return (char)('a' + ((c - 'a' + 1) % 26));
            if (c >= 'A' && c <= 'Z') return (char)('A' + ((c - 'A' + 1) % 26));
            return c;
        }

        /// <summary>
        /// Extracts the readable text of a license plate, i.e. everything that
        /// is not part of an HTML tag.
        /// </summary>
        public static string ExtractVisibleText(string body)
        {
            if (string.IsNullOrEmpty(body)) return string.Empty;

            var sb = new StringBuilder();
            int index = 0;
            while (index < body.Length)
            {
                if (body[index] == '<')
                {
                    int close = body.IndexOf('>', index);
                    if (close < 0) break;
                    index = close + 1;
                    continue;
                }

                int next = body.IndexOf('<', index);
                string run = next < 0 ? body.Substring(index) : body.Substring(index, next - index);
                if (run.Trim().Length > 0)
                {
                    sb.Append(run.Trim());
                    break;
                }
                if (next < 0) break;
                index = next;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Replaces the readable text of a plate body with a placeholder so
        /// that plates sharing the same markup compare equal.
        /// </summary>
        public static string MaskPlateBody(string body)
        {
            if (string.IsNullOrEmpty(body)) return string.Empty;

            var sb = new StringBuilder();
            int index = 0;
            while (index < body.Length)
            {
                if (body[index] == '<')
                {
                    int close = body.IndexOf('>', index);
                    if (close < 0)
                    {
                        sb.Append(body.Substring(index));
                        break;
                    }
                    sb.Append(body, index, close - index + 1);
                    index = close + 1;
                    continue;
                }

                int next = body.IndexOf('<', index);
                if (next < 0)
                {
                    if (body.Length > index) sb.Append(TextPlaceholder);
                    break;
                }
                if (next > index) sb.Append(TextPlaceholder);
                index = next;
            }

            return sb.ToString();
        }

        /// <summary>Puts the given text back into a masked plate template.</summary>
        private static string ApplyTextToTemplate(string template, string text)
        {
            int index = template.IndexOf(TextPlaceholder, StringComparison.Ordinal);
            if (index < 0) return template;

            string head = template.Substring(0, index) + text;
            string tail = template.Substring(index + TextPlaceholder.Length)
                              .Replace(TextPlaceholder, string.Empty);
            return head + tail;
        }

        /// <summary>
        /// Key of a license plate "family": country, length and tag count.
        /// The editor's one-character mutation keeps all three stable, so a
        /// broken plate still lands in the same family as its intact siblings.
        /// </summary>
        private static string PlateFamilyKey(string plate)
        {
            int pipe = plate.LastIndexOf('|');
            string country = pipe >= 0 ? plate.Substring(pipe + 1) : string.Empty;
            string body = pipe >= 0 ? plate.Substring(0, pipe) : plate;

            int tags = 0;
            foreach (char c in body)
            {
                if (c == '<') tags++;
            }

            return country + "|" + body.Length.ToString(CultureInfo.InvariantCulture) +
                   "|" + tags.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Returns the masked template that most plates of a family use.</summary>
        private static string MostFrequentMaskedTemplate(List<string> plates)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string plate in plates)
            {
                int pipe = plate.IndexOf('|');
                string body = pipe >= 0 ? plate.Substring(0, pipe) : plate;
                string masked = MaskPlateBody(body);
                if (string.IsNullOrEmpty(masked)) continue;

                int count;
                counts.TryGetValue(masked, out count);
                counts[masked] = count + 1;
            }

            string best = string.Empty;
            int bestCount = 0;
            foreach (var pair in counts)
            {
                if (pair.Value > bestCount)
                {
                    bestCount = pair.Value;
                    best = pair.Key;
                }
            }
            return best;
        }

        /// <summary>
        /// Changes the last letter or digit of a plate text so that the
        /// resulting plate is unique. Returns null when no unique text exists.
        /// </summary>
        private static string MutateText(string text, HashSet<string> used, string suffix)
        {
            char[] chars = text.ToCharArray();
            for (int pos = chars.Length - 1; pos >= 0; pos--)
            {
                char original = chars[pos];
                if (!IsAsciiAlphaNumeric(original)) continue;

                for (int delta = 1; delta < 36; delta++)
                {
                    char candidate = MutateChar(original, delta);
                    if (candidate == original) continue;

                    chars[pos] = candidate;
                    string plate = new string(chars) + suffix;
                    if (!used.Contains(plate)) return new string(chars);
                }

                chars[pos] = original;
            }

            for (int n = 1; ; n++)
            {
                string plate = text + n.ToString(CultureInfo.InvariantCulture) + suffix;
                if (!used.Contains(plate)) return text + n.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>Returns whether the character is an ASCII letter or digit.</summary>
        private static bool IsAsciiAlphaNumeric(char c)
        {
            return (c >= '0' && c <= '9') ||
                   (c >= 'a' && c <= 'z') ||
                   (c >= 'A' && c <= 'Z');
        }

        /// <summary>Cycles an ASCII letter or digit by <paramref name="delta"/>.</summary>
        private static char MutateChar(char c, int delta)
        {
            if (c >= '0' && c <= '9') return (char)('0' + ((c - '0' + delta) % 10));
            if (c >= 'a' && c <= 'z') return (char)('a' + ((c - 'a' + delta) % 26));
            if (c >= 'A' && c <= 'Z') return (char)('A' + ((c - 'A' + delta) % 26));
            return c;
        }
    }
}
