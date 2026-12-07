Shader "CGSS/Additive"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _MulColor0 ("Mul Color 0", Color) = (1, 1, 1, 1)
        _MulColor1 ("Mul Color 1", Color) = (1, 1, 1, 1)
        _ColorPower ("Color Power", Float) = 1.0
        _UseDualColor ("Use Dual Color (WashLight)", Float) = 0
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+10" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite Off
        Offset -1, -1
        Blend One One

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
            fixed4 _Color;
            fixed4 _MulColor0;
            fixed4 _MulColor1;
            half _ColorPower;
            half _UseDualColor;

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
                half3 beam;
                if (_UseDualColor > 0.5)
                {
                    // Cygames StageAddLightV (WashLight / FootLight)
                    half3 grad = lerp(_MulColor0.rgb, _MulColor1.rgb, i.vcolor.a);
                    beam = tex.rgb * tex.a * grad * (i.vcolor.a * _ColorPower * 0.65);
                }
                else
                {
                    // Cygames StageAddLight1 / Laser / Shaft
                    beam = tex.rgb * tex.a * i.vcolor.rgb * _MulColor0.rgb * _Color.rgb *
                           (i.vcolor.a * _Color.a * _ColorPower * 0.65);
                }
                return fixed4(saturate(beam), 1.0);
            }
            ENDCG
        }
    }
}
