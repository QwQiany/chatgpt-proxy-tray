using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("ChatGPT 独立代理托盘工具")]
[assembly: AssemblyVersion("1.2.0.0")]

namespace ChatGPTProxyTray
{
    public class Settings { public int Port = 7890; }
    public class LaunchRecord
    {
        public int Pid;
        public long StartTicks;
        public string ProxyUrl;
        public string Executable;
        public long WindowHandle;
    }
    public class AppInfo
    {
        public int Pid;
        public long StartTicks;
        public string Executable;
        public IntPtr Window;
    }
    public class Snapshot
    {
        public string ProxyUrl;
        public bool PortReady;
        public bool StartupEnabled;
        public bool GlobalProxy;
        public bool InTray;
        public List<AppInfo> Apps = new List<AppInfo>();
        public LaunchRecord Managed;
        public string GptText { get { return Apps.Count == 0 ? "未运行" : (InTray ? "已在托盘运行 · " : "已运行 · ") + Apps.Count + " 个进程"; } }
        public string ProxyText
        {
            get
            {
                if (Apps.Count == 0) return "下次启动时设置 " + ProxyUrl;
                return Managed == null ? "无法确认 · 当前实例未由本工具启动" : "已设置 · " + Managed.ProxyUrl;
            }
        }
    }

    public static class Core
    {
        public static readonly string Home = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static readonly string Exe = Assembly.GetExecutingAssembly().Location;
        public static readonly string StartupLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "ChatGPT代理自启动.lnk");
        public static readonly string Key = @"Local\ChatGPTProxyTray-" + WindowsIdentity.GetCurrent().User.Value;
        public static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        public static readonly object LogLock = new object();

