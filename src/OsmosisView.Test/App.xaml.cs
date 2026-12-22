using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
namespace OsmosisView.Test {
    sealed partial class App : Application {
        static void Log(string text) {
            try {
                string path = System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "log.txt");
                System.IO.File.AppendAllText(path, "[" + System.DateTime.UtcNow.ToString("O") + "] APP " + text + "\r\n");
            } catch { }
        }
        public App() { Log("ctor start"); InitializeComponent(); Log("ctor done"); }
        protected override void OnLaunched(LaunchActivatedEventArgs e) {
            try {
                Log("OnLaunched start");
                var frame = Window.Current.Content as Frame ?? new Frame();
                Window.Current.Content = frame;
                if (frame.Content == null) frame.Navigate(typeof(MainPage));
                Window.Current.Activate();
                Log("OnLaunched done");
            } catch (System.Exception ex) { Log("OnLaunched error " + ex); throw; }
        }
    }
}
