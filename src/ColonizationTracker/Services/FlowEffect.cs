using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace ColonizationTracker.Services;

/// <summary>
/// RGB 水流动效（HLSL 像素着色器）：彩虹色在主体色上任意方向流动。
/// 显卡不支持像素着色时 WPF 自动降级为无效果（文字仍正常显示主体色）。
/// </summary>
public sealed class FlowEffect : ShaderEffect
{
    private static readonly PixelShader Shader = LoadShader();

    private static PixelShader LoadShader()
    {
        var shader = new PixelShader();
        var asm = Assembly.GetExecutingAssembly();
        using Stream stream = asm.GetManifestResourceStream("ColonizationTracker.FlowEffect.ps")
            ?? throw new InvalidOperationException("缺少嵌入资源 FlowEffect.ps（fxc 编译产物）");
        shader.SetStreamSource(stream);
        return shader;
    }

    public FlowEffect()
    {
        PixelShader = Shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(MainColorProperty);
        UpdateShaderValue(TimeProperty);
    }

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(FlowEffect), 0);

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    /// <summary>主体色（当前进度色），彩虹在其基础上柔和流动。</summary>
    public static readonly DependencyProperty MainColorProperty =
        DependencyProperty.Register(nameof(MainColor), typeof(Color), typeof(FlowEffect),
            new UIPropertyMetadata(Colors.Gray, PixelShaderConstantCallback(0)));

    public Color MainColor
    {
        get => (Color)GetValue(MainColorProperty);
        set => SetValue(MainColorProperty, value);
    }

    /// <summary>流动时间 0..1（循环动画驱动）。</summary>
    public static readonly DependencyProperty TimeProperty =
        DependencyProperty.Register(nameof(Time), typeof(double), typeof(FlowEffect),
            new UIPropertyMetadata(0.0, PixelShaderConstantCallback(1)));

    public double Time
    {
        get => (double)GetValue(TimeProperty);
        set => SetValue(TimeProperty, value);
    }
}
