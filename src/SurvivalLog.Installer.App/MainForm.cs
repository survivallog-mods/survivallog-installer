using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SurvivalLog.Installer.App
{
    internal sealed class MainForm : Form
    {
        private const string VirtualOrigin = "https://app.local/";
        private const string StartUrl = "https://app.local/index.html";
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
                { ".ico", "image/x-icon" },
                { ".woff2", "font/woff2" }
            };

        private readonly Dictionary<string, string> _webResources;
        private readonly WebView2 _webView;
        private readonly WebBridge _bridge;
        private readonly bool _isDevMode;
        private CoreWebView2Environment _environment;

        public MainForm(string devPayloadDir, bool isDevMode)
        {
            _isDevMode = isDevMode;
            _webResources = IndexWebResources();

            Text = "生存日志 MOD 一键安装器";
            Size = new Size(980, 700);
            MinimumSize = new Size(840, 580);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgColor;

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = BgColor
            };
            Controls.Add(_webView);

            _bridge = new WebBridge(devPayloadDir, isDevMode, PostJsonToWeb, BrowseForFolder);

            Load += OnFormLoad;
            FormClosed += OnFormClosed;
        }

        private async void OnFormLoad(object sender, EventArgs e)
        {
            try
            {
                var userDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SurvivalLogInstaller",
                    "webview2");
                Directory.CreateDirectory(userDataFolder);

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
                core.NewWindowRequested += OnNewWindowRequested;

                core.Navigate(StartUrl);
            }
            catch (Exception ex)
            {
                if (IsDisposed || _webView == null || _webView.IsDisposed)
                {
                    return;
                }

                MessageBox.Show(
                    this,
                    "初始化界面组件失败：" + ex.Message,
                    "生存日志 MOD 一键安装器",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Close();
            }
        }

        private void OnWebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            var uri = new Uri(e.Request.Uri);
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
                    "正在写入或卸载文件，请等待当前操作完成后再关闭窗口。",
                    "生存日志 MOD 一键安装器",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                e.Cancel = true;
                return;
            }

            base.OnFormClosing(e);
        }

        private void OnFormClosed(object sender, FormClosedEventArgs e)
        {
            _bridge.Dispose();
        }
    }
}
