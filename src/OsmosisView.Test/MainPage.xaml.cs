using System;
using System.Linq;
using System.Runtime.InteropServices;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OsmosisView.Test {
    public sealed partial class MainPage : Page {
        // Exact C ABI in third_party/upstream/lumiaweb.h; strings remain alive through lw_init.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Config {
            [MarshalAs(UnmanagedType.LPWStr)] public string resources, data, cache;
            public ulong memoryLimit;
            [MarshalAs(UnmanagedType.LPWStr)] public string userAgent;
            public IntPtr callback, context;
            [MarshalAs(UnmanagedType.LPWStr)] public string downloads;
            public int keepSessionCookies;
        }
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern int lw_init(ref Config config);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern IntPtr lw_view_create(IntPtr panel, int width, int height, float scale);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_view_resize(IntPtr view, int width, int height);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern void lw_view_load_url(IntPtr view, string url);
        IntPtr view;
        public MainPage() { InitializeComponent(); }
        void Log(string text) { System.Diagnostics.Debug.WriteLine(text); Status.Text = text; }
        async void SurfaceLoaded(object sender, RoutedEventArgs e) {
            try {
                var runtime = Package.Current.Dependencies.FirstOrDefault(p => p.Id.Name == "OsmosisView.Runtime");
                if (runtime == null) throw new Exception("OsmosisView.Runtime missing from package graph");
                var local = ApplicationData.Current.LocalFolder;
                var cache = await local.CreateFolderAsync("cache", CreationCollisionOption.OpenIfExists);
                var config = new Config { resources = runtime.InstalledLocation.Path, data = local.Path, cache = cache.Path, memoryLimit = Windows.System.MemoryManager.AppMemoryUsageLimit };
                int code = lw_init(ref config);
                if (code != 0) throw new Exception("lw_init returned " + code);
                IntPtr panel = Marshal.GetIUnknownForObject(Surface);
                try { view = lw_view_create(panel, Math.Max(1, (int)Surface.ActualWidth), Math.Max(1, (int)Surface.ActualHeight), 1.0f); }
                finally { Marshal.Release(panel); }
                if (view == IntPtr.Zero) throw new Exception("lw_view_create returned null");
                lw_view_load_url(view, "data:text/html,%3Chtml%3E%3Cbody%3E%3Ch1%3EOsmosisView%3C%2Fh1%3E%3Cp%20id%3D%27result%27%3EJavaScript%20pending%3C%2Fp%3E%3Cscript%3Edocument.getElementById(%27result%27).textContent%3D%27JavaScript%20works%27%3B%3C%2Fscript%3E%3C%2Fbody%3E%3C%2Fhtml%3E");
                Log("Engine initialised; test page requested.");
            } catch (Exception ex) { Log("Initialisation error: " + ex); }
        }
        void SurfaceSizeChanged(object sender, SizeChangedEventArgs e) {
            if (view != IntPtr.Zero) lw_view_resize(view, Math.Max(1, (int)e.NewSize.Width), Math.Max(1, (int)e.NewSize.Height));
        }
    }
}
