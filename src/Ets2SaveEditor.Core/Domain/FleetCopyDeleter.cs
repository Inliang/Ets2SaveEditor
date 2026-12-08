using System;
using System.Collections.Generic;
using System.Linq;
using Ets2SaveEditor.Core.Common;
using Ets2SaveEditor.Core.Sii.Model;

namespace Ets2SaveEditor.Core.Domain
{
    /// <summary>
    /// Result of <see cref="FleetCopyDeleter.DeleteCopies"/>.
    /// </summary>
    public sealed class CopyDeletionReport
    {
        /// <summary>Number of copied trucks that were removed.</summary>
        public int TrucksDeleted { get; internal set; }

        /// <summary>Number of copied trailers that were removed.</summary>
        public int TrailersDeleted { get; internal set; }

        /// <summary>Number of player_vehicles wrappers that were removed.</summary>
        public int WrappersDeleted { get; internal set; }

        /// <summary>Number of trailer definitions that became unused.</summary>
        public int TrailerDefinitionsDeleted { get; internal set; }

        /// <summary>
        /// Number of auxiliary units that were removed with the copies
        /// (profit logs, usage logs and exclusive accessories).
        /// </summary>
        public int AuxiliaryUnitsDeleted { get; internal set; }

        /// <summary>
        /// Trucks that are only recognisable through the tool-written profit log.
        /// <para>
        /// 这类命中属于「低置信」：该证据与游戏语义相关（若游戏改用整数 0 表示新车龄，
        /// 它会同时命中刚买的原车），所以默认**不自动删除**，只列出交给用户确认。
        /// </para>
        /// </summary>
        public List<string> LowConfidenceCopies { get; } = new List<string>();

        /// <summary>Ids of the copies that were removed.</summary>
        public List<string> DeletedIds { get; } = new List<string>();

        /// <summary>
        /// Number of the affected copies whose license plate is empty.
        /// <para>
        /// 玩家自有车的车牌从不为空，空牌只可能是工具把经销商库存车复制成了自有车
        /// —— 这种车游戏一用就会崩，属于必须清理的非法状态。
        /// </para>
        /// </summary>
        public int EmptyPlateCopies { get; internal set; }

