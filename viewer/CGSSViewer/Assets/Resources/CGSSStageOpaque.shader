Shader "CGSS/StageOpaque"
{
    Properties
    {
        _MainTex ("Main Texture", 2D) = "white" {}
        _SubTexture ("Additive Sub Texture (StageSubTexAdditive)", 2D) = "black" {}
        _HasSubTex ("Has Sub Texture", Float) = 0
        _UseUV2 ("Use UV2 For Sub Texture", Float) = 0
        _SubColor ("Sub Texture Color * Power", Color) = (1, 1, 1, 1)

        _DiscoTex ("Sphere Map (StageMirrorBall / Glass / Cubemap)", 2D) = "white" {}
        _HasDiscoTex ("Has Disco Sphere Map", Float) = 0
        _DiscoBias ("Disco / Env Bias", Float) = 1.0
        _DiscoBlend ("Disco Blend (1=Mul, <1=Lerp)", Float) = 1.0

        _Color ("Tint / Base Color", Color) = (1, 1, 1, 1)
        _BrightColor ("Neon Bright Color", Color) = (1, 1, 1, 1)
        _NeonMode ("Is StageNeonLight", Float) = 0
        _ColorPower ("Color Power", Float) = 1.0

        _AmbientColor ("Stage Ambient", Color) = (1, 1, 1, 1)
        _UseAmbient ("Use Stage Ambient", Float) = 1
        _UseVertexColor ("Use Vertex Color", Float) = 1
        _UVAdjust ("UV Adjust", Vector) = (1, 1, 0, 0)
        _ScrollSpeed ("UV Scroll Speed", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" }
        Cull Back
        ZWrite On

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
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 uvSub : TEXCOORD1;
                float2 viewNormalXY : TEXCOORD2;
                fixed4 vcolor : COLOR;
                UNITY_FOG_COORDS(3)
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _SubTexture;
            float4 _SubTexture_ST;
            sampler2D _DiscoTex;

            half _HasSubTex;
            half _UseUV2;
            half4 _SubColor;
            half _HasDiscoTex;
            half _DiscoBias;
            half _DiscoBlend;

            half4 _Color;
            half4 _BrightColor;
            half _NeonMode;
            half _ColorPower;
            half4 _AmbientColor;
            half _UseAmbient;
            half _UseVertexColor;
            float4 _UVAdjust;
            float4 _ScrollSpeed;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                float2 uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.uv = (uv * _UVAdjust.xy + _UVAdjust.zw) + _ScrollSpeed.xy * _Time.y;

                float2 rawSubUv = _UseUV2 > 0.5 ? v.uv2 : v.uv;
                o.uvSub = TRANSFORM_TEX(rawSubUv, _SubTexture);

                float3 worldN = UnityObjectToWorldNormal(v.normal);
                float3 viewN = mul((float3x3)UNITY_MATRIX_V, worldN);
                float vnLen = length(viewN);
                o.viewNormalXY = vnLen > 1e-4 ? (viewN.xy / vnLen) : float2(0.0, 0.0);

                o.vcolor = v.color;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                half3 amb = lerp(half3(1.0, 1.0, 1.0), _AmbientColor.rgb, _UseAmbient);

                if (_NeonMode > 0.5)
                {
                    // Exact Cygames StageNeonLight: lerp(_BaseColor, _BrightColor, v.color.r) * _ColorPower
                    half4 neonCol = half4(max(lerp(_Color.rgb, _BrightColor.rgb, i.vcolor.r) * _ColorPower, 0.0), 1.0);
                    UNITY_APPLY_FOG(i.fogCoord, neonCol);
                    return neonCol;
                }

                half4 tex = tex2D(_MainTex, i.uv);
                half3 vcol = lerp(half3(1.0, 1.0, 1.0), i.vcolor.rgb, _UseVertexColor);
                half3 rgb = tex.rgb;

                if (_HasDiscoTex > 0.5)
                {
                    // StageMirrorBall / StageMirrorGlass / StageCubemap sphere-map reflection
                    float2 sphereUv = saturate(i.viewNormalXY * 0.5 + 0.5);
                    half3 disco = tex2D(_DiscoTex, sphereUv).rgb * _DiscoBias;
                    rgb = lerp(rgb + disco * _DiscoBlend, rgb * disco, step(0.95, _DiscoBlend));
                }

                rgb = rgb * vcol * _Color.rgb * amb;

                if (_HasSubTex > 0.5)
                {
                    // Exact Cygames StageSubTexAdditive: SV_Target0.rgb = main * (vcol * amb) + sub * _MulColor0 * _ColorPower
                    half3 sub = tex2D(_SubTexture, i.uvSub).rgb * _SubColor.rgb;
                    rgb += sub;
                }

                half4 outCol = half4(max(rgb, 0.0), 1.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }

        // Depth-only pass for Camera DepthTextureMode.Depth (DoF)
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Cull Back
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #include "UnityCG.cginc"

            struct v2f_d { V2F_SHADOW_CASTER; };

            v2f_d vertDepth(appdata_base v)
            {
                v2f_d o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 fragDepth(v2f_d i) : SV_Target
            {
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
}
