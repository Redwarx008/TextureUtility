using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using SVTGenerator.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SVTGenerator.Service
{
    internal interface IWindowService
    {
        public void ShowWindow<TViewModel>(string? title = null, params object[] args) where TViewModel : ViewModelBase;
    }

    internal class WindowService : IWindowService
    {
        public void ShowWindow<TViewModel>(string? title = null, params object[] args) where TViewModel : ViewModelBase
        {
            var vm = Activator.CreateInstance(typeof(TViewModel), args);
            var window = new Window
            {
                DataContext = vm,
                Content = vm
            };

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                window.SizeToContent = SizeToContent.WidthAndHeight;
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                window.ShowDialog(desktop.MainWindow);
                window.Title = title;
            }
            else
            {
                window.Show();
            }
        }
    }
}