        /// <summary>Human-readable summary for the UI.</summary>
        public string Summary
        {
            get
            {
                if (TrucksDeleted == 0 && TrailersDeleted == 0)
                {
                    return "没有找到需要删除的副本。";
                }

                var sb = new System.Text.StringBuilder();
                sb.Append("已删除 ");
                sb.Append(TrucksDeleted.ToString(System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(" 辆卡车副本、");
                sb.Append(TrailersDeleted.ToString(System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(" 辆挂车副本");

                int extras = WrappersDeleted + AuxiliaryUnitsDeleted;
                if (extras > 0)
                {
                    sb.Append("，并清理了 ");
                    sb.Append(extras.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(" 个多余记录");
                }

                if (EmptyPlateCopies > 0)
                {
                    sb.Append("（其中 ");
                    sb.Append(EmptyPlateCopies.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(" 辆没有车牌，属于游戏会崩溃的非法状态，也已删除）");
                }

                sb.Append("，车库与玩家清单已恢复一致。");
                return sb.ToString();
            }
        }
    }

    /// <summary>
    /// Removes the copies that older versions of the editor created.
    /// <para>
    /// A copy is recognised by the same facts the repair feature uses: it
    /// shares its configuration with another unit (same accessory set / same
    /// trailer definition) and its license plate is the one-character variant
    /// of that unit's plate — or it has no plate at all, which no game vehicle
    /// has. Originals are never touched.
    /// </para>
    /// <para>
    /// Everything the copy owns is removed as well: the vehicle / trailer unit,
    /// its profit log / usage log, the accessories only it referenced and the
    /// trailer definitions only it used. Driver assignments, garage drivers and
    /// the player's driver list are never modified.
    /// </para>
    /// </summary>
    public static class FleetCopyDeleter
    {
        /// <summary>
        /// Counts the copies that <see cref="DeleteCopies"/> would remove
        /// without changing anything.
        /// </summary>
        /// <param name="knownCopyIds">
        /// 之前（例如修复车牌时）已经确认过的副本 id。修复车牌后这些副本不再满足
        /// 「车牌差一个字符」的识别特征，靠这份名单才能在同一次会话里被删掉。
        /// </param>
        public static CopyDeletionReport PreviewCopies(
            SiiDocument doc, IEnumerable<string> knownCopyIds = null)
        {
            var report = new CopyDeletionReport();
            if (doc == null) return report;

            var player = doc.GetFirstByType(Constants.PlayerType);
            if (player == null) return report;

            // 只删「能被证明是副本」的单元：游戏从不产生的证据（空牌 / 坏车牌 /
            // 克隆出来的 trailer_def）+ 工具侧清单。工具写的 profit_log 属于低置信，
            // 不参与这里的计数，只列在 LowConfidenceCopies 里交给用户确认。
            var trucks = FleetCopyDetector.DetectProvableCopies(doc, player, false);
            var trailers = FleetCopyDetector.DetectProvableCopies(doc, player, true);

            var busy = CollectDriverAssignments(doc);
            trucks.RemoveAll(id => busy.Contains(id));
            trailers.RemoveAll(id => busy.Contains(id));

            MergeKnownCopies(doc, player, knownCopyIds, trucks, trailers);

            report.TrucksDeleted = trucks.Count;
            report.TrailersDeleted = trailers.Count;
            report.EmptyPlateCopies = CountEmptyPlateCopies(doc, trucks, trailers);

            var copyIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in trucks) copyIds.Add(id);
            foreach (string id in trailers) copyIds.Add(id);
            report.WrappersDeleted = CountRemovableWrappers(doc, player, copyIds);

            // 低置信命中：工具写的 profit_log 指纹 ∪ 车牌合法但模板与同族多数不同。
            // 必须排除司机占用项、以及已经在可证明删除清单里的车/挂车，
            // 否则对话框里列出的 id 与实际「额外」删除集合不一致。
            var lowConfidence = FleetCopyDetector.DetectAllLowConfidenceCopies(doc, player);
            foreach (string id in lowConfidence)
            {
                if (busy.Contains(id)) continue;
                if (trucks.Contains(id) || trailers.Contains(id)) continue;
                report.LowConfidenceCopies.Add(id);
            }

            return report;
        }

        /// <summary>
        /// Removes the copies from the save: the ids leave the player lists and
        /// the garages, the units and everything only they referenced are
        /// deleted.
        /// </summary>
        /// <param name="doc">Document to clean up.</param>
        /// <returns>What was removed.</returns>
        /// <param name="knownCopyIds">
        /// 之前已经确认过的副本 id（见 <see cref="PreviewCopies"/>）。
        /// </param>
        public static CopyDeletionReport DeleteCopies(
            SiiDocument doc, IEnumerable<string> knownCopyIds = null, bool includeLowConfidence = false)
        {
            var report = new CopyDeletionReport();
            if (doc == null) return report;

            var player = doc.GetFirstByType(Constants.PlayerType);
            if (player == null) return report;

            var truckIds = ReferenceIds(player, "trucks");
            var profitLogIds = ReferenceIds(player, "truck_profit_logs");
            var trailerIds = ReferenceIds(player, "trailers");
            var utilizationLogIds = ReferenceIds(player, "trailer_utilization_logs");

            // 只删「能被证明是副本」的单元：车牌形态之外的证据（空牌 / 工具写的
            // profit_log / 克隆出来的 trailer_def）+ 工具侧清单。
            var trucks = FleetCopyDetector.DetectProvableCopies(doc, player, false);
            var trailers = FleetCopyDetector.DetectProvableCopies(doc, player, true);

            MergeKnownCopies(doc, player, knownCopyIds, trucks, trailers);

            // 低置信命中默认不删；只有用户明确确认后才纳入。
            // 模板不一致判据同时覆盖卡车与挂车，必须按类型分流到各自的列表。
            if (includeLowConfidence)
            {
                foreach (string id in FleetCopyDetector.DetectAllLowConfidenceCopies(doc, player))
                {
                    var unit = doc.GetUnitById(id);
                    if (unit == null) continue;
                    List<string> target = unit.Type == Constants.TrailerType ? trailers : trucks;
                    if (!target.Contains(id)) target.Add(id);
                }
            }

            // 被司机占用的副本不删：driver_ai 的引用不能悬空。
            var busy = CollectDriverAssignments(doc);
            trucks.RemoveAll(id => busy.Contains(id));
            trailers.RemoveAll(id => busy.Contains(id));

            var doomedUnits = new HashSet<string>(StringComparer.Ordinal);
            var doomedDefinitions = new HashSet<string>(StringComparer.Ordinal);

            for (int i = truckIds.Count - 1; i >= 0; i--)
            {
                string vehicleId = truckIds[i];
                if (!trucks.Contains(vehicleId)) continue;

                if (i < profitLogIds.Count && !string.IsNullOrEmpty(profitLogIds[i]))
                {
                    doomedUnits.Add(profitLogIds[i]);
                }

                RemoveAt(player, "trucks", i);
                if (i < profitLogIds.Count) RemoveAt(player, "truck_profit_logs", i);

                ClearGarageSlot(doc, "vehicles", vehicleId);
                doomedUnits.Add(vehicleId);
                report.DeletedIds.Add(vehicleId);
                report.TrucksDeleted++;
                if (string.IsNullOrEmpty(doc.GetUnitById(vehicleId)?.GetString("license_plate"))) report.EmptyPlateCopies++;
            }

            for (int i = trailerIds.Count - 1; i >= 0; i--)
            {
                string trailerId = trailerIds[i];
                if (!trailers.Contains(trailerId)) continue;

                if (i < utilizationLogIds.Count && !string.IsNullOrEmpty(utilizationLogIds[i]))
                {
                    doomedUnits.Add(utilizationLogIds[i]);
                }

                string definition = doc.GetUnitById(trailerId)?.GetReference("trailer_definition") ?? string.Empty;
                if (!string.IsNullOrEmpty(definition)) doomedDefinitions.Add(definition);

                RemoveAt(player, "trailers", i);
                if (i < utilizationLogIds.Count) RemoveAt(player, "trailer_utilization_logs", i);

                RemoveFromGarageList(doc, "trailers", trailerId);
                doomedUnits.Add(trailerId);
                report.DeletedIds.Add(trailerId);
                report.TrailersDeleted++;
                if (string.IsNullOrEmpty(doc.GetUnitById(trailerId)?.GetString("license_plate"))) report.EmptyPlateCopies++;
            }

            // 配件：只有被这些副本独占引用时才删除（先收集，删除副本后再判断）。
            var accessoryCandidates = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in doomedUnits)
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;

                foreach (var item in unit.GetArrayItems("accessories"))
                {
                    string accessoryId = item.AsReferenceId();
                    if (!string.IsNullOrEmpty(accessoryId)) accessoryCandidates.Add(accessoryId);
                }
            }

            // 先删副本与它们的日志，再判断附属 unit 是否还有人引用。
            foreach (string id in doomedUnits)
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;
                doc.RemoveUnit(unit);

                if (unit.Type == Constants.ProfitLogType || unit.Type == "trailer_utilization_log")
                {
                    report.AuxiliaryUnitsDeleted++;
                }
            }

            // 配件：没人引用才删（被原车共用的必须保留）。
            foreach (string id in accessoryCandidates)
            {
                if (IsUnitReferenced(doc, id)) continue;

                var unit = doc.GetUnitById(id);
                if (unit == null) continue;
                doc.RemoveUnit(unit);
                report.AuxiliaryUnitsDeleted++;
            }

            // 克隆出来的 trailer_def：副本删掉后没人引用了，连带从
            // player.trailer_defs[] 注销（共享的原定义不动）。
            foreach (string id in doomedDefinitions)
            {
                // 只被副本用过的克隆定义：删掉副本后没人引用了，连带从
                // player.trailer_defs[] 注销（共享给原挂车的定义不动）。
                if (IsReferencedByTrailer(doc, id)) continue;

                var unit = doc.GetUnitById(id);
                if (unit == null) continue;

                doc.RemoveUnit(unit);
                RemoveFromArray(player, "trailer_defs", id);
                report.TrailerDefinitionsDeleted++;
            }

            // 清理旧版本塞进来的多余 player_vehicles 包装：只移除指向被删副本的。
            report.WrappersDeleted = RemoveWrappersFor(doc, player, doomedUnits);

            // 游戏只有三个模式槽位（truck / bus / car），my_vehicles 里多出来的条目
            // 都是旧版本工具追加的；指向已不存在 unit 或 vehicle/trailer 都为空的
            // 条目一并清掉，指向真实车辆的一律不动。
            report.WrappersDeleted += RemoveStaleMyVehicles(doc, player);

            doc.InvalidateIndex();
            return report;
        }

        /// <summary>
        /// Removes the player_vehicles wrappers that point at the deleted
        /// copies. Wrappers of real vehicles are never touched.
        /// </summary>
        private static int RemoveWrappersFor(SiiDocument doc, SiiUnit player, HashSet<string> deletedIds)
        {
            int removed = 0;

            foreach (var wrapper in doc.GetUnitsByType("player_vehicles"))
            {
                string vehicleId = wrapper.GetReference("vehicle");
                string trailerId = wrapper.GetReference("trailer");

                bool pointsAtCopy =
                    (!string.IsNullOrEmpty(vehicleId) && deletedIds.Contains(vehicleId)) ||
                    (!string.IsNullOrEmpty(trailerId) && deletedIds.Contains(trailerId));
                if (!pointsAtCopy) continue;

                RemoveFromArray(player, "my_vehicles", wrapper.Id);

                string assigned = player.GetReference("assigned_vehicles");
                if (string.Equals(assigned, wrapper.Id, StringComparison.Ordinal))
                {
                    player.SetScalar("assigned_vehicles", new ReferenceValue("null"));
                }

                doc.RemoveUnit(wrapper);
                removed++;
            }

            return removed;
        }

        /// <summary>
        /// Adds the previously confirmed copy ids to the candidate lists.
        /// <para>
        /// 修复车牌之后，副本的车牌已经合法，不再与任何原车差一个字符，
        /// 靠车牌特征就认不出来了；这份名单保证「先修复车牌、再删除副本」也能一次清干净。
        /// </para>
        /// </summary>
        private static void MergeKnownCopies(
            SiiDocument doc, SiiUnit player, IEnumerable<string> knownCopyIds,
            List<string> trucks, List<string> trailers)
        {
            if (knownCopyIds == null) return;

            var owned = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in ReferenceIds(player, "trucks")) owned.Add(id);
            foreach (string id in ReferenceIds(player, "trailers")) owned.Add(id);

            foreach (string id in knownCopyIds)
            {
                if (string.IsNullOrEmpty(id) || !owned.Contains(id)) continue;
                if (doc.GetUnitById(id) == null) continue;

                bool isTrailer = doc.GetUnitById(id).Type == "trailer";
                List<string> target = isTrailer ? trailers : trucks;
                if (!target.Contains(id)) target.Add(id);
            }
        }

        /// <summary>Counts the affected copies that have no license plate at all.</summary>
        private static int CountEmptyPlateCopies(SiiDocument doc, List<string> trucks, List<string> trailers)
        {
            int count = 0;

            foreach (string id in trucks)
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;
                if (string.IsNullOrEmpty(unit.GetString("license_plate"))) count++;
            }

            foreach (string id in trailers)
            {
                var unit = doc.GetUnitById(id);
                if (unit == null) continue;
                if (string.IsNullOrEmpty(unit.GetString("license_plate"))) count++;
            }

            return count;
        }

