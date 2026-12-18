float4x4 Transform;
float4x4 MaskTransform;
float4 TextureRect;
float WrapTexture;
float4 MaskRect;
float4 MaskTextureRect;
float MaskType;
Texture2D SpriteTexture;
Texture2D MaskTexture;
SamplerState SpriteSampler : register(s0);
SamplerState MaskSampler : register(s1);

struct VertexInput
{
    float4 position : POSITION0;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
    float2 capDistance : TEXCOORD1;
    float2 ribbon : TEXCOORD2;
};

struct VertexOutput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
    float2 maskPosition : TEXCOORD1;
    float2 capDistance : TEXCOORD2;
    float2 ribbon : TEXCOORD3;
};

VertexOutput VSMain(VertexInput input)
{
    VertexOutput output;
    output.position = mul(input.position, Transform);
    output.maskPosition = mul(input.position, MaskTransform).xy;
    output.color = input.color;
    output.uv = input.uv;
    output.capDistance = input.capDistance;
    output.ribbon = input.ribbon;
    return output;
}

float4 PSMain(VertexOutput input) : SV_Target0
{
    clip(input.capDistance);
    float2 ribbonUv = input.uv;
    ribbonUv.y -= input.ribbon.x * (1 - input.ribbon.x) * input.ribbon.y;
    float2 textureUv = WrapTexture != 0 ? frac(ribbonUv) : saturate(ribbonUv);
    float2 uv = TextureRect.xy + textureUv * TextureRect.zw;
    float4 color = SpriteTexture.Sample(SpriteSampler, uv) * input.color;
    if (MaskType != 0)
    {
        float2 maskUv = (input.maskPosition - MaskRect.xy) / (MaskRect.zw - MaskRect.xy);
        bool inside = all(maskUv == saturate(maskUv));
        float2 sampleUv = MaskTextureRect.xy + saturate(maskUv) * MaskTextureRect.zw;
        float mask = inside ? MaskTexture.Sample(MaskSampler, sampleUv).a : 0;
        color *= MaskType == 2 ? 1 - mask : mask;
    }
    return color;
}

technique ParticleMesh
{
    pass P0
    {
        VertexShader = compile vs_5_0 VSMain();
        PixelShader = compile ps_5_0 PSMain();
    }
}
