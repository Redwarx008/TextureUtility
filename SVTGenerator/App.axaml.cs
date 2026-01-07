using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SVTGenerator.Service;
using SVTGenerator.ViewModels;
using SVTGenerator.Views;

namespace SVTGenerator
{
    public partial class App : Application
    {
        private IWindowService _windowService = new WindowService();
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.MainWindow = new MainWindow()
                {
                    DataContext = new MainWindowViewModel(_windowService)
                };
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}