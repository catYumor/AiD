using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EsportsDirector.Core;
using EsportsDirector.Diagnostics;
using EsportsDirector.Platform;

namespace EsportsDirector;

public partial class App : Application
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private const int AttachParentProcess = -1;

    private SingleInstance? _singleInstance;
    private UI.MainWindow? _mainWindow;

    /// <summary>本次启动时的数据目录迁移结果（自动化模式下为 null：自检不碰真实 %APPDATA%）。</summary>
    private DataMigration.Result? _startupMigration;

    /// <summary>主窗口启动时读它，把"已迁移"这句可读提示写进状态栏。</summary>
    internal DataMigration.Result? StartupMigration => _startupMigration;

    /// <summary>
    /// 自动化模式（`--selftest` / `--screenshot` / `--bp-shot` / `--tone`）：进程里**一律不弹模态框**。
    ///
    /// 2.1.0 出过一次事故：自检清理阶段删掉带联动音频的视频源，`MainWindow.RemoveSource` 弹了
    /// "会同时移除它的联动音频…继续？"的确认框 —— 模态框等一个永远没人点的按钮，整条自检挂死。
    /// 修完具体那处之后，这里再加一道进程级兜底：确认框当"是"、提示框不打，避免以后任何测试路径再撞上。
    /// </summary>
    internal static bool AutomationMode { get; private set; }

    /// <summary>2.3.3：截图/自检时强制启用新右栏布局（--newflow）。</summary>
    internal static bool NewFlowMode { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogCrash("AppDomain.UnhandledException", args.ExceptionObject as Exception);
        DispatcherUnhandledException += (_, args) =>
            LogCrash("DispatcherUnhandledException", args.Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
            LogCrash("UnobservedTaskException", args.Exception);

        AutomationMode = SingleInstance.IsAutomationMode(e.Args);
        NewFlowMode = e.Args.Any(a => a.Equals("--newflow", StringComparison.OrdinalIgnoreCase));

        // 所有二级窗口（选手信息 / 跳转 / Picker / 编辑器…）统一用 DWM 深色标题栏。
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnAnyWindowLoaded));

        RedirectTempDirectory();

        // 数据目录解析 + 便携模式初始化（在旧目录迁移 / 读工程之前）：
        // 便携 / --data 模式会在这里补齐缺失的 pools.json / rules.json，并写一行"数据目录：…（便携）"日志。
        InitializeDataDirectory();

        // 单实例守卫：**只拦"正常启动 GUI"**。
        // 自检 / 放测试音 / 截图属于自动化模式，一律放行 —— 否则开发期没法在程序开着的时候跑验证。
        if (!SingleInstance.IsAutomationMode(e.Args))
        {
            // 产品从 EsportsDirector 改名为 AiD：%APPDATA%\EsportsDirector → %APPDATA%\AiD。
            // 新目录不存在或为空时把旧目录**复制**过来；旧目录一律保留（里面可能还有 record 等），
            // 失败只写日志、不阻断启动。自动化模式（自检 / 截图 / 放音）不碰真实 %APPDATA%。
            if (AppPaths.ShouldMigrateLegacyData)
            {
                _startupMigration = DataMigration.MigrateIfNeeded();
                LogMigration(_startupMigration);
            }
            else
            {
                // 便携 / --data 模式：不读写 %APPDATA%，也不做旧目录迁移（避免污染用户漫游目录）。
                LogStartup($"跳过 %APPDATA% 旧目录迁移（{AppPaths.DataSourceText}模式不读写 AppData）");
            }

            _singleInstance = new SingleInstance();
            if (!_singleInstance.IsFirstInstance)
            {
                // 已经有 GUI 实例在跑：请它把自己弹到前台，然后本进程立刻退出（退出码 0，不是错误）
                _singleInstance.SignalFirstInstance();
                Shutdown(0);
                return;
            }

            _singleInstance.ShowRequested += BringMainWindowToFront;
            _singleInstance.StartListening();
        }

