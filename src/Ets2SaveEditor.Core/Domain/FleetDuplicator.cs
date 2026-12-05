using System;
using System.Collections.Generic;
using System.Globalization;
using Ets2SaveEditor.Core.Common;
using Ets2SaveEditor.Core.Domain.TypedUnits;
using Ets2SaveEditor.Core.Sii.Model;

namespace Ets2SaveEditor.Core.Domain
{
    /// <summary>
    /// Copies a truck or trailer into another garage without touching drivers.
    /// <para>
    /// A copy is a new <c>vehicle</c>/<c>trailer</c> unit plus freshly cloned
    /// accessory units. A trailer definition is cloned as well: the game owns
    /// each <c>player.trailer_defs[]</c> entry exclusively and refuses to load
    /// a save that references one definition twice. The player's parallel
    /// arrays and the target garage arrays are updated so the game can actually
    /// see and load the new vehicle.
    /// </para>
    /// </summary>
    public static class FleetDuplicator
    {
        private const string AccessoriesAttribute = "accessories";
        private const string PlayerVehiclesType = "player_vehicles";
        private const string MyVehiclesAttribute = "my_vehicles";

        /// <summary>
        /// Copies one truck into <paramref name="target"/>. The original stays
        /// where it is; the copy has a new id, new accessories and a new plate.
        /// </summary>
        /// <param name="doc">Document containing both units.</param>
        /// <param name="source">Truck to copy.</param>
        /// <param name="target">Garage that receives the copy.</param>
        /// <returns>A typed wrapper around the new truck.</returns>
        public static Vehicle DuplicateVehicle(SiiDocument doc, Vehicle source, Garage target)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            var sourceUnit = RequireSourceUnit(doc, source.Unit, Constants.VehicleType);
            var targetUnit = RequireTargetUnit(target);
            int slot = FindFreeVehicleSlot(target);

            // Fail before adding anything if the save cannot accept the copy.
            var player = RequirePlayer(doc);
            RequireParallelArrays(player, "trucks", "truck_profit_logs");

            var clone = sourceUnit.CloneUnit();

            CloneAccessories(doc, clone);
            AssignUniqueLicensePlate(doc, clone);
            string profitLogId = CreateProfitLog(doc);

            // 主单元最后取 id：配件/日志已经加入索引，避免与它们撞号。
            clone.Id = NamelessId.Next(doc);
            doc.AddUnit(clone);

            // 每个副本都要有自己的 player_vehicles 包装单元，否则游戏在
            // 「迁移 / 出售 / 分配司机」等操作里取不到副本的运行时状态。
            string wrapperId = CreatePlayerVehiclesWrapper(doc, clone.Id, null);

            AppendReference(player, "trucks", clone.Id);
            AppendReference(player, "truck_profit_logs", profitLogId);
            AppendPlayerVehicle(player, wrapperId);

            var slots = targetUnit.GetArrayItems("vehicles");
            slots[slot] = new ReferenceValue(clone.Id);
            targetUnit.SetArrayItems("vehicles", slots);

            doc.InvalidateIndex();
            return new Vehicle(clone, doc);
        }

        /// <summary>
        /// Copies one trailer into <paramref name="target"/>. The original stays
        /// where it is; the copy has a new id, new accessories and a new plate.
        /// The trailer definition is cloned too, because player.trailer_defs[]
        /// entries must be owned by exactly one trailer.
        /// </summary>
        /// <param name="doc">Document containing both units.</param>
        /// <param name="source">Trailer to copy.</param>
        /// <param name="target">Garage that receives the copy.</param>
        /// <returns>A typed wrapper around the new trailer.</returns>
        public static Trailer DuplicateTrailer(SiiDocument doc, Trailer source, Garage target)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            var sourceUnit = RequireSourceUnit(doc, source.Unit, Constants.TrailerType);
            var targetUnit = RequireTargetUnit(target);
            RequireArray(targetUnit, "trailers");

            // The three player arrays are indexed in parallel; all must already
            // have the same length and all grow by exactly one.
            var player = RequirePlayer(doc);
            RequireParallelArrays(player, "trailers", "trailer_utilization_logs", "trailer_defs");

