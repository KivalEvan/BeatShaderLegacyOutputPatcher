// Original, self-contained premultiplied-alpha unlit fallback shader. It outputs
// base color multiplied by alpha for the One / OneMinusSrcAlpha blend state and
// includes no Unity or URP source files.
Shader "ShaderConversion/URP/BaseColorPremultiplied"
{
    Properties
    {
        [MainTexture] _MainTex("Base texture", 2D) = "white" {}
        [MainColor] _Color("Base color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" "UniversalMaterialType"="Unlit" }
        Cull Back
        Pass
        {
            Name "Unlit"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11
            #pragma vertex FbPremultipliedVertex
            #pragma fragment FbPremultipliedFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #pragma multi_compile_fog

            cbuffer UnityPerMaterial
            {
                float4 _MainTex_ST;
                float4 _Color;
            };

            Texture2D _MainTex;
            SamplerState sampler_MainTex;

            // Per-renderer engine data in Unity's UnityPerDraw layout.
            cbuffer UnityPerDraw
            {
                float4x4 unity_ObjectToWorld;
                float4x4 unity_WorldToObject;
                float4 unity_LODFade;
                float4 unity_WorldTransformParams;
                float4 unity_RenderingLayer;
                float4 unity_LightData;
                float4 unity_LightIndices[2];
                float4 unity_ProbesOcclusion;
                float4 unity_SpecCube0_HDR;
                float4 unity_SpecCube1_HDR;
                float4 unity_SpecCube0_BoxMax;
                float4 unity_SpecCube0_BoxMin;
                float4 unity_SpecCube0_ProbePosition;
                float4 unity_SpecCube0_Rotation;
                float4 unity_SpecCube1_BoxMax;
                float4 unity_SpecCube1_BoxMin;
                float4 unity_SpecCube1_ProbePosition;
                float4 unity_SpecCube1_Rotation;
                float4 unity_LightmapST;
                float4 unity_DynamicLightmapST;
                float4 unity_SHAr;
                float4 unity_SHAg;
                float4 unity_SHAb;
                float4 unity_SHBr;
                float4 unity_SHBg;
                float4 unity_SHBb;
                float4 unity_SHC;
                float4 unity_RendererBounds_Min;
                float4 unity_RendererBounds_Max;
                float4x4 unity_MatrixPreviousM;
                float4x4 unity_MatrixPreviousMI;
                float4 unity_MotionVectorsParams;
                float4 unity_SpriteColor;
                float4 unity_SpriteProps;
            };

            float2 _GlobalMipBias;
            float4 unity_FogParams;
            float4 unity_FogColor;

#if defined(STEREO_INSTANCING_ON)
            // Per-eye camera matrices supplied by the engine for single-pass instanced stereo.
            cbuffer UnityStereoViewBuffer
            {
                float4x4 unity_StereoMatrixP[2];
                float4x4 unity_StereoMatrixInvP[2];
                float4x4 unity_StereoMatrixV[2];
                float4x4 unity_StereoMatrixInvV[2];
                float4x4 unity_StereoMatrixVP[2];
                float4x4 unity_StereoMatrixInvVP[2];
                float4x4 unity_StereoCameraProjection[2];
                float4x4 unity_StereoCameraInvProjection[2];
                float3 unity_StereoWorldSpaceCameraPos[2];
            };
#else
            float4x4 unity_MatrixV;
            float4x4 unity_MatrixVP;
#endif

#if defined(INSTANCING_ON)
            cbuffer UnityDrawCallInfo
            {
                int unity_BaseInstanceID;
                int unity_InstanceCount;
            };

            cbuffer UnityInstancing_PerDraw0
            {
                struct
                {
                    float4x4 unity_ObjectToWorldArray;
                    float4x4 unity_WorldToObjectArray;
                } unity_Builtins0Array[2];
            };
#endif

            struct FbPremultipliedAttributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
                uint instanceID : SV_InstanceID;
#endif
            };

            struct FbPremultipliedVaryings
            {
                float2 uv : TEXCOORD0;
                float fogFactor : TEXCOORD1;
                float4 positionCS : SV_POSITION;
#if defined(STEREO_INSTANCING_ON)
                uint stereoTargetEye : SV_RenderTargetArrayIndex;
#endif
            };

            FbPremultipliedVaryings FbPremultipliedVertex(FbPremultipliedAttributes input)
            {
                FbPremultipliedVaryings output;
                uint instanceId = 0u;
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
                instanceId = input.instanceID;
#endif
                float4 positionWS;
#if defined(INSTANCING_ON)
                uint objectIndex = instanceId;
#if defined(STEREO_INSTANCING_ON)
                objectIndex = objectIndex >> 1u;
#endif
                objectIndex += (uint)unity_BaseInstanceID;
                positionWS = mul(unity_Builtins0Array[objectIndex].unity_ObjectToWorldArray, input.positionOS);
#else
                positionWS = mul(unity_ObjectToWorld, input.positionOS);
#endif
#if defined(STEREO_INSTANCING_ON)
                uint eye = instanceId & 1u;
                output.positionCS = mul(unity_StereoMatrixVP[eye], positionWS);
                float4 positionVS = mul(unity_StereoMatrixV[eye], positionWS);
#else
                output.positionCS = mul(unity_MatrixVP, positionWS);
                float4 positionVS = mul(unity_MatrixV, positionWS);
#endif
                output.fogFactor = max(-positionVS.z, 0.0);
                output.uv = input.uv * _MainTex_ST.xy + _MainTex_ST.zw;
#if defined(STEREO_INSTANCING_ON)
                output.stereoTargetEye = instanceId & 1u;
#endif
                return output;
            }

            float4 FbPremultipliedFragment(FbPremultipliedVaryings input) : SV_Target
            {
                float4 color = _MainTex.SampleBias(sampler_MainTex, input.uv, _GlobalMipBias.x) * _Color;
#if defined(FOG_LINEAR)
                float fogFactor = saturate(input.fogFactor * unity_FogParams.z + unity_FogParams.w);
                color.rgb = lerp(unity_FogColor.rgb, color.rgb, fogFactor);
#elif defined(FOG_EXP)
                float fogFactor = saturate(exp2(-unity_FogParams.y * input.fogFactor));
                color.rgb = lerp(unity_FogColor.rgb, color.rgb, fogFactor);
#elif defined(FOG_EXP2)
                float scaled = unity_FogParams.x * input.fogFactor;
                float fogFactor = saturate(exp2(-(scaled * scaled)));
                color.rgb = lerp(unity_FogColor.rgb, color.rgb, fogFactor);
#endif
                color.rgb *= color.a;
                return color;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
