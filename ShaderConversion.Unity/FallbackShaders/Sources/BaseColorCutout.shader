// Base-texture alpha test for the explicit no-bloom approximation.
Shader "ShaderConversion/URP/BaseColorCutout"
{
    Properties
    {
        [MainTexture] _MainTex("Base texture", 2D) = "white" {}
        [MainColor] _Color("Base color", Color) = (1,1,1,1)
        _Cutoff("Alpha threshold", Range(0,1)) = 0.5
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout" "Queue"="AlphaTest" "UniversalMaterialType"="Unlit" }
        Cull Back
        Pass
        {
            Name "Unlit"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend One Zero, Zero Zero
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma only_renderers d3d11
            #pragma vertex FbUnlitVertex
            #pragma fragment FbUnlitFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
            #pragma multi_compile_fog

            #define FB_ALPHA_TEST
            #include "BaseColorUnlit.hlsl"
            ENDHLSL
        }
    }
    Fallback Off
}
