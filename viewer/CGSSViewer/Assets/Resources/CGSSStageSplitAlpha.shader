Shader "CGSS/StageSplitAlpha"
{
    Properties
    {
        _MainTex ("Main RGB", 2D) = "white" {}
        _MainTexAlpha ("Split Alpha (R)", 2D) = "white" {}
        _HasAlphaTex ("Has Split Alpha", Float) = 0
        _DiscoTex ("Sphere Map (StageMirrorGlass)", 2D) = "white" {}
        _HasDiscoTex ("Has Disco Sphere Map", Float) = 0
        _DiscoBias ("Disco Bias", Float) = 1.0
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _AmbientColor ("Stage Ambient", Color) = (1, 1, 1, 1)
        _UseAmbient ("Use Stage Ambient", Float) = 1
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.0
        _ZWrite ("ZWrite", Float) = 0
        _ScrollSpeed ("UV Scroll Speed (XY, AlphaXY)", Vector) = (0, 0, 0, 0)
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 10
    }
    SubShader
    {
        // Direct GLSL port of StageTrasparentAlpha, StageAlphaTest[NoCull], StageWaterfall, StageMirrorGlass, PropsTransparent
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull [_Cull]
        ZWrite [_ZWrite]
        Blend [_SrcBlend] [_DstBlend]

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
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 uvAlpha : TEXCOORD1;
                float2 viewNormalXY : TEXCOORD2;
                fixed4 vcolor : COLOR;
                UNITY_FOG_COORDS(3)
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _MainTexAlpha;
            sampler2D _DiscoTex;
            half _HasAlphaTex;
            half _HasDiscoTex;
            half _DiscoBias;
            half4 _Color;
            half4 _AmbientColor;
            half _UseAmbient;
            half _Cutoff;
            float4 _ScrollSpeed;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                float2 baseUv = TRANSFORM_TEX(v.uv, _MainTex);
                o.uv = baseUv + _ScrollSpeed.xy * _Time.y;
                o.uvAlpha = baseUv + _ScrollSpeed.zw * _Time.y;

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
                half4 tex = tex2D(_MainTex, i.uv);
                half a = _HasAlphaTex > 0.5 ? tex2D(_MainTexAlpha, i.uvAlpha).r : tex.a;
                a *= i.vcolor.a * _Color.a;
                if (_Cutoff > 0.005) clip(a - _Cutoff);

                half3 rgb = tex.rgb;
                if (_HasDiscoTex > 0.5)
                {
                    float2 sphereUv = saturate(i.viewNormalXY * 0.5 + 0.5);
                    rgb *= tex2D(_DiscoTex, sphereUv).rgb * _DiscoBias;
                }

                half3 amb = lerp(half3(1.0, 1.0, 1.0), _AmbientColor.rgb, _UseAmbient);
                rgb = rgb * i.vcolor.rgb * _Color.rgb * amb;
                half4 outCol = half4(max(rgb, 0.0), saturate(a));
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }
    }
}
