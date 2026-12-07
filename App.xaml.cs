using System;
using System.Windows;

namespace MPVDialogueImprovement
{
    public partial class App : Application
    {
        private void OnStartup(object sender, StartupEventArgs e)
        {
            string initialFile = null;
            if (e != null && e.Args != null && e.Args.Length > 0)
            {
                initialFile = e.Args[0];
            }
            MainWindow window = new MainWindow(initialFile);
            MainWindow = window;
            window.Show();
        }
    }
}
