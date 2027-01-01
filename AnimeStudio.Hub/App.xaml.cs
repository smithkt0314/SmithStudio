using System.Windows;

namespace AnimeStudio.Hub;

public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        MainWindow = e.Args is ["--cache-settings"] ? new CacheWindow() : new HubWindow();
        MainWindow.Show();
    }
}
