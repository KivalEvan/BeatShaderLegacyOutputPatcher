// Straight-alpha particles with multiplicative vertex tint and opacity.
Shader "ShaderConversion/URP/ParticleColor"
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
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11
            #pragma vertex FbUnlitVertex
            #pragma fragment FbUnlitFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #pragma multi_compile_fog

            #define FB_PARTICLE_COLOR
            #include "BaseColorUnlit.hlsl"
            ENDHLSL
        }
    }
    Fallback Off
}
