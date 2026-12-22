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

        const int LW_PHASE_BEGIN = 1;
        const int LW_PHASE_UPDATE = 2;
        const int LW_PHASE_END = 3;
        const int LW_PHASE_CANCEL = 4;
        const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15";

        struct TouchState {
            public float X, Y;
            public ulong Timestamp;
        }

        IntPtr view;
        LwEventCallback callback;
        readonly ConcurrentQueue<string> pending = new ConcurrentQueue<string>();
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

        public MainPage() { InitializeComponent(); }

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
            } catch (Exception ex) { pending.Enqueue("callback error " + ex.Message); }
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

        float ScaleCoordX(PointerPoint pt) { return (float)(pt.Position.X * displayScale); }
        float ScaleCoordY(PointerPoint pt) { return (float)(pt.Position.Y * displayScale); }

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
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                timer.Tick += TimerTick;
                timer.Start();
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
                int w = Math.Max(1, (int)Math.Round(Surface.ActualWidth * scale));
                int h = Math.Max(1, (int)Math.Round(Surface.ActualHeight * scale));
                IntPtr panel = Marshal.GetIUnknownForObject(Surface);
                try {
                    await WriteLog("calling lw_view_create size=" + w + "x" + h + " deviceScale=1 logicalScale=" + scale + " bounds=" + Window.Current.Bounds.Width + "x" + Window.Current.Bounds.Height);
                    view = lw_view_create(panel, w, h, 1.0f);
                } finally { Marshal.Release(panel); }
                await WriteLog("lw_view_create returned 0x" + view.ToInt64().ToString("X"));
                if (view == IntPtr.Zero) throw new Exception("lw_view_create returned null");
                lw_view_set_user_agent(view, UserAgent);
                lw_view_set_visible(view, 1);
                lw_view_load_url(view, "https://www.google.com/");
                await WriteLog("Engine initialised; test page requested.");
            } catch (Exception ex) { Status.Text = "Initialisation error: " + ex; Status.Visibility = Visibility.Visible; await WriteLog("Initialisation error: " + ex); }
        }

        async void SurfaceSizeChanged(object sender, SizeChangedEventArgs e) {
            float scale = displayScale;
            int w = Math.Max(1, (int)Math.Round(e.NewSize.Width * scale));
            int h = Math.Max(1, (int)Math.Round(e.NewSize.Height * scale));
            if (view != IntPtr.Zero) lw_view_resize(view, w, h);
            await WriteLog("surface resized dip=" + e.NewSize.Width + "x" + e.NewSize.Height + " physical=" + w + "x" + h + " view=" + (view != IntPtr.Zero));
        }
    }
}
