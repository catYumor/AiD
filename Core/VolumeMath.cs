namespace EsportsDirector.Core;

/// <summary>
/// 音量换算，语义与 OBS 的 obs_fader / obs_volume 一致：
///   * 推子位置 f ∈ [0,1] 走三次曲线：mul = f³，因此 f=0.5 → -18.06 dB（OBS 手感）
///   * 线性增益 mul 与 dB 的换算用 20·log10
///   * -100 dB 及以下视为 -∞（推子拉到底即静音）
///   * 允许超过 0 dB 提升（OBS 上限 +26 dB），此时推子停在 1.0，数值框显示实际 dB
/// </summary>
public static class VolumeMath
{
    public const double MinDb = -100.0;
    public const double MaxDb = 26.0;

    /// <summary>低于该线性增益就按 -∞ 处理（≈ -100 dB）。</summary>
    public const double MinMul = 1e-5;

    public static double DbToMul(double db)
        => db <= MinDb ? 0.0 : Math.Pow(10.0, db / 20.0);

    public static double MulToDb(double mul)
        => mul <= MinMul ? MinDb : 20.0 * Math.Log10(mul);

    public static double FaderToMul(double fader)
    {
        fader = Math.Clamp(fader, 0.0, 1.0);
        return fader * fader * fader;
    }

    public static double MulToFader(double mul)
    {
        mul = Math.Clamp(mul, 0.0, 1.0);
        return Math.Cbrt(mul);
    }

    public static double FaderToDb(double fader) => MulToDb(FaderToMul(fader));

    public static double DbToFader(double db) => MulToFader(DbToMul(db));

    public static string FormatDb(double db)
        => db <= MinDb ? "-∞ dB" : (db > 0 ? $"+{db:0.0} dB" : $"{db:0.0} dB");

    public static string FormatLevelDb(double db)
        => db <= MinDb ? "-∞" : (db > 0 ? $"+{db:0.0}" : $"{db:0.0}");
}
