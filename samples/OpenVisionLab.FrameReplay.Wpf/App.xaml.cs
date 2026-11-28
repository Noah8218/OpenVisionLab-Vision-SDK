using System.Windows;
using OpenVisionLab.FirstInspection;
using OpenVisionLab.FrameReplay.ViewModels;
using OpenVisionLab.FrameReplay.Views;

namespace OpenVisionLab.FrameReplay;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ReplayViewModel model = new ReplayViewModel(new FrameReplayRunner(), e.Args.FirstOrDefault() ?? "");
        MainWindow window = new MainWindow { DataContext = model };
        MainWindow = window;
        window.Show();
    }
}
