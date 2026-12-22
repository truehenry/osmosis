using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace LoaderProbe {
    public sealed partial class MainPage : Page {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern IntPtr LoadLibraryExW(string path, IntPtr hFile, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true, ExactSpelling = true)]
        static extern IntPtr GetProcAddress(IntPtr hModule, string proc);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        static extern bool FreeLibrary(IntPtr hModule);

        public MainPage() { InitializeComponent(); Loaded += async (s, e) => await Probe(); }

        async System.Threading.Tasks.Task Probe() {
            var sb = new StringBuilder();
            try {
                foreach (object[] entry in Checks.Modules) {
                    string dll = (string)entry[0];
                    string[] symbols = (string[])entry[1];
                    IntPtr h = GetModuleHandleW(dll);
                    bool loadedHere = false;
                    if (h == IntPtr.Zero) {
                        h = LoadLibraryExW(dll, IntPtr.Zero, 0x00000800);
                        if (h == IntPtr.Zero) h = LoadLibraryExW(dll, IntPtr.Zero, 0);
                        loadedHere = h != IntPtr.Zero;
                    }
                    if (h == IntPtr.Zero) {
                        sb.AppendLine("NOLOAD " + dll + " err=" + Marshal.GetLastWin32Error());
                        continue;
                    }
                    int missing = 0;
                    foreach (string sym in symbols) {
                        if (GetProcAddress(h, sym) == IntPtr.Zero) { sb.AppendLine("MISSING " + dll + " " + sym); missing++; }
                    }
                    sb.AppendLine("OK " + dll + " checked=" + symbols.Length + " missing=" + missing);
                    if (loadedHere) FreeLibrary(h);
                }
            } catch (Exception ex) {
                sb.AppendLine("ERROR " + ex);
            }
            string text = sb.ToString();
            try {
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("result.txt", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, text);
                Status.Text = "Done (" + text.Length + " chars)";
            } catch (Exception ex) { Status.Text = "Write error: " + ex.Message; }
        }
    }
}
