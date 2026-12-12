using MailDog.UI.Services;

namespace MailDog.UI.Tests;

/// <summary>正文缩放修复的判据：页面 CSS 宽度与宿主 DIP 宽度不等才算坏了，补偿比例按两者比值算。</summary>
public sealed class WebViewScaleRepairTests
{
    [Theory]
    [InlineData(640d, 640d, false)]
    [InlineData(640d, 642d, false)]
    [InlineData(640d, 320d, true)]   // 页面按 2 倍物理像素渲染，正文只有一半大
    [InlineData(640d, 1280d, true)]  // 页面按 0.5 倍渲染，正文偏大
    [InlineData(0d, 640d, false)]
    [InlineData(640d, 0d, false)]
    [InlineData(double.NaN, 640d, false)]
    public void CorrectionIsNeededOnlyWhenWidthRatioIsOff(double hostWidth, double pageWidth, bool expected)
    {
        Assert.Equal(expected, WebViewScaleRepair.NeedsCorrection(hostWidth, pageWidth));
    }

    [Theory]
    [InlineData(640d, 640d, 1d)]
    [InlineData(640d, 320d, 2d)]
    [InlineData(640d, 1280d, 0.5d)]
    [InlineData(1000d, 300d, 3.3333d)]
    [InlineData(640d, 0d, 1d)]
    public void CorrectionFactorIsHostOverPage(double hostWidth, double pageWidth, double expected)
    {
        Assert.Equal(expected, WebViewScaleRepair.CorrectionFactor(hostWidth, pageWidth), 4);
    }

    [Fact]
    public void ExtremeRatiosStayInsideCompensationLimits()
    {
        Assert.Equal(WebViewScaleRepair.MinCompensation, WebViewScaleRepair.CorrectionFactor(10d, 1000d), 4);
        Assert.Equal(WebViewScaleRepair.MaxCompensation, WebViewScaleRepair.CorrectionFactor(10000d, 10d), 4);
    }

    [Theory]
    [InlineData(2d, 2d, false)]
    [InlineData(2d, 1d, true)]
    [InlineData(1d, 2d, true)]
    [InlineData(1.5, 1.505, false)]
    public void AdapterRebuildsOnlyWhenScalingStepChanges(double scaling, double adapterScaling, bool expected)
    {
        Assert.Equal(expected, WebViewScaleRepair.NeedsRebuild(scaling, adapterScaling));
    }

    [Theory]
    [InlineData(0.1, 0.25)]
    [InlineData(4.5, 4d)]
    [InlineData(1.5, 1.5)]
    [InlineData(double.NaN, 1d)]
    public void ClampCompensationKeepsFactorUsable(double factor, double expected)
    {
        Assert.Equal(expected, WebViewScaleRepair.ClampCompensation(factor), 4);
    }

    [Theory]
    [InlineData("640", true, 640d)]
    [InlineData("\"1280\"", true, 1280d)]
    [InlineData(" 800.5 ", true, 800.5)]
    [InlineData("", false, 0d)]
    [InlineData("null", false, 0d)]
    [InlineData("NaN", false, 0d)]
    [InlineData(null, false, 0d)]
    public void ScriptOutputParsesAsNumber(string? raw, bool parsed, double expected)
    {
        Assert.Equal(parsed, WebViewScaleRepair.TryParseNumber(raw, out var value));
        Assert.Equal(expected, value, 4);
    }
}
