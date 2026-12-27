using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace SurvivalLog.WorkshopTool.App
{
    internal static class Program
    {
        private const string AppTitle = "生存日志 · 创意工坊 MOD 同步助手";
        private const string WebView2DownloadUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
        private const int AttachParentProcess = -1;
        private const int StdOutputHandle = -11;
        private const int StdErrorHandle = -12;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [STAThread]
        private static int Main(string[] args)
        {
            RuntimeBootstrap.Install();
            return RunAfterBootstrap(args ?? Array.Empty<string>());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunAfterBootstrap(string[] args)
        {
            if (args.Any(a => string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase)))
            {
                EnsureParentConsoleAttached();
                return SilentWorkshopCliRunner.Run(args);
            }

            var devPayloadDir = ReadFlagValue(args, "--dev-payload");
            var isDevMode = !string.IsNullOrWhiteSpace(devPayloadDir);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                RuntimeBootstrap.EnsureNativeWebView2Loader();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "加载界面运行库失败：" + ex.Message,
                    AppTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }

            if (!IsWebView2RuntimeAvailable())
            {
                ShowMissingWebView2Dialog();
                return 1;
            }

            Application.Run(new MainForm(devPayloadDir, isDevMode));
            return 0;
        }

        private static void EnsureParentConsoleAttached()
        {
            var outHandle = GetStdHandle(StdOutputHandle);
            var errHandle = GetStdHandle(StdErrorHandle);
            var invalid = new IntPtr(-1);
            if ((outHandle == IntPtr.Zero || outHandle == invalid) &&
                (errHandle == IntPtr.Zero || errHandle == invalid))
            {
                AttachConsole(AttachParentProcess);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsWebView2RuntimeAvailable()
        {
            try
            {
                var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
                return !string.IsNullOrWhiteSpace(version);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                return false;
            }
        }

        private static void ShowMissingWebView2Dialog()
        {
            using (var form = new Form())
            {
                form.Text = AppTitle;
                form.ClientSize = new Size(460, 180);
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.StartPosition = FormStartPosition.CenterScreen;

                var label = new Label
                {
                    AutoSize = false,
                    Location = new Point(24, 24),
                    Size = new Size(412, 82),
                    Text = "未检测到 Microsoft Edge WebView2 运行时，工具界面无法启动。\r\n\r\n" +
                           "请点击下方按钮前往微软官方页面下载安装 Evergreen 运行时，安装完成后重新打开本程序。"
                };

                var downloadBtn = new Button
                {
                    Text = "前往微软官方下载页",
                    Location = new Point(156, 124),
                    Size = new Size(176, 34)
                };
                downloadBtn.Click += (_, __) =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(WebView2DownloadUrl) { UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(
                            form,
                            "无法自动打开浏览器，请手动访问：\r\n" + WebView2DownloadUrl + "\r\n\r\n错误信息：" + ex.Message,
                            AppTitle,
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                    }
                };

                var closeBtn = new Button
                {
                    Text = "退出",
                    DialogResult = DialogResult.Cancel,
                    Location = new Point(344, 124),
                    Size = new Size(92, 34)
                };

                form.Controls.Add(label);
                form.Controls.Add(downloadBtn);
                form.Controls.Add(closeBtn);
                form.AcceptButton = downloadBtn;
                form.CancelButton = closeBtn;
                form.ShowDialog();
            }
        }

        private static string ReadFlagValue(string[] args, string flag)
        {
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }

            return null;
        }
    }
}
