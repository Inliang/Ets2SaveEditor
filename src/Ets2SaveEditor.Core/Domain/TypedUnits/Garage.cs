using System.Collections.Generic;
using Ets2SaveEditor.Core.Common;
using Ets2SaveEditor.Core.Sii.Model;

namespace Ets2SaveEditor.Core.Domain.TypedUnits
{
    /// <summary>
    /// Typed wrapper around the <c>garage</c> unit.
    /// <para>
    /// The modern save format stores one <c>garage</c> unit per city. Each of
    /// them holds the parked vehicles (<c>vehicles</c>), the hired drivers
    /// (<c>drivers</c>), the parked trailers (<c>trailers</c>), a <c>status</c>
    /// flag, a reference to its <c>profit_log</c> and a <c>productivity</c>
    /// factor.
    /// </para>
    /// </summary>
    public class Garage
    {
        /// <summary>
        /// Status value the game uses for a regular (usable) garage. All
        /// garages of a real save file carry this value.
        /// </summary>
        public const int RegularStatus = 3;

        private readonly SiiUnit _unit;

        /// <summary>The underlying SII unit.</summary>
        public SiiUnit Unit => _unit;

        /// <summary>Full identifier of the garage (e.g. <c>garage.calais</c>).</summary>
        public string Id => _unit != null ? _unit.Id : string.Empty;

        public Garage(SiiUnit unit)
        {
            _unit = unit;
        }

        /// <summary>Game internal status flag of the garage.</summary>
        public int Status
        {
            get { return _unit != null ? (int)_unit.GetLong("status") : 0; }
            set { if (_unit != null) _unit.SetScalar("status", (long)value); }
        }

        /// <summary>Productivity factor of the garage (<c>productivity</c>).</summary>
        public double Productivity
        {
            get { return _unit != null ? _unit.GetDouble("productivity") : 0; }
            set { if (_unit != null) _unit.SetScalar("productivity", value); }
        }

        /// <summary>Identifier of the profit log of this garage.</summary>
        public string ProfitLogId
        {
            get { return _unit != null ? _unit.GetReference("profit_log") : string.Empty; }
        }

        /// <summary>City the garage belongs to (taken from the unit id).</summary>
        public string City
        {
            get
            {
                if (_unit == null) return string.Empty;
                string id = _unit.Id;
                int index = id.LastIndexOf('.');
                return index >= 0 && index < id.Length - 1 ? id.Substring(index + 1) : id;
            }
        }

        /// <summary>
        /// Readable name of the city the garage is in (e.g. <c>卡尔斯塔德</c>).
        /// </summary>
        public string CityName => GameData.CityCatalogue.DisplayName(City);

