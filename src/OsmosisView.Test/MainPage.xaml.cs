using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OsmosisView.Test {
    public sealed partial class MainPage : Page {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Config {
            [MarshalAs(UnmanagedType.LPWStr)] public string resources, data, cache;
            public ulong memoryLimit;
            [MarshalAs(UnmanagedType.LPWStr)] public string userAgent;
            public IntPtr callback, context;
            [MarshalAs(UnmanagedType.LPWStr)] public string downloads;
            public int keepSessionCookies;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct LwEvent {
            public int type;
            public int id;
            public long number;
            public IntPtr text;
            public IntPtr text2;
            public IntPtr field;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void LwEventCallback(IntPtr context, IntPtr view, IntPtr ev);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern int lw_init(ref Config config);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern IntPtr lw_view_create(IntPtr panel, int width, int height, float scale);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_view_resize(IntPtr view, int width, int height);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_view_set_visible(IntPtr view, int visible);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern void lw_view_load_url(IntPtr view, string url);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_view_run_script(IntPtr view, int id, [MarshalAs(UnmanagedType.LPWStr)] string script);
        IntPtr view;
        LwEventCallback callback;
        readonly ConcurrentQueue<string> pending = new ConcurrentQueue<string>();
        volatile bool loadFinished;
        volatile bool scriptRequested;

        public MainPage() { InitializeComponent(); }

        async Task WriteLog(string text) {
            System.Diagnostics.Debug.WriteLine(text);
            try {
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("log.txt", CreationCollisionOption.OpenIfExists);
                await FileIO.AppendTextAsync(file, "[" + DateTime.UtcNow.ToString("O") + "] " + text + "\r\n");
            } catch { }
        }

        void OnEngineEvent(IntPtr context, IntPtr viewPtr, IntPtr evPtr) {
            try {
                var ev = (LwEvent)Marshal.PtrToStructure(evPtr, typeof(LwEvent));
                string text = ev.text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(ev.text);
                string text2 = ev.text2 == IntPtr.Zero ? "" : Marshal.PtrToStringUni(ev.text2);
                pending.Enqueue("EVENT type=" + ev.type + " id=" + ev.id + " num=" + ev.number + " text=[" + text + "] text2=[" + text2 + "]");
                if (ev.type == 4 && ev.number == 3) loadFinished = true;
                if (ev.type == 4 && ev.number == 4) loadFinished = true;
            } catch (Exception ex) { pending.Enqueue("callback error " + ex.Message); }
        }

        async void TimerTick(object sender, object e) {
            string line;
            while (pending.TryDequeue(out line)) await WriteLog(line);
            if (loadFinished && !scriptRequested && view != IntPtr.Zero) {
                scriptRequested = true;
                try { lw_view_run_script(view, 1, "document.body ? document.body.innerText : 'nobody'"); pending.Enqueue("requested script result"); }
                catch (Exception ex) { await WriteLog("script error " + ex); }
            }
        }

        async void SurfaceLoaded(object sender, RoutedEventArgs e) {
            try {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                timer.Tick += TimerTick;
                timer.Start();
                await WriteLog("surface loaded");
                var runtime = Package.Current.Dependencies.FirstOrDefault(p => p.Id.Name == "OsmosisView.Runtime");
                if (runtime == null) throw new Exception("OsmosisView.Runtime missing from package graph");
                await WriteLog("runtime=" + runtime.Id.FullName + " path=" + runtime.InstalledLocation.Path);
                var local = ApplicationData.Current.LocalFolder;
                var cache = await local.CreateFolderAsync("cache", CreationCollisionOption.OpenIfExists);
                callback = OnEngineEvent;
                var config = new Config {
                    resources = runtime.InstalledLocation.Path, data = local.Path, cache = cache.Path,
                    memoryLimit = Windows.System.MemoryManager.AppMemoryUsageLimit,
                    callback = Marshal.GetFunctionPointerForDelegate(callback), context = IntPtr.Zero
                };
                await WriteLog("calling lw_init resources=" + config.resources + " data=" + config.data + " cache=" + config.cache + " mem=" + config.memoryLimit);
                int code = lw_init(ref config);
                await WriteLog("lw_init returned " + code);
                if (code != 0) throw new Exception("lw_init returned " + code);
                int w = Math.Max(1, (int)Surface.ActualWidth), h = Math.Max(1, (int)Surface.ActualHeight);
                IntPtr panel = Marshal.GetIUnknownForObject(Surface);
                try {
                    await WriteLog("calling lw_view_create size=" + w + "x" + h);
                    view = lw_view_create(panel, w, h, 1.0f);
                } finally { Marshal.Release(panel); }
                await WriteLog("lw_view_create returned 0x" + view.ToInt64().ToString("X"));
                if (view == IntPtr.Zero) throw new Exception("lw_view_create returned null");
                lw_view_set_visible(view, 1);
                lw_view_load_url(view, "data:text/html,%3Chtml%3E%3Cbody%3E%3Ch1%3EOsmosisView%3C%2Fh1%3E%3Cp%20id%3D%27result%27%3EJavaScript%20pending%3C%2Fp%3E%3Cscript%3Edocument.getElementById(%27result%27).textContent%3D%27JavaScript%20works%27%3B%3C%2Fscript%3E%3C%2Fbody%3E%3C%2Fhtml%3E");
                Status.Text = "Engine initialised; test page requested.";
                await WriteLog("Engine initialised; test page requested.");
            } catch (Exception ex) { Status.Text = "Initialisation error: " + ex; await WriteLog("Initialisation error: " + ex); }
        }
        async void SurfaceSizeChanged(object sender, SizeChangedEventArgs e) {
            if (view != IntPtr.Zero) lw_view_resize(view, Math.Max(1, (int)e.NewSize.Width), Math.Max(1, (int)e.NewSize.Height));
            await WriteLog("surface resized " + e.NewSize.Width + "x" + e.NewSize.Height + " view=" + (view != IntPtr.Zero));
        }
    }
}
