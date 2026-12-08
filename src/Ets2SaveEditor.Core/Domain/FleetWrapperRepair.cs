using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text;
using Ets2SaveEditor.Core.Common;
using Ets2SaveEditor.Core.Sii.Model;

namespace Ets2SaveEditor.Core.Domain
{
    /// <summary>
    /// Result of <see cref="FleetDuplicator.RepairCopyLicensePlates"/>.
    /// </summary>
    public sealed class WrapperRepairReport
    {
        /// <summary>Number of license plates whose broken markup was rebuilt.</summary>
        public int LicensePlatesRepaired { get; internal set; }

        /// <summary>Number of copies that got a generated license plate.</summary>
        public int EmptyPlatesFilled { get; internal set; }

        /// <summary>
        /// The ids of the copies that were recognised while repairing.
        /// <para>
        /// 修好车牌之后，这些副本就不再满足「车牌与某辆原车差一个字符」的识别特征，
        /// 删除功能将认不出它们。把这份名单交给
        /// <c>FleetDuplicator.DeleteCopies(doc, knownCopyIds)</c>，就能在同一次会话里
        /// 先修后删，一次清干净。
        /// </para>
        /// </summary>
        public List<string> RepairedCopyIds { get; } = new List<string>();

        /// <summary>Human-readable summary for the UI.</summary>
        public string Summary
        {
            get
            {
                if (LicensePlatesRepaired == 0 && EmptyPlatesFilled == 0)
                {
                    return "没有发现需要修复的副本车牌。";
                }

                var sb = new StringBuilder();
                if (LicensePlatesRepaired > 0)
                {
                    sb.Append("已修复 " + LicensePlatesRepaired.ToString(CultureInfo.InvariantCulture) +
                              " 个被写坏的车牌占位文本");
                }
                if (EmptyPlatesFilled > 0)
                {
                    if (sb.Length > 0) sb.Append("，");
                    sb.Append("已为 " + EmptyPlatesFilled.ToString(CultureInfo.InvariantCulture) +
                              " 辆空车牌副本补上合法车牌");
                }
                return sb.ToString() + "。";
            }
        }
    }

    /// <summary>
    /// Helpers for repairing the license plates of copies made by older
    /// versions of the tool.
    /// <para>
    /// A copy produced by the editor is a deep clone of its source, so it can be
    /// recognised by two facts: it shares the configuration of another unit
    /// (same accessory set / same trailer definition) and its license plate
    /// differs from that unit's plate by exactly one character — the character
    /// the editor used to make the plate unique. Copies of stock vehicles keep
    /// an empty plate, which no game-created vehicle has.
    /// </para>
    /// <para>
    /// 这里只处理车牌：早期版本改车牌唯一性时改到了 HTML 占位文本的标签或属性
    /// 上（例如 &lt;/align&gt; 变成 &lt;/aligo&gt;），游戏解析车牌失败
    /// （game.log: "Failed to decompose license plate:"），副本因此在游戏里一操作
    /// 就崩。player_vehicles 包装与 trailer_def 都不在这里处理。
    /// </para>
    /// </summary>
    public static class FleetWrapperRepair
    {
        /// <summary>Placeholder for the readable text inside a license plate.</summary>
        private const string TextPlaceholder = "{T}";