        /// <summary>
        /// Readable description of the garage status.
        /// <para>
        /// The game stores an internal flag; every garage of a real save
        /// carries <see cref="RegularStatus"/>. The value itself has no
        /// documented meaning, so it is shown as-is with a short hint.
        /// </para>
        /// </summary>
        public string StatusText
        {
            get
            {
                int status = Status;
                return status == RegularStatus
                    ? status + "（正常）"
                    : status.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// Identifiers of the vehicles parked in this garage.
        /// <para>
        /// The game stores a fixed-size slot array in which unused slots hold
        /// <c>null</c>. Those placeholders are skipped here so the count
        /// reflects the vehicles that are actually there.
        /// </para>
        /// </summary>
        public List<string> Vehicles => GetIdList("vehicles");

        /// <summary>
        /// Identifiers of the drivers hired in this garage (unused slots hold
        /// <c>null</c> and are skipped).
        /// </summary>
        public List<string> Drivers => GetIdList("drivers");

        /// <summary>
        /// Identifiers of the trailers parked in this garage (unused slots hold
        /// <c>null</c> and are skipped).
        /// </summary>
        public List<string> Trailers => GetIdList("trailers");

        /// <summary>Number of vehicles parked in this garage.</summary>
        public int VehicleCount => Vehicles.Count;

        /// <summary>
        /// Whether the game actually offers parking slots in this garage.
        /// <para>
        /// 这是「工具是否可以往里写车」的判据，不是对车库本身有效性的断言：
        /// 权威容量映射 {0:0, 2:3, 3:5, 6:1} 之外的 status（例如 1）我们无法
        /// 证明它有几个可用车位，因此不往里复制。历史备份里 status=1 的车库
        /// 装过车且能正常加载，1.62 下它的权威语义尚未证实 —— 所以这里既不
        /// 改它的值，也不把它说成「无效」，只是不把它当作复制目标。
        /// </para>
        /// </summary>
        public bool IsUsable
        {
            get
            {
                int status = Status;
                return status == 2 || status == 3 || status == 6;
            }
        }

        /// <summary>
        /// Number of vehicle slots the game actually enables for this garage.
        /// <para>
        /// Authoritative mapping: 0 = 0 slots, 2 = 3, 3 = 5, 6 = 1.
        /// Unknown statuses return 0. We must NOT fall back to the stored
        /// array length: a status=1 garage has a length-5 vehicles array and
        /// used to be misread as five usable slots — that is exactly how the
        /// tool wrote copies into a garage the game then refused to open.
        /// </para>
        /// </summary>
        public int VehicleCapacity
        {
            get
            {
                switch (Status)
                {
                    case 2: return 3;
                    case 3: return 5;
                    case 6: return 1;
                    default: return 0;
                }
            }
        }

        /// <summary>
        /// Human-readable label for garage selectors. Never empty, so WPF
        /// never falls back to the runtime type name.
        /// </summary>
        public string Display
        {
            get
            {
                string city = CityName;
                if (string.IsNullOrWhiteSpace(city)) city = City;
                if (string.IsNullOrWhiteSpace(city)) city = Id;
                if (string.IsNullOrWhiteSpace(city)) city = "未知车库";

                return city + "（" +
                       VehicleCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" +
                       VehicleCapacity.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                       " 辆）";
            }
        }

        /// <summary>Number of drivers hired in this garage.</summary>
        public int DriverCount => Drivers.Count;

        /// <summary>Number of trailers parked in this garage.</summary>
        public int TrailerCount => Trailers.Count;

        /// <summary>
        /// Reads an array of unit references and drops the empty slots.
        /// <para>
        /// The game pads the arrays with <c>null</c> for unused slots — the
        /// placeholder is a reference whose target literally reads
        /// <c>"null"</c>. Keeping those would make every garage look like it
        /// owns five vehicles and five drivers.
        /// </para>
        /// </summary>
        private List<string> GetIdList(string attribute)
        {
            var result = new List<string>();
            if (_unit == null) return result;
            foreach (var item in _unit.GetArrayItems(attribute))
            {
                // AsReferenceId 会跳过 "null" 空位占位符。
                string id = item.AsReferenceId();
                if (string.IsNullOrEmpty(id)) continue;
                result.Add(id);
            }
            return result;
        }

        /// <summary>
        /// Marks the garage as usable by applying the status value the game
        /// uses for regular garages.
        /// </summary>
        public void Buy()
        {
            Status = RegularStatus;
        }

        /// <summary>Resets the productivity factor of the garage.</summary>
        public void ResetProductivity()
        {
            Productivity = 0;
        }

        public static Garage FromDocument(SiiDocument doc, string id)
        {
            if (doc == null) return null;
            var unit = doc.GetUnitById(id);
            if (unit == null || unit.Type != Constants.GarageType) return null;
            return new Garage(unit);
        }

        public static List<Garage> AllFromDocument(SiiDocument doc)
        {
            var list = new List<Garage>();
            if (doc == null) return list;
            foreach (var u in doc.GetUnitsByType(Constants.GarageType))
            {
                list.Add(new Garage(u));
            }
            return list;
        }
    }
}
