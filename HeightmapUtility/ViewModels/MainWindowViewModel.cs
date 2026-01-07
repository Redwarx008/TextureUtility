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

        [ObservableProperty]
        private int _leafNodeSizeSelectedIndex = 2;

        public MainWindowViewModel()
        {
            LeafNodeSizeCandidates = [16, 32, 64];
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
            int lodCount = DetermineLodCount(leafNodeSize);

            if (leafNodeSize << lodCount > Math.Min(_textureHeight, _textureWidth))
            {
                ErrorTxt = $"Invalid leafNodeSize({leafNodeSize} or lodCount({lodCount}), which makes topNodeSize({leafNodeSize << lodCount}))";
                return;
            }

            var maps = MinMaxErrorMap.Generate(FilePath, leafNodeSize, lodCount);
            string minMaxErrorMapOutPath = Path.ChangeExtension(FilePath, ".height");
            MinMaxErrorMap.SaveAll(maps, minMaxErrorMapOutPath);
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
