using System.Globalization;

namespace MailDog.UI.Services;

/// <summary>
/// WebView2 的适配器建好后不跟随 DPI 变化，正文会和外围界面差一个比例。
/// 判据用「页面 CSS 宽度 : 宿主 DIP 宽度」——两者相等说明 1 CSS px 正好 1 DIP，是健康状态；
/// 不等说明页面按别的比例在栅格化，需要抖动原生尺寸或重建适配器。不要用 CSS zoom 补偿，
/// 页面重排时会叠加放大。全是纯计算，便于单测。
/// </summary>
public static class WebViewScaleRepair
{
    /// <summary>宽度差在 6% 以内视为一致，容忍滚动条和亚像素抖动，避免误判后反复重建。</summary>
    public const double WidthTolerance = 0.06;

    /// <summary>同一档缩放的判定精度。</summary>
    public const double ScalingTolerance = 0.01;

    public const double MinCompensation = 0.25;

    public const double MaxCompensation = 4d;

    /// <summary>宿主宽度或页面宽度异常时一律当作健康，宁可不动也不要乱缩。</summary>
    public static bool NeedsCorrection(double hostWidth, double pageCssWidth)
    {
        if (!IsUsable(hostWidth) || !IsUsable(pageCssWidth))
        {
            return false;
        }

        return Math.Abs(1d - (hostWidth / pageCssWidth)) > WidthTolerance;
    }

    /// <summary>页面 CSS 宽度比宿主窄一半（按 2 倍物理像素渲染）时，需要 zoom 2 才和界面同尺度。</summary>
    public static double CorrectionFactor(double hostWidth, double pageCssWidth)
    {
        if (!IsUsable(hostWidth) || !IsUsable(pageCssWidth))
        {
            return 1d;
        }

        return ClampCompensation(hostWidth / pageCssWidth);
    }

    /// <summary>适配器是否需要在缩放档变化后重建。</summary>
    public static bool NeedsRebuild(double renderScaling, double adapterScaling)
        => Math.Abs(renderScaling - adapterScaling) > ScalingTolerance;

    public static double ClampCompensation(double factor)
        => double.IsFinite(factor) ? Math.Clamp(factor, MinCompensation, MaxCompensation) : 1d;

    /// <summary>脚本返回的可能是 <c>640</c>、<c>"640"</c> 或空串，统一在这里解析。</summary>
    public static bool TryParseNumber(string? raw, out double value)
    {
        value = 0;

        if (!double.TryParse(
                (raw ?? string.Empty).Trim().Trim('"'),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var parsed)
            || !double.IsFinite(parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool IsUsable(double value) => double.IsFinite(value) && value >= 1d;
}