#if !AID_NO_SELFTEST
        if (e.Args.Any(a => a.StartsWith("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            // WinExe 没有控制台，尽量挂到父进程的控制台上；挂不上也不影响，自检会写日志文件
            TryAttachConsole();

            // --show：先显示一个真实窗口再自检。
            // 用途：Windows 对未打包应用的首次屏幕捕捉会要弹一次系统授权框，
            // 无窗口进程弹不出来会被直接拒（E_ACCESSDENIED）。带窗口才能区分这两种情况。
            if (e.Args.Any(a => a.Equals("--show", StringComparison.OrdinalIgnoreCase)))
            {
                RunSelfTestWithWindow(e.Args);
                return;
            }

            int exitCode = SelfTest.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(a => a.StartsWith("--tone", StringComparison.OrdinalIgnoreCase)))
        {
            TryAttachConsole();
            Shutdown(SelfTest.RunTonePlayer(e.Args));
            return;
        }

        if (e.Args.Any(a => a.StartsWith("--bp-shot", StringComparison.OrdinalIgnoreCase)))
        {
            TryAttachConsole();
            Shutdown(Diagnostics.BpShot.Run(e.Args));
            return;
        }

        if (e.Args.Any(a => a.StartsWith("--screenshot", StringComparison.OrdinalIgnoreCase)))
        {
            TryAttachConsole();
            ScreenshotMode.Run(e.Args);
            return;
        }
#else
        // 发布版不包含自检工具；自动化参数直接拒绝，避免误弹出主窗口。
        if (e.Args.Any(a => a.StartsWith("--selftest", StringComparison.OrdinalIgnoreCase)
                            || a.StartsWith("--tone", StringComparison.OrdinalIgnoreCase)
                            || a.StartsWith("--bp-shot", StringComparison.OrdinalIgnoreCase)
                            || a.StartsWith("--screenshot", StringComparison.OrdinalIgnoreCase)))
        {
            TryAttachConsole();
            Console.Error.WriteLine("此发布版不包含自检 / 截图工具。");
            Shutdown(2);
            return;
        }
#endif

        base.OnStartup(e);
        _mainWindow = new UI.MainWindow();
        MainWindow = _mainWindow;
        _mainWindow.Show();
    }

    /// <summary>
    /// 第二个实例请求"把已有窗口弹到前台"时调用（在监听线程上触发）。
    /// 注意 <c>SetForegroundWindow</c> 受前台锁定限制，可能只闪任务栏 —— 详见 NativeMethods.BringToFront。
    /// </summary>
    private void BringMainWindowToFront()
    {
        var window = _mainWindow;
        if (window == null || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

        try
        {
            Dispatcher.Invoke(() =>
            {
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
                NativeMethods.BringToFront(new WindowInteropHelper(window).Handle);
            });
        }
        catch
        {
            // 退出过程中的竞态，忽略
        }
    }

    /// <summary>
    /// 所有 Window 加载后统一打开 DWM 深色标题栏。
    /// 主窗口自己原本就会设置一次；这里保证二级窗口（选手信息、跳转、Picker、编辑器等）不再是白色标题栏。
    /// </summary>
    private static void OnAnyWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window) return;
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        int enabled = 1;
        int hr = NativeMethods.DwmSetWindowAttribute(
            hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref enabled, sizeof(int));
        if (hr != 0)
        {
            NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE_LEGACY, ref enabled, sizeof(int));
        }

        // 标题栏文字/边框跟随深色模式；失败不影响窗口内容。
        int borderColor = 0x00000000; // COLORREF black
        NativeMethods.DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        _singleInstance = null;
        base.OnExit(e);
    }

    /// <summary>
    /// 数据目录解析之后的第一步：
    ///   · 便携 / --data 模式：确保 data 目录存在，缺 pools.json / rules.json 就按内置默认值生成
    ///     （**只写这个数据目录，绝不写 %APPDATA%**）；
    ///   · AppData 模式：保持老行为（首次运行不落盘，迁移逻辑照旧）。
    /// 初始化失败只记日志，不阻断启动。
    /// </summary>
    private static void InitializeDataDirectory()
    {
        string summary = AppPaths.DataDirectorySummary + " · " + AppPaths.DataDirectoryReason;
        if (AppPaths.UsesAppData)
        {
            LogStartup(summary);
            return;
        }

        var init = AppPaths.EnsureDefaultDataFiles(AppPaths.DataDirectory);
        LogStartup(summary + " · " + init.Describe());
        if (!init.Ok)
            LogStartup("数据目录初始化不完整（启动继续）：" + string.Join("；", init.Errors));
    }

    /// <summary>启动信息落盘（artifacts\startup.log）：数据目录来源 / 便携初始化结果。失败不影响启动。</summary>
    private static void LogStartup(string message)
    {
        try
        {
            string path = Path.Combine(AppPaths.ArtifactsDirectory, "startup.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志写不了也不影响启动
        }
    }

    /// <summary>
    /// 把本进程的临时目录指到程序目录下的 <c>temp</c> 子目录。
    ///
    /// **为什么必须这么做（这是实测踩到的坑）**：ClosedXML（Excel 读写）在打开 / 保存工作簿时
    /// 会在 <c>%TEMP%</c> 下建临时文件。而程序所在目录如果带 **Low 强制完整性标签**（例如直接从
    /// <c>D:\workspace</c> 里跑编译产物），进程完整性就是 Low，按 Windows 的 no-write-up 规则
    /// **写不进 Medium 完整性的 <c>%TEMP%</c>**，于是导入 / 导出模板会失败在
    /// 「Access to the path '…\Temp\tmpXXXX.tmp' is denied」。
    /// 指到程序自己的目录后，临时文件与进程同处一个完整性级别，任何部署位置都能用；
    /// 同时也更符合本程序"整个文件夹拷走即可"的可迁移设计。
    /// 失败不影响别的功能（无非是回到系统临时目录的旧行为）。
    /// </summary>
    private static void RedirectTempDirectory()
    {
        try
        {
            string temp = Path.Combine(AppPaths.BaseDirectory, "temp");
            Directory.CreateDirectory(temp);
            // 这三个 .NET 都要看；Path.GetTempPath() 优先取 TMP，其次 TEMP
            Environment.SetEnvironmentVariable("TMP", temp);
            Environment.SetEnvironmentVariable("TEMP", temp);
            Environment.SetEnvironmentVariable("TMPDIR", temp);
        }
        catch
        {
            // 建不出来就沿用系统临时目录，不阻塞启动
        }
    }

    private static void TryAttachConsole()
    {
        try
        {
            if (!AttachConsole(AttachParentProcess)) return;
            var stdout = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
            Console.SetOut(stdout);
        }
        catch
        {
            // 忽略：日志文件才是可靠出口
        }
    }

    /// <summary>迁移成功 / 失败都往 artifacts\migration.log 写一行（用户排查时能看到发生了什么）。</summary>
    private static void LogMigration(DataMigration.Result result)
    {
        if (!result.Migrated && !result.Failed) return;

        try
        {
            string path = Path.Combine(AppPaths.ArtifactsDirectory, "migration.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {result.Message}{Environment.NewLine}");
        }
        catch
        {
            // 日志写不了也不影响启动
        }
    }

    /// <summary>崩溃现场落盘。原生崩溃（AV）不会走到这里，但托管异常会被记下来。</summary>
    private static void LogCrash(string source, Exception? exception)
    {
        try
        {
            string path = Path.Combine(AppPaths.ArtifactsDirectory, "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // 连崩溃日志都写不了就只能放弃
        }
    }

#if !AID_NO_SELFTEST
    /// <summary>
    /// 带窗口跑自检：UI 线程负责泵消息（这样系统授权框/窗口才有活着的宿主），
    /// 自检本体跑在后台线程上，跑完自动关闭。
    /// </summary>
    private void RunSelfTestWithWindow(string[] args)
    {
        var window = new Window
        {
            Title = "AiD 自检宿主窗口",
            Width = 520,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = System.Windows.Media.Brushes.Black,
            Content = new System.Windows.Controls.TextBlock
            {
                Text = "自检正在运行，请勿关闭本窗口。\n如果弹出系统授权对话框，请点「允许」。",
                Foreground = System.Windows.Media.Brushes.White,
                Margin = new Thickness(16),
                TextWrapping = TextWrapping.Wrap,
            },
        };
        window.Show();

        int exitCode = 0;
        var thread = new Thread(() =>
        {
            try { exitCode = SelfTest.Run(args); }
            catch { exitCode = 99; }
            finally { Dispatcher.Invoke(() => Shutdown(exitCode)); }
        })
        {
            IsBackground = true,
            Name = "AiD-SelfTest",
        };
        thread.Start();
    }
#endif
}