        /// <summary>Counts the wrappers and stale slots that would be cleaned up.</summary>
        private static int CountRemovableWrappers(SiiDocument doc, SiiUnit player, HashSet<string> deletedIds)
        {
            int count = 0;

            foreach (var wrapper in doc.GetUnitsByType("player_vehicles"))
            {
                string vehicleId = ReferenceId(wrapper, "vehicle");
                string trailerId = ReferenceId(wrapper, "trailer");

                if ((!string.IsNullOrEmpty(vehicleId) && deletedIds.Contains(vehicleId)) ||
                    (!string.IsNullOrEmpty(trailerId) && deletedIds.Contains(trailerId)))
                {
                    count++;
                }
            }

            var items = player.GetArrayItems("my_vehicles");
            for (int i = 3; i < items.Count; i++)
            {
                string wrapperId = items[i].AsReferenceId();
                var wrapper = string.IsNullOrEmpty(wrapperId) ? null : doc.GetUnitById(wrapperId);

                if (wrapper == null ||
                    (string.IsNullOrEmpty(ReferenceId(wrapper, "vehicle")) &&
                     string.IsNullOrEmpty(ReferenceId(wrapper, "trailer"))))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// Removes the extra player.my_vehicles entries: the game only keeps
        /// three mode slots (truck / bus / car), everything beyond that was
        /// appended by older versions of the editor.
        /// </summary>
        private static int RemoveStaleMyVehicles(SiiDocument doc, SiiUnit player)
        {
            var items = player.GetArrayItems("my_vehicles");
            if (items.Count <= 3) return 0;

            var kept = new List<SiiValue>();
            int removed = 0;

            for (int i = 0; i < items.Count; i++)
            {
                if (i < 3)
                {
                    kept.Add(items[i]);
                    continue;
                }

                string wrapperId = items[i].AsReferenceId();
                var wrapper = string.IsNullOrEmpty(wrapperId) ? null : doc.GetUnitById(wrapperId);

                bool stale = wrapper == null ||
                             (string.IsNullOrEmpty(ReferenceId(wrapper, "vehicle")) &&
                              string.IsNullOrEmpty(ReferenceId(wrapper, "trailer")));

                if (!stale)
                {
                    kept.Add(items[i]);
                    continue;
                }

                removed++;
                if (wrapper != null) doc.RemoveUnit(wrapper);
            }

            if (removed > 0) player.SetArrayItems("my_vehicles", kept);
            return removed;
        }

        /// <summary>Reads a reference field; the game's literal null becomes an empty string.</summary>
        private static string ReferenceId(SiiUnit unit, string name)
        {
            var attribute = unit.GetAttribute(name);
            return attribute == null ? string.Empty : attribute.Value.AsReferenceId();
        }

        /// <summary>Unit ids referenced by driver_ai assignments.</summary>
        private static HashSet<string> CollectDriverAssignments(SiiDocument doc)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);

            foreach (var driver in doc.GetUnitsByType("driver_ai"))
            {
                string truck = driver.GetReference("assigned_truck");
                if (!string.IsNullOrEmpty(truck)) result.Add(truck);

                string trailer = driver.GetReference("assigned_trailer");
                if (!string.IsNullOrEmpty(trailer)) result.Add(trailer);
            }

            return result;
        }

