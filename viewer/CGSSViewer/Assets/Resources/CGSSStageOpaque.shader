Shader "CGSS/StageOpaque"
{
    Properties
    {
        _MainTex ("Main Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _AmbientColor ("Stage Ambient", Color) = (1, 1, 1, 1)
        _UseAmbient ("Use Stage Ambient", Float) = 1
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
            half4 _Color;
            half4 _AmbientColor;
            half _UseAmbient;
            float4 _UVAdjust;
            float4 _ScrollSpeed;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                float2 uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.uv = (uv * _UVAdjust.xy + _UVAdjust.zw) + _ScrollSpeed.xy * _Time.y;
                o.vcolor = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv);
                half3 amb = lerp(half3(1.0, 1.0, 1.0), _AmbientColor.rgb, _UseAmbient);
                half3 rgb = tex.rgb * i.vcolor.rgb * _Color.rgb * amb;
                return fixed4(saturate(rgb), 1.0);
            }
            ENDCG
        }
    }
}