        /// <summary>
        /// Units whose plate needs <b>repair</b>: no plate at all, or a plate whose
        /// markup differs from the template the rest of its family uses.
        /// <para>
        /// ⚠️ 这是<b>修复判据，不是删除判据</b>，不可当作「可证明副本」的硬证据：
        /// 模板分组键（国家 + 长度 + 标签数 + 图片 src，见 <see cref="PlateFamilyKey"/>）
        /// 粒度不足，因此「车牌完全合法、只是数字属性不同」（如 <c>right=148</c> vs
        /// <c>right=149</c>）也会被判为「模板不一致」。按此删除会误删玩家原车。
        /// </para>
        /// <para>
        /// 用途仅限：<see cref="RepairLicensePlates"/> / <see cref="FillEmptyLicensePlates"/>
        /// 重建车牌（只改车牌文本，不动车辆），以及
        /// <see cref="FleetCopyDetector.DetectTemplateMismatchCopies"/> 提取低置信清单
        /// 供用户二次确认。真正的删除硬证据见
        /// <see cref="FleetCopyDetector.DetectProvableCopies"/>：只看空牌、客观非法
        /// 标记（<see cref="LicensePlateRules.IsValidLicensePlate"/>）与克隆 def。
        /// </para>
        /// </summary>
        public static List<string> DetectDamagedPlates(SiiDocument doc, SiiUnit player)
        {
            var result = new List<string>();
            if (doc == null || player == null) return result;

            var families = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            foreach (string id in ReferenceIdsOf(player, "trucks").Concat(ReferenceIdsOf(player, "trailers")))
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate))
                {
                    result.Add(id);
                    continue;
                }

