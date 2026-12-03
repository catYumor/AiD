using System.Diagnostics;
using EsportsDirector.Core;
using NAudio.Wave;

namespace EsportsDirector.Audio;

/// <summary>
/// 应用程序音频捕捉源：抓某个窗口/进程（及其子进程）的声音。
/// 这就是"窗口的音频也要有输入"那条需求的落点 —— 窗口画面走 WindowCaptureSource，
/// 窗口声音走这里，两者各自独立，音量也各自独立。
/// </summary>
public sealed class ApplicationAudioSource : AudioSourceBase
{
    private readonly System.Timers.Timer _processWatch;
    private bool _processAlive = true;

    public ApplicationAudioSource(string name, uint processId, string processName, string windowTitle, string windowClass,
        WasapiInterop.ProcessLoopbackMode mode = WasapiInterop.ProcessLoopbackMode.IncludeTargetProcessTree)
        : base(name, TimeSpan.FromMilliseconds(300))
    {
        ProcessId = processId;
        ProcessName = processName;
        WindowTitle = windowTitle;
        WindowClass = windowClass;
        Mode = mode;

        _processWatch = new System.Timers.Timer(3000) { AutoReset = true };
        _processWatch.Elapsed += (_, _) => CheckProcessAlive();
    }

    public uint ProcessId { get; }

    public string ProcessName { get; }

    public string WindowTitle { get; }

    public string WindowClass { get; }

    public WasapiInterop.ProcessLoopbackMode Mode { get; }

    /// <summary>
    /// 自动联动：这个音频源是"添加窗口捕捉时勾了同时捕捉音频"自动创建的，
    /// 值是那条**视频源**的 <see cref="DirectorSource.Id"/>；删除视频源时按它级联删除。
    /// null = 用户手动添加的独立音频源（删视频源不动它）。
    /// </summary>
    public Guid? LinkedVideoSourceId { get; internal set; }

    /// <summary>按"窗口"命名 / 展示（窗口音频、联动窗口音频）。手动加的"应用音频"为 false。</summary>
    public bool WindowScoped { get; internal set; }

    /// <summary>
    /// 混音条上的类型文字：联动窗口音频 / 窗口音频 / 应用音频三者一眼能分开
    /// （不再统一显示"应用程序音频捕捉"）。
    /// </summary>
    public override string KindText => LinkedVideoSourceId != null
        ? "联动窗口音频"
        : WindowScoped ? "窗口音频" : "应用音频";

    /// <summary>底层进程回环采集对象（诊断用）。</summary>
    public ProcessLoopbackCapture? Loopback => Capture as ProcessLoopbackCapture;

    public override SourceKind Kind => SourceKind.AudioApplication;

    protected override IWaveIn CreateCapture()
    {
        if (!Diagnostics.WindowsCapabilities.SupportsProcessLoopback)
            throw new InvalidOperationException(Diagnostics.WindowsCapabilities.ProcessLoopbackUnavailableReason);

        if (!IsProcessAlive(ProcessId))
            throw new InvalidOperationException($"目标进程已退出（pid {ProcessId} · {ProcessName}）");

        var capture = new ProcessLoopbackCapture(ProcessId, Mode);
        _processWatch.Start();
        return capture;
    }

    private void CheckProcessAlive()
    {
        bool alive = IsProcessAlive(ProcessId);
        if (alive == _processAlive) return;
        _processAlive = alive;
        Status = alive ? "运行中 · 目标进程已重新出现" : $"目标进程已退出（pid {ProcessId}），该路为静音";
    }

    private static bool IsProcessAlive(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    protected override void DisposeCore()
    {
        _processWatch.Stop();
        _processWatch.Dispose();
        base.DisposeCore();
    }
}
