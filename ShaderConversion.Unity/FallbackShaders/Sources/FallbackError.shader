// Original, self-contained magenta diagnostic fallback. It infers no associations
// with original Shader Graph objects and includes no Unity or URP source files.
Shader "Hidden/Shader Graph/FallbackError"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Cull Back
        Pass
        {
            Name "Error"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend One Zero
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11
            #pragma vertex FbErrorVertex
            #pragma fragment FbErrorFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON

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

            struct FbErrorAttributes
            {
                float4 positionOS : POSITION;
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
                uint instanceID : SV_InstanceID;
#endif
            };

            struct FbErrorVaryings
            {
                float4 positionCS : SV_POSITION;
#if defined(STEREO_INSTANCING_ON)
                uint stereoTargetEye : SV_RenderTargetArrayIndex;
#endif
            };

            FbErrorVaryings FbErrorVertex(FbErrorAttributes input)
            {
                FbErrorVaryings output;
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
                output.stereoTargetEye = eye;
#else
                output.positionCS = mul(unity_MatrixVP, positionWS);
#endif
                return output;
            }

            half4 FbErrorFragment(FbErrorVaryings input) : SV_Target
            {
                return half4(1.0, 0.0, 1.0, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
