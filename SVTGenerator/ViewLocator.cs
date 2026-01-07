using Avalonia.Controls;
using Avalonia.Controls.Templates;
using SVTGenerator.ViewModels;
using SVTGenerator.Views;
using System;
using System.Diagnostics.CodeAnalysis;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace SVTGenerator
{
    /// <summary>
    /// Given a view model, returns the corresponding view if possible.
    /// </summary>
    [RequiresUnreferencedCode(
        "Default implementation of ViewLocator involves reflection which may be trimmed away.",
        Url = "https://docs.avaloniaui.net/docs/concepts/view-locator")]
    public class ViewLocator : IDataTemplate
    {
        public Control? Build(object? data)
        {
            //if (param is null)
            //    return null;

            //var name = param.GetType().FullName!.Replace("ViewModel", "View", StringComparison.Ordinal);
            //var type = Type.GetType(name);

            //if (type != null)
            //{
            //    return (Control)Activator.CreateInstance(type)!;
            //}

            //return new TextBlock { Text = "Not Found: " + name };
            return data switch
            {
                MainWindowViewModel vm => new MainWindow { DataContext = vm },
                ProgressWindowViewModel vm => new ProgressWindow { DataContext = vm },
                _ => new TextBlock { Text = $"View not found for {data.GetType().Name}" }
            };
        }

        public bool Match(object? data)
        {
            return data is ViewModelBase;
        }
    }
}
