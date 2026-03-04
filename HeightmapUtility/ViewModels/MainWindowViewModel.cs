using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace HeightmapUtility.ViewModels
{
    public partial class MainWindowViewModel : ViewModelBase
    {
        private int _textureWidth = 0;
        private int _textureHeight = 0;


        [ObservableProperty]
        private string _errorTxt = string.Empty;

        public int[] LeafNodeSizeCandidates { get; }

        private int _leafNodeSizeSelectedIndex = 2;

        public int LeafNodeSizeSelectedIndex
        {
            get => _leafNodeSizeSelectedIndex;
            set
            {
                if (SetProperty(ref _leafNodeSizeSelectedIndex, value))
                {
                    int leafNodeSize = LeafNodeSizeCandidates[value];
                    MaxLodCount = DetermineMaxLodCount(leafNodeSize);
                }
            }
        }

        [ObservableProperty]
        private int _lodCount = 1;

        [ObservableProperty]
        private int _maxLodCount = 1;

        public MainWindowViewModel()
        {
            LeafNodeSizeCandidates = [8, 16, 32, 64];
        }

        #region OpenFile
        public string FilePath
        {
            get => _filePath;
            set
            {
                if (SetProperty(ref _filePath, value))
                {
                    OpenFileCommand.NotifyCanExecuteChanged();
                }
            }
        }
        private string _filePath = string.Empty;

        [ObservableProperty]
        private string _outFilePath = string.Empty;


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

                // --- 新增：使用 ImageSharp 读取纹理尺寸（只读元数据，速度快） ---
                try
                {
                    var imageInfo = SixLabors.ImageSharp.Image.Identify(files[0].Path.LocalPath);
                    if (imageInfo != null)
                    {
                        _textureWidth = imageInfo.Width;
                        _textureHeight = imageInfo.Height;
                        MaxLodCount = DetermineMaxLodCount(LeafNodeSizeCandidates[_leafNodeSizeSelectedIndex]);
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

        private IRelayCommand? _generateMinMaxErrorMapCommand;
        public IRelayCommand GenerateMinMaxErrorMapCommand => _generateMinMaxErrorMapCommand ??= new RelayCommand(GenerateMinMaxErrorMap);

        private void GenerateMinMaxErrorMap()
        {
            int leafNodeSize = LeafNodeSizeCandidates[LeafNodeSizeSelectedIndex];
            int maxLodCount = DetermineMaxLodCount(leafNodeSize);


            if (LodCount > maxLodCount)
            {
                ErrorTxt = $"Invalid leafNodeSize({leafNodeSize} or lodCount({LodCount}), which makes topNodeSize({leafNodeSize << LodCount}))";
                return;
            }

            var maps = MinMaxMap.Generate(FilePath, leafNodeSize, LodCount);
            string minMaxMapOutPath = Path.ChangeExtension(FilePath, ".bounds");
            MinMaxMap.SaveAll(maps, leafNodeSize, minMaxMapOutPath);
        }

        private int DetermineMaxLodCount(int leafNodeSize)
        {
            int minLength = Math.Min(_textureWidth, _textureHeight);
            int lodCount = (int)Math.Ceiling(Math.Log2(minLength / (float)leafNodeSize));
            //lodCount = Math.Clamp(lodCount, 0 , 8); //出于效率考虑最大8层
            return lodCount;
        }
    }
}
