Shader "Hidden/ShaderConversion/PackRawDepthSlice"
{
    Properties
    {
        _BlitTexture ("Source depth array", 2DArray) = "" {}
        _BlitScaleBias ("Source UV scale and bias", Vector) = (1, 1, 0, 0)
        _BlitTexArraySlice ("Source array slice", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "PackRawDepthSlice"
            ZWrite Off ZTest Always Blend Off Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma only_renderers d3d11
            #pragma vertex Vert
            #pragma fragment Frag

            Texture2DArray<float> _BlitTexture;
            SamplerState sampler_PointClamp;
            float4 _BlitScaleBias;
            float _BlitTexArraySlice;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 texcoord : TEXCOORD0;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                // D3D11 fullscreen triangle and UVs match Core 17.3's helpers.
                // One explicit slice is drawn into a 2D atlas; there is no
                // stereo output or instance-derived eye selection.
                float2 corner = float2((vertexID << 1) & 2, vertexID & 2);
                Varyings output;
                output.positionCS = float4(corner * 2 - 1, 1, 1);
                output.texcoord = float2(corner.x, 1 - corner.y) * _BlitScaleBias.xy + _BlitScaleBias.zw;
                return output;
            }

            float Frag(Varyings input) : SV_Target
            {
                return _BlitTexture.SampleLevel(sampler_PointClamp, float3(input.texcoord, _BlitTexArraySlice), 0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