        public static T Read<T>(string name) where T : class, new()
        {
            try { return new JavaScriptSerializer().Deserialize<T>(File.ReadAllText(Path.Combine(Home, name), Encoding.UTF8)) ?? new T(); }
            catch { return new T(); }
        }
        public static void Save(string name, object value)
        {
            File.WriteAllText(Path.Combine(Home, name), new JavaScriptSerializer().Serialize(value), Encoding.UTF8);
        }
        public static string Proxy(Settings settings) { return "http://127.0.0.1:" + settings.Port; }
        public static Settings LoadSettings()
        {
            Settings settings = Read<Settings>("settings.json");
            if (settings.Port < 1 || settings.Port > 65535) settings.Port = 7890;
            return settings;
        }
        public static void Log(string text)
        {
            try
            {
                lock (LogLock)
                {
                    string folder = Path.Combine(Home, "logs");
                    Directory.CreateDirectory(folder);
                    string path = Path.Combine(folder, "tray.log");
                    if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                        File.WriteAllText(path, "", Encoding.UTF8);
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + text + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
        public static bool Probe(string proxyUrl, int timeout)
        {
            try
            {
                Uri uri = new Uri(proxyUrl);
                using (TcpClient client = new TcpClient())
                    return client.ConnectAsync(uri.Host, uri.Port).Wait(timeout) && client.Connected;
            }
            catch { return false; }
        }
        public static List<AppInfo> GetApps()
        {
            List<AppInfo> apps = new List<AppInfo>();
            int session = Process.GetCurrentProcess().SessionId;
            foreach (Process process in Process.GetProcessesByName("ChatGPT"))
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId != session) continue;
                        string path = process.MainModule.FileName;
                        if (path.IndexOf(@"\WindowsApps\OpenAI.", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        apps.Add(new AppInfo { Pid = process.Id, StartTicks = process.StartTime.ToUniversalTime().Ticks, Executable = path, Window = process.MainWindowHandle });
                    }
                    catch { }
                }
            }
            return apps.OrderBy(a => a.StartTicks).ToList();
        }
        public static bool Matches(LaunchRecord record, AppInfo app)
        {
            return record.Pid == app.Pid && record.StartTicks == app.StartTicks &&
                string.Equals(record.Executable, app.Executable, StringComparison.OrdinalIgnoreCase);
        }
        public static Snapshot Inspect(Settings settings)
        {
            Snapshot result = new Snapshot();
            result.ProxyUrl = Proxy(settings);
            result.PortReady = Probe(result.ProxyUrl, 600);
            result.Apps = GetApps();
            LaunchRecord record = Read<LaunchRecord>("launch-state.json");
            if (result.Apps.Any(a => Matches(record, a))) result.Managed = record;
            result.InTray = result.Managed != null && record.WindowHandle != 0 &&
                Native.IsOwnedWindow(new IntPtr(record.WindowHandle), record.Pid) && !Native.IsWindowVisible(new IntPtr(record.WindowHandle));
            result.StartupEnabled = File.Exists(StartupLink);
            string[] names = { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" };
            result.GlobalProxy = names.Any(n => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(n, EnvironmentVariableTarget.User)) ||
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(n, EnvironmentVariableTarget.Machine)));
            return result;
        }
        public static ProcessStartInfo AppStartInfo(string executable, string proxyUrl, bool background = false)
        {
            ProcessStartInfo info = new ProcessStartInfo(executable);
            info.UseShellExecute = false;
            info.WorkingDirectory = Path.GetDirectoryName(executable);
            info.EnvironmentVariables["HTTP_PROXY"] = proxyUrl;
            info.EnvironmentVariables["HTTPS_PROXY"] = proxyUrl;
            // Supported by the current desktop build: avoid activating its initial window.
            // The startup window guard below also handles builds that ignore this hint.
            info.EnvironmentVariables["CODEX_ELECTRON_START_IN_BACKGROUND"] = background ? "1" : "0";
            return info;
        }
        public static Process StartApp(string executable, string proxyUrl, bool background)
        {
            ProcessStartInfo info = AppStartInfo(executable, proxyUrl, background);
            return background ? Native.StartMinimized(info) : Process.Start(info);
        }
        public static async Task<bool> HideStartupWindowToTray(LaunchRecord record, CancellationToken cancellation)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < 45 && !cancellation.IsCancellationRequested)
            {
                try
                {
                    using (Process process = Process.GetProcessById(record.Pid))
                    {
                        if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != record.StartTicks ||
                            !string.Equals(process.MainModule.FileName, record.Executable, StringComparison.OrdinalIgnoreCase)) return false;
                        process.Refresh();
                        IntPtr handle = process.MainWindowHandle;
                        if (handle != IntPtr.Zero && Native.IsWindowVisible(handle))
                        {
                            // Hide only the newly launched main window. Do not send WM_CLOSE:
                            // an application version or preference could turn that into Quit.
                            if (cancellation.IsCancellationRequested) return false;
                            Native.ShowWindowAsync(handle, 0); // SW_HIDE: removes the running taskbar button too.
                            await Task.Delay(100, cancellation);
                            if (Native.IsOwnedWindow(handle, record.Pid) && !Native.IsWindowVisible(handle) && !process.HasExited)
                            {
                                record.WindowHandle = handle.ToInt64();
                                return true;
                            }
                            // A user who restores the window during this check keeps control.
                            return false;
                        }
                    }
                    await Task.Delay(100, cancellation);
                }
                catch (OperationCanceledException) { return false; }
                catch (ArgumentException) { return false; }
                catch (InvalidOperationException) { return false; }
                catch (System.ComponentModel.Win32Exception) { return false; }
            }
            return false;
        }
        public static bool RestoreAppWindow(AppInfo app, LaunchRecord record)
        {
            try
            {
                using (Process process = Process.GetProcessById(app.Pid))
                {
                    if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != app.StartTicks ||
                        !string.Equals(process.MainModule.FileName, app.Executable, StringComparison.OrdinalIgnoreCase)) return false;
                    IntPtr handle = record != null && Matches(record, app) && record.WindowHandle != 0 ? new IntPtr(record.WindowHandle) : app.Window;
                    if (!Native.IsOwnedWindow(handle, app.Pid)) handle = Native.FindAppWindow(app.Pid);
                    if (handle == IntPtr.Zero) return false;
                    Native.ShowWindow(handle, 9); // SW_RESTORE also reveals hidden windows.
                    Native.SetForegroundWindow(handle);
                    return true;
                }
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }
        public static string ResolveApp()
        {
            // Ask Windows for the current registered package, rather than pinning a versioned path.
            string script = "$ErrorActionPreference='Stop';[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding($false);" +
                "$p=Get-AppxPackage -Name OpenAI.Codex|Sort-Object Version -Descending|Select-Object -First 1;" +
                "if(!$p){$p=Get-AppxPackage -Name OpenAI.ChatGPT-Desktop|Select-Object -First 1};" +
                "if(!$p){throw 'OpenAI Store package not found'};" +
                "$m=Get-AppxPackageManifest -Package $p.PackageFullName;" +
                @"$a=$m.Package.Applications.Application|Where-Object {$_.Executable -match '(^|[/\\])ChatGPT\.exe$'}|Select-Object -First 1;" +
                "if(!$a){throw 'ChatGPT executable not found'};Join-Path $p.InstallLocation $a.Executable";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            ProcessStartInfo info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + encoded);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            using (Process process = Process.Start(info))
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(15000)) { process.Kill(); throw new Exception("读取商店版安装位置超时，请稍后重试。"); }
                string path = output.Result.Trim();
                if (process.ExitCode != 0 || !File.Exists(path))
                {
                    Log("Package lookup failed: " + errors.Result.Trim());
                    throw new Exception("找不到当前用户安装的微软商店版 ChatGPT/Codex。");
                }
                return path;
            }
        }
        public static void SetShortcut(string path, string arguments, string description)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic shortcut = shell.CreateShortcut(path);
            try
            {
                shortcut.TargetPath = Exe;
                shortcut.Arguments = arguments;
                shortcut.WorkingDirectory = Home;
                shortcut.IconLocation = Exe + ",0";
                shortcut.Description = description;
                shortcut.Save();
            }
            finally { Marshal.FinalReleaseComObject(shortcut); Marshal.FinalReleaseComObject(shell); }
        }
        public static void SetStartup(bool enabled)
        {
            if (enabled) SetShortcut(StartupLink, "--autostart", "登录后运行代理托盘工具，等待 FlClash 就绪并将 ChatGPT 收起到托盘");
            else if (File.Exists(StartupLink)) File.Delete(StartupLink);
        }
        public static async Task<string> CheckInternet(string proxyUrl)
        {
            return await Task.Run(() =>
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create("https://auth.openai.com/");
                request.Proxy = new WebProxy(proxyUrl, false);
                request.Method = "HEAD";
                request.AllowAutoRedirect = false;
                request.Timeout = 12000;
                request.ReadWriteTimeout = 12000;
                request.UserAgent = "ChatGPTProxyTray/1.0";
                try
                {
                    using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                        return "收到 OpenAI 响应 · HTTP " + (int)response.StatusCode;
                }
                catch (WebException error)
                {
                    using (HttpWebResponse response = error.Response as HttpWebResponse)
                    {
                        if (response != null && (int)response.StatusCode != 407)
                            return "收到 HTTP " + (int)response.StatusCode + " · 仍需在 ChatGPT 中确认可用";
                    }
                    return "连接失败 · 请检查 FlClash 节点和规则（" + error.Status + "）";
                }
                finally { request.Abort(); }
            });
        }
    }

    public class StatusWindow : Form
    {
        readonly Label gpt, proxy, port, startup, globals, note, internet;
        readonly Button launch, test;
        public Action LaunchAction, RefreshAction, TestAction;
        public StatusWindow()
        {
            SuspendLayout();
            Text = "ChatGPT 独立代理 · 状态";
            Font = new Font("Microsoft YaHei UI", 10F);
            AutoScaleDimensions = new SizeF(7F, 17F);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(660, 535);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(245, 247, 250);
            Icon = Icon.ExtractAssociatedIcon(Core.Exe);
            Label heading = new Label { Text = "ChatGPT 独立代理", Font = new Font(Font.FontFamily, 19F, FontStyle.Bold), AutoSize = true, Location = new Point(26, 22) };
            Controls.Add(heading);
            Controls.Add(new Label { Text = "代理仅传给 ChatGPT 及其子进程，其他应用不受本工具影响。", AutoSize = true, ForeColor = Color.DimGray, Location = new Point(28, 67) });
            Panel card = new Panel { BackColor = Color.White, Location = new Point(26, 106), Size = new Size(608, 238) };
            Controls.Add(card);
            gpt = Row(card, 18, "ChatGPT");
            proxy = Row(card, 61, "GPT 代理设置");
            port = Row(card, 104, "FlClash 端口");
            startup = Row(card, 147, "登录自启动");
            globals = Row(card, 190, "全局代理变量");
            internet = new Label { Font = Font, Text = "OpenAI 连接：尚未检测", Location = new Point(28, 361), Size = new Size(603, 25), AutoEllipsis = true };
            Controls.Add(internet);
            Controls.Add(new Label { Text = "端口可连接不代表节点可用；连接测试也不代表每次对话都经过代理。", Location = new Point(28, 390), Size = new Size(606, 24), ForeColor = Color.DimGray, Font = new Font(Font.FontFamily, 9F) });
            note = new Label { Font = Font, Text = "正在检查状态…", Location = new Point(28, 421), Size = new Size(602, 36), ForeColor = Color.FromArgb(84, 96, 112), AutoEllipsis = true };
            Controls.Add(note);
            launch = new Button { Text = "打开代理版 ChatGPT", Location = new Point(27, 472), Size = new Size(190, 38), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(16, 120, 103), ForeColor = Color.White };
            launch.FlatAppearance.BorderSize = 0;
            launch.Click += delegate { if (LaunchAction != null) LaunchAction(); };
            Controls.Add(launch);
            test = new Button { Text = "检测 OpenAI 连接", Location = new Point(227, 472), Size = new Size(170, 38) };
            test.Click += delegate { if (TestAction != null) TestAction(); };
            Controls.Add(test);
            Button refresh = new Button { Text = "刷新", Location = new Point(407, 472), Size = new Size(94, 38) };
            refresh.Click += delegate { if (RefreshAction != null) RefreshAction(); };
            Controls.Add(refresh);
            Button hide = new Button { Text = "隐藏", Location = new Point(511, 472), Size = new Size(122, 38) };
            hide.Click += delegate { Hide(); };
            Controls.Add(hide);
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
            Resize += delegate { if (WindowState == FormWindowState.Minimized) Hide(); };
            ResumeLayout(false);
        }
        Label Row(Panel panel, int y, string caption)
        {
            panel.Controls.Add(new Label { Font = Font, Text = caption, Location = new Point(18, y + 2), Size = new Size(126, 26), ForeColor = Color.DimGray });
            Label value = new Label { Font = Font, Text = "检查中…", Location = new Point(146, y), Size = new Size(445, 33), AutoEllipsis = true };
            panel.Controls.Add(value);
            return value;
        }
        public void Render(Snapshot s, bool launching, string action)
        {
            gpt.Text = s.GptText;
            gpt.ForeColor = s.Apps.Count > 0 ? Color.FromArgb(16, 120, 103) : Color.DimGray;
            proxy.Text = s.ProxyText;
            proxy.ForeColor = s.Apps.Count > 0 && s.Managed == null ? Color.FromArgb(154, 95, 0) : Color.FromArgb(32, 49, 66);
            port.Text = s.PortReady ? "可连接 · " + s.ProxyUrl : "未就绪 · " + s.ProxyUrl;
            port.ForeColor = s.PortReady ? Color.FromArgb(16, 120, 103) : Color.FromArgb(174, 60, 52);
            startup.Text = s.StartupEnabled ? "已启用 · 登录后启动 GPT 并收起到托盘" : "未启用";
            globals.Text = s.GlobalProxy ? "检测到全局变量，其他应用可能受影响" : "未设置 · 本工具仅给 GPT 传入代理";
            globals.ForeColor = s.GlobalProxy ? Color.FromArgb(154, 95, 0) : Color.DimGray;
            note.Text = action;
            launch.Enabled = !launching;
            launch.Text = launching ? "正在等待 / 启动…" : "打开代理版 ChatGPT";
        }
        public void InternetState(string text, bool busy) { internet.Text = "OpenAI 连接：" + text; test.Enabled = !busy; }
    }

    public sealed class TrayContext : ApplicationContext
    {
        readonly StatusWindow window = new StatusWindow();
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly ToolStripMenuItem gptItem, proxyItem, portItem, startupItem;
        readonly EventWaitHandle launchEvent, showEvent, quitEvent;
        readonly List<RegisteredWaitHandle> listeners = new List<RegisteredWaitHandle>();
        Settings settings = Core.LoadSettings();
        Snapshot snapshot = new Snapshot { ProxyUrl = Core.Proxy(Core.LoadSettings()) };
        bool refreshing, launching, exiting, testing;
        CancellationTokenSource startupTrayHider;
        string actionText = "关闭此窗口后继续驻留托盘。";

        public TrayContext(bool autostart, bool launchNow, bool show)
        {
            IntPtr handle = window.Handle;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Font = new Font("Microsoft YaHei UI", 9F);
            menu.Items.Add("ChatGPT 独立代理", null, delegate { ShowStatus(); });
            menu.Items.Add(new ToolStripSeparator());
            gptItem = new ToolStripMenuItem("ChatGPT：检查中…") { Enabled = false };
            proxyItem = new ToolStripMenuItem("GPT 代理：检查中…") { Enabled = false };
            portItem = new ToolStripMenuItem("FlClash：检查中…") { Enabled = false };
            menu.Items.AddRange(new ToolStripItem[] { gptItem, proxyItem, portItem, new ToolStripSeparator() });
            menu.Items.Add("打开代理版 ChatGPT", null, delegate { StartChatGpt(false); });
            menu.Items.Add("查看详细状态", null, delegate { ShowStatus(); });
            menu.Items.Add("检测 OpenAI 连接", null, delegate { CheckInternet(); });
            menu.Items.Add("设置代理端口…", null, delegate { ConfigurePort(); });
            startupItem = new ToolStripMenuItem("登录后启动工具并将 GPT 收起到托盘");
            startupItem.Click += delegate
            {
                try { Core.SetStartup(!File.Exists(Core.StartupLink)); RefreshStatus(); }
                catch (Exception error) { Fail(error.Message, true); }
            };
            menu.Items.Add(startupItem);
            menu.Items.Add("打开工具文件夹", null, delegate { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Core.Home + "\"") { UseShellExecute = true }); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出托盘工具（保留 GPT）", null, delegate { ExitThread(); });
            tray = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Core.Exe), ContextMenuStrip = menu, Text = "ChatGPT 独立代理 · 检查中", Visible = true };
            tray.DoubleClick += delegate { ShowStatus(); };
            window.LaunchAction = delegate { StartChatGpt(false); };
            window.RefreshAction = RefreshStatus;
            window.TestAction = CheckInternet;
            launchEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Core.Key + "-Launch");
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Core.Key + "-Show");
            quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Core.Key + "-Quit");
            Listen(launchEvent, delegate { StartChatGpt(false); });
            Listen(showEvent, ShowStatus);
            Listen(quitEvent, ExitThread);
            timer.Interval = 4000;
            timer.Tick += delegate { RefreshStatus(); };
            timer.Start();
            Core.Log("Tray started. Mode=" + (autostart ? "autostart" : "manual"));
            window.BeginInvoke(new Action(delegate
            {
                RefreshStatus();
                if (show) ShowStatus();
                if (autostart || launchNow) StartChatGpt(autostart);
            }));
        }
        void Listen(EventWaitHandle signal, Action callback)
        {
            listeners.Add(ThreadPool.RegisterWaitForSingleObject(signal, delegate { Post(callback); }, null, Timeout.Infinite, false));
        }
        void Post(Action callback)
        {
            if (exiting || window.IsDisposed) return;
            try { window.BeginInvoke(new Action(delegate { if (!exiting) callback(); })); } catch (InvalidOperationException) { }
        }
        public void ShowStatus() { window.Show(); window.WindowState = FormWindowState.Normal; window.Activate(); RefreshStatus(); }
        async void RefreshStatus()
        {
            if (refreshing || exiting) return;
            refreshing = true;
            try
            {
                Snapshot next = await Task.Run(() => Core.Inspect(settings));
                if (exiting) return;
                snapshot = next;
                PaintStatus();
            }
            catch (Exception error) { Core.Log("Refresh failed: " + error.Message); }
            finally { refreshing = false; }
        }
        void PaintStatus()
        {
            if (exiting) return;
            window.Render(snapshot, launching, actionText);
            gptItem.Text = "ChatGPT：" + snapshot.GptText;
            proxyItem.Text = "GPT 代理：" + (snapshot.Apps.Count == 0 ? "下次启动时设置" : snapshot.Managed == null ? "无法确认当前实例" : "已由工具设置");
            portItem.Text = "FlClash 端口：" + (snapshot.PortReady ? "可连接" : "未就绪") + " · " + settings.Port;
            startupItem.Checked = snapshot.StartupEnabled;
            tray.Text = "ChatGPT " + (snapshot.Apps.Count > 0 ? "运行中" : "未运行") + " | 代理端口" + (snapshot.PortReady ? "可连接" : "未就绪");
        }
        async void StartChatGpt(bool automatic)
        {
            if (!automatic && startupTrayHider != null) startupTrayHider.Cancel();
            if (launching || exiting) return;
            launching = true;
            try
            {
                List<AppInfo> apps = await Task.Run(() => Core.GetApps());
                if (exiting) return;
                if (apps.Count > 0)
                {
                    LaunchRecord record = Core.Read<LaunchRecord>("launch-state.json");
                    bool managed = apps.Any(a => Core.Matches(record, a));
                    actionText = managed ? "ChatGPT 已运行，已保留原实例。" : "ChatGPT 已运行，无法确认本次代理设置；完全退出后再从本工具打开。";
                    if (!automatic)
                    {
                        bool restored = apps.OrderByDescending(a => Core.Matches(record, a)).Any(a => Core.RestoreAppWindow(a, record));
                        if (!restored)
                        {
                            // The app may have destroyed its last window while keeping its tray.
                            // Its normal second-instance handler recreates/reveals the window.
                            using (Process activation = Process.Start(Core.AppStartInfo(apps[0].Executable, Core.Proxy(settings)))) { }
                        }
                        if (!managed) MessageBox.Show(actionText, "ChatGPT 独立代理", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    Core.Log(managed ? "Existing managed instance retained." : "Existing external instance retained; proxy settings unknown.");
                    return;
                }
                string proxyUrl = Core.Proxy(settings);
                actionText = automatic ? "等待 FlClash 端口就绪，最多三分钟…" : "正在连接 FlClash 端口…";
                PaintStatus();
                Stopwatch watch = Stopwatch.StartNew();
                bool ready;
                do
                {
                    ready = await Task.Run(() => Core.Probe(proxyUrl, 800));
                    if (exiting) return;
                    if (ready) break;
                    if (watch.Elapsed.TotalSeconds >= (automatic ? 180 : 5)) break;
                    await Task.Delay(2000);
                } while (!exiting);
                if (!ready) throw new Exception("FlClash 代理端口未就绪。请打开 FlClash，再从托盘菜单打开 ChatGPT。");
                actionText = "正在读取商店版安装位置并启动 ChatGPT…";
                PaintStatus();
                string executable = await Task.Run(() => Core.ResolveApp());
                if (exiting) return;
                if ((await Task.Run(() => Core.GetApps())).Count > 0)
                {
                    actionText = "ChatGPT 已在等待期间启动，已保留原实例。";
                    return;
                }
                using (Process app = Core.StartApp(executable, proxyUrl, automatic))
                {
                    LaunchRecord record = new LaunchRecord { Pid = app.Id, StartTicks = app.StartTime.ToUniversalTime().Ticks, Executable = executable, ProxyUrl = proxyUrl };
                    Core.Save("launch-state.json", record);
                    Core.Log("ChatGPT launched. PID=" + record.Pid + " proxy=" + proxyUrl + " trayStartup=" + automatic);
                    actionText = automatic ? "已设置代理，正在将 ChatGPT 收起到托盘。" : "已为 ChatGPT 设置代理并发出启动请求。";
                    if (automatic) HideNewStartupToTray(record);
                }
                await Task.Delay(1500);
                if (!exiting && (await Task.Run(() => Core.GetApps())).Count == 0)
                    throw new Exception("ChatGPT 启动后退出了。请查看工具日志或稍后重试。");
            }
            catch (Exception error) { Fail(error.Message, !automatic); }
            finally { launching = false; if (!exiting) { PaintStatus(); RefreshStatus(); } }
        }
        async void HideNewStartupToTray(LaunchRecord record)
        {
            CancellationTokenSource source = new CancellationTokenSource();
            startupTrayHider = source;
            try
            {
                bool hidden = await Core.HideStartupWindowToTray(record, source.Token);
                if (exiting || source.IsCancellationRequested) return;
                if (hidden) Core.Save("launch-state.json", record);
                actionText = hidden ? "ChatGPT 已带代理收起到托盘，任务栏不保留运行窗口。" : "ChatGPT 已发出启动请求，未确认收起到托盘；可查看当前运行状态。";
                Core.Log("Startup window hidden to tray=" + hidden + " PID=" + record.Pid);
                PaintStatus();
                RefreshStatus();
            }
            catch (Exception error) { Core.Log("Startup tray hiding failed: " + error.Message); }
            finally
            {
                if (startupTrayHider == source) startupTrayHider = null;
                source.Dispose();
            }
        }
        void Fail(string text, bool dialog)
        {
            actionText = text;
            Core.Log("Error: " + text);
            if (exiting) return;
            if (dialog) MessageBox.Show(text, "ChatGPT 独立代理", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else { tray.BalloonTipTitle = "ChatGPT 独立代理"; tray.BalloonTipText = text; tray.ShowBalloonTip(5000); }
        }
        async void CheckInternet()
        {
            if (testing || exiting) return;
            testing = true;
            ShowStatus();
            window.InternetState("正在通过 FlClash 检测…", true);
            try
            {
                string result = await Core.CheckInternet(Core.Proxy(settings));
                if (!exiting) window.InternetState(result, false);
                Core.Log("Connection test: " + result);
            }
            catch (Exception error) { if (!exiting) window.InternetState("检测失败 · " + error.Message, false); }
            finally { testing = false; }
        }
        void ConfigurePort()
        {
            using (Form dialog = new Form { Text = "设置 FlClash 代理端口", Font = window.Font, ClientSize = new Size(375, 160), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen })
            {
                dialog.Controls.Add(new Label { Text = "本地 HTTP / 混合端口（127.0.0.1）", AutoSize = true, Location = new Point(20, 20) });
                NumericUpDown port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = settings.Port, Location = new Point(23, 58), Width = 180 };
                dialog.Controls.Add(port);
                Button save = new Button { Text = "保存", DialogResult = DialogResult.OK, Location = new Point(255, 108), Size = new Size(95, 32) };
                dialog.Controls.Add(save);
                dialog.AcceptButton = save;
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    try
                    {
                        settings = new Settings { Port = (int)port.Value };
                        Core.Save("settings.json", settings);
                        actionText = "端口已保存；已运行的 ChatGPT 需要完全退出后重新打开才能使用新端口。";
                        window.InternetState("端口已更改，请重新检测", false);
                        RefreshStatus();
                    }
                    catch (Exception error) { Fail(error.Message, true); }
                }
            }
        }
        protected override void ExitThreadCore()
        {
            exiting = true;
            if (startupTrayHider != null) startupTrayHider.Cancel();
            timer.Stop(); timer.Dispose();
            foreach (RegisteredWaitHandle listener in listeners) listener.Unregister(null);
            launchEvent.Dispose(); showEvent.Dispose(); quitEvent.Dispose();
            tray.Visible = false;
            tray.Dispose();
            window.Dispose();
            Core.Log("Tray exited; ChatGPT was left running.");
            base.ExitThreadCore();
        }
    }
    static class Native
    {
        [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
        delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

        internal static bool IsOwnedWindow(IntPtr window, int processId)
        {
            if (window == IntPtr.Zero || !IsWindow(window)) return false;
            uint actualId; GetWindowThreadProcessId(window, out actualId);
            return actualId == (uint)processId;
        }
        internal static IntPtr FindAppWindow(int processId)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr window, IntPtr parameter)
            {
                if (!IsOwnedWindow(window, processId) || GetWindow(window, 4) != IntPtr.Zero || GetWindowTextLength(window) == 0) return true;
                StringBuilder name = new StringBuilder(256);
                GetClassName(window, name, name.Capacity);
                // Skip IME and message helper windows. Include WinForms for the test fixture.
                if (!name.ToString().StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal) &&
                    !name.ToString().StartsWith("WindowsForms10.Window.", StringComparison.Ordinal)) return true;
                if (IsWindowVisible(window)) { found = window; return false; }
                if (found == IntPtr.Zero) found = window;
                return true;
            }, IntPtr.Zero);
            return found;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo
        {
            public int Size;
            public string Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XChars, YChars, FillAttribute, Flags;
            public short ShowWindow, ReservedSize;
            public IntPtr ReservedPointer, StandardInput, StandardOutput, StandardError;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInformation { public IntPtr Process, Thread; public int ProcessId, ThreadId; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment,
            string workingDirectory, ref StartupInfo startupInfo, out ProcessInformation processInformation);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        internal static Process StartMinimized(ProcessStartInfo info)
        {
            // .NET Framework ignores WindowStyle when UseShellExecute=false. Supply both
            // the private environment and STARTUPINFO directly to CreateProcessW instead.
            string[] keys = info.EnvironmentVariables.Keys.Cast<string>().OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
            StringBuilder block = new StringBuilder();
            foreach (string key in keys) block.Append(key).Append('=').Append(info.EnvironmentVariables[key]).Append('\0');
            block.Append('\0');
            IntPtr environment = Marshal.StringToHGlobalUni(block.ToString());
            ProcessInformation created = new ProcessInformation();
            try
            {
                StartupInfo startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)), Flags = 1, ShowWindow = 7 };
                StringBuilder arguments = new StringBuilder("\"" + info.FileName + "\"");
                if (!string.IsNullOrWhiteSpace(info.Arguments)) arguments.Append(' ').Append(info.Arguments);
                if (!CreateProcess(info.FileName, arguments, IntPtr.Zero, IntPtr.Zero, false, 0x400, environment,
                    info.WorkingDirectory, ref startup, out created))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                return Process.GetProcessById(created.ProcessId);
            }
            finally
            {
                if (created.Thread != IntPtr.Zero) CloseHandle(created.Thread);
                if (created.Process != IntPtr.Zero) CloseHandle(created.Process);
                Marshal.FreeHGlobal(environment);
            }
        }
    }
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 2 && args[0] == "--diagnose")
            {
                try
                {
                    Snapshot s = Core.Inspect(Core.LoadSettings());
                    File.WriteAllText(args[1], Core.Json.Serialize(new { s.ProxyUrl, s.PortReady, s.StartupEnabled, s.GlobalProxy, s.InTray, AppCount = s.Apps.Count, s.GptText, s.ProxyText, ManagedPid = s.Managed == null ? 0 : s.Managed.Pid, Executable = Core.ResolveApp() }), Encoding.UTF8);
                    return 0;
                }
                catch (Exception error) { Core.Log(error.ToString()); return 1; }
            }
            bool created;
            using (Mutex mutex = new Mutex(true, Core.Key, out created))
            {
                if (!created)
                {
                    if (args.Contains("--autostart")) return 0;
                    string suffix = args.Contains("--quit") ? "-Quit" : args.Contains("--launch") ? "-Launch" : "-Show";
                    for (int i = 0; i < 20; i++)
                    {
                        try { using (EventWaitHandle signal = EventWaitHandle.OpenExisting(Core.Key + suffix)) { signal.Set(); return 0; } }
                        catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(100); }
                    }
                    return 1;
                }
                if (args.Contains("--quit")) { mutex.ReleaseMutex(); return 0; }
                try
                {
                    Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) { Core.Log(e.Exception.ToString()); };
                    Application.Run(new TrayContext(args.Contains("--autostart"), args.Contains("--launch"), !args.Contains("--autostart") && !args.Contains("--launch")));
                    return 0;
                }
                catch (Exception error)
                {
                    Core.Log(error.ToString());
                    if (!args.Contains("--autostart")) MessageBox.Show(error.Message, "ChatGPT 独立代理", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }
}
