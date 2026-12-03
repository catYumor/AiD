namespace EsportsDirector.Diagnostics;

/// <summary>
/// 系统能力探测。可迁移性的关键一环：程序要能在比开发机更旧/更新的 Windows 上跑，
/// 并且**明确告诉用户"这台机器少什么"**，而不是抛一个看不出所以然的 HRESULT。
///
/// 各功能的最低系统版本：
///   * Windows.Graphics.Capture（窗口/显示器捕捉）：10.0.19041（Windows 10 2004）
///   * 进程回环（应用程序音频捕捉）：**官方**最低 10.0.20348（Windows 11 21H2 / Server 2022）；
///     但同一套 `VAD\Process_Loopback` 激活在**更新到最新累积补丁的 Windows 10 2004+** 上实际可用
///     （OBS 28 / win-capture-audio 也走这条未文档化路径），所以本程序把最低支持降到 10.0.19041，
///     并在 Win10 上标为「实验性」：激活失败时源状态会写「启动失败：…」。
///   * 捕捉去边框（IsBorderRequired）：10.0.20348，且只对打包应用有效 —— 本程序用不到
/// 本项目目标框架是 net10.0-windows10.0.19041.0，所以最老的可用系统就是 Windows 10 2004。
/// </summary>
public static class WindowsCapabilities
{
    public const int MinimumSupportedBuild = 19041;

    /// <summary>本程序实际开放进程回环的最低 build（Windows 10 2004）。</summary>
    public const int ProcessLoopbackBuild = 19041;

    /// <summary>微软文档里进程回环的官方最低 build（20348）；低于它属于未文档化行为。</summary>
    public const int ProcessLoopbackOfficialBuild = 20348;

    public static Version OsVersion { get; } = Environment.OSVersion.Version;

    public static bool IsWindows => OperatingSystem.IsWindows();

    public static bool IsSupportedOs => OperatingSystem.IsWindowsVersionAtLeast(10, 0, MinimumSupportedBuild);

    /// <summary>能不能用 Windows.Graphics.Capture（拿不准时以 GraphicsCaptureSession.IsSupported() 为准）。</summary>
    public static bool SupportsWindowCapture => OperatingSystem.IsWindowsVersionAtLeast(10, 0, MinimumSupportedBuild);

    /// <summary>能不能按进程抓音频（对应 OBS 的"应用程序音频捕捉"）。Win10 2004+ 实验性开放。</summary>
    public static bool SupportsProcessLoopback => OperatingSystem.IsWindowsVersionAtLeast(10, 0, ProcessLoopbackBuild);

    /// <summary>进程回环是否在微软官方支持的系统版本上（20348+，即 Win11 21H2 / Server 2022）。</summary>
    public static bool IsProcessLoopbackOfficial
        => OperatingSystem.IsWindowsVersionAtLeast(10, 0, ProcessLoopbackOfficialBuild);

    /// <summary>Win10 2004–19045 上的实验性提示（界面 / 状态栏用；官方版本返回空串）。</summary>
    public static string ProcessLoopbackExperimentalNote => SupportsProcessLoopback && !IsProcessLoopbackOfficial
        ? "Windows 10 下按进程抓音频为实验性支持：官方 API 要求 build 20348+，请先更新到最新累积补丁；" +
          "若启动失败，改用「音频输出回环」或虚拟声卡（VB-CABLE）方案。"
        : string.Empty;

    public static string Describe()
        => $"Windows {OsVersion}（build {OsVersion.Build}）· " +
           $"窗口捕捉(WGC)={(SupportsWindowCapture ? "可用" : "不可用")} · " +
           $"进程回环(应用音频)={(SupportsProcessLoopback
               ? (IsProcessLoopbackOfficial ? "可用" : "可用（Win10 实验性，官方要求 build 20348+）")
               : $"不可用（需要 build {ProcessLoopbackBuild}+）")}";

    /// <summary>进程回环不可用时给用户的解释（界面直接用）。</summary>
    public static string ProcessLoopbackUnavailableReason
        => $"当前系统 build {OsVersion.Build} 不支持按进程抓音频（最低 Windows 10 2004 / build {ProcessLoopbackBuild}；" +
           $"微软官方要求 build {ProcessLoopbackOfficialBuild}+，Win10 2004+ 为实验性支持，需最新累积补丁）。\n" +
           "替代方案：用「音频输出回环」抓整个输出设备的声音，或虚拟声卡（VB-CABLE）把单应用路由出来。";
}
