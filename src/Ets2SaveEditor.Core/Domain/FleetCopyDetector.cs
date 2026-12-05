using System;
using System.Collections.Generic;
using System.Linq;
using Ets2SaveEditor.Core.Common;
using Ets2SaveEditor.Core.Sii.Model;

namespace Ets2SaveEditor.Core.Domain
{
    /// <summary>
    /// Detects the copies that older versions of the editor created — using
    /// evidence that is <b>independent of the license plate</b> and that cannot
    /// occur in a save the game wrote itself.
    /// <para>
    /// Why this matters: the plate was the last usable fingerprint, but repairing
    /// a plate turns it into a legal one and the copy becomes invisible again.
    /// Worse, "same configuration" alone is not proof: the game happily lets a
    /// player own nine identical trucks, and two of them may carry plates that
    /// differ by a single character by pure chance. Deleting on that basis would
    /// destroy real vehicles.
    /// </para>
    /// <para>So every rule below is something the game itself never produces:</para>
    /// <list type="number">
    ///   <item><description>
    ///     <b>Empty plate</b> — the game always gives an owned vehicle a plate;
    ///     the empty ones belong to the dealer stock (used_truck_offer), which is
    ///     not part of the player's fleet.
    ///   </description></item>
    ///   <item><description>
    ///     <b>Truck profit log written by this tool</b> — our copies get a fresh
    ///     profit log that carries a <c>history_age</c> field; the game's own logs
    ///     never contain that field.
    ///   </description></item>
    ///   <item><description>
    ///     <b>Cloned trailer definition</b> — old versions cloned the
    ///     <c>trailer_def</c> unit for every copy, so a copy shares its
    ///     definition's <c>source_name</c> with an older trailer while pointing at
    ///     a different definition unit. The game registers every trailer type
    ///     exactly once, so that combination is proof of a clone.
    ///   </description></item>
    /// </list>
    /// </summary>
    public static class FleetCopyDetector
    {
        /// <summary>
        /// Returns the units in the player's fleet that can be <b>proven</b> to
        /// be editor-made copies.
        /// </summary>
        /// <param name="doc">Document holding the fleet.</param>
        /// <param name="player">The player unit (owner of the fleet lists).</param>
        /// <param name="isTrailer">True for trailers, false for trucks.</param>
        /// <param name="allowLogFingerprint">
        /// 是否允许使用「工具写的 profit_log」这条证据。工具侧清单已有记录时应传
        /// false（清单是主判据），避免游戏若改变 history_age 语义时误删原车。
        /// </param>
        public static List<string> DetectProvableCopies(
            SiiDocument doc, SiiUnit player, bool isTrailer, bool allowLogFingerprint = true)
        {
            var result = new List<string>();
            if (doc == null || player == null) return result;

            var vehicleIds = ReferenceIds(player, isTrailer ? "trailers" : "trucks");
            var logIds = ReferenceIds(player, isTrailer ? "trailer_utilization_logs" : "truck_profit_logs");

            for (int i = 0; i < vehicleIds.Count; i++)
            {
                string id = vehicleIds[i];
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;

                // ① 自有车的车牌从不为空：空牌必是工具复制出来的库存车副本。
                if (string.IsNullOrEmpty(unit.GetString("license_plate")))
                {
                    result.Add(id);
                    continue;
                }

                if (!isTrailer)
                {
                    if (!allowLogFingerprint) continue;

                    // ② 卡车：工具新建的 profit_log 写 history_age: 0，游戏自己写的是 nil。
                    string logId = i < logIds.Count ? logIds[i] : string.Empty;
                    var log = string.IsNullOrEmpty(logId) ? null : doc.GetUnitById(logId);
                    if (log == null || !IsToolWrittenProfitLog(log)) continue;

                    // 再要求存在一辆配置相同的车辆：工具复制出来的车必然与源车同配置，
                    // 而「今天刚买的车」通常还没有同配置的同伴。
                    if (HasSameConfigurationSibling(doc, vehicleIds, id, unit)) result.Add(id);
                    continue;
                }

                // ③ 挂车：旧版工具给每个副本克隆了一份 trailer_def（source_name 相同、
                //    def 单元不同）；游戏里同类型挂车共享同一个 def 单元。
                if (HasClonedTrailerDefinition(doc, vehicleIds, id, unit)) result.Add(id);
            }

            return result;
        }

