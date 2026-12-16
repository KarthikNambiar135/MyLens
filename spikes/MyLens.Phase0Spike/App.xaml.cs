using System.Windows;

namespace MyLens.Phase0Spike;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var win = new MainWindow(e.Args);
        MainWindow = win;
        win.Show();
    }
}
