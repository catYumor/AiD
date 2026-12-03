using System.Runtime.InteropServices;

namespace EsportsDirector.Audio;

/// <summary>
/// 进程回环（per-process / per-window audio capture）所需的 WASAPI + COM 互操作。
///
/// 为什么必须自己写而不用 NAudio：NAudio 2.x 的 WasapiLoopbackCapture 只能抓
/// "整个输出设备"的回环；要抓"某一个应用/窗口的声音"，只能用 Windows 10 20348 / Windows 11
/// 提供的虚拟设备 VAD\Process_Loopback + ActivateAudioInterfaceAsync，
/// 这条路径 NAudio 没有封装（对应 OBS 的 wasapi_process_output_capture）。
/// </summary>
public static class WasapiInterop
{
    public const string VirtualAudioDeviceProcessLoopback = @"VAD\Process_Loopback";

    public const int AUDCLNT_SHAREMODE_SHARED = 0;
    public const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    public const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
    /// <summary>让音频引擎把混音格式转换成我们请求的格式（进程回环靠它才能用任意格式）。</summary>
    public const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;
    /// <summary>配合 AUTOCONVERTPCM，让引擎用默认质量的采样率转换。</summary>
    public const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;
    public const uint AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY = 0x1;
    public const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    public const ushort WAVE_FORMAT_PCM = 1;
    public const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
    public const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

    public const int VT_BLOB = 65;

    public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    public static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");

    public enum AudioClientActivationType
    {
        Default = 0,
        ProcessLoopback = 1,
    }

    public enum ProcessLoopbackMode
    {
        IncludeTargetProcessTree = 0,
        ExcludeTargetProcessTree = 1,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
    {
        public uint TargetProcessId;
        public ProcessLoopbackMode ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AUDIOCLIENT_ACTIVATION_PARAMS
    {
        public AudioClientActivationType ActivationType;
        public AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS ProcessLoopbackParams;
    }

    /// <summary>PROPVARIANT 的 VT_BLOB 形态（x64 布局：8 字节头 + BLOB{cbSize, pBlobData}）。</summary>
    [StructLayout(LayoutKind.Explicit)]
    public struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public uint blobSize;
        [FieldOffset(16)] public IntPtr blobData;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;

        public static WAVEFORMATEX Create(ushort formatTag, ushort channels, uint sampleRate, ushort bitsPerSample)
        {
            ushort blockAlign = (ushort)(channels * bitsPerSample / 8);
            return new WAVEFORMATEX
            {
                wFormatTag = formatTag,
                nChannels = channels,
                nSamplesPerSec = sampleRate,
                nAvgBytesPerSec = sampleRate * blockAlign,
                nBlockAlign = blockAlign,
                wBitsPerSample = bitsPerSample,
                cbSize = 0,
            };
        }

        public override string ToString()
        {
            string tag = wFormatTag switch
            {
                WAVE_FORMAT_PCM => "PCM",
                WAVE_FORMAT_IEEE_FLOAT => "float",
                WAVE_FORMAT_EXTENSIBLE => "extensible",
                _ => "0x" + wFormatTag.ToString("X4"),
            };
            return $"{nSamplesPerSec} Hz / {nChannels} ch / {wBitsPerSample} bit {tag}";
        }
    }

    [ComImport]
    [Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport]
    [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    /// <summary>IAudioClient 的 vtable 顺序必须与 Aaudioclient.h 完全一致。</summary>
    [ComImport]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioClient
    {
        [PreserveSig]
        int Initialize(
            int shareMode,
            uint streamFlags,
            long hnsBufferDuration,
            long hnsPeriodicity,
            ref WAVEFORMATEX format,
            IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint bufferFrames);

        [PreserveSig]
        int GetStreamLatency(out long latency);

        [PreserveSig]
        int GetCurrentPadding(out uint paddingFrames);

        [PreserveSig]
        int IsFormatSupported(int shareMode, ref WAVEFORMATEX format, out IntPtr closestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr deviceFormat);

        [PreserveSig]
        int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(
            out IntPtr data,
            out uint framesToRead,
            out uint flags,
            out ulong devicePosition,
            out ulong qpcPosition);

        [PreserveSig]
        int ReleaseBuffer(uint framesRead);

        [PreserveSig]
        int GetNextPacketSize(out uint framesInNextPacket);
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
    public static extern void ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        ref PROPVARIANT activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation activationOperation);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr CreateEventW(IntPtr attributes, bool manualReset, bool initialState, IntPtr name);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    public static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    public static extern void CoUninitialize();

    public const uint COINIT_MULTITHREADED = 0x0;
    public const uint WAIT_OBJECT_0 = 0;
    public const uint WAIT_TIMEOUT = 0x102;
}

/// <summary>把 ActivateAudioInterfaceAsync 的异步回调变成同步等待（在 MTA 线程上调用，避免 STA 死锁）。</summary>
internal sealed class ActivationCompletionHandler : WasapiInterop.IActivateAudioInterfaceCompletionHandler
{
    private readonly ManualResetEventSlim _completed = new(false);
    private WasapiInterop.IActivateAudioInterfaceAsyncOperation? _operation;

    public void ActivateCompleted(WasapiInterop.IActivateAudioInterfaceAsyncOperation activateOperation)
    {
        _operation = activateOperation;
        _completed.Set();
    }

    public WasapiInterop.IActivateAudioInterfaceAsyncOperation Wait(int millisecondsTimeout)
    {
        if (!_completed.Wait(millisecondsTimeout))
            throw new TimeoutException("ActivateAudioInterfaceAsync 超时");
        return _operation ?? throw new InvalidOperationException("激活回调没有返回操作对象");
    }
}
