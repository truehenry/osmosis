using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Devices.Input;
using Windows.Graphics.Display;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI.Core;
using Windows.UI.Input;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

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
        [StructLayout(LayoutKind.Sequential)]
        struct LwField {
            public int kind;
            public IntPtr text;
            public int selectionStart, selectionEnd;
            public int x, y, width, height;
            public int enterAction;
            public int maxLength;
            public uint sequence;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void LwEventCallback(IntPtr context, IntPtr view, IntPtr ev);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern int lw_init(ref Config config);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern IntPtr lw_view_create(IntPtr panel, int width, int height, float scale);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_view_resize(IntPtr view, int width, int height);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_view_set_visible(IntPtr view, int visible);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern void lw_view_load_url(IntPtr view, string url);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern void lw_view_set_user_agent(IntPtr view, string userAgent);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_view_run_script(IntPtr view, int id, [MarshalAs(UnmanagedType.LPWStr)] string script);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_input_touch(IntPtr view, int pointerId, int phase, float x, float y, ulong timestampUs);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_input_pan(IntPtr view, int phase, float x, float y, float dx, float dy, ulong timestampUs);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_input_zoom(IntPtr view, int phase, float scale, float centerX, float centerY);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_input_tap(IntPtr view, float x, float y, ulong timestampUs);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_input_double_tap(IntPtr view, float x, float y);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_input_long_press(IntPtr view, float x, float y);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern void lw_text_edit(IntPtr view, uint sequence, int start, int end, string text, int selectionStart, int selectionEnd);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_text_enter(IntPtr view);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_text_blur(IntPtr view);
        [DllImport("webkit.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)] static extern void lw_file_chooser_reply(IntPtr view, int id, IntPtr paths, int count);

        const int LW_PHASE_BEGIN = 1;
        const int LW_PHASE_UPDATE = 2;
        const int LW_PHASE_END = 3;
        const int LW_PHASE_CANCEL = 4;
        const string MobileUserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1";
        const string DesktopUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15";
        const string UserAgent = MobileUserAgent;

        struct TouchState {
            public float X, Y;
            public ulong Timestamp;
        }

        IntPtr view;
        LwEventCallback callback;
        readonly ConcurrentQueue<string> pending = new ConcurrentQueue<string>();
        readonly ConcurrentQueue<Action> uiActions = new ConcurrentQueue<Action>();
        bool engineFieldFocused;
        bool updatingInput;
        bool suppressBlurNotify;
        int currentFieldKind;
        int currentEnterAction;
        string uiText = "";
        uint inputSequence;
        DateTime scrollIntoViewUntil = DateTime.MinValue;
        DateTime nextScrollAt = DateTime.MinValue;
        volatile bool loadFinished;
        volatile bool scriptRequested;
        volatile bool themeScriptAtCommit;
        volatile bool viewportScriptAtCommit;
        volatile float displayScale = 1.0f;
        volatile bool currentDark;
        volatile int lastThemeLogged = -1;

        CoreIndependentInputSource input;
        readonly object inputLock = new object();
        readonly Dictionary<uint, TouchState> touches = new Dictionary<uint, TouchState>();
        uint primaryId;
        bool primaryDown;
        bool panActive;
        bool moved;
        bool longPressFired;
        bool tapCandidate;
        float downX, downY, lastPanX, lastPanY;
        ulong downTimestamp;
        ulong lastTapTimestamp;
        float lastTapX, lastTapY;
        bool zoomActive;
        uint zoomId1, zoomId2;
        float pinchStartDistance;
        float lastZoomScale = 1.0f, lastZoomCx, lastZoomCy;
        long moveCount;
        Timer longPressTimer;
        DateTime lastThemeCheck = DateTime.MinValue;

        public MainPage() {
            InitializeComponent();
            HiddenInput.TextChanged += HiddenInputTextChanged;
            HiddenInput.LostFocus += HiddenInputLostFocus;
            HiddenInput.KeyDown += HiddenInputKeyDown;
        }

        readonly object logLock = new object();
        System.Threading.Tasks.Task WriteLog(string text) {
            System.Diagnostics.Debug.WriteLine(text);
            try {
                lock (logLock) {
                    string path = System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "log.txt");
                    System.IO.File.AppendAllText(path, "[" + DateTime.UtcNow.ToString("O") + "] " + text + "\r\n");
                }
            } catch { }
            return System.Threading.Tasks.Task.FromResult(true);
        }

        void OnEngineEvent(IntPtr context, IntPtr viewPtr, IntPtr evPtr) {
            try {
                var ev = (LwEvent)Marshal.PtrToStructure(evPtr, typeof(LwEvent));
                string text = ev.text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(ev.text);
                string text2 = ev.text2 == IntPtr.Zero ? "" : Marshal.PtrToStringUni(ev.text2);
                pending.Enqueue("EVENT type=" + ev.type + " id=" + ev.id + " num=" + ev.number + " text=[" + text + "] text2=[" + text2 + "]");
                if (ev.type == 4 && ev.number == 1) {
                    loadFinished = false;
                    scriptRequested = false;
                    themeScriptAtCommit = false;
                    viewportScriptAtCommit = false;
                }
                if (ev.type == 4 && ev.number == 2) {
                    themeScriptAtCommit = true;
                    viewportScriptAtCommit = true;
                }
                if (ev.type == 4 && ev.number == 3) loadFinished = true;
                if (ev.type == 4 && ev.number == 4) loadFinished = true;
                if (ev.type == 6 || ev.type == 7) {
                    int kind = 0, selStart = 0, selEnd = 0, fx = 0, fy = 0, fw = 0, fh = 0, enterAction = 0, maxLength = 0;
                    uint seq = 0;
                    string ftext = "";
                    if (ev.field != IntPtr.Zero) {
                        var f = (LwField)Marshal.PtrToStructure(ev.field, typeof(LwField));
                        kind = f.kind;
                        ftext = f.text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(f.text);
                        selStart = f.selectionStart; selEnd = f.selectionEnd;
                        fx = f.x; fy = f.y; fw = f.width; fh = f.height;
                        enterAction = f.enterAction; maxLength = f.maxLength; seq = f.sequence;
                    }
                    int etype = ev.type;
                    pending.Enqueue("FIELD " + (etype == 6 ? "FOCUS" : "UPDATE") + " kind=" + kind + " len=" + ftext.Length + " sel=" + selStart + "," + selEnd +
                        " rect=" + fx + "," + fy + "," + fw + "," + fh + " enter=" + enterAction + " max=" + maxLength + " seq=" + seq);
                    if (etype == 6) {
                        uiActions.Enqueue(() => HandleFieldFocus(kind, ftext, selStart, selEnd, enterAction, maxLength, fx, fy, fw, fh));
                    } else {
                        uiActions.Enqueue(() => HandleFieldUpdate(kind, ftext, selStart, selEnd, enterAction, maxLength, seq));
                    }
                } else if (ev.type == 9) {
                    int chooserId = ev.id;
                    string accept = text;
                    bool multipleFiles = ev.number == 1;
                    pending.Enqueue("FILE_CHOOSER id=" + chooserId + " accept=[" + accept + "] multiple=" + multipleFiles);
                    uiActions.Enqueue(() => { var t = HandleFileChooserAsync(chooserId, accept, multipleFiles); });
                }
            } catch (Exception ex) { pending.Enqueue("callback error " + ex.Message); }
        }

        static InputScope MakeInputScope(int kind) {
            InputScopeNameValue value = InputScopeNameValue.Default;
            switch (kind) {
                case 2: value = InputScopeNameValue.Url; break;
                case 3: value = InputScopeNameValue.EmailSmtpAddress; break;
                case 4: value = InputScopeNameValue.Number; break;
                case 5: value = InputScopeNameValue.TelephoneNumber; break;
                case 6: value = InputScopeNameValue.Password; break;
                case 7: value = InputScopeNameValue.Search; break;
            }
            var scope = new InputScope();
            scope.Names.Add(new InputScopeName(value));
            return scope;
        }

        void HandleFieldFocus(int kind, string text, int selStart, int selEnd, int enterAction, int maxLength, int x, int y, int width, int height) {
            if (view == IntPtr.Zero) return;
            currentFieldKind = kind;
            currentEnterAction = enterAction;
            if (kind == 0) {
                engineFieldFocused = false;
                suppressBlurNotify = true;
                try { HiddenInput.IsEnabled = false; } catch { }
                suppressBlurNotify = false;
                pending.Enqueue("field blur: keyboard hidden");
                return;
            }
            engineFieldFocused = true;
            updatingInput = true;
            try {
                HiddenInput.IsEnabled = true;
                HiddenInput.MaxLength = maxLength > 0 ? maxLength : 0;
                HiddenInput.InputScope = MakeInputScope(kind);
                string value = text ?? "";
                if (HiddenInput.Text != value) HiddenInput.Text = value;
                int len = HiddenInput.Text.Length;
                int s = Math.Max(0, Math.Min(selStart, len));
                int e = Math.Max(s, Math.Min(selEnd, len));
                HiddenInput.SelectionStart = s;
                HiddenInput.SelectionLength = e - s;
            } catch (Exception ex) { pending.Enqueue("field focus setup error " + ex.Message); }
            finally { updatingInput = false; }
            uiText = HiddenInput.Text ?? "";
            suppressBlurNotify = true;
            try { HiddenInput.Focus(FocusState.Programmatic); }
            catch (Exception ex) { pending.Enqueue("keyboard focus error " + ex.Message); }
            suppressBlurNotify = false;
            DateTime now = DateTime.UtcNow;
            scrollIntoViewUntil = now.AddMilliseconds(1200);
            nextScrollAt = now;
            pending.Enqueue("field focus applied kind=" + kind + " len=" + uiText.Length + " rect=" + x + "," + y + "," + width + "," + height +
                " enter=" + enterAction + " inputScope=" + HiddenInput.InputScope.Names[0].NameValue + " focusState=" + HiddenInput.FocusState);
        }

        void HandleFieldUpdate(int kind, string text, int selStart, int selEnd, int enterAction, int maxLength, uint sequence) {
            if (!engineFieldFocused) return;
            pending.Enqueue("field update localSeq=" + inputSequence + " pageSeq=" + sequence + " inputLen=" + uiText.Length + " pageLen=" + text.Length);
            if (sequence < inputSequence) return;
            updatingInput = true;
            try {
                HiddenInput.MaxLength = maxLength > 0 ? maxLength : 0;
                string value = text ?? "";
                if (HiddenInput.Text != value) HiddenInput.Text = value;
                int len = HiddenInput.Text.Length;
                int s = Math.Max(0, Math.Min(selStart, len));
                int e = Math.Max(s, Math.Min(selEnd, len));
                HiddenInput.SelectionStart = s;
                HiddenInput.SelectionLength = e - s;
            } catch (Exception ex) { pending.Enqueue("field update sync error " + ex.Message); }
            finally { updatingInput = false; }
            uiText = HiddenInput.Text ?? "";
        }

        void ApplyUiTextChange(string newText, string oldText) {
            if (view == IntPtr.Zero) return;
            int p = 0;
            while (p < oldText.Length && p < newText.Length && oldText[p] == newText[p]) p++;
            int s = 0;
            while (s < oldText.Length - p && s < newText.Length - p && oldText[oldText.Length - 1 - s] == newText[newText.Length - 1 - s]) s++;
            string inserted = newText.Substring(p, newText.Length - p - s);
            int selStart = HiddenInput.SelectionStart;
            int selLen = HiddenInput.SelectionLength;
            uint seq = ++inputSequence;
            uiText = newText;
            try {
                lw_text_edit(view, seq, p, oldText.Length - s, inserted, selStart, selStart + selLen);
                pending.Enqueue("text edit seq=" + seq + " replace=" + p + ".." + (oldText.Length - s) + " ins=" + inserted.Length + " len=" + newText.Length);
            } catch (Exception ex) { pending.Enqueue("text edit error " + ex.Message); }
        }

        void SyncHiddenInputFromUi() {
            if (!engineFieldFocused || updatingInput || view == IntPtr.Zero) return;
            string newText = HiddenInput.Text ?? "";
            string oldText = uiText ?? "";
            if (newText == oldText) return;
            bool submitOnEnter = currentFieldKind != 8 || currentEnterAction != 0;
            if (submitOnEnter && (newText.IndexOf('\n') >= 0 || newText.IndexOf('\r') >= 0)) {
                string cleaned = newText.Replace("\r", "").Replace("\n", "");
                if (cleaned != oldText) ApplyUiTextChange(cleaned, oldText);
                updatingInput = true;
                try {
                    HiddenInput.Text = cleaned;
                    HiddenInput.SelectionStart = cleaned.Length;
                    HiddenInput.SelectionLength = 0;
                } catch { }
                finally { updatingInput = false; }
                uiText = cleaned;
                try { lw_text_enter(view); } catch (Exception ex) { pending.Enqueue("text enter error " + ex.Message); }
                pending.Enqueue("text enter from input sync");
                return;
            }
            ApplyUiTextChange(newText, oldText);
        }

        void HiddenInputTextChanged(object sender, TextChangedEventArgs e) {
            pending.Enqueue("HiddenInputTextChanged updating=" + updatingInput + " engine=" + engineFieldFocused + " textLen=" + ((HiddenInput.Text ?? "").Length) + " uiLen=" + ((uiText ?? "").Length));
            SyncHiddenInputFromUi();
        }

        void HiddenInputKeyDown(object sender, KeyRoutedEventArgs e) {
            if (e.Key != Windows.System.VirtualKey.Enter || !engineFieldFocused || view == IntPtr.Zero) return;
            if (currentFieldKind != 8 || currentEnterAction != 0) {
                e.Handled = true;
                try { lw_text_enter(view); } catch (Exception ex) { pending.Enqueue("text enter error " + ex.Message); }
                pending.Enqueue("text enter sent kind=" + currentFieldKind + " action=" + currentEnterAction);
            }
        }

        void HiddenInputLostFocus(object sender, RoutedEventArgs e) {
            if (updatingInput || suppressBlurNotify || !engineFieldFocused) return;
            engineFieldFocused = false;
            if (view != IntPtr.Zero) {
                try { lw_text_blur(view); } catch (Exception ex) { pending.Enqueue("text blur error " + ex.Message); }
            }
            pending.Enqueue("hidden input lost focus: lw_text_blur");
        }

        void ReplyFileChooser(int id, IList<string> paths) {
            if (view == IntPtr.Zero) return;
            int count = paths == null ? 0 : paths.Count;
            if (count == 0) {
                try { lw_file_chooser_reply(view, id, IntPtr.Zero, 0); } catch (Exception ex) { pending.Enqueue("file chooser reply error " + ex.Message); }
                return;
            }
            IntPtr array = Marshal.AllocHGlobal(IntPtr.Size * count);
            var strings = new IntPtr[count];
            try {
                for (int i = 0; i < count; i++) {
                    strings[i] = Marshal.StringToHGlobalUni(paths[i]);
                    Marshal.WriteIntPtr(array, i * IntPtr.Size, strings[i]);
                }
                lw_file_chooser_reply(view, id, array, count);
            } catch (Exception ex) { pending.Enqueue("file chooser reply error " + ex.Message); }
            finally {
                for (int i = 0; i < count; i++) if (strings[i] != IntPtr.Zero) Marshal.FreeHGlobal(strings[i]);
                Marshal.FreeHGlobal(array);
            }
        }

        static readonly Dictionary<string, string[]> MimeExtensions = new Dictionary<string, string[]> {
            { "image/jpeg", new[] { ".jpg", ".jpeg" } },
            { "image/jpg", new[] { ".jpg", ".jpeg" } },
            { "image/png", new[] { ".png" } },
            { "image/gif", new[] { ".gif" } },
            { "image/webp", new[] { ".webp" } },
            { "image/bmp", new[] { ".bmp" } },
            { "image/tiff", new[] { ".tif", ".tiff" } },
            { "image/heic", new[] { ".heic" } },
            { "image/heif", new[] { ".heif" } },
            { "image/avif", new[] { ".avif" } },
            { "image/svg+xml", new[] { ".svg" } },
            { "video/mp4", new[] { ".mp4", ".m4v" } },
            { "video/quicktime", new[] { ".mov" } },
            { "video/x-msvideo", new[] { ".avi" } },
            { "video/x-matroska", new[] { ".mkv" } },
            { "video/webm", new[] { ".webm" } },
            { "video/3gpp", new[] { ".3gp" } },
            { "audio/mpeg", new[] { ".mp3" } },
            { "audio/mp4", new[] { ".m4a", ".aac" } },
            { "audio/wav", new[] { ".wav" } },
            { "audio/x-wav", new[] { ".wav" } },
            { "audio/ogg", new[] { ".ogg" } },
            { "audio/flac", new[] { ".flac" } },
            { "application/pdf", new[] { ".pdf" } },
            { "application/zip", new[] { ".zip" } },
            { "text/plain", new[] { ".txt" } },
            { "text/csv", new[] { ".csv" } },
            { "text/html", new[] { ".html", ".htm" } },
            { "application/json", new[] { ".json" } }
        };

        static List<string> BuildExtensions(string accept, out bool hasImages, out bool hasVideos, out bool wildcard) {
            var result = new List<string>();
            var seen = new HashSet<string>();
            hasImages = false; hasVideos = false; wildcard = false;
            Action<string> add = ext => {
                if (string.IsNullOrEmpty(ext)) return;
                if (!ext.StartsWith(".")) ext = "." + ext;
                ext = ext.ToLowerInvariant();
                if (seen.Add(ext)) result.Add(ext);
            };
            string[] tokens = (accept ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in tokens) {
                string t = raw.Trim().ToLowerInvariant();
                if (t.Length == 0) continue;
                if (t == "*" || t == "*/*") { wildcard = true; continue; }
                if (t.StartsWith(".")) { add(t); if (t == ".heic" || t == ".heif") hasImages = true; continue; }
                if (t.StartsWith("image/")) {
                    hasImages = true;
                    if (t == "image/*") { add(".jpg"); add(".jpeg"); add(".png"); add(".gif"); add(".webp"); add(".bmp"); add(".tif"); add(".tiff"); add(".heic"); add(".heif"); add(".avif"); }
                    else { string[] exts; if (MimeExtensions.TryGetValue(t, out exts)) foreach (var ext in exts) add(ext); }
                    continue;
                }
                if (t.StartsWith("video/")) {
                    hasVideos = true;
                    if (t == "video/*") { add(".mp4"); add(".m4v"); add(".mov"); add(".avi"); add(".mkv"); add(".wmv"); add(".webm"); add(".3gp"); }
                    else { string[] exts; if (MimeExtensions.TryGetValue(t, out exts)) foreach (var ext in exts) add(ext); }
                    continue;
                }
                if (t.StartsWith("audio/")) {
                    if (t == "audio/*") { add(".mp3"); add(".wav"); add(".m4a"); add(".aac"); add(".wma"); add(".ogg"); add(".flac"); }
                    else { string[] exts; if (MimeExtensions.TryGetValue(t, out exts)) foreach (var ext in exts) add(ext); }
                    continue;
                }
                if (t.StartsWith("text/")) {
                    if (t == "text/*") { add(".txt"); add(".csv"); add(".html"); add(".htm"); add(".css"); add(".js"); add(".json"); add(".xml"); add(".md"); }
                    else { string[] exts; if (MimeExtensions.TryGetValue(t, out exts)) foreach (var ext in exts) add(ext); }
                    continue;
                }
                string[] mapped;
                if (MimeExtensions.TryGetValue(t, out mapped)) foreach (var ext in mapped) add(ext);
            }
            if (result.Count == 0) wildcard = true;
            return result;
        }

        async Task HandleFileChooserAsync(int id, string accept, bool multiple) {
            try {
                bool hasImages, hasVideos, wildcard;
                var extensions = BuildExtensions(accept, out hasImages, out hasVideos, out wildcard);
                var picker = new FileOpenPicker();
                if (hasImages) picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                else if (hasVideos) picker.SuggestedStartLocation = PickerLocationId.VideosLibrary;
                else picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                if (wildcard) {
                    picker.FileTypeFilter.Add("*");
                } else {
                    foreach (var ext in extensions) {
                        try { picker.FileTypeFilter.Add(ext); } catch { }
                    }
                }
                if (picker.FileTypeFilter.Count == 0) picker.FileTypeFilter.Add("*");
                await WriteLog("file picker opening id=" + id + " extensions=" + (wildcard ? "*" : string.Join(",", extensions.ToArray())) + " multiple=" + multiple);
                var files = new List<StorageFile>();
                if (multiple) {
                    var picked = await picker.PickMultipleFilesAsync();
                    if (picked != null) files.AddRange(picked);
                } else {
                    var picked = await picker.PickSingleFileAsync();
                    if (picked != null) files.Add(picked);
                }
                if (files.Count == 0) {
                    ReplyFileChooser(id, null);
                    await WriteLog("file picker cancelled id=" + id);
                    return;
                }
                var pickedFolder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("picked", CreationCollisionOption.OpenIfExists);
                var paths = new List<string>();
                foreach (var file in files) {
                    try {
                        string name = string.IsNullOrEmpty(file.Name) ? "picked" : file.Name;
                        var dest = await file.CopyAsync(pickedFolder, name, NameCollisionOption.GenerateUniqueName);
                        paths.Add(dest.Path);
                    } catch (Exception ex) { await WriteLog("file picker copy error " + ex.Message); }
                }
                ReplyFileChooser(id, paths);
                await WriteLog("file picker replied id=" + id + " count=" + paths.Count + (paths.Count > 0 ? " first=" + paths[0] : ""));
            } catch (Exception ex) {
                await WriteLog("file picker error id=" + id + ": " + ex);
                ReplyFileChooser(id, null);
            }
        }

        string DetectTheme(out bool dark) {
            var sb = new StringBuilder();
            dark = false;
            bool uiKnown = false;
            try {
                var requested = Application.Current.RequestedTheme;
                sb.Append("requested=" + requested);
                if (requested == ApplicationTheme.Dark) dark = true;
            } catch (Exception ex) { sb.Append("requestedErr=" + ex.GetType().Name); }
            try {
                var settings = new UISettings();
                var bg = settings.GetColorValue(UIColorType.Background);
                var fg = settings.GetColorValue(UIColorType.Foreground);
                int luminance = (bg.R * 299 + bg.G * 587 + bg.B * 114) / 1000;
                sb.Append(" uiBg=" + bg.R + "," + bg.G + "," + bg.B + " uiFg=" + fg.R + "," + fg.G + "," + fg.B + " lum=" + luminance);
                dark = luminance < 128;
                uiKnown = true;
            } catch (Exception ex) { sb.Append(" uiErr=" + ex.GetType().Name); }
            if (!uiKnown) {
                try { dark = Application.Current.RequestedTheme == ApplicationTheme.Dark; } catch { dark = false; }
            }
            sb.Append(" dark=" + dark);
            return sb.ToString();
        }

        static string ThemeScript(bool dark) {
            return @"
(function(){
  var dark = " + (dark ? "true" : "false") + @";
  window.__osmosisTheme = dark ? 'dark' : 'light';
  try {
    var orig = window.matchMedia ? window.matchMedia.bind(window) : null;
    try { window.__osmosisNativeDark = orig ? orig('(prefers-color-scheme: dark)').matches : null; } catch(e) { window.__osmosisNativeDark = 'err'; }
    function fake(matches){
      return {
        matches: matches, media: '', onchange: null,
        addListener: function(){}, removeListener: function(){},
        addEventListener: function(){}, removeEventListener: function(){},
        dispatchEvent: function(){ return false; }
      };
    }
    window.matchMedia = function(q){
      q = String(q || '');
      if (/prefers-color-scheme\s*:\s*dark/i.test(q)) return fake(dark);
      if (/prefers-color-scheme\s*:\s*light/i.test(q)) return fake(!dark);
      return orig ? orig(q) : fake(false);
    };
  } catch(e) {}
  try {
    var root = document.documentElement;
    if (root) {
      root.style.colorScheme = dark ? 'dark' : 'light';
      root.setAttribute('data-osmosis-theme', dark ? 'dark' : 'light');
    }
  } catch(e) {}
  function rewrite(sheet, dark) {
    var rules;
    try { rules = sheet.cssRules; } catch(e) { return; }
    if (!rules) return;
    for (var i = rules.length - 1; i >= 0; i--) {
      var r = rules[i];
      if (r.media && r.cssRules) {
        var cond = r.conditionText || (r.media && r.media.mediaText) || '';
        if (cond.toLowerCase().indexOf('prefers-color-scheme') >= 0) {
          var wantsDark = /prefers-color-scheme\s*:\s*dark/i.test(cond);
          var wantsLight = /prefers-color-scheme\s*:\s*light/i.test(cond);
          var match = (wantsDark && dark) || (wantsLight && !dark);
          if (match) {
            for (var j = r.cssRules.length - 1; j >= 0; j--) {
              try { sheet.insertRule(r.cssRules[j].cssText, i); } catch(e) {}
            }
            try { sheet.deleteRule(i); } catch(e) {}
          } else {
            try { sheet.deleteRule(i); } catch(e) {}
          }
        } else if (r.cssRules) {
          rewrite(r, dark);
        }
      } else if (r.styleSheet) {
        rewrite(r.styleSheet, dark);
      }
    }
  }
  try {
    for (var s = 0; s < document.styleSheets.length; s++) rewrite(document.styleSheets[s], dark);
  } catch(e) {}
})();
";
        }

        string BuildViewportScript() {
            int cssWidth = Math.Max(1, (int)Math.Round(Surface.ActualWidth));
            return @"
(function(){
  try {
    var head = document.head || document.documentElement;
    if (!head) return 'nohead';
    var m = document.querySelector('meta[name=viewport]');
    if (!m) {
      m = document.createElement('meta');
      m.setAttribute('name', 'viewport');
      head.appendChild(m);
    }
    var content = 'width=' + __CSSWIDTH__;
    if (m.getAttribute('content') !== content) m.setAttribute('content', content);
    return 'viewport=' + content;
  } catch(e) { return 'err ' + e; }
})()
".Replace("__CSSWIDTH__", cssWidth.ToString());
        }

        const string ScrollActiveScript = @"
(function(){
  try {
    var e = document.activeElement;
    if (!e || e === document.body || e === document.documentElement) return 'noactive';
    try { e.scrollIntoView({ block: 'center', inline: 'nearest' }); }
    catch (x) { try { e.scrollIntoView(true); } catch (y) {} }
    return 'scrolled';
  } catch (err) { return 'err'; }
})()
";

        const string DiagnosticScript = @"
(function(){
  function mm(q){ try { return window.matchMedia(q).matches; } catch(e){ return 'err'; } }
  function cs(){ try { var v = getComputedStyle(document.documentElement).colorScheme; return v || 'none'; } catch(e){ return 'err'; } }
  var vv = window.visualViewport ? (window.visualViewport.scale + '@' + window.visualViewport.width + 'x' + window.visualViewport.height) : 'none';
  var body = document.body ? document.body.innerText : '';
  return JSON.stringify({
    ua: navigator.userAgent,
    platform: navigator.platform,
    dpr: window.devicePixelRatio,
    inner: window.innerWidth + 'x' + window.innerHeight,
    outer: window.outerWidth + 'x' + window.outerHeight,
    screen: screen.width + 'x' + screen.height,
    vv: vv,
    dark: mm('(prefers-color-scheme: dark)'),
    light: mm('(prefers-color-scheme: light)'),
    colorScheme: cs(),
    nativeDark: window.__osmosisNativeDark,
    htmlBg: getComputedStyle(document.documentElement).backgroundColor,
    bodyBg: document.body ? getComputedStyle(document.body).backgroundColor : '',
    themeAttr: document.documentElement ? document.documentElement.getAttribute('data-osmosis-theme') : '',
    theme: window.__osmosisTheme || '',
    title: document.title,
    url: location.href,
    ready: document.readyState,
    bodyLen: body.length,
    snippet: body.substring(0, 300)
  });
})()
";

        void SendThemeScript(int id) {
            if (view == IntPtr.Zero) return;
            try {
                lw_view_run_script(view, id, ThemeScript(currentDark));
                pending.Enqueue("theme script sent id=" + id + " dark=" + currentDark);
            } catch (Exception ex) { pending.Enqueue("theme script error " + ex.Message); }
        }

        async void TimerTick(object sender, object e) {
            Action action;
            while (uiActions.TryDequeue(out action)) {
                try { action(); } catch (Exception ex) { pending.Enqueue("ui action error " + ex); }
            }
            SyncHiddenInputFromUi();
            if (scrollIntoViewUntil != DateTime.MinValue && view != IntPtr.Zero) {
                DateTime now = DateTime.UtcNow;
                if (now >= scrollIntoViewUntil) {
                    scrollIntoViewUntil = DateTime.MinValue;
                } else if (now >= nextScrollAt) {
                    nextScrollAt = now.AddMilliseconds(350);
                    try {
                        lw_view_run_script(view, 10, ScrollActiveScript);
                    } catch { }
                }
            }
            string line;
            while (pending.TryDequeue(out line)) await WriteLog(line);
            if ((DateTime.UtcNow - lastThemeCheck).TotalMilliseconds >= 1500) {
                lastThemeCheck = DateTime.UtcNow;
                bool dark;
                string info = DetectTheme(out dark);
                int flag = dark ? 1 : 0;
                if (flag != lastThemeLogged) {
                    lastThemeLogged = flag;
                    currentDark = dark;
                    pending.Enqueue("THEME " + info);
                    if (view != IntPtr.Zero) SendThemeScript(7);
                }
            }
            if (themeScriptAtCommit && !loadFinished && view != IntPtr.Zero) {
                themeScriptAtCommit = false;
                SendThemeScript(5);
            }
            if (viewportScriptAtCommit && !loadFinished && view != IntPtr.Zero) {
                viewportScriptAtCommit = false;
                try {
                    lw_view_run_script(view, 8, BuildViewportScript());
                    pending.Enqueue("viewport script sent");
                } catch (Exception ex) { await WriteLog("viewport script error " + ex); }
            }
            if (loadFinished && !scriptRequested && view != IntPtr.Zero) {
                scriptRequested = true;
                SendThemeScript(6);
                lw_view_run_script(view, 8, BuildViewportScript());
                try {
                    lw_view_run_script(view, 3, DiagnosticScript);
                    pending.Enqueue("requested diagnostic script result");
                } catch (Exception ex) { await WriteLog("script error " + ex); }
            }
        }

        void StartLongPressTimer() {
            if (longPressTimer == null) longPressTimer = new Timer(OnLongPressTimer, null, Timeout.Infinite, Timeout.Infinite);
            longPressTimer.Change(550, Timeout.Infinite);
        }

        void CancelLongPressTimer() {
            try { longPressTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        }

        void OnLongPressTimer(object state) {
            lock (inputLock) {
                if (!primaryDown || moved || longPressFired || touches.Count != 1 || panActive == false) return;
                if (view == IntPtr.Zero) return;
                longPressFired = true;
                tapCandidate = false;
                lw_input_pan(view, LW_PHASE_CANCEL, downX, downY, 0, 0, 0);
                panActive = false;
                lw_input_long_press(view, downX, downY);
                pending.Enqueue("input longpress x=" + downX + " y=" + downY);
            }
        }

        float ScaleCoordX(PointerPoint pt) { return (float)pt.Position.X; }
        float ScaleCoordY(PointerPoint pt) { return (float)pt.Position.Y; }

        void InputPointerPressed(object sender, PointerPoint pt) {
            if (view == IntPtr.Zero) return;
            try {
                if (pt.PointerDevice.PointerDeviceType == PointerDeviceType.Mouse && !pt.Properties.IsLeftButtonPressed) return;
                uint id = pt.PointerId;
                ulong ts = pt.Timestamp;
                float x = ScaleCoordX(pt), y = ScaleCoordY(pt);
                lock (inputLock) {
                    touches[id] = new TouchState { X = x, Y = y, Timestamp = ts };
                    lw_input_touch(view, (int)id, LW_PHASE_BEGIN, x, y, ts);
                    if (touches.Count == 1) {
                        primaryId = id;
                        primaryDown = true;
                        panActive = true;
                        zoomActive = false;
                        moved = false;
                        longPressFired = false;
                        tapCandidate = true;
                        downX = x; downY = y; lastPanX = x; lastPanY = y;
                        downTimestamp = ts;
                        lw_input_pan(view, LW_PHASE_BEGIN, x, y, 0, 0, ts);
                        StartLongPressTimer();
                        pending.Enqueue("input down id=" + id + " at=" + x + "," + y + " dip=" + pt.Position.X + "," + pt.Position.Y + " ts=" + ts);
                    } else if (touches.Count == 2) {
                        if (panActive) {
                            lw_input_pan(view, LW_PHASE_CANCEL, x, y, 0, 0, ts);
                            panActive = false;
                        }
                        tapCandidate = false;
                        moved = true;
                        CancelLongPressTimer();
                        var ids = touches.Keys.ToArray();
                        zoomId1 = ids[0]; zoomId2 = ids[1];
                        var a = touches[zoomId1]; var b = touches[zoomId2];
                        float dx = a.X - b.X, dy = a.Y - b.Y;
                        pinchStartDistance = (float)Math.Sqrt(dx * dx + dy * dy);
                        if (pinchStartDistance < 1f) pinchStartDistance = 1f;
                        lastZoomScale = 1.0f;
                        lastZoomCx = (a.X + b.X) * 0.5f;
                        lastZoomCy = (a.Y + b.Y) * 0.5f;
                        zoomActive = true;
                        lw_input_zoom(view, LW_PHASE_BEGIN, 1.0f, lastZoomCx, lastZoomCy);
                        pending.Enqueue("input zoom begin fingers=" + touches.Count + " center=" + lastZoomCx + "," + lastZoomCy);
                    } else {
                        tapCandidate = false;
                        moved = true;
                        CancelLongPressTimer();
                    }
                }
            } catch (Exception ex) { pending.Enqueue("input press error " + ex.Message); }
        }

        void InputPointerMoved(object sender, PointerPoint pt) {
            if (view == IntPtr.Zero) return;
            try {
                uint id = pt.PointerId;
                ulong ts = pt.Timestamp;
                float x = ScaleCoordX(pt), y = ScaleCoordY(pt);
                lock (inputLock) {
                    TouchState old;
                    if (!touches.TryGetValue(id, out old)) return;
                    float dx = x - old.X, dy = y - old.Y;
                    touches[id] = new TouchState { X = x, Y = y, Timestamp = ts };
                    lw_input_touch(view, (int)id, LW_PHASE_UPDATE, x, y, ts);
                    if (touches.Count == 1 && panActive) {
                        float mdx = x - downX, mdy = y - downY;
                        if (!moved && (mdx * mdx + mdy * mdy) > 100f) {
                            moved = true;
                            tapCandidate = false;
                            CancelLongPressTimer();
                        }
                        lw_input_pan(view, LW_PHASE_UPDATE, x, y, dx, dy, ts);
                        lastPanX = x; lastPanY = y;
                        long n = Interlocked.Increment(ref moveCount);
                        if (n % 20 == 0) pending.Enqueue("input moves=" + n);
                    } else if (touches.Count >= 2 && zoomActive) {
                        TouchState a, b;
                        if (touches.TryGetValue(zoomId1, out a) && touches.TryGetValue(zoomId2, out b)) {
                            float zdx = a.X - b.X, zdy = a.Y - b.Y;
                            float dist = (float)Math.Sqrt(zdx * zdx + zdy * zdy);
                            float scale = dist / pinchStartDistance;
                            if (scale < 0.05f) scale = 0.05f;
                            lastZoomScale = scale;
                            lastZoomCx = (a.X + b.X) * 0.5f;
                            lastZoomCy = (a.Y + b.Y) * 0.5f;
                            lw_input_zoom(view, LW_PHASE_UPDATE, scale, lastZoomCx, lastZoomCy);
                        }
                    }
                }
            } catch (Exception ex) { pending.Enqueue("input move error " + ex.Message); }
        }

        void InputPointerReleased(object sender, PointerPoint pt) {
            if (view == IntPtr.Zero) return;
            try {
                uint id = pt.PointerId;
                ulong ts = pt.Timestamp;
                float x = ScaleCoordX(pt), y = ScaleCoordY(pt);
                lock (inputLock) {
                    TouchState old;
                    if (!touches.TryGetValue(id, out old)) return;
                    touches.Remove(id);
                    lw_input_touch(view, (int)id, LW_PHASE_END, x, y, ts);
                    if (zoomActive) {
                        if (touches.Count < 2) {
                            lw_input_zoom(view, LW_PHASE_END, lastZoomScale, lastZoomCx, lastZoomCy);
                            zoomActive = false;
                            pending.Enqueue("input zoom end scale=" + lastZoomScale);
                        }
                        tapCandidate = false;
                    } else if (panActive && id == primaryId) {
                        lw_input_pan(view, LW_PHASE_END, x, y, x - lastPanX, y - lastPanY, ts);
                        panActive = false;
                        primaryDown = false;
                        CancelLongPressTimer();
                        if (tapCandidate && !moved && !longPressFired) {
                            bool isDouble = lastTapTimestamp != 0 && ts >= lastTapTimestamp && (ts - lastTapTimestamp) < 400000 &&
                                (x - lastTapX) * (x - lastTapX) + (y - lastTapY) * (y - lastTapY) < 1600f;
                            if (isDouble) {
                                lw_input_double_tap(view, x, y);
                                lastTapTimestamp = 0;
                                pending.Enqueue("input doubletap id=" + id + " at=" + x + "," + y);
                            } else {
                                lw_input_tap(view, x, y, ts);
                                lastTapTimestamp = ts; lastTapX = x; lastTapY = y;
                                pending.Enqueue("input tap id=" + id + " at=" + x + "," + y);
                            }
                        } else {
                            pending.Enqueue("input up id=" + id + " at=" + x + "," + y + " moved=" + moved + " long=" + longPressFired);
                        }
                    } else if (touches.Count == 0) {
                        primaryDown = false;
                        CancelLongPressTimer();
                    }
                }
            } catch (Exception ex) { pending.Enqueue("input release error " + ex.Message); }
        }

        void InputPointerCanceled(object sender, PointerPoint pt) {
            if (view == IntPtr.Zero) return;
            try {
                uint id = pt.PointerId;
                ulong ts = pt.Timestamp;
                float x = ScaleCoordX(pt), y = ScaleCoordY(pt);
                lock (inputLock) {
                    if (!touches.ContainsKey(id)) return;
                    touches.Remove(id);
                    lw_input_touch(view, (int)id, LW_PHASE_CANCEL, x, y, ts);
                    if (zoomActive) {
                        lw_input_zoom(view, LW_PHASE_CANCEL, lastZoomScale, lastZoomCx, lastZoomCy);
                        zoomActive = false;
                    }
                    if (panActive) {
                        lw_input_pan(view, LW_PHASE_CANCEL, x, y, 0, 0, ts);
                        panActive = false;
                    }
                    if (touches.Count == 0) {
                        primaryDown = false;
                        tapCandidate = false;
                        CancelLongPressTimer();
                    }
                    pending.Enqueue("input cancel id=" + id);
                }
            } catch (Exception ex) { pending.Enqueue("input cancel error " + ex.Message); }
        }

        void AttachXamlInput() {
            try {
                Root.ManipulationMode = ManipulationModes.None;
                Surface.IsHitTestVisible = false;
                Root.PointerPressed += XamlPointerPressed;
                Root.PointerMoved += XamlPointerMoved;
                Root.PointerReleased += XamlPointerReleased;
                Root.PointerCanceled += XamlPointerCanceled;
                Root.PointerCaptureLost += XamlPointerCanceled;
                pending.Enqueue("XAML pointer input attached");
            } catch (Exception ex) {
                pending.Enqueue("XAML pointer attach error: " + ex);
            }
        }

        void CiiPointerPressed(object sender, PointerEventArgs e) { InputPointerPressed(sender, e.CurrentPoint); }
        void CiiPointerMoved(object sender, PointerEventArgs e) { InputPointerMoved(sender, e.CurrentPoint); }
        void CiiPointerReleased(object sender, PointerEventArgs e) { InputPointerReleased(sender, e.CurrentPoint); }
        void CiiPointerCanceled(object sender, PointerEventArgs e) { InputPointerCanceled(sender, e.CurrentPoint); }

        void XamlPointerPressed(object sender, PointerRoutedEventArgs e) {
            try { Root.CapturePointer(e.Pointer); } catch { }
            InputPointerPressed(sender, e.GetCurrentPoint(Surface));
        }
        void XamlPointerMoved(object sender, PointerRoutedEventArgs e) { InputPointerMoved(sender, e.GetCurrentPoint(Surface)); }
        void XamlPointerReleased(object sender, PointerRoutedEventArgs e) {
            InputPointerReleased(sender, e.GetCurrentPoint(Surface));
            try { Root.ReleasePointerCapture(e.Pointer); } catch { }
        }
        void XamlPointerCanceled(object sender, PointerRoutedEventArgs e) { InputPointerCanceled(sender, e.GetCurrentPoint(Surface)); }

        void AttachInput() {
            try {
                input = Surface.CreateCoreIndependentInputSource(CoreInputDeviceTypes.Touch | CoreInputDeviceTypes.Mouse | CoreInputDeviceTypes.Pen);
                input.PointerPressed += CiiPointerPressed;
                input.PointerMoved += CiiPointerMoved;
                input.PointerReleased += CiiPointerReleased;
                input.PointerCaptureLost += CiiPointerCanceled;
                pending.Enqueue("CoreIndependentInputSource attached");
            } catch (Exception ex) {
                pending.Enqueue("CoreIndependentInputSource attach error: " + ex.Message);
                AttachXamlInput();
            }
        }

        async void SurfaceLoaded(object sender, RoutedEventArgs e) {
            try {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
                timer.Tick += TimerTick;
                timer.Start();
                try {
                    var inputPane = InputPane.GetForCurrentView();
                    inputPane.Showing += (s, a) => {
                        pending.Enqueue("keyboard showing occludedRect=" + a.OccludedRect);
                        DateTime now = DateTime.UtcNow;
                        scrollIntoViewUntil = now.AddMilliseconds(1000);
                        nextScrollAt = now;
                    };
                    inputPane.Hiding += (s, a) => {
                        pending.Enqueue("keyboard hiding");
                        if (engineFieldFocused && view != IntPtr.Zero) {
                            engineFieldFocused = false;
                            suppressBlurNotify = true;
                            try { HiddenInput.IsEnabled = false; } catch { }
                            suppressBlurNotify = false;
                            try { lw_text_blur(view); } catch { }
                            pending.Enqueue("keyboard dismissed: lw_text_blur sent");
                        }
                    };
                } catch (Exception ex) { pending.Enqueue("inputPane attach error " + ex.Message); }
                await WriteLog("surface loaded");
                bool dark;
                string themeInfo = DetectTheme(out dark);
                currentDark = dark;
                lastThemeLogged = dark ? 1 : 0;
                await WriteLog("THEME initial " + themeInfo);
                var display = DisplayInformation.GetForCurrentView();
                float scale = (float)(display.LogicalDpi / 96.0);
                if (!(scale > 0.1f) || float.IsNaN(scale) || float.IsInfinity(scale)) scale = 1.0f;
                displayScale = scale;
                await WriteLog("display dpi=" + display.LogicalDpi + " scale=" + scale + " surfaceDips=" + Surface.ActualWidth + "x" + Surface.ActualHeight + " physical=" + (Surface.ActualWidth * scale) + "x" + (Surface.ActualHeight * scale));
                var runtime = Package.Current.Dependencies.FirstOrDefault(p => p.Id.Name == "OsmosisView.Runtime");
                if (runtime == null) throw new Exception("OsmosisView.Runtime missing from package graph");
                await WriteLog("runtime=" + runtime.Id.FullName + " path=" + runtime.InstalledLocation.Path);
                var local = ApplicationData.Current.LocalFolder;
                var cache = await local.CreateFolderAsync("cache", CreationCollisionOption.OpenIfExists);
                callback = OnEngineEvent;
                var config = new Config {
                    resources = runtime.InstalledLocation.Path, data = local.Path, cache = cache.Path,
                    memoryLimit = Windows.System.MemoryManager.AppMemoryUsageLimit,
                    userAgent = UserAgent,
                    callback = Marshal.GetFunctionPointerForDelegate(callback), context = IntPtr.Zero
                };
                AttachInput();
                await WriteLog("calling lw_init resources=" + config.resources + " data=" + config.data + " cache=" + config.cache + " mem=" + config.memoryLimit + " ua=" + config.userAgent);
                int code = lw_init(ref config);
                await WriteLog("lw_init returned " + code);
                if (code != 0) throw new Exception("lw_init returned " + code);
                int w = Math.Max(1, (int)Math.Round(Surface.ActualWidth));
                int h = Math.Max(1, (int)Math.Round(Surface.ActualHeight));
                IntPtr panel = Marshal.GetIUnknownForObject(Surface);
                try {
                    await WriteLog("calling lw_view_create size=" + w + "x" + h + " deviceScale=" + scale + " bounds=" + Window.Current.Bounds.Width + "x" + Window.Current.Bounds.Height);
                    view = lw_view_create(panel, w, h, scale);
                } finally { Marshal.Release(panel); }
                await WriteLog("lw_view_create returned 0x" + view.ToInt64().ToString("X"));
                if (view == IntPtr.Zero) throw new Exception("lw_view_create returned null");
                lw_view_set_user_agent(view, UserAgent);
                lw_view_set_visible(view, 1);
                lw_view_load_url(view, "https://www.google.com/");
                await WriteLog("Engine initialised; test page requested.");
                try {
                    string marker = System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "kbfield.done");
                    if (!System.IO.File.Exists(marker)) {
                        System.IO.File.WriteAllText(marker, "1");
                        for (int i = 0; i < 60 && !loadFinished; i++) await Task.Delay(250);
                        await WriteLog("KBTEST2 loaded=" + loadFinished);
                        lw_view_run_script(view, 20, "(function(){var e=document.querySelector('textarea.gLFyf, textarea, input[type=search], input[type=text]'); if(!e) return 'nofield'; e.focus(); return 'focusRequested ' + e.tagName + ' ' + e.className;})()");
                        await Task.Delay(1800);
                        bool kb1 = false; try { kb1 = InputPane.GetForCurrentView().Visible; } catch { }
                        await WriteLog("KBTEST2 afterPageFocus kb=" + kb1 + " engineFieldFocused=" + engineFieldFocused + " hiddenState=" + HiddenInput.FocusState);
                        if (engineFieldFocused) {
                            string beforeText = HiddenInput.Text ?? "";
                            HiddenInput.Text = "hello";
                            await WriteLog("KBTEST2 setText beforeLen=" + beforeText.Length + " after=[" + HiddenInput.Text + "] enabled=" + HiddenInput.IsEnabled + " updating=" + updatingInput + " engine=" + engineFieldFocused + " uiText=[" + uiText + "]");
                            await Task.Delay(1200);
                            lw_view_run_script(view, 21, "(function(){var e=document.activeElement; return JSON.stringify({tag:e&&e.tagName, value:e&&e.value, text:e&&e.textContent, active:!!e});})()");
                            await Task.Delay(1000);
                            lw_view_run_script(view, 22, "(function(){var e=document.activeElement; if(e&&e.blur) e.blur(); return 'blurred';})()");
                            await Task.Delay(1200);
                            bool kb2 = false; try { kb2 = InputPane.GetForCurrentView().Visible; } catch { }
                            await WriteLog("KBTEST2 afterPageBlur kb=" + kb2 + " engineFieldFocused=" + engineFieldFocused + " hiddenState=" + HiddenInput.FocusState);
                        }
                    }
                } catch (Exception ex) { await WriteLog("KBTEST2 error " + ex); }
            } catch (Exception ex) { Status.Text = "Initialisation error: " + ex; Status.Visibility = Visibility.Visible; await WriteLog("Initialisation error: " + ex); }
        }

        async void SurfaceSizeChanged(object sender, SizeChangedEventArgs e) {
            float scale = displayScale;
            int w = Math.Max(1, (int)Math.Round(e.NewSize.Width));
            int h = Math.Max(1, (int)Math.Round(e.NewSize.Height));
            if (view != IntPtr.Zero) lw_view_resize(view, w, h);
            await WriteLog("surface resized dip=" + e.NewSize.Width + "x" + e.NewSize.Height + " physical=" + (w * scale) + "x" + (h * scale) + " view=" + (view != IntPtr.Zero));
        }
    }
}
