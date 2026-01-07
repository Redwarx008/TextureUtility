using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using SVTGenerator.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SVTGenerator.ViewModels
{
    internal partial class ProgressWindowViewModel : ViewModelBase
    {
        [ObservableProperty]
        private string _operationStatusText = "Starting texture generation...";

        [ObservableProperty]
        private string _statusText = "Stats: Mips: - | Total Tiles: -";

        [ObservableProperty]
        private string _currentTileTextBlock = "Processing Tile: 0 / 0";

        [ObservableProperty]
        private double _progress = 0;

        [ObservableProperty]
        private string _percentageText = "0%";

        public ProgressWindowViewModel(int maxMips, int totalTiles)
        {
            IsActive = true;
            InitializeStats(maxMips, totalTiles);
        }

        public void InitializeStats(int maxMips, int totalTiles)
        {
            StatusText = $"Stats: Mips: {maxMips} | Total Tiles: {totalTiles}";
        }

        /// <summary>
        /// 安全地更新进度条和文本 (在 MainWindow 中使用 Progress<T> 即可，这里仅是控件引用)
        /// </summary>
        public void UpdateProgress(int currentTileIndex, int totalTiles)
        {
            CurrentTileTextBlock = $"Processing Tile: {currentTileIndex} / {totalTiles}";

            double percentage = (double)currentTileIndex / totalTiles * 100;
            Progress = percentage;
            PercentageText = $"{(int)percentage}%";

            //// 确保窗口能实时更新
            if (currentTileIndex > 0 && OperationStatusText.StartsWith("Starting"))
            {
                OperationStatusText = "Generating Mipmap Tiles...";
            }
            if ((int)Math.Round(percentage) == 100)
            {
                StatusText = "Processing Complete!";
            }
        }

        protected override void OnActivated()
        {
            Messenger.Register<ProgressWindowViewModel, ProgressMessage, int>(this, 0, static (recipient, msg) =>
            {
                recipient.UpdateProgress(msg.CurrentTileIndex, msg.TotalTiles);
            });
        }
    }
}
