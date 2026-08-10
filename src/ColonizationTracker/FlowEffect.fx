// RGB 水流动效：像素级彩虹波动（任意方向/角度），叠加于主体色之上，柔和不刺眼。
// 注意：所有 Time 系数必须是 2π 的整数倍，否则动画循环边界相位跳变会闪烁。
// 编译：fxc /T ps_3_0 /E main /Fo FlowEffect.ps FlowEffect.fx
sampler2D implicitInput : register(s0);
float4 MainColor : register(c0);   // 主体色（当前进度色）
float Time : register(c1);         // 时间 0..1 循环

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 base = tex2D(implicitInput, uv);

    // 非文字区域（预乘 alpha 管线：alpha=0 时 rgb 必须为 0，否则出现半透明色块）
    if (base.a <= 0.003)
        return float4(0, 0, 0, 0);

    // 水流波：两轴不同频率/方向/相位 → 任意角度流动感（模拟水流）
    float waveX = sin(uv.x * 7.0 + Time * 6.28318) * 0.5 + 0.5;
    float waveY = sin(uv.y * 5.0 - Time * 6.28318) * 0.5 + 0.5;
    float waveD = sin((uv.x + uv.y) * 4.0 + Time * 6.28318) * 0.5 + 0.5;

    // RGB 三通道相位差 → 彩虹色任意流动
    float phase = waveX * 0.45 + waveY * 0.35 + waveD * 0.2 + Time * 6.28318;
    float r = sin(phase) * 0.5 + 0.5;
    float g = sin(phase + 2.09439) * 0.5 + 0.5;   // 120°
    float b = sin(phase + 4.18879) * 0.5 + 0.5;   // 240°

    // 主体色 + 柔和彩虹（强度 0.3）；alpha 保持输入（文字区域不透明）
    float4 result = lerp(base, float4(r, g, b, base.a), 0.3);
    return result;
}
