Shader "CGSS/CharaShadow"
{
    Properties
    {
        _MainTex ("Shadow Mask (pf_stg_shadow_0001)", 2D) = "white" {}
        _ShadowColor ("Shadow Color", Color) = (0, 0, 0, 1)
        _ShadowIntensity ("Shadow Intensity", Range(0, 1)) = 0.65
    }
    SubShader
    {
        // Direct GLSL port of Cygames/3DLive/Chara/Shadow (fakeShadow floor blob shadow)
        // Multiply blend (DstColor Zero): white = no shadow, dark = shadowed floor
        Tags { "Queue" = "Geometry+20" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite Off
        ZTest LEqual
        Offset -1, -1
        Blend DstColor Zero

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_FOG_COORDS(1)
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            half4 _ShadowColor;
            half _ShadowIntensity;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                // Exact Cygames Chara/Shadow formula:
                // SV_Target0 = 1.0 - tex * (1.0 - _ShadowColor) * _ShadowIntensity
                half3 mask = tex2D(_MainTex, i.uv).rgb;
                half3 invCol = half3(1.0, 1.0, 1.0) - _ShadowColor.rgb;
                half3 outRgb = saturate(half3(1.0, 1.0, 1.0) - mask * invCol * _ShadowIntensity);
                UNITY_APPLY_FOG_COLOR(i.fogCoord, outRgb, half4(1.0, 1.0, 1.0, 1.0));
                return fixed4(outRgb, 1.0);
            }
            ENDCG
        }
    }
}
