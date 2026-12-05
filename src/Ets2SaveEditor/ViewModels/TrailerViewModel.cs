using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ets2SaveEditor.Core.Domain;
using Ets2SaveEditor.Core.Domain.TypedUnits;

namespace Ets2SaveEditor.ViewModels
{
    public partial class TrailerViewModel : ObservableObject
    {
        [ObservableProperty] private ObservableCollection<Trailer> _items = new();
        [ObservableProperty] private ObservableCollection<Garage> _targetGarages = new();
        [ObservableProperty] private Garage? _selectedTargetGarage;
        [ObservableProperty] private string _copyMessage = string.Empty;

        private SaveFile? _sf;

        public void LoadFrom(SaveFile sf)
        {
            _sf = sf;
            Refresh();
            OnPropertyChanged(nameof(CanRepair));
        }
        public void ApplyToModel() { }

        /// <summary>是否可以修复副本（需要先打开存档）。</summary>
        public bool CanRepair => _sf != null;

        private void Refresh()
        {
            string previousGarageId = SelectedTargetGarage != null ? SelectedTargetGarage.Id : string.Empty;

            var garages = _sf != null ? _sf.GetGarages() : new List<Garage>();
            TargetGarages = new ObservableCollection<Garage>(garages);

            SelectedTargetGarage = null;
            foreach (var garage in TargetGarages)
            {
                if (garage.Id == previousGarageId)
                {
                    SelectedTargetGarage = garage;
                    break;
                }
            }

            if (_sf == null)
            {
                Items = new ObservableCollection<Trailer>();
                return;
            }

            var all = _sf.GetTrailers();
            if (OnlyInGarage)
            {
                // 存档里会保留玩家卖掉/换掉的挂车单元，只显示还停在车库的。
                var owned = new List<Trailer>();
                foreach (var t in all) if (t.IsInGarage) owned.Add(t);
                Items = new ObservableCollection<Trailer>(owned);
            }
            else
            {
                Items = new ObservableCollection<Trailer>(all);
            }
        }

        /// <summary>
        /// 只显示当前停在车库里的挂车（存档里还留着已处理挂车的历史单元）。
        /// </summary>
        [ObservableProperty] private bool _onlyInGarage;

        partial void OnOnlyInGarageChanged(bool value) => Refresh();

        /// <summary>修理全部挂车。</summary>
        [RelayCommand]
        private void RepairAll() { foreach (var t in Items) t.Repair(); Refresh(); }

        /// <summary>只修理指定的一辆挂车。</summary>
        [RelayCommand]
        private void RepairOne(Trailer t) { if (t == null) return; t.Repair(); Refresh(); }

        /// <summary>把指定的一辆挂车复制到选中的车库（原件保留）。</summary>
        [RelayCommand]
        private void CopyOne(Trailer t)
        {
            if (_sf == null || t == null)
            {
                CopyMessage = "请选择一辆挂车。";
                return;
            }
            if (SelectedTargetGarage == null)
            {
                CopyMessage = "请先选择目标车库。";
                return;
            }

            try
            {
                string city = SelectedTargetGarage.CityName;
                var copy = FleetDuplicator.DuplicateTrailer(_sf.Document, t, SelectedTargetGarage);
                Refresh();
                CopyMessage = "已复制车牌 " + copy.LicensePlate + " 到 " + city + " 车库";
            }
            catch (Exception ex)
            {
                CopyMessage = "复制失败：" + ex.Message;
            }
        }

        /// <summary>修复旧版工具复制出来的副本车牌（被改坏的占位文本 / 空车牌）。</summary>
        [RelayCommand]
        private void RepairPlates()
        {
            if (_sf == null)
            {
                CopyMessage = "请先打开一个存档文件。";
                return;
            }

            try
            {
                var report = FleetDuplicator.RepairCopyLicensePlates(_sf.Document);
                CopyMessage = report.Summary + "保存后生效。";
                Refresh();
            }
            catch (Exception ex)
            {
                CopyMessage = "修复失败：" + ex.Message;
            }
        }
    }
}
