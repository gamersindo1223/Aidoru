Shader "CGSS/StageMonitor"
{
    Properties
    {
        _MainTex ("Monitor Feed", 2D) = "black" {}
        _FilterTex ("LED Reticulation Filter", 2D) = "white" {}
        _UseFilter ("Use Filter", Float) = 0
        _MonitorColorPower ("Monitor Color Power", Float) = 1.0
        _Color ("Mul Color", Color) = (1, 1, 1, 1)
        _AmbientColor ("Stage Ambient", Color) = (1, 1, 1, 1)
        _UseAmbient ("Use Stage Ambient (StageDefaultUV)", Float) = 0
        _UseVertexColor ("Use Vertex Color (StageDefaultUV)", Float) = 0
        _UVAdjust ("UV Adjust", Vector) = (1, 1, 0, 0)
        _OffsetFactor ("Depth Offset Factor", Float) = 0
        _OffsetUnits ("Depth Offset Units", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }
    SubShader
    {
        Tags { "Queue" = "Geometry+5" "RenderType" = "Opaque" }
        Cull [_Cull]
        ZWrite On
        Offset [_OffsetFactor], [_OffsetUnits]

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
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 rawUv : TEXCOORD0;
                float2 filterUv : TEXCOORD1;
                fixed4 vcolor : COLOR;
                UNITY_FOG_COORDS(2)
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _FilterTex;
            float4 _FilterTex_ST;
            half _UseFilter;
            half _MonitorColorPower;
            half4 _Color;
            half4 _AmbientColor;
            half4 _CGSSStageAmbient;
            half _CGSSHasStageAmbient;
            half _UseAmbient;
            half _UseVertexColor;
            float4 _UVAdjust;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.rawUv = v.uv * _UVAdjust.xy + _UVAdjust.zw;
                o.filterUv = TRANSFORM_TEX(v.uv, _FilterTex);
                o.vcolor = v.color;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 u2 = i.rawUv;
                u2.x = (u2.x >= -0.001 && u2.x <= 1.001) ? saturate(u2.x) : frac(u2.x);
                u2.y = (u2.y >= -0.001 && u2.y <= 1.001) ? saturate(u2.y) : frac(u2.y);

                float2 uvMain = u2 * _MainTex_ST.xy + _MainTex_ST.zw;
                half3 mainRgb = tex2D(_MainTex, uvMain).rgb;

                // Exact Cygames StageMonitor GLSL: tex2D(_FilterTex) * _MonitorColorPower * tex2D(_MainTex) * _MulColor0
                half3 filt = _UseFilter > 0.5
                    ? (tex2D(_FilterTex, i.filterUv).rgb * _MonitorColorPower)
                    : half3(1.0, 1.0, 1.0);

                half3 vcol = lerp(half3(1.0, 1.0, 1.0), i.vcolor.rgb, _UseVertexColor);
                half3 stageAmb = _CGSSHasStageAmbient > 0.5 ? _CGSSStageAmbient.rgb : _AmbientColor.rgb;
                half3 amb = lerp(half3(1.0, 1.0, 1.0), stageAmb, _UseAmbient);

                half4 col = half4(max(mainRgb * filt * _Color.rgb * vcol * amb, 0.0), 1.0);
                UNITY_APPLY_FOG(i.fogCoord, col);
                return col;
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Cull [_Cull]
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
