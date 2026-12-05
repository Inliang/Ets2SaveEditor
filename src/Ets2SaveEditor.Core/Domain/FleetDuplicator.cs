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

            // 经销商库存车没有车牌：游戏解析空车牌会失败（game.log 里
            // "Failed to decompose license plate:"），这类车不允许复制。
            RequireLicensePlate(sourceUnit);

            var clone = sourceUnit.CloneUnit();

            CloneAccessories(doc, clone);
            AssignUniqueLicensePlate(doc, clone);
            string profitLogId = CreateProfitLog(doc);

            // 主单元最后取 id：配件/日志已经加入索引，避免与它们撞号。
            clone.Id = NamelessId.Next(doc);
            doc.AddUnit(clone);

            // 注意：这里**不**创建 player_vehicles 包装、也**不**追加
            // player.my_vehicles[]。权威实现（truck-save-editor）明确说明：
            // 包装是「每种车型模式（卡车/大巴/小汽车）各一个」的运行时记录，
            // my_vehicles 恒为 3，与拥有多少辆车无关；复制车辆不会新建包装。
            AppendReference(player, "trucks", clone.Id);
            AppendReference(player, "truck_profit_logs", profitLogId);

            var slots = targetUnit.GetArrayItems("vehicles");
            slots[slot] = new ReferenceValue(clone.Id);
            targetUnit.SetArrayItems("vehicles", slots);

            doc.InvalidateIndex();
            return new Vehicle(clone, doc);
        }

        /// <summary>
        /// Copies one trailer into <paramref name="target"/>. The original stays
        /// where it is; the copy has a new id, new accessories and a new plate.
        /// <para>
        /// The trailer definition is <b>shared</b>: the game registers every
        /// trailer type once in <c>player.trailer_defs[]</c>, and all trailers of
        /// that type point at the same definition unit. The copy therefore keeps
        /// the source's <c>trailer_definition</c> and <c>player.trailer_defs[]</c>
        /// is left untouched (it must stay the same length as the number of
        /// trailer types, not the number of trailers).
        /// </para>
        /// <para>
        /// 这正是 v0.0.18 存档损坏的真正原因：当时把同一个 def id 第二次追加进
        /// trailer_defs，游戏判定「该 unit 已被别人占用」而拒绝加载存档。
        /// 现在完全不动 trailer_defs，自然不会出现重复引用。
        /// </para>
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
            EnsureTrailerCapacity(targetUnit);

            // trailers 与 trailer_utilization_logs 一一对应（每辆挂车一条用量记录），
            // 两者等长并同时 +1；trailer_defs 不是平行数组，完全不碰。
            var player = RequirePlayer(doc);
            RequireParallelArrays(player, "trailers", "trailer_utilization_logs");

            // trailer_def 与原挂车共享：既不克隆 def 单元，也不追加 trailer_defs。
            string definitionId = RequireSharedTrailerDefinition(sourceUnit);

            var clone = sourceUnit.CloneUnit();
            clone.SetScalar("trailer_definition", new ReferenceValue(definitionId));

            CloneAccessories(doc, clone);
            AssignUniqueLicensePlate(doc, clone);
            string utilizationLogId = CreateTrailerUtilizationLog(doc);

            // 主单元最后取 id：配件/日志已经加入索引，避免与它们撞号。
            clone.Id = NamelessId.Next(doc);
            doc.AddUnit(clone);

            AppendReference(player, "trailers", clone.Id);
            AppendReference(player, "trailer_utilization_logs", utilizationLogId);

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
        /// alone.
        /// </para>
        /// </summary>
        /// <param name="doc">Document to repair.</param>
        /// <returns>What was repaired; a zero report when there was nothing to do.</returns>
        public static WrapperRepairReport RepairCopyLicensePlates(SiiDocument doc)
        {
            var report = new WrapperRepairReport();
            if (doc == null) return report;

            var player = doc.GetFirstByType(Constants.PlayerType);
            if (player == null) return report;

            var truckCandidates = FleetWrapperRepair.DetectCopyCandidates(
                doc, ReferenceIds(player, "trucks"), new HashSet<string>(StringComparer.Ordinal), false);
            var trailerCandidates = FleetWrapperRepair.DetectCopyCandidates(
                doc, ReferenceIds(player, "trailers"), new HashSet<string>(StringComparer.Ordinal), true);

            var candidates = new List<string>();
            candidates.AddRange(truckCandidates);
            candidates.AddRange(trailerCandidates);

            report.LicensePlatesRepaired = FleetWrapperRepair.RepairLicensePlates(doc, candidates);
            report.EmptyPlatesFilled = FleetWrapperRepair.FillEmptyLicensePlates(doc, candidates);

            if (report.LicensePlatesRepaired > 0 || report.EmptyPlatesFilled > 0) doc.InvalidateIndex();
            return report;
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
        /// Returns the trailer definition the copy has to share.
        /// <para>
        /// 挂车定义（trailer_def）是「每种车型一个」的共享定义：游戏在
        /// player.trailer_defs[] 里每个类型只登记一次，同类型的挂车都指向同一个
        /// def 单元。因此副本必须沿用源挂车的 def id，既不克隆 def 单元，
        /// 也不往 trailer_defs 追加任何内容。
        /// </para>
        /// </summary>
        private static string RequireSharedTrailerDefinition(SiiUnit trailer)
        {
            var attribute = trailer.GetAttribute("trailer_definition");
            string sourceId = attribute != null ? attribute.Value.AsReferenceId() : string.Empty;

            if (string.IsNullOrEmpty(sourceId))
            {
                throw new InvalidOperationException("挂车缺少 trailer_definition，无法安全复制。");
            }

            return sourceId;
        }

        /// <summary>
        /// Rejects vehicles without a license plate (dealer stock trucks).
        /// <para>
        /// 游戏解析空车牌会失败（game.log 里崩溃前最后一行就是
        /// "Failed to decompose license plate:"），所以这类车不能复制。
        /// </para>
        /// </summary>
        private static void RequireLicensePlate(SiiUnit vehicle)
        {
            string plate = vehicle.GetString("license_plate");
            if (!string.IsNullOrEmpty(plate)) return;

            throw new InvalidOperationException("该车没有车牌（经销商库存车），无法复制。");
        }

        /// <summary>
        /// Checks that the garage still has room for one more trailer.
        /// <para>
        /// 游戏允许的车位规则：挂车数量必须小于该车库的车位槽数（权威实现
        /// <c>Kind::Trailer =&gt; garage.items("trailers").len() &lt; slots.len()</c>）。
        /// </para>
        /// </summary>
        private static void EnsureTrailerCapacity(SiiUnit garage)
        {
            int slots = garage.GetArrayItems("vehicles").Count;
            int trailers = garage.GetArrayItems("trailers").Count;

            if (trailers < slots) return;

            throw new InvalidOperationException(
                "车库挂车已满（最多 " + slots.ToString(CultureInfo.InvariantCulture) +
                " 个），无法复制。");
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