        /// <summary>
        /// Whether the profit log is one this tool wrote.
        /// <para>
        /// 工具给每个副本新建一条空日志：<c>history_age: 0</c> 且没有统计条目。
        /// 游戏自己写的日志里 <c>history_age</c> 的完整分布（47 份存档实测）：
        /// <c>7</c> 16685 条、<c>14</c> 9972 条、<c>nil</c> 547 条、<c>0</c> 仅 10 条
        /// —— 而那 10 条正是本工具写的。**游戏历来只写 7 / 14 / nil，从不写 0**，
        /// 所以「history_age 恰好为 0」是本工具独占的指纹。
        /// </para>
        /// <para>
        /// 统计条目为空**单独不足以判定**：实测 <c>stats_data</c> 长度为 0 的日志
        /// 有 26260 条（游戏自己写的空日志也长这样）。因此这里要求
        /// 「<c>history_age == 0</c>」**与**「统计条目为空」**同时成立**，
        /// 调用方再叠加「存在一辆配置相同的车辆」，三重条件缺一不可。
        /// </para>
        /// <para>
        /// 若将来游戏开始写 0（或改变统计条目的写法），这条判据会静默失效 ——
        /// 届时表现是「漏删」（可接受），而不是「误删原车」（绝不可接受）。
        /// </para>
        /// </summary>
        private static bool IsToolWrittenProfitLog(SiiUnit log)
        {
            var age = log.GetAttribute("history_age");
            if (age == null) return false;
            if (age.Value == null || !(age.Value is IntValue)) return false;
            if (((IntValue)age.Value).Value != 0) return false;

            return log.GetArrayItems("stats_data").Count == 0;
        }

        /// <summary>
        /// Whether the trailer points at a cloned definition: another trailer of
        /// the player's fleet uses the same definition source name but a
        /// different definition unit, and that other trailer is older.
        /// </summary>
        private static bool HasClonedTrailerDefinition(
            SiiDocument doc, List<string> trailerIds, string id, SiiUnit trailer)
        {
            string definitionId = trailer.GetReference("trailer_definition");
            if (string.IsNullOrEmpty(definitionId)) return false;

            var definition = doc.GetUnitById(definitionId);
            string sourceName = definition != null ? definition.GetString("source_name") : string.Empty;
            if (string.IsNullOrEmpty(sourceName)) return false;

            ulong selfValue = NamelessId.ParseValue(id) ?? ulong.MaxValue;

            foreach (string otherId in trailerIds)
            {
                if (otherId == id) continue;

                var other = doc.GetUnitById(otherId);
                if (other == null) continue;

                string otherDefinitionId = other.GetReference("trailer_definition");
                if (string.IsNullOrEmpty(otherDefinitionId) || otherDefinitionId == definitionId) continue;

                var otherDefinition = doc.GetUnitById(otherDefinitionId);
                string otherSourceName = otherDefinition != null ? otherDefinition.GetString("source_name") : string.Empty;
                if (!string.Equals(otherSourceName, sourceName, StringComparison.Ordinal)) continue;

                // 原型是「定义单元最早」的那辆：游戏给每个车型只建一个 def，
                // 旧版工具克隆出来的 def 一定更新（id 更大）。
                ulong selfDefinitionValue = NamelessId.ParseValue(definitionId) ?? ulong.MaxValue;
                ulong otherDefinitionValue = NamelessId.ParseValue(otherDefinitionId) ?? ulong.MaxValue;
                if (otherDefinitionValue < selfDefinitionValue) return true;
            }

            return false;
        }

        /// <summary>Whether another vehicle of the fleet has the same configuration.</summary>
        private static bool HasSameConfigurationSibling(
            SiiDocument doc, List<string> vehicleIds, string id, SiiUnit vehicle)
        {
            string signature = ConfigurationSignature(doc, vehicle);
            if (string.IsNullOrEmpty(signature)) return false;

            foreach (string otherId in vehicleIds)
            {
                if (otherId == id) continue;

                var other = doc.GetUnitById(otherId);
                if (other == null) continue;
                if (ConfigurationSignature(doc, other) != signature) continue;

                return true;
            }

            return false;
        }

        /// <summary>
        /// The configuration of a vehicle: its accessory data paths (and the
        /// trailer definition for trailers).
        /// </summary>
        private static string ConfigurationSignature(SiiDocument doc, SiiUnit unit)
        {
            var parts = new List<string>();

            string definition = unit.GetReference("trailer_definition");
            if (!string.IsNullOrEmpty(definition))
            {
                var definitionUnit = doc.GetUnitById(definition);
                string sourceName = definitionUnit != null ? definitionUnit.GetString("source_name") : string.Empty;
                parts.Add("def=" + (string.IsNullOrEmpty(sourceName) ? definition : sourceName));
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

        /// <summary>Reads the unit ids of an array attribute.</summary>
        private static List<string> ReferenceIds(SiiUnit unit, string name)
        {
            var result = new List<string>();
            foreach (var item in unit.GetArrayItems(name))
            {
                string id = item.AsReferenceId();
                if (!string.IsNullOrEmpty(id)) result.Add(id);
            }
            return result;
        }
    }
}
