// 液态玻璃：D2D 效果像素着色器，由 d3dcompiler_47.dll 在运行时编译（无需 fxc）。
//
// 输入 0 = 背景流光层的 RenderTarget（整块内容区）。
// 输出   = 仅卡片范围内的玻璃，圆角外 alpha = 0。
//
// 下面这段声明等价于 Windows SDK 的 d2d1effecthelpers.hlsli 对「单输入 + COMPLEX」的展开形式：
//   #define D2D_INPUT_COUNT 1
//   #define D2D_INPUT0_COMPLEX
//   #include "d2d1effecthelpers.hlsli"
//   D2D_PS_ENTRY(main)   →  float4 main(float4 pos : SV_POSITION, float4 uv0 : TEXCOORD0) : SV_Target
// 寄存器约定（t0 / s0）来自 D2D 效果着色器规范，不能改。

Texture2D D2DInput0   : register(t0);
SamplerState D2DSampler0 : register(s0);

// 带初始化器的全局变量进常量缓冲区，Win2D 按变量名反射成 PixelShaderEffect.Properties，可逐帧动画。
// ---- 可动画属性 ----
float2 TexSize    = float2(1.0, 1.0);      // 背景纹理像素尺寸
float2 CardOrigin = float2(0.0, 0.0);      // 卡片左上角在背景纹理中的像素坐标
float2 CardSize   = float2(100.0, 100.0);  // 卡片像素尺寸
float  Radius     = 28.0;                  // 圆角半径(px)
float  BlurRadius = 26.0;                  // 背景模糊半径(px)
float  Refraction = 16.0;                  // 边缘折射偏移(px)
float  Dispersion = 3.5;                   // 色散强度(px)
float  Vibrancy   = 1.35;                  // 饱和度倍率
float  TintAlpha  = 0.10;                  // 暗色染色
float  RimLight   = 1.0;                   // 边缘高光强度

// 12 点 Poisson 圆盘，够验证折射/色散的观感
static const float2 kKernel[12] = {
    float2(-0.326, -0.406), float2(-0.840, -0.074), float2(-0.696,  0.457), float2(-0.203,  0.621),
    float2( 0.962, -0.195), float2( 0.473, -0.480), float2( 0.519,  0.767), float2( 0.185, -0.893),
    float2( 0.507,  0.064), float2( 0.896,  0.412), float2(-0.322, -0.933), float2(-0.792, -0.598)
};

float SdRoundBox(float2 p, float2 halfSize, float r)
{
    float2 q = abs(p) - halfSize + r;
    return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - r;
}

float3 BlurAt(float2 px, float radius)
{
    float3 acc = float3(0.0, 0.0, 0.0);
    [unroll]
    for (int i = 0; i < 12; i++)
    {
        float2 uv = saturate((px + kKernel[i] * radius) / TexSize);
        acc += D2DInput0.Sample(D2DSampler0, uv).rgb;
    }
    return acc / 12.0;
}

float4 main(
    float4 pos : SV_POSITION,
    float4 uv0 : TEXCOORD0) : SV_Target
{
    // 实测（Win2D 1.4.0）：TEXCOORD0 是「纹素坐标」(0..TexSize)，不是归一化 UV。
    // 与微软文档 D2DGetInputCoordinate 里那句 "coordinate is in texel space" 字面一致。
    // 归一化 UV = px / TexSize，采样时用。
    float2 px      = uv0.xy;
    float2 local   = px - CardOrigin;
    float2 halfSz  = CardSize * 0.5;
    float2 p       = local - halfSz;

    float d     = SdRoundBox(p, halfSz, Radius);
    float alpha = saturate(0.5 - d);
    [branch]
    if (alpha <= 0.0)
    {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    // SDF 梯度 = 外法线
    float e = 1.0;
    float2 n = normalize(float2(
        SdRoundBox(p + float2(e, 0.0), halfSz, Radius) - SdRoundBox(p - float2(e, 0.0), halfSz, Radius),
        SdRoundBox(p + float2(0.0, e), halfSz, Radius) - SdRoundBox(p - float2(0.0, e), halfSz, Radius)));

    float inward  = max(-d, 0.0);                       // 距边缘的向内距离
    float band    = min(Radius * 2.5, 44.0);            // 折射带宽
    float edge    = pow(saturate(1.0 - inward / band), 2.0);

    float2 hit   = px - n * Refraction * edge;           // 向内拉 → 透镜放大感
    float3 cR   = BlurAt(hit + n * Dispersion * edge, BlurRadius);
    float3 cG   = BlurAt(hit, BlurRadius);
    float3 cB   = BlurAt(hit - n * Dispersion * edge, BlurRadius);
    float3 col   = float3(cR.r, cG.g, cB.b);

    float luma = dot(col, float3(0.299, 0.587, 0.114));
    col = lerp(float3(luma, luma, luma), col, Vibrancy);
    col = col * (1.0 - TintAlpha);

    // 双向边缘光：左上主光、右下弱反光
    float2 L    = normalize(float2(-0.62, -0.78));
    float  rim  = smoothstep(band, 0.0, inward);
    col += pow(saturate(dot(n, L)), 6.0)  * rim * 0.85 * RimLight;
    col += pow(saturate(dot(n, -L)), 5.0) * rim * 0.28 * RimLight;

    col *= alpha;
    return float4(col, alpha);
}
