using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SurvivalLog.WorkshopTool.App
{
    internal sealed class MainForm : Form
    {
        private const string AppTitle = "生存日志 · 创意工坊 MOD 同步助手";
        private const string VirtualOrigin = "https://app.local/";
        private const string StartUrl = "https://app.local/index.html";
        private const string CoverPrefix = "cover/";
        private const int LogicalDefaultWidth = 1140;
        private const int LogicalDefaultHeight = 780;
        private const int LogicalMinWidth = 900;
        private const int LogicalMinHeight = 620;
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaUseImmersiveDarkModeLegacy = 19;
        private static readonly Color BgColor = Color.FromArgb(0x15, 0x18, 0x22);

        private static readonly Dictionary<string, string> ContentTypes =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { ".html", "text/html; charset=utf-8" },
                { ".css", "text/css; charset=utf-8" },
                { ".js", "application/javascript; charset=utf-8" },
                { ".svg", "image/svg+xml" },
                { ".json", "application/json; charset=utf-8" },
                { ".png", "image/png" },
                { ".jpg", "image/jpeg" },
                { ".jpeg", "image/jpeg" },
                { ".webp", "image/webp" },
                { ".gif", "image/gif" },
                { ".ico", "image/x-icon" },
                { ".woff2", "font/woff2" }
            };

        private readonly Dictionary<string, string> _webResources;
        private readonly WebView2 _webView;
        private readonly StartupOverlay _loadingOverlay;
        private readonly Timer _revealFallbackTimer;
        private readonly WorkshopBridge _bridge;
        private readonly bool _isDevMode;
        private readonly Icon _appIcon;
        private CoreWebView2Environment _environment;
        private bool _uiRevealed;

        public MainForm(string devPayloadDir, bool isDevMode)
        {
            _isDevMode = isDevMode;
            _webResources = IndexWebResources();

            Text = AppTitle;
            StartPosition = FormStartPosition.Manual;
            BackColor = BgColor;

            _appIcon = LoadEmbeddedIcon();
            if (_appIcon != null)
            {
                Icon = _appIcon;
            }

            ApplyDpiWindowBounds();

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = BgColor,
                Visible = false
            };
            Controls.Add(_webView);

            _loadingOverlay = new StartupOverlay();
            Controls.Add(_loadingOverlay);
            _loadingOverlay.BringToFront();

            _revealFallbackTimer = new Timer { Interval = 3500 };
            _revealFallbackTimer.Tick += (_, __) => RevealWebView();

            var appDataRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SurvivalLogWorkshopTool");
            var cacheDir = Path.Combine(appDataRoot, "cache");
            _bridge = new WorkshopBridge(devPayloadDir, isDevMode, cacheDir, PostJsonToWeb, BrowseForFolder, RevealWebView);

            Load += OnFormLoad;
            FormClosed += OnFormClosed;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDarkTitleBar();
            ApplyDpiWindowBounds();
        }

        private void ApplyDpiWindowBounds()
        {
            var screen = Screen.FromPoint(Cursor.Position);
            var wa = screen.WorkingArea;
            var scale = GetWindowDpiScale(screen);

            var maxW = (int)Math.Round(wa.Width * 0.92);
            var maxH = (int)Math.Round(wa.Height * 0.92);

            var minW = Math.Min((int)Math.Round(LogicalMinWidth * scale), maxW);
            var minH = Math.Min((int)Math.Round(LogicalMinHeight * scale), maxH);
            var targetW = Math.Max(minW, Math.Min((int)Math.Round(LogicalDefaultWidth * scale), maxW));
            var targetH = Math.Max(minH, Math.Min((int)Math.Round(LogicalDefaultHeight * scale), maxH));

            MinimumSize = new Size(minW, minH);
            Size = new Size(targetW, targetH);
            Location = new Point(
                wa.Left + Math.Max(0, (wa.Width - targetW) / 2),
                wa.Top + Math.Max(0, (wa.Height - targetH) / 2));
        }

        private float GetWindowDpiScale(Screen screen)
        {
            try
            {
                if (IsHandleCreated)
                {
                    var dpi = GetDpiForWindow(Handle);
                    if (dpi >= 96)
                    {
                        return dpi / 96f;
                    }
                }
            }
            catch
            {
            }

            try
            {
                var hMon = MonitorFromPoint(new POINT { X = screen.Bounds.Left + 10, Y = screen.Bounds.Top + 10 }, 2);
                if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out var dpiX, out _) == 0 && dpiX >= 96)
                {
                    return dpiX / 96f;
                }
            }
            catch
            {
            }

            return Math.Max(1.0f, DeviceDpi / 96f);
        }

        private void ApplyDarkTitleBar()
        {
            try
            {
                var dark = 1;
                if (DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkModeLegacy, ref dark, sizeof(int));
                }
            }
            catch
            {
            }
        }

        private void RevealWebView()
        {
            if (IsDisposed || _uiRevealed)
            {
                return;
            }

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action(RevealWebView));
                }
                catch
                {
                }
                return;
            }

            _uiRevealed = true;
            _revealFallbackTimer.Stop();
            _webView.Visible = true;
            _webView.BringToFront();
            _loadingOverlay.StopAndHide();
        }

        private async void OnFormLoad(object sender, EventArgs e)
        {
            try
            {
                var userDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SurvivalLogWorkshopTool",
                    "webview2");
                Directory.CreateDirectory(userDataFolder);

                _loadingOverlay.SetStatus("正在初始化 WebView2 内核…");
                _environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder);
                if (IsDisposed || _webView == null || _webView.IsDisposed)
                {
                    return;
                }

                await _webView.EnsureCoreWebView2Async(_environment);
                if (IsDisposed || _webView == null || _webView.IsDisposed)
                {
                    return;
                }

                _loadingOverlay.SetStatus("正在扫描游戏目录与创意工坊…");

                var core = _webView.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = _isDevMode;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;

                core.AddWebResourceRequestedFilter(VirtualOrigin + "*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += OnWebResourceRequested;
                core.WebMessageReceived += OnWebMessageReceived;
                core.NavigationStarting += OnNavigationStarting;
                core.NavigationCompleted += (_, __) =>
                {
                    if (!IsDisposed && !_uiRevealed)
                    {
                        _revealFallbackTimer.Start();
                    }
                };
                core.NewWindowRequested += OnNewWindowRequested;

                core.Navigate(StartUrl);
            }
            catch (Exception ex)
            {
                if (IsDisposed || _webView == null || _webView.IsDisposed)
                {
                    return;
                }

                _loadingOverlay.StopAndHide();
                MessageBox.Show(
                    this,
                    "初始化界面组件失败：" + ex.Message,
                    AppTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Close();
            }
        }

        private void OnWebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri))
            {
                e.Response = _environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
                return;
            }

            var relPath = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
            if (string.IsNullOrEmpty(relPath))
            {
                relPath = "index.html";
            }

            if (relPath.Contains("..") || relPath.Contains("\\"))
            {
                e.Response = _environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
                return;
            }

            if (relPath.StartsWith(CoverPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var workshopId = relPath.Substring(CoverPrefix.Length);
                if (_bridge.TryOpenCoverMemoryStream(workshopId, out var memStream, out var coverContentType))
                {
                    e.Response = _environment.CreateWebResourceResponse(
                        memStream,
                        200,
                        "OK",
                        "Content-Type: " + coverContentType + "\r\nCache-Control: no-store");
                }
                else
                {
                    e.Response = _environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
                }

                return;
            }

            var resourceKey = "web/" + relPath;
            if (!_webResources.TryGetValue(resourceKey, out var actualName))
            {
                e.Response = _environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
                return;
            }

            var stream = typeof(MainForm).Assembly.GetManifestResourceStream(actualName);
            if (stream == null)
            {
                e.Response = _environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
                return;
            }

            var ext = Path.GetExtension(relPath);
            var contentType = ContentTypes.TryGetValue(ext, out var mapped)
                ? mapped
                : "application/octet-stream";

            e.Response = _environment.CreateWebResourceResponse(
                stream,
                200,
                "OK",
                "Content-Type: " + contentType + "\r\nCache-Control: no-store");
        }

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Source) ||
                !e.Source.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string rawJson;
            try
            {
                rawJson = e.TryGetWebMessageAsString();
            }
            catch (ArgumentException)
            {
                rawJson = e.WebMessageAsJson;
            }

            if (!IsHandleCreated || IsDisposed)
            {
                return;
            }

            try
            {
                BeginInvoke(new Action<string>(msg =>
                {
                    if (!IsDisposed)
                    {
                        _bridge.HandleMessage(msg);
                    }
                }), rawJson);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Uri) ||
                !e.Uri.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
            }
        }

        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
        }

        private void PostJsonToWeb(string json)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action<string>(PostJsonToWeb), json);
                    return;
                }

                _webView.CoreWebView2?.PostWebMessageAsJson(json);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private string BrowseForFolder(string initialDir)
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "请选择《生存日志》游戏根目录（包含 SurvivalLog.exe）";
                dialog.ShowNewFolderButton = false;
                if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
                {
                    dialog.SelectedPath = initialDir;
                }

                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        private static Icon LoadEmbeddedIcon()
        {
            try
            {
                using (var stream = typeof(MainForm).Assembly.GetManifestResourceStream("assets/app.ico"))
                {
                    return stream != null ? new Icon(stream) : null;
                }
            }
            catch
            {
                return null;
            }
        }

        private static Dictionary<string, string> IndexWebResources()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in typeof(MainForm).Assembly.GetManifestResourceNames())
            {
                if (name.StartsWith("web/", StringComparison.OrdinalIgnoreCase))
                {
                    map[name] = name;
                }
            }

            return map;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_bridge.IsExecuting &&
                e.CloseReason != CloseReason.WindowsShutDown &&
                e.CloseReason != CloseReason.TaskManagerClosing)
            {
                MessageBox.Show(
                    this,
                    "正在同步或卸载文件，请等待当前操作完成后再关闭窗口。",
                    AppTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                e.Cancel = true;
                return;
            }

            base.OnFormClosing(e);
        }

        private void OnFormClosed(object sender, FormClosedEventArgs e)
        {
            _revealFallbackTimer.Stop();
            _revealFallbackTimer.Dispose();
            _loadingOverlay.Dispose();
            _bridge.Dispose();
            _appIcon?.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
    }
}