                string key = PlateFamilyKey(plate);
                if (!families.ContainsKey(key)) families[key] = new List<string>();
                families[key].Add(plate);
            }

            foreach (string id in ReferenceIdsOf(player, "trucks").Concat(ReferenceIdsOf(player, "trailers")))
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate)) continue;

                List<string> family;
                if (!families.TryGetValue(PlateFamilyKey(plate), out family) || family.Count == 0) continue;

                string canonical = MostFrequentMaskedTemplate(family);
                if (string.IsNullOrEmpty(canonical)) continue;

                int pipe = plate.IndexOf('|');
                string body = pipe >= 0 ? plate.Substring(0, pipe) : plate;
                if (MaskPlateBody(body) == canonical) continue;

                result.Add(id);
            }

            return result;
        }

        /// <summary>Reads the unit ids of an array attribute.</summary>
        private static List<string> ReferenceIdsOf(SiiUnit unit, string name)
        {
            var result = new List<string>();
            foreach (var item in unit.GetArrayItems(name))
            {
                string id = item.AsReferenceId();
                if (!string.IsNullOrEmpty(id)) result.Add(id);
            }
            return result;
        }

        /// <summary>
        /// Finds the units in <paramref name="ids"/> that look like copies made
        /// by the editor and are not referenced by any player_vehicles wrapper.
        /// <para>
        /// <paramref name="ids"/> 必须是**玩家自有**的车 / 挂车 id（来自
        /// <c>player.trucks</c> / <c>player.trailers</c>）。这是「空车牌 = 工具
        /// 复制的库存车」这一推断成立的前提：游戏给自有车的车牌从不为空
        /// （8 份存档实测自有车空牌恒为 0），空车牌只属于经销商库存车
        /// （<c>used_truck_offer.truck</c> 指向的那些），而库存车不在玩家清单里。
        /// 因此玩家清单里的空牌一定是工具把库存车复制成了自有车 —— 无论车队里
        /// 有几辆空牌，都按副本处理（哪怕找不到同族的有牌原型车，它也仍然是
        /// 非法状态，补牌比留空好）。
        /// </para>
        /// </summary>
        /// <param name="doc">Document holding the units.</param>
        /// <param name="ids">Unit ids taken from player.trucks / player.trailers (owned units only).</param>
        /// <param name="covered">Ids already referenced by a wrapper.</param>
        /// <param name="isTrailer">True for trailers, false for trucks.</param>
        public static List<string> DetectCopyCandidates(
            SiiDocument doc, List<string> ids, HashSet<string> covered, bool isTrailer)
        {
            var result = new List<string>();
            if (doc == null || ids == null || ids.Count == 0) return result;

            var plates = new Dictionary<string, string>(StringComparer.Ordinal);
            var signatures = new Dictionary<string, string>(StringComparer.Ordinal);
            int emptyPlateCount = 0; // 仅用于统计（空牌一律视为副本候选）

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
                    // 游戏自有车的车牌从不为空：空牌只出现在经销商库存车
                    // （used_truck_offer 指向的那些），而库存车不在 player.trucks /
                    // player.trailers 里。因此玩家车队里出现空牌，一定是工具把
                    // 库存车复制成了自有车 —— 一律视为副本候选。
                    // （早期版本要求「整队只有它一个空牌」，2 辆以上就会漏掉，
                    //  存档里就会留下仍然会让游戏闪退的空牌自有车。）
                    isCopy = true;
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
        /// Gives every copy with an empty license plate a legal, unique plate.
        /// <para>
        /// 经销商库存车没有车牌；旧版工具复制它们时会产出空车牌的自有车，
        /// 游戏解析空车牌会失败（game.log: "Failed to decompose license plate:"）。
        /// 这里按存档里现有车牌的格式（含国家后缀）生成一个全局唯一的车牌。
        /// </para>
        /// </summary>
        /// <returns>Number of plates that were filled.</returns>
        public static int FillEmptyLicensePlates(SiiDocument doc, List<string> candidates)
        {
            int filled = 0;
            if (doc == null || candidates == null || candidates.Count == 0) return filled;

            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != Constants.VehicleType && unit.Type != Constants.TrailerType) continue;

                string plate = unit.GetString("license_plate");
                if (!string.IsNullOrEmpty(plate)) used.Add(plate);
            }

            string suffix = MostCommonCountrySuffix(doc);
            string template = FindIntactPlateTemplate(doc, suffix);
            if (string.IsNullOrEmpty(template)) template = FindPlateTemplate(doc, suffix);
            if (string.IsNullOrEmpty(template)) template = FindPlateTemplate(doc, string.Empty);

            foreach (string id in candidates)
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;

                string plate = unit.GetString("license_plate");
                if (!string.IsNullOrEmpty(plate)) continue;

                string generated = BuildPlateFromTemplate(doc, template, suffix, used);
                if (string.IsNullOrEmpty(generated)) continue;

                unit.SetScalarPreserveStyle("license_plate", generated);
                used.Add(generated);
                filled++;
            }

            return filled;
        }

        /// <summary>The country suffix used by most plates of the save.</summary>
        private static string MostCommonCountrySuffix(SiiDocument doc)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != Constants.VehicleType && unit.Type != Constants.TrailerType) continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate)) continue;

                int pipe = plate.LastIndexOf('|');
                if (pipe < 0 || pipe >= plate.Length - 1) continue;

                string country = plate.Substring(pipe + 1);
                int count;
                counts.TryGetValue(country, out count);
                counts[country] = count + 1;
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
        /// Finds a plate whose markup is intact (its masked template matches the
        /// most common one of its family), so a new plate never inherits broken
        /// markup.
        /// </summary>
        private static string FindIntactPlateTemplate(SiiDocument doc, string suffix)
        {
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != Constants.VehicleType && unit.Type != Constants.TrailerType) continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate)) continue;

                int pipe = plate.LastIndexOf('|');
                string country = pipe >= 0 ? plate.Substring(pipe + 1) : string.Empty;
                if (!string.Equals(country, suffix, StringComparison.OrdinalIgnoreCase)) continue;

                int bodyPipe = plate.IndexOf('|');
                string body = bodyPipe >= 0 ? plate.Substring(0, bodyPipe) : plate;
                if (!IsPlateMarkupIntact(body)) continue;

                return plate;
            }
            return string.Empty;
        }

        /// <summary>Finds any plate that carries the given country suffix.</summary>
        private static string FindPlateTemplate(SiiDocument doc, string suffix)
        {
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != Constants.VehicleType && unit.Type != Constants.TrailerType) continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate)) continue;

                int pipe = plate.LastIndexOf('|');
                string country = pipe >= 0 ? plate.Substring(pipe + 1) : string.Empty;
                if (!string.Equals(country, suffix, StringComparison.OrdinalIgnoreCase)) continue;

                return plate;
            }
            return string.Empty;
        }

        /// <summary>Builds a unique plate from an existing template.</summary>
        private static string BuildPlateFromTemplate(SiiDocument doc, string template, string country, HashSet<string> used)
        {
            string body;
            string canonical = string.Empty;
            string text = string.Empty;

            if (!string.IsNullOrEmpty(template))
            {
                int pipe = template.IndexOf('|');
                body = pipe >= 0 ? template.Substring(0, pipe) : template;

                // 用同族里最常见的模板，避免把被改坏的标记继承给新车牌。
                canonical = CanonicalTemplate(doc, body, country);
                if (string.IsNullOrEmpty(canonical)) canonical = MaskPlateBody(body);
                text = ExtractVisibleText(body);
            }
            else
            {
                body = "ETS 000AA";
            }

            string suffix = string.IsNullOrEmpty(country) ? string.Empty : "|" + country;

            if (body.IndexOf('<') >= 0)
            {
                if (string.IsNullOrEmpty(text))
                {
                    // 图片车牌没有可改文字，只能换成普通文本车牌。
                    body = "ETS 000AA";
                }
                else
                {
                    // HTML 车牌只改可见文字：改标签会写坏标记。
                    string mutated = MutateText(text, canonical, used, suffix);
                    if (mutated == null) return string.Empty;

                    string candidate = ApplyTextToTemplate(canonical, mutated) + suffix;
                    if (!used.Contains(candidate)) return candidate;

                    for (int n = 1; ; n++)
                    {
                        string numbered = text + n.ToString(CultureInfo.InvariantCulture);
                        candidate = ApplyTextToTemplate(canonical, numbered) + suffix;
                        if (!used.Contains(candidate)) return candidate;
                    }
                }
            }

            for (int delta = 1; delta < 36; delta++)
            {
                int pos = LastAlphanumericIndex(body);
                if (pos < 0) break;

                char original = body[pos];
                char candidateChar = MutateChar(original, delta);
                if (candidateChar == original) continue;

                string candidateBody = body.Substring(0, pos) + candidateChar + body.Substring(pos + 1);
                string plate = candidateBody + suffix;
                if (!used.Contains(plate)) return plate;
            }

            for (int n = 1; ; n++)
            {
                string plate = body + n.ToString(CultureInfo.InvariantCulture) + suffix;
                if (!used.Contains(plate)) return plate;
            }
        }

        /// <summary>
        /// The markup template used by most plates of the same family
        /// (country + length + tag count), ignoring the given template itself.
        /// </summary>
        private static string CanonicalTemplate(SiiDocument doc, string body, string country)
        {
            string probe = body + (string.IsNullOrEmpty(country) ? string.Empty : "|" + country);
            string key = PlateFamilyKey(probe);

            var family = new List<string>();
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != Constants.VehicleType && unit.Type != Constants.TrailerType) continue;

                string plate = unit.GetString("license_plate");
                if (string.IsNullOrEmpty(plate)) continue;
                if (!string.Equals(PlateFamilyKey(plate), key, StringComparison.Ordinal)) continue;

                int bodyPipe = plate.IndexOf('|');
                string plateBody = bodyPipe >= 0 ? plate.Substring(0, bodyPipe) : plate;
                if (!IsPlateMarkupIntact(plateBody)) continue; // 只用完好的模板做参照

                family.Add(plate);
            }

            var withoutSelf = new List<string>();
            foreach (string plate in family)
            {
                if (!string.Equals(plate, probe, StringComparison.Ordinal)) withoutSelf.Add(plate);
            }

            string canonical = MostFrequentMaskedTemplate(withoutSelf);
            if (string.IsNullOrEmpty(canonical)) canonical = MostFrequentMaskedTemplate(family);
            return canonical;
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

                // 统计时排除候选自身：否则「只有它坏掉」的族会把自己当成标准模板。
                var familyWithoutSelf = new List<string>();
                foreach (string other in family)
                {
                    if (!string.Equals(other, plate, StringComparison.Ordinal)) familyWithoutSelf.Add(other);
                }
                string canonical = MostFrequentMaskedTemplate(familyWithoutSelf);
                if (string.IsNullOrEmpty(canonical)) canonical = MostFrequentMaskedTemplate(family);
                if (string.IsNullOrEmpty(canonical)) continue;

                int pipe = plate.IndexOf('|');
                string body = pipe >= 0 ? plate.Substring(0, pipe) : plate;
                string suffix = pipe >= 0 ? plate.Substring(pipe) : string.Empty;

                if (IsPlateMarkupIntact(body) && MaskPlateBody(body) == canonical) continue; // 车牌本身是好的

                string text = ExtractVisibleText(body);
                if (string.IsNullOrEmpty(text)) continue; // 图片车牌没有可改文字

                string rebuiltText = MutateText(text, canonical, used, suffix);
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
        /// Whether the HTML markup of a license plate is intact.
        /// <para>
        /// 游戏的占位车牌只用 align / font / img / offset 这几个标签；被改坏的
        /// 标记（例如 &lt;/align&gt; 被改成 &lt;/aligo&gt;）会出现未知标签名。
        /// </para>
        /// </summary>
        public static bool IsPlateMarkupIntact(string body)
        {
            if (string.IsNullOrEmpty(body) || body.IndexOf('<') < 0) return true;

            // 用与写回守卫同一份白名单（12 个标签）：合法的 sup/sub/ret/color 不会被
            // 误判成损坏，而被改坏的标签（如 </aligo>）仍然会被抓住。
            return LicensePlateRules.HasOnlyAllowedTags(body);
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

            // 图片地址不会被改坏（改写只发生在最后一个字母/数字），把它算进
            // 分组键可以避免「图片车牌」和「文字车牌」混成同一族。
            string image = string.Empty;
            int src = body.IndexOf("src=", StringComparison.Ordinal);
            if (src >= 0)
            {
                int start = src + 4;
                int end = body.IndexOf(' ', start);
                if (end < 0) end = body.IndexOf('>', start);
                if (end > start) image = body.Substring(start, end - start);
            }

            return country + "|" + body.Length.ToString(CultureInfo.InvariantCulture) +
                   "|" + tags.ToString(CultureInfo.InvariantCulture) + "|" + image;
        }

        /// <summary>
        /// Returns the masked template that most plates of a family use.
        /// <para>
        /// 标签合法的模板优先：被改坏的模板（例如 &lt;/aligo&gt;）只含未知标签，
        /// 即使它与完好模板出现次数一样多，也不能被选成「标准模板」。
        /// </para>
        /// </summary>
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
            int bestScore = -1;
            foreach (var pair in counts)
            {
                int score = pair.Value;
                if (!LicensePlateRules.HasOnlyAllowedTags(pair.Key)) score -= 1000000;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = pair.Key;
                }
            }
            return best;
        }

        /// <summary>
        /// Changes the last letter or digit of a plate text so that the
        /// resulting plate is unique. Returns null when no unique text exists.
        /// </summary>
        /// <summary>
        /// Changes the visible plate text until the resulting plate is unique.
        /// <para>
        /// 唯一性比较必须用**完整车牌**：<paramref name="used"/> 里存的是含 markup
        /// 的完整车牌，若拿「纯文字 + 国家码」去比，永远不相等，HTML 型车牌就会
        /// 出现重号（两辆同族坏副本都拿到同一块牌）。
        /// </para>
        /// </summary>
        /// <param name="text">The visible text to change.</param>
        /// <param name="template">Masked markup template ({T} placeholder), may be empty.</param>
        /// <param name="used">All license plates already in use.</param>
        /// <param name="suffix">Country suffix including the leading '|'.</param>
        /// <returns>The new visible text.</returns>
        private static string MutateText(string text, string template, HashSet<string> used, string suffix)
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
                    string candidateText = new string(chars);
                    if (!used.Contains(BuildPlate(template, candidateText, suffix))) return candidateText;
                }

                chars[pos] = original;
            }

            for (int n = 1; ; n++)
            {
                string candidateText = text + n.ToString(CultureInfo.InvariantCulture);
                if (!used.Contains(BuildPlate(template, candidateText, suffix))) return candidateText;
            }
        }

        /// <summary>Assembles the full license plate (markup + text + country).</summary>
        private static string BuildPlate(string template, string text, string suffix)
        {
            string body = string.IsNullOrEmpty(template)
                ? text
                : ApplyTextToTemplate(template, text);
            return body + suffix;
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