        /// <summary>Whether any trailer still uses the given trailer definition.</summary>
        private static bool IsReferencedByTrailer(SiiDocument doc, string definitionId)
        {
            if (string.IsNullOrEmpty(definitionId)) return false;

            foreach (var trailer in doc.GetUnitsByType(Constants.TrailerType))
            {
                string definition = trailer.GetReference("trailer_definition");
                if (string.Equals(definition, definitionId, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        /// <summary>Whether any unit still references the given id.</summary>
        private static bool IsUnitReferenced(SiiDocument doc, string id)
        {
            if (string.IsNullOrEmpty(id)) return false;

            foreach (var unit in doc.Units)
            {
                if (unit == null || unit.Id == id) continue;

                foreach (var attribute in unit.Attributes)
                {
                    if (attribute?.Value == null) continue;

                    if (attribute.Value is ReferenceValue reference)
                    {
                        if (string.Equals(reference.TargetId, id, StringComparison.Ordinal)) return true;
                        continue;
                    }

                    if (attribute.Value is ArrayValue array)
                    {
                        foreach (var item in array.Items)
                        {
                            if (item is ReferenceValue itemReference &&
                                string.Equals(itemReference.TargetId, id, StringComparison.Ordinal))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>Sets the given slot of a garage's vehicle array back to null.</summary>
        private static void ClearGarageSlot(SiiDocument doc, string arrayName, string unitId)
        {
            foreach (var garage in doc.GetUnitsByType(Constants.GarageType))
            {
                var items = garage.GetArrayItems(arrayName);
                bool changed = false;
                for (int i = 0; i < items.Count; i++)
                {
                    if (!string.Equals(items[i].AsReferenceId(), unitId, StringComparison.Ordinal)) continue;
                    items[i] = new ReferenceValue("null");
                    changed = true;
                }
                if (changed) garage.SetArrayItems(arrayName, items);
            }
        }

        /// <summary>Removes an entry from a garage's variable length array.</summary>
        private static void RemoveFromGarageList(SiiDocument doc, string arrayName, string unitId)
        {
            foreach (var garage in doc.GetUnitsByType(Constants.GarageType))
            {
                var items = garage.GetArrayItems(arrayName);
                int removed = items.RemoveAll(item =>
                    string.Equals(item.AsReferenceId(), unitId, StringComparison.Ordinal));
                if (removed > 0) garage.SetArrayItems(arrayName, items);
            }
        }

        /// <summary>Removes one entry of a player array.</summary>
        private static void RemoveAt(SiiUnit player, string arrayName, int index)
        {
            var items = player.GetArrayItems(arrayName);
            if (index < 0 || index >= items.Count) return;

            items.RemoveAt(index);
            player.SetArrayItems(arrayName, items);
        }

        /// <summary>Removes every occurrence of an id from a player array.</summary>
        private static void RemoveFromArray(SiiUnit player, string arrayName, string id)
        {
            var items = player.GetArrayItems(arrayName);
            int removed = items.RemoveAll(item =>
                string.Equals(item.AsReferenceId(), id, StringComparison.Ordinal));
            if (removed > 0) player.SetArrayItems(arrayName, items);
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
