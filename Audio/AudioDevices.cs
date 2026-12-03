using NAudio.CoreAudioApi;

namespace EsportsDirector.Audio;

public sealed record AudioDeviceInfo(string Id, string FriendlyName, string DeviceName, DataFlow Flow, bool IsDefault)
{
    public string Display
        => string.IsNullOrWhiteSpace(DeviceName) || DeviceName == FriendlyName
            ? FriendlyName + (IsDefault ? "（默认）" : string.Empty)
            : $"{FriendlyName} · {DeviceName}" + (IsDefault ? "（默认）" : string.Empty);

    public override string ToString() => Display;
}

/// <summary>
/// WASAPI 端点枚举。采样端（DataFlow.Capture = 麦克风/线路输入）与
/// 渲染端（DataFlow.Render = 扬声器/耳机，用于回环捕捉）分别对应 OBS 的
/// wasapi_input_capture 与 wasapi_output_capture 的设备列表。
/// </summary>
public static class AudioDevices
{
    public static IReadOnlyList<AudioDeviceInfo> Enumerate(DataFlow flow)
    {
        var result = new List<AudioDeviceInfo>();
        string? defaultId = null;
        using (var enumerator = new MMDeviceEnumerator())
        {
            try { defaultId = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia).ID; }
            catch { /* 没有任何该方向的端点 */ }

            foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (device)
                {
                    result.Add(new AudioDeviceInfo(device.ID, SafeFriendlyName(device), SafeDeviceName(device), flow, device.ID == defaultId));
                }
            }
        }

        result.Sort((a, b) =>
        {
            if (a.IsDefault != b.IsDefault) return a.IsDefault ? -1 : 1;
            return string.Compare(a.FriendlyName, b.FriendlyName, StringComparison.CurrentCulture);
        });
        return result;
    }

    public static IReadOnlyList<AudioDeviceInfo> Inputs() => Enumerate(DataFlow.Capture);

    public static IReadOnlyList<AudioDeviceInfo> Outputs() => Enumerate(DataFlow.Render);

    /// <summary>按 id 打开端点；id 为空或找不到时回落到该方向的默认端点。</summary>
    public static MMDevice? Open(DataFlow flow, string? deviceId)
    {
        var enumerator = new MMDeviceEnumerator();
        try
        {
            if (!string.IsNullOrEmpty(deviceId))
            {
                try { return enumerator.GetDevice(deviceId); }
                catch { /* 设备已拔出，回落到默认 */ }
            }

            return enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
        }
        catch
        {
            return null;
        }
        finally
        {
            // MMDevice 的生命周期独立于 enumerator，可以安全释放 enumerator
            enumerator.Dispose();
        }
    }

    public static string? DefaultId(DataFlow flow)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
            return device.ID;
        }
        catch
        {
            return null;
        }
    }

    private static string SafeFriendlyName(MMDevice device)
    {
        try { return device.FriendlyName; } catch { return "(未知设备)"; }
    }

    private static string SafeDeviceName(MMDevice device)
    {
        try { return device.DeviceFriendlyName; } catch { return string.Empty; }
    }
}
