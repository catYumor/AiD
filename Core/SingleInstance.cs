using System.Threading;

namespace EsportsDirector.Core;

/// <summary>
/// 单实例守卫。
///
/// 目的：防止用户把程序开两份 —— 那会让两路同时抓同一个麦克风、两份预览各自占 GPU，
/// 而且关窗时两份都会去覆写同一个工程文件。
///
/// **只对"正常启动 GUI"生效**。带 <see cref="AutomationSwitches"/> 里任意开关启动的进程
/// （自检 / 放测试音 / 截图）**一律放行**，因为它们是无界面的短命进程，
/// 而且开发期经常需要在程序开着的时候跑自检（本项目所有验证都依赖这一点）。
///
/// 第二个实例的行为：给第一个实例发一个信号，让它把自己弹到前台，然后自己立刻退出（退出码 0，不是错误）。
///
/// 名字用 `Local\` 前缀 = **按登录会话**隔离：同一个用户的多台远程桌面会话各自可以开一份，
/// 同会话内仍然只允许一份。
/// </summary>
public sealed class SingleInstance : IDisposable
{
    /// <summary>互斥体名。改名字会让新旧版本互相看不见（相当于各自单实例）。</summary>
    public const string MutexName = @"Local\AiD.SingleInstance.v1";

    /// <summary>"把已有实例弹到前台"的信号名。</summary>
    public const string ShowEventName = @"Local\AiD.ShowInstance.v1";

    /// <summary>这些开关属于自动化模式，不受单实例限制。</summary>
    public static readonly string[] AutomationSwitches =
    {
        "--selftest", "--tone", "--screenshot", "--bp-shot", "--newflow",
    };

    private readonly Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private Thread? _listener;
    private volatile bool _disposed;

    public SingleInstance()
    {
        try
        {
            _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
            IsFirstInstance = createdNew;
        }
        catch (Exception ex)
        {
            // 拿不到互斥体（例如已有实例属于别的用户或更高完整性级别）时**失败即放行**：
            // 宁可多开一个，也不要把用户挡在门外。
            Failure = ex.Message;
            IsFirstInstance = true;
        }

        if (IsFirstInstance)
        {
            try
            {
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            }
            catch
            {
                // 建不出信号对象不影响单实例判定，只是失去"弹到前台"的能力
                _showEvent = null;
            }
        }
    }

    /// <summary>本进程是不是第一个 GUI 实例。false = 已经有一个在跑，调用方应当发信号后退出。</summary>
    public bool IsFirstInstance { get; }

    /// <summary>互斥体创建失败时的原因（此时按"第一个实例"处理）。</summary>
    public string? Failure { get; }

    /// <summary>收到"弹到前台"请求（在后台监听线程上触发）。</summary>
    public event Action? ShowRequested;

    /// <summary>参数里是否含自动化开关（这些模式不受单实例限制）。</summary>
    public static bool IsAutomationMode(IEnumerable<string> args)
        => args.Any(a => AutomationSwitches.Any(s => a.StartsWith(s, StringComparison.OrdinalIgnoreCase)));

    /// <summary>当前会话里是否已经有 GUI 实例在跑（不需要互斥体，纯探测）。</summary>
    public static bool IsInstanceRunning()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out EventWaitHandle? handle))
            {
                handle.Dispose();
                return true;
            }
        }
        catch
        {
            // 事件存在但打不开（权限/完整性不同）也算"有实例"更保守，但无法区分，按没有处理
        }

        return false;
    }

    /// <summary>第一个实例调用：开始监听"弹到前台"请求。</summary>
    public void StartListening()
    {
        if (!IsFirstInstance || _showEvent == null || _listener != null) return;

        _listener = new Thread(ListenLoop)
        {
            IsBackground = true,
            Name = "AiD-SingleInstance",
        };
        _listener.Start();
    }

    private void ListenLoop()
    {
        while (!_disposed)
        {
            try
            {
                // 带超时等待，这样 Dispose 时能干净退出，不需要额外打断手段
                if (!_showEvent!.WaitOne(500)) continue;
            }
            catch
            {
                break;   // 句柄被关闭（退出中）
            }

            if (_disposed) break;

            try
            {
                ShowRequested?.Invoke();
            }
            catch
            {
                // 监听线程上的异常绝不能冒泡
            }
        }
    }

    /// <summary>第二个实例调用：请求第一个实例把自己弹到前台。失败也不影响退出。</summary>
    public void SignalFirstInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out EventWaitHandle? handle))
            {
                using (handle) handle.Set();
            }
        }
        catch
        {
            // 拿不到信号对象就算了：用户至少不会开出第二份
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _showEvent?.Set(); } catch { }          // 让监听线程立刻醒过来
        try { _listener?.Join(TimeSpan.FromMilliseconds(800)); } catch { }
        _listener = null;

        if (IsFirstInstance && _mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { }  // 只有创建它的那个进程拥有所有权
        }

        _showEvent?.Dispose();
        _showEvent = null;
        _mutex?.Dispose();
    }
}
