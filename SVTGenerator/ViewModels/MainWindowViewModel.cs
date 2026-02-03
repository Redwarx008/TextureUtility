using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SVTGenerator.Models;
using SVTGenerator.Service;
using SVTGenerator.Views;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Tool;

namespace SVTGenerator.ViewModels
{
    internal partial class MainWindowViewModel : ViewModelBase
    {
        private int _textureWidth = 0;
        private int _textureHeight = 0;

        #region UI Element

        [ObservableProperty]
        private string _errorTxt = string.Empty;

        [ObservableProperty]
        private int _tileSizeSelectedIndex = 0;

        [ObservableProperty]
        private int _textureForamtSelectedIndex = 0;

        [ObservableProperty]
        private int _borderPadding = 1;

        public int[] TileSizeCandidates { get; }

        public string[] TextureFormatCandidates { get; }

        private bool _processing = false;

        #endregion

        private readonly IWindowService _windowService;
        public MainWindowViewModel(IWindowService windowService)
        {
            _windowService = windowService;
            TileSizeCandidates = [128, 256, 512];
            TextureFormatCandidates = ["Albedo", "Heightmap", "Normal"];
        }

        #region OpenFile
        public string FilePath
        {
            get => _filePath;
            set
            {
                if (SetProperty(ref _filePath, value))
                {
                    ProcessCommand.NotifyCanExecuteChanged();
                }
            }
        }
        private string _filePath = string.Empty;

        [ObservableProperty]
        private string _outFilePath= string.Empty;


        private AsyncRelayCommand? _openFileCommand;
        public IAsyncRelayCommand OpenFileCommand => _openFileCommand ??= new AsyncRelayCommand(OpenFile);

        private async Task OpenFile()
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
                    desktop.MainWindow?.StorageProvider is not { } provider)
                throw new NullReferenceException("Missing StorageProvider instance.");
            var files = await provider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "选择图片文件",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType("Images")
                    {
                        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.tif", "*.tiff"]
                    }
                ]
            });

            if (files != null && files.Count > 0)
            {
                var file = files[0];
                FilePath = file.Path.LocalPath;
                OutFilePath = Path.ChangeExtension(file.Path.LocalPath, ".svt");

                // --- 新增：使用 ImageSharp 读取纹理尺寸（只读元数据，速度快） ---
                try
                {
                    var imageInfo = SixLabors.ImageSharp.Image.Identify(files[0].Path.LocalPath);
                    if (imageInfo != null)
                    {
                        _textureWidth = imageInfo.Width;
                        _textureHeight = imageInfo.Height;
                        ErrorTxt = $"File selected. Dimensions: {_textureWidth}x{_textureHeight}.";
                    }
                    else
                    {
                        ErrorTxt = "Warning: Could not identify image dimensions.";
                        _textureWidth = 0;
                        _textureHeight = 0;
                    }
                }
                catch (Exception ex)
                {
                    ErrorTxt = $"Error reading image info: {ex.Message}";
                    _textureWidth = 0;
                    _textureHeight = 0;
                }
            }
        }

        #endregion

        #region Process

        private IAsyncRelayCommand? _processCommand;
        public IAsyncRelayCommand ProcessCommand => _processCommand ??= new AsyncRelayCommand(Process, CanProcess);

        private async Task Process()
        {
            string inputPath = FilePath;
            string outputPath = OutFilePath;

            if (!File.Exists(inputPath))
            {
                ErrorTxt = $"Error: Input file not found at {inputPath}";
                return;
            }

            // --- 核心验证：Root Node Size 不能超过纹理尺寸 ---
            if (_textureWidth == 0 || _textureHeight == 0)
            {
                ErrorTxt = "Validation Error: Please select a valid image file first or image dimensions could not be read.";
                return;
            }

            int tileSize = TileSizeCandidates[TileSizeSelectedIndex];

            int maxDimension = Math.Max(_textureWidth, _textureHeight);
            if (maxDimension < tileSize)
            {
                ErrorTxt = $"Tile size ({tileSize}) cannot be larger than the   ({_textureWidth} × {_textureHeight}).";
            }


            int mipmaps = (int)Math.Ceiling(Math.Log2((float)maxDimension / tileSize));
            if (mipmaps > 10)
            {
                ErrorTxt = $"mipmaps ({mipmaps}) cannot be larger than 10.";
                return;
            }

            int padding = BorderPadding;

            string textureType = TextureFormatCandidates[TextureForamtSelectedIndex];

            int totalTiles = CalcTotalTiles(tileSize, mipmaps);

            _windowService.ShowWindow<ProgressWindowViewModel>("Processing Status", mipmaps, totalTiles);


            //// --- 3. 初始化进度报告 ---

            // Progress<int> 负责将进度更新安全地调度回 UI 线程
            var progress = new Progress<int>(currentTileIndex =>
            {
                // UI 线程代码：更新进度窗口中的控件
                Messenger.Send(new ProgressMessage(currentTileIndex, totalTiles), 0);
            });
            // --- 3. 禁用 UI 并更新状态 ---
            _processing = true;
            ErrorTxt = $"Processing '{textureType}' texture...";

            try
            {
                // 使用 Task.Run 将耗时的处理移到后台线程
                await Task.Run(() =>
                {
                    if (textureType == "Heightmap")
                    {
                        VTProcessor.ProcessHeightMap(inputPath, outputPath, mipmaps, tileSize, padding, progress);
                    }
                    else if (textureType == "Albedo")
                    {
                        VTProcessor.ProcessColorMap(inputPath, outputPath, mipmaps, tileSize, padding, progress);
                    }
                    else
                    {
                        VTProcessor.ProcessNormalMap(inputPath, outputPath, mipmaps, tileSize, padding, progress);
                    }
                });

                ErrorTxt = $"Success! Output saved to: {outputPath}";
            }
            catch (Exception ex)
            {
                ErrorTxt = $"Processing Error: {ex.Message}";

            }
            finally
            {
                // 恢复 UI
                _processing = false;
            }

        }

        private bool CanProcess()
        {
            if(FilePath.Length == 0 || _processing)
                return false;
            return true;
        }

        #endregion

        private int CalcTotalTiles(int tileSize, int maxMipLevels)
        {
            int totalTiles = 0;
            int mipWidth = _textureWidth;
            int mipHeight = _textureHeight;
            for (int level = 0; level < maxMipLevels; level++)
            {

                // N_X(L): X 方向的 Tile 数量 (向上取整)
                int tilesX = (int)Math.Ceiling(mipWidth / (float)tileSize);

                // N_Y(L): Y 方向的 Tile 数量 (向上取整)
                int tilesY = (int)Math.Ceiling(mipHeight / (float)tileSize);

                totalTiles += tilesX * tilesY;

                mipWidth = (int)Math.Ceiling(mipWidth / 2f);
                mipHeight = (int)Math.Ceiling(mipHeight / 2f);
            }

            return totalTiles;
        }

        private int DetermineLodCount(int leafNodeSize)
        {
            int minLength = Math.Min(_textureWidth, _textureHeight);
            int lodCount = (int)Math.Log2(minLength) - (int)Math.Log2(leafNodeSize);
            //lodCount = Math.Clamp(lodCount, 0 , 8); //出于效率考虑最大8层
            return lodCount;
        }

    }
}
