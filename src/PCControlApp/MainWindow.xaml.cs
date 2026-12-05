using System;
using Wpf.Ui.Controls;

namespace PCControlApp
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// Kế thừa Wpf.Ui.Controls.FluentWindow chuẩn Windows 11 Fluent Design
    /// </summary>
    public partial class MainWindow : FluentWindow
    {
        public MainWindow()
        {
            InitializeComponent();
            Closed += (_, _) =>
            {
                if (DataContext is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            };
        }
    }
}
