Shader "CGSS/StageSplitAlpha"
{
    Properties
    {
        _MainTex ("Main RGB", 2D) = "white" {}
        _MainTexAlpha ("Split Alpha (R)", 2D) = "white" {}
        _HasAlphaTex ("Has Split Alpha", Float) = 0
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _AmbientColor ("Stage Ambient", Color) = (1, 1, 1, 1)
        _UseAmbient ("Use Stage Ambient", Float) = 1
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.0
        _ZWrite ("ZWrite", Float) = 0
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite [_ZWrite]
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 vcolor : COLOR;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _MainTexAlpha;
            half _HasAlphaTex;
            fixed4 _Color;
            fixed4 _AmbientColor;
            half _UseAmbient;
            fixed _Cutoff;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.vcolor = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv);
                fixed a = _HasAlphaTex > 0.5 ? tex2D(_MainTexAlpha, i.uv).r : tex.a;
                a *= i.vcolor.a * _Color.a;
                if (_Cutoff > 0.005) clip(a - _Cutoff);

                half3 amb = lerp(half3(1.0, 1.0, 1.0), _AmbientColor.rgb, _UseAmbient);
                half3 rgb = tex.rgb * i.vcolor.rgb * _Color.rgb * amb;
                return fixed4(saturate(rgb), a);
            }
            ENDCG
        }
    }
}