            // trailer_def 必须由副本独占：原 def 仍被原挂车和 player.trailer_defs
            // 引用，复用会造成游戏报 "already owned by something else"。
            // 先校验/克隆它，保证定义缺失时不会在文档里留下孤立单元。
            string definitionId = CloneTrailerDefinition(doc, sourceUnit);

            var clone = sourceUnit.CloneUnit();
            clone.SetScalar("trailer_definition", new ReferenceValue(definitionId));

            CloneAccessories(doc, clone);
            AssignUniqueLicensePlate(doc, clone);
            string utilizationLogId = CreateTrailerUtilizationLog(doc);

            // 主单元最后取 id：配件/日志/定义已经加入索引，避免与它们撞号。
            clone.Id = NamelessId.Next(doc);
            doc.AddUnit(clone);

            // 挂车同样需要一个 player_vehicles 包装单元；vehicle 字段留空，
            // 避免一个包装单元同时指向两辆车。
            string wrapperId = CreatePlayerVehiclesWrapper(doc, null, clone.Id);

            AppendReference(player, "trailers", clone.Id);
            AppendReference(player, "trailer_utilization_logs", utilizationLogId);
            AppendReference(player, "trailer_defs", definitionId);
            AppendPlayerVehicle(player, wrapperId);

            var parked = targetUnit.GetArrayItems("trailers");
            parked.Add(new ReferenceValue(clone.Id));
            targetUnit.SetArrayItems("trailers", parked);

