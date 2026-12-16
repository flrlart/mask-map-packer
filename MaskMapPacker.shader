Shader "Hidden/MaskMapPacker/Pack"
{
    Properties
    {
        _MetallicTex("Metallic", 2D) = "white" {}
        _OcclusionTex("Occlusion", 2D) = "white" {}
        _SmoothnessTex("Smoothness", 2D) = "white" {}
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "Pack"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5

            #include "UnityCG.cginc"

            sampler2D _MetallicTex;
            sampler2D _OcclusionTex;
            sampler2D _SmoothnessTex;

            float4 _MetallicChannel;
            float4 _OcclusionChannel;
            float4 _SmoothnessChannel;

            float _MetallicSRGB;
            float _OcclusionSRGB;
            float _SmoothnessSRGB;

            float _MetallicUse;
            float _OcclusionUse;
            float _SmoothnessUse;

            float _MetallicValue;
            float _OcclusionValue;
            float _SmoothnessValue;

            float _SmoothnessInvert;

            float3 LinearToSRGB3(float3 c)
            {
                c = max(c, 0.0);
                float3 low = c * 12.92;
                float3 high = 1.055 * pow(c, 1.0 / 2.4) - 0.055;
                float3 t = step(0.0031308, c);
                return lerp(low, high, t);
            }

            float ReadChannel(sampler2D tex, float2 uv, float4 channelMask, float srgb)
            {
                float4 sample = tex2D(tex, uv);

                float3 rgb = (srgb > 0.5) ? LinearToSRGB3(sample.rgb) : sample.rgb;

                return dot(rgb, channelMask.rgb) + sample.a * channelMask.a;
            }

            v2f_img vert(appdata_img v)
            {
                return vert_img(v);
            }

            float4 frag(v2f_img i) : SV_Target
            {
                float metallic = (_MetallicUse > 0.5)
                    ? ReadChannel(_MetallicTex, i.uv, _MetallicChannel, _MetallicSRGB)
                    : _MetallicValue;

                float occlusion = (_OcclusionUse > 0.5)
                    ? ReadChannel(_OcclusionTex, i.uv, _OcclusionChannel, _OcclusionSRGB)
                    : _OcclusionValue;

                float smoothness = (_SmoothnessUse > 0.5)
                    ? ReadChannel(_SmoothnessTex, i.uv, _SmoothnessChannel, _SmoothnessSRGB)
                    : _SmoothnessValue;

                if (_SmoothnessInvert > 0.5)
                    smoothness = 1.0 - smoothness;

                return float4(saturate(metallic), saturate(occlusion), 0.0, saturate(smoothness));
            }
            ENDHLSL
        }
    }

    FallBack Off
}
