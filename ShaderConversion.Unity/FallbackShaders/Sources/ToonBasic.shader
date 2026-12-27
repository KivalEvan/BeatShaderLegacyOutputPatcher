// Original, self-contained fallback shader. It approximates base color with the
// active main light, light-probe ambient and optional fog. It does not include
// Unity or URP source files and does not reconstruct the original toon model.
Shader "Toon/Basic"
{
    Properties
    {
        [MainTexture] _MainTex("Base texture", 2D) = "white" {}
        [MainColor] _Color("Base color", Color) = (1,1,1,1)
        _Cutoff("Alpha cutoff", Range(0,1)) = 0.5
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "UniversalMaterialType"="SimpleLit" }
        Cull Back
        HLSLINCLUDE
        // Material constants. The renderer updates _MainTex_ST from the texture
        // scale and offset, like any Unity texture property.
        cbuffer UnityPerMaterial
        {
            float4 _MainTex_ST;
            float4 _Color;
            float _Cutoff;
        };

        Texture2D _MainTex;
        SamplerState sampler_MainTex;

        // Per-renderer engine data. Field order and size match Unity's UnityPerDraw
        // constant buffer layout so offsets agree across render paths.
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
        float4 _MainLightPosition;
        float4 _MainLightColor;
        float4 unity_FogParams;
        float4 unity_FogColor;
        float4 _ShadowBias;
        float3 _LightDirection;
        float3 _LightPosition;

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

        // GPU instancing uploads one entry per object. The array size of two is
        // the minimum dynamic-indexed layout supported by Direct3D 11.
        cbuffer UnityInstancing_PerDraw0
        {
            struct
            {
                float4x4 unity_ObjectToWorldArray;
                float4x4 unity_WorldToObjectArray;
            } unity_Builtins0Array[2];
        };
#endif

        uint FbObjectArrayIndex(uint instanceId)
        {
            uint objectIndex = instanceId;
#if defined(STEREO_INSTANCING_ON)
            objectIndex = objectIndex >> 1u;
#endif
#if defined(INSTANCING_ON)
            objectIndex += (uint)unity_BaseInstanceID;
#endif
            return objectIndex;
        }

        float4 FbObjectToWorld(float4 positionOS, uint objectIndex)
        {
#if defined(INSTANCING_ON)
            return mul(unity_Builtins0Array[objectIndex].unity_ObjectToWorldArray, positionOS);
#else
            return mul(unity_ObjectToWorld, positionOS);
#endif
        }

        float3 FbObjectToWorldNormal(float3 normalOS, uint objectIndex)
        {
#if defined(INSTANCING_ON)
            return normalize(mul(normalOS, (float3x3)unity_Builtins0Array[objectIndex].unity_WorldToObjectArray));
#else
            return normalize(mul(normalOS, (float3x3)unity_WorldToObject));
#endif
        }

        float4 FbWorldToClip(float4 positionWS, uint instanceId)
        {
#if defined(STEREO_INSTANCING_ON)
            return mul(unity_StereoMatrixVP[instanceId & 1u], positionWS);
#else
            return mul(unity_MatrixVP, positionWS);
#endif
        }

        float4 FbWorldToView(float4 positionWS, uint instanceId)
        {
#if defined(STEREO_INSTANCING_ON)
            return mul(unity_StereoMatrixV[instanceId & 1u], positionWS);
#else
            return mul(unity_MatrixV, positionWS);
#endif
        }

        float3 FbApplyFog(float3 color, float viewDepth)
        {
#if defined(FOG_LINEAR)
            float fogFactor = saturate(viewDepth * unity_FogParams.z + unity_FogParams.w);
            return lerp(unity_FogColor.rgb, color, fogFactor);
#elif defined(FOG_EXP)
            float fogFactor = saturate(exp2(-unity_FogParams.y * viewDepth));
            return lerp(unity_FogColor.rgb, color, fogFactor);
#elif defined(FOG_EXP2)
            float scaled = unity_FogParams.x * viewDepth;
            float fogFactor = saturate(exp2(-(scaled * scaled)));
            return lerp(unity_FogColor.rgb, color, fogFactor);
#else
            return color;
#endif
        }

        float3 FbSampleAmbient(float3 normalWS)
        {
            float4 normal = float4(normalWS, 1.0);
            float3 linearTerm = float3(dot(unity_SHAr, normal), dot(unity_SHAg, normal), dot(unity_SHAb, normal));
            float4 quadraticBasis = normal.xyzz * normal.yzzx;
            float3 quadratic = float3(dot(unity_SHBr, quadraticBasis), dot(unity_SHBg, quadraticBasis), dot(unity_SHBb, quadraticBasis));
            quadratic += unity_SHC.rgb * (normal.x * normal.x - normal.y * normal.y);
            return max(float3(0.0, 0.0, 0.0), linearTerm + quadratic);
        }
        ENDHLSL
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Blend One Zero
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11
            #pragma vertex FbLitVertex
            #pragma fragment FbLitFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile_fog
            #pragma multi_compile_fragment _ _ALPHATEST_ON

            struct FbLitAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
                uint instanceID : SV_InstanceID;
#endif
            };

            struct FbLitVaryings
            {
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float fogFactor : TEXCOORD2;
                float4 positionCS : SV_POSITION;
#if defined(STEREO_INSTANCING_ON)
                uint stereoTargetEye : SV_RenderTargetArrayIndex;
#endif
            };

            FbLitVaryings FbLitVertex(FbLitAttributes input)
            {
                FbLitVaryings output;
                uint instanceId = 0u;
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
                instanceId = input.instanceID;
#endif
                uint objectIndex = FbObjectArrayIndex(instanceId);
                float4 positionWS = FbObjectToWorld(input.positionOS, objectIndex);
                output.positionCS = FbWorldToClip(positionWS, instanceId);
                output.fogFactor = max(-FbWorldToView(positionWS, instanceId).z, 0.0);
                output.normalWS = FbObjectToWorldNormal(input.normalOS, objectIndex);
                output.uv = input.uv * _MainTex_ST.xy + _MainTex_ST.zw;
#if defined(STEREO_INSTANCING_ON)
                output.stereoTargetEye = instanceId & 1u;
#endif
                return output;
            }

            float4 FbLitFragment(FbLitVaryings input) : SV_Target
            {
                float4 albedo = _MainTex.SampleBias(sampler_MainTex, input.uv, _GlobalMipBias.x) * _Color;
#if defined(_ALPHATEST_ON)
                clip(albedo.a - _Cutoff);
#endif
                float3 normalWS = normalize(input.normalWS);
                float3 ambient = FbSampleAmbient(normalWS);
                float mainDiffuse = saturate(dot(normalWS, _MainLightPosition.xyz)) * unity_LightData.z;
                float3 color = albedo.rgb * (ambient + _MainLightColor.rgb * mainDiffuse);
                color = FbApplyFog(color, input.fogFactor);
                return float4(color, albedo.a);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11
            #pragma vertex FbShadowVertex
            #pragma fragment FbShadowFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_fragment _ _ALPHATEST_ON

            struct FbShadowAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
                uint instanceID : SV_InstanceID;
#endif
            };

            struct FbShadowVaryings
            {
                float2 uv : TEXCOORD0;
                float4 positionCS : SV_POSITION;
#if defined(STEREO_INSTANCING_ON)
                uint stereoTargetEye : SV_RenderTargetArrayIndex;
#endif
            };

            FbShadowVaryings FbShadowVertex(FbShadowAttributes input)
            {
                FbShadowVaryings output;
                uint instanceId = 0u;
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
                instanceId = input.instanceID;
#endif
                uint objectIndex = FbObjectArrayIndex(instanceId);
                float4 positionWS = FbObjectToWorld(input.positionOS, objectIndex);
                float3 normalWS = FbObjectToWorldNormal(input.normalOS, objectIndex);
#if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 lightDirectionWS = normalize(_LightPosition - positionWS.xyz);
#else
                float3 lightDirectionWS = _LightDirection;
#endif
                float invNdotL = 1.0 - saturate(dot(lightDirectionWS, normalWS));
                positionWS.xyz += lightDirectionWS * _ShadowBias.x + normalWS * (invNdotL * _ShadowBias.y);
                float4 positionCS = FbWorldToClip(positionWS, instanceId);
                if (round(_ShadowBias.z) == 1.0)
                {
                    // Direct3D 11 uses reversed depth, so the near plane is w.
                    positionCS.z = min(positionCS.z, positionCS.w);
                }
                output.positionCS = positionCS;
                output.uv = input.uv * _MainTex_ST.xy + _MainTex_ST.zw;
#if defined(STEREO_INSTANCING_ON)
                output.stereoTargetEye = instanceId & 1u;
#endif
                return output;
            }

            half4 FbShadowFragment(FbShadowVaryings input) : SV_Target
            {
#if defined(_ALPHATEST_ON)
                half alpha = _MainTex.SampleBias(sampler_MainTex, input.uv, _GlobalMipBias.x).a * _Color.a;
                clip(alpha - _Cutoff);
#endif
                return half4(0.0, 0.0, 0.0, 0.0);
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On
            ColorMask R
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11
            #pragma vertex FbDepthVertex
            #pragma fragment FbDepthFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #pragma multi_compile_fragment _ _ALPHATEST_ON

            struct FbDepthAttributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
                uint instanceID : SV_InstanceID;
#endif
            };

            struct FbDepthVaryings
            {
                float2 uv : TEXCOORD0;
                float4 positionCS : SV_POSITION;
#if defined(STEREO_INSTANCING_ON)
                uint stereoTargetEye : SV_RenderTargetArrayIndex;
#endif
            };

            FbDepthVaryings FbDepthVertex(FbDepthAttributes input)
            {
                FbDepthVaryings output;
                uint instanceId = 0u;
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
                instanceId = input.instanceID;
#endif
                uint objectIndex = FbObjectArrayIndex(instanceId);
                float4 positionWS = FbObjectToWorld(input.positionOS, objectIndex);
                output.positionCS = FbWorldToClip(positionWS, instanceId);
                output.uv = input.uv * _MainTex_ST.xy + _MainTex_ST.zw;
#if defined(STEREO_INSTANCING_ON)
                output.stereoTargetEye = instanceId & 1u;
#endif
                return output;
            }

            half FbDepthFragment(FbDepthVaryings input) : SV_Target
            {
#if defined(_ALPHATEST_ON)
                half alpha = _MainTex.SampleBias(sampler_MainTex, input.uv, _GlobalMipBias.x).a * _Color.a;
                clip(alpha - _Cutoff);
#endif
                return input.positionCS.z;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