            doc.InvalidateIndex();
            return new Trailer(clone, doc);
        }

        /// <summary>
        /// Repairs copies made by older versions of the tool: every copy that
        /// has no <c>player_vehicles</c> wrapper gets one, and license plate
        /// placeholders whose HTML markup was broken by the editor are rebuilt.
        /// <para>
        /// Only units that look like editor-made copies are repaired (same
        /// configuration as another unit plus a one-character plate difference,
        /// or an empty plate no game vehicle has). Ordinary vehicles are left
        /// alone: a real save keeps only a handful of wrappers, so creating one
        /// per vehicle would be wrong. Existing wrappers are never modified and
        /// the method is idempotent.
        /// </para>
        /// </summary>
        /// <param name="doc">Document to repair.</param>
        /// <returns>What was repaired; a zero report when there was nothing to do.</returns>
        public static WrapperRepairReport RepairMissingVehicleWrappers(SiiDocument doc)
        {
            var report = new WrapperRepairReport();
            if (doc == null) return report;

            var player = doc.GetFirstByType(Constants.PlayerType);
            if (player == null) return report;
            if (player.GetAttribute(MyVehiclesAttribute) == null) return report;

            var coveredVehicles = new HashSet<string>(StringComparer.Ordinal);
            var coveredTrailers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var wrapper in doc.GetUnitsByType(PlayerVehiclesType))
            {
                string vehicleId = ReferenceId(wrapper, "vehicle");
                if (!string.IsNullOrEmpty(vehicleId)) coveredVehicles.Add(vehicleId);

                string trailerId = ReferenceId(wrapper, "trailer");
                if (!string.IsNullOrEmpty(trailerId)) coveredTrailers.Add(trailerId);
            }

            var truckCandidates = FleetWrapperRepair.DetectCopyCandidates(
                doc, ReferenceIds(player, "trucks"), coveredVehicles, false);
            var trailerCandidates = FleetWrapperRepair.DetectCopyCandidates(
                doc, ReferenceIds(player, "trailers"), coveredTrailers, true);

            var candidates = new List<string>();
            candidates.AddRange(truckCandidates);
            candidates.AddRange(trailerCandidates);
            report.LicensePlatesRepaired = FleetWrapperRepair.RepairLicensePlates(doc, candidates);

            foreach (string id in truckCandidates)
            {
                string wrapperId = CreatePlayerVehiclesWrapper(doc, id, null);
                AppendPlayerVehicle(player, wrapperId);
                report.TrucksRepaired++;
            }

            foreach (string id in trailerCandidates)
            {
                string wrapperId = CreatePlayerVehiclesWrapper(doc, null, id);
                AppendPlayerVehicle(player, wrapperId);
                report.TrailersRepaired++;
            }

            if (report.TrucksRepaired > 0 || report.TrailersRepaired > 0) doc.InvalidateIndex();
            return report;
        }

        /// <summary>Reads a reference field; the game's literal null becomes an empty string.</summary>
        private static string ReferenceId(SiiUnit unit, string name)
        {
            var attribute = unit.GetAttribute(name);
            return attribute == null ? string.Empty : attribute.Value.AsReferenceId();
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

        /// <summary>Validates that the source unit really belongs to this document.</summary>
        private static SiiUnit RequireSourceUnit(SiiDocument doc, SiiUnit unit, string expectedType)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (unit == null) throw new ArgumentException("The source unit is missing.", nameof(unit));
            if (unit.Type != expectedType)
            {
                throw new ArgumentException("Expected a " + expectedType + " unit, got " + unit.Type + ".", nameof(unit));
            }
            if (doc.GetUnitById(unit.Id) != unit)
            {
                throw new ArgumentException("The source unit does not belong to this document.", nameof(unit));
            }
            return unit;
        }

        /// <summary>Validates the garage wrapper and its underlying unit.</summary>
        private static SiiUnit RequireTargetUnit(Garage target)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (target.Unit == null || target.Unit.Type != Constants.GarageType)
            {
                throw new ArgumentException("The target is not a garage unit.", nameof(target));
            }
            return target.Unit;
        }

        /// <summary>
        /// Finds an empty parking slot. Only slots the garage status actually
        /// enables are considered; unused slots hold the literal reference
        /// <c>null</c>.
        /// </summary>
        private static int FindFreeVehicleSlot(Garage garage)
        {
            var slots = RequireArray(garage.Unit, "vehicles");
            int capacity = garage.VehicleCapacity;
            int limit = capacity < slots.Count ? capacity : slots.Count;

            for (int i = 0; i < limit; i++)
            {
                if (string.IsNullOrEmpty(slots[i].AsReferenceId())) return i;
            }

            throw new InvalidOperationException(
                "车库已满（最多 " + capacity.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " 辆），无法复制。");
        }

        /// <summary>Returns the items of an array that must already exist.</summary>
        private static List<SiiValue> RequireArray(SiiUnit unit, string name)
        {
            if (unit == null || unit.GetAttribute(name) == null)
            {
                throw new InvalidOperationException("Required array is missing: " + name);
            }
            return unit.GetArrayItems(name);
        }

        /// <summary>Finds the player unit that owns the parallel fleet arrays.</summary>
        private static SiiUnit RequirePlayer(SiiDocument doc)
        {
            var player = doc.GetFirstByType(Constants.PlayerType);
            if (player == null)
            {
                throw new InvalidOperationException("The save has no player unit.");
            }
            return player;
        }

        /// <summary>Ensures the parallel arrays have the same length before appending.</summary>
        private static void RequireParallelArrays(SiiUnit player, params string[] names)
        {
            if (player == null || names == null || names.Length == 0) return;

            int expected = -1;
            foreach (string name in names)
            {
                int count = RequireArray(player, name).Count;
                if (expected < 0) expected = count;
                else if (count != expected)
                {
                    throw new InvalidOperationException(
                        "Player arrays are out of sync: " + name + " has " + count +
                        " entries, expected " + expected + ".");
                }
            }
        }

        /// <summary>Appends one reference to an existing player array.</summary>
        private static void AppendReference(SiiUnit player, string name, string id)
        {
            var items = RequireArray(player, name);
            items.Add(new ReferenceValue(id));
            player.SetArrayItems(name, items);
        }

        /// <summary>Appends one player_vehicles wrapper id to player.my_vehicles[].</summary>
        private static void AppendPlayerVehicle(SiiUnit player, string wrapperId)
        {
            var items = player.GetArrayItems(MyVehiclesAttribute);
            items.Add(new ReferenceValue(wrapperId));
            player.SetArrayItems(MyVehiclesAttribute, items);
        }

        /// <summary>
        /// Creates a <c>player_vehicles</c> wrapper unit for a copied vehicle
        /// or trailer. The field set mirrors a real save: the placement is the
        /// game's zero placement, the city/country are <c>null</c> and the
        /// trailer side starts empty.
        /// </summary>
        /// <param name="doc">Document the wrapper is added to.</param>
        /// <param name="vehicleId">Truck the wrapper points at, or null.</param>
        /// <param name="trailerId">Trailer the wrapper points at, or null.</param>
        /// <returns>The id of the new wrapper unit.</returns>
        private static string CreatePlayerVehiclesWrapper(SiiDocument doc, string vehicleId, string trailerId)
        {
            var unit = new SiiUnit(PlayerVehiclesType, NamelessId.Next(doc));

            unit.SetScalar("vehicle", new ReferenceValue(string.IsNullOrEmpty(vehicleId) ? "null" : vehicleId));
            unit.SetAttribute("stored_vehicle_placement", CreateZeroPlacement());
            unit.SetScalar("stored_vehicle_city", new ReferenceValue("null"));
            unit.SetScalar("stored_vehicle_country", new ReferenceValue("null"));
            unit.SetScalar("trailer", new ReferenceValue(string.IsNullOrEmpty(trailerId) ? "null" : trailerId));
            unit.SetArrayItems("stored_trailer_placements", new List<SiiValue>());
            unit.SetScalar("stored_trailer_attached", false);

            doc.AddUnit(unit);
            return unit.Id;
        }

        /// <summary>
        /// Builds the game's zero placement <c>(0, 0, 0) (1; 0, 0, 0)</c>: the
        /// position plus the identity rotation quaternion.
        /// </summary>
        private static VectorValue CreateZeroPlacement()
        {
            var placement = new VectorValue(new List<SiiValue>
            {
                new IntValue(0),
                new IntValue(0),
                new IntValue(0)
            });

            var rotation = new VectorValue(new List<SiiValue>
            {
                new IntValue(1),
                new IntValue(0),
                new IntValue(0),
                new IntValue(0)
            })
            { FirstSeparator = "; " };

            placement.Rotation = rotation;
            return placement;
        }

        /// <summary>
        /// Clones every accessory referenced by the unit and rewrites the
        /// cloned unit's array to point at the new accessory ids.
        /// </summary>
        private static void CloneAccessories(SiiDocument doc, SiiUnit clone)
        {
            var items = clone.GetArrayItems(AccessoriesAttribute);
            if (items.Count == 0) return;

            var updated = new List<SiiValue>(items.Count);
            foreach (var item in items)
            {
                string id = item.AsReferenceId();
                var accessory = string.IsNullOrEmpty(id) ? null : doc.GetUnitById(id);

                if (accessory == null)
                {
                    // 引用缺失时保留原值：删掉引用只会让游戏丢配件。
                    updated.Add(item != null ? item.Clone() : null);
                    continue;
                }

                var accessoryClone = accessory.CloneUnit();
                accessoryClone.Id = NamelessId.Next(doc);
                doc.AddUnit(accessoryClone);
                updated.Add(new ReferenceValue(accessoryClone.Id));
            }

            clone.SetArrayItems(AccessoriesAttribute, updated);
        }

        /// <summary>
        /// Gives the copy a plate that differs from every plate currently in
        /// the document while preserving the <c>|country</c> suffix. An empty
        /// plate (an unregistered stock vehicle) stays empty.
        /// <para>
        /// 未上牌的车用的是 HTML 占位文本（如
        /// <c>&lt;align ...&gt;TA 6366&lt;/font&gt;&lt;/align&gt;</c>）。这种车牌
        /// 只能改「可见文字」，改标签或属性会写坏标记，游戏解析车牌失败
        /// （game.log 里的 "Failed to decompose license plate"）甚至崩溃。
        /// </para>
        /// </summary>
        private static void AssignUniqueLicensePlate(SiiDocument doc, SiiUnit clone)
        {
            string current = clone.GetString("license_plate");
            if (string.IsNullOrEmpty(current)) return;

            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var unit in doc.Units)
            {
                if (unit == null) continue;
                if (unit.Type != Constants.VehicleType && unit.Type != Constants.TrailerType) continue;

                string plate = unit.GetString("license_plate");
                if (!string.IsNullOrEmpty(plate)) used.Add(plate);
            }
            used.Add(current);

            int pipe = current.IndexOf('|');
            string body = pipe >= 0 ? current.Substring(0, pipe) : current;
            string suffix = pipe >= 0 ? current.Substring(pipe) : string.Empty;

            // HTML 占位车牌：只改可见文字，绝不动标记。
            if (body.IndexOf('<') >= 0)
            {
                string text = FleetWrapperRepair.ExtractVisibleText(body);
                if (string.IsNullOrEmpty(text)) return; // 图片车牌没有可改的文字

                string mutated = MutateVisibleText(text, used, suffix);
                if (mutated == null) return;

                clone.SetScalarPreserveStyle("license_plate", mutated + suffix);
                return;
            }

            char[] chars = body.ToCharArray();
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
                    if (!used.Contains(plate))
                    {
                        clone.SetScalarPreserveStyle("license_plate", plate);
                        return;
                    }
                }

                chars[pos] = original;
            }

            // 车牌全是空格/符号等极端情况：追加序号保证唯一。
            for (int n = 1; ; n++)
            {
                string plate = body + n.ToString(CultureInfo.InvariantCulture) + suffix;
                if (!used.Contains(plate))
                {
                    clone.SetScalarPreserveStyle("license_plate", plate);
                    return;
                }
            }
        }

        /// <summary>
        /// Changes the last letter or digit of the visible plate text so that
        /// the plate stays unique. Returns null when nothing unique could be built.
        /// </summary>
        private static string MutateVisibleText(string text, HashSet<string> used, string suffix)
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

            return null;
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

        /// <summary>
        /// Clones the trailer definition unit so the copy gets its own
        /// exclusively owned <c>player.trailer_defs[]</c> entry.
        /// </summary>
        private static string CloneTrailerDefinition(SiiDocument doc, SiiUnit trailer)
        {
            var attribute = trailer.GetAttribute("trailer_definition");
            string sourceId = attribute != null ? attribute.Value.AsReferenceId() : string.Empty;

            if (string.IsNullOrEmpty(sourceId))
            {
                throw new InvalidOperationException("挂车缺少 trailer_definition，无法安全复制。");
            }

            var source = doc.GetUnitById(sourceId);
            if (source == null || source.Type != "trailer_def")
            {
                throw new InvalidOperationException(
                    "找不到挂车定义单元 " + sourceId + "，无法安全复制。");
            }

            var clone = source.CloneUnit();
            clone.Id = NamelessId.Next(doc);
            doc.AddUnit(clone);
            return clone.Id;
        }

        /// <summary>Creates an empty profit log for a copied truck.</summary>
        private static string CreateProfitLog(SiiDocument doc)
        {
            var unit = new SiiUnit(Constants.ProfitLogType, NamelessId.Next(doc));
            unit.SetArrayItems("stats_data", new List<SiiValue>());
            unit.SetScalar("acc_distance_free", 0L);
            unit.SetScalar("acc_distance_on_job", 0L);
            unit.SetScalar("history_age", 0L);
            doc.AddUnit(unit);
            return unit.Id;
        }

        /// <summary>
        /// Creates an empty utilization log for a copied trailer. The field
        /// names and their zero values mirror a real save-file sample.
        /// </summary>
        private static string CreateTrailerUtilizationLog(SiiDocument doc)
        {
            var unit = new SiiUnit("trailer_utilization_log", NamelessId.Next(doc));
            unit.SetArrayItems("entries", new List<SiiValue>());
            unit.SetScalar("total_driven_distance_km", 0L);
            unit.SetScalar("total_transported_cargoes", 0L);
            unit.SetScalar("total_transported_weight", 0L);
            doc.AddUnit(unit);
            return unit.Id;
        }
    }
}
