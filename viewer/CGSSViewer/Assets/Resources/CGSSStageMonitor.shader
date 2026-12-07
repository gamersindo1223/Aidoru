Shader "CGSS/StageMonitor"
{
    Properties
    {
        _MainTex ("Monitor Feed", 2D) = "black" {}
        _FilterTex ("LED Reticulation Filter", 2D) = "white" {}
        _UseFilter ("Use Filter", Float) = 0
        _MonitorColorPower ("Monitor Color Power", Float) = 1.0
        _Color ("Mul Color", Color) = (1, 1, 1, 1)
        _UVAdjust ("UV Adjust", Vector) = (1, 1, 0, 0)
    }
    SubShader
    {
        Tags { "Queue" = "Geometry+5" "RenderType" = "Opaque" }
        Cull Off
        ZWrite On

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
                float2 rawUv : TEXCOORD0;
                float2 filterUv : TEXCOORD1;
                fixed4 vcolor : COLOR;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _FilterTex;
            float4 _FilterTex_ST;
            half _UseFilter;
            half _MonitorColorPower;
            fixed4 _Color;
            float4 _UVAdjust;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.rawUv = v.uv * _UVAdjust.xy + _UVAdjust.zw;
                o.filterUv = TRANSFORM_TEX(v.uv, _FilterTex);
                o.vcolor = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                // Keep [0..1] monitor UVs intact while cleanly tiling >1 catwalk UVs inside the current atlas cell
                float2 u2 = i.rawUv;
                u2.x = (u2.x >= -0.001 && u2.x <= 1.001) ? saturate(u2.x) : frac(u2.x);
                u2.y = (u2.y >= -0.001 && u2.y <= 1.001) ? saturate(u2.y) : frac(u2.y);
                u2 = lerp(0.004, 0.996, u2);

                float2 uvMain = u2 * _MainTex_ST.xy + _MainTex_ST.zw;
                half3 mainRgb = tex2D(_MainTex, uvMain).rgb;

                half3 filt = _UseFilter > 0.5
                    ? min(half3(1.18, 1.18, 1.18), tex2D(_FilterTex, i.filterUv).rgb * _MonitorColorPower)
                    : half3(1.0, 1.0, 1.0);

                half3 rgb = mainRgb * filt * _Color.rgb;
                return fixed4(saturate(rgb), 1.0);
            }
            ENDCG
        }
    }
}
