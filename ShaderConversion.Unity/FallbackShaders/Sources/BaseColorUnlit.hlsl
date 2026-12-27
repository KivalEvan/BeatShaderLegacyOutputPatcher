cbuffer UnityPerMaterial
{
    float4 _MainTex_ST;
    float4 _Color;
#if defined(FB_ALPHA_TEST)
    float _Cutoff;
#endif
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

struct FbAttributes
{
    float4 positionOS : POSITION;
    float2 uv : TEXCOORD0;
#if defined(FB_PARTICLE_COLOR)
    float4 color : COLOR;
#endif
#if defined(INSTANCING_ON) || defined(STEREO_INSTANCING_ON)
    uint instanceID : SV_InstanceID;
#endif
};

struct FbVaryings
{
    float2 uv : TEXCOORD0;
    float fogFactor : TEXCOORD1;
#if defined(FB_PARTICLE_COLOR)
    float4 color : TEXCOORD2;
#endif
    float4 positionCS : SV_POSITION;
#if defined(STEREO_INSTANCING_ON)
    uint stereoTargetEye : SV_RenderTargetArrayIndex;
#endif
};

FbVaryings FbUnlitVertex(FbAttributes input)
{
    FbVaryings output;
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
#if defined(FB_PARTICLE_COLOR)
    output.color = input.color;
#endif
#if defined(STEREO_INSTANCING_ON)
    output.stereoTargetEye = instanceId & 1u;
#endif
    return output;
}

float4 FbUnlitFragment(FbVaryings input) : SV_Target
{
    float4 texel = _MainTex.SampleBias(sampler_MainTex, input.uv, _GlobalMipBias.x);
#if defined(FB_ALPHA_TEST)
    // Coverage belongs to the sampled image. Tint alpha can carry bloom.
    clip(texel.a - _Cutoff);
#endif
    float4 color = texel * _Color;
#if defined(FB_PARTICLE_COLOR)
    color *= input.color;
#endif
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
    return color;
}
