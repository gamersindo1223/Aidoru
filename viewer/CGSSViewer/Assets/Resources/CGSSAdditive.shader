Shader "CGSS/Additive"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _MulColor0 ("Mul Color 0", Color) = (1, 1, 1, 1)
        _MulColor1 ("Mul Color 1", Color) = (1, 1, 1, 1)
        _ColorPower ("Color Power", Float) = 1.0
        _UseDualColor ("Use Dual Color (StageAddLightV)", Float) = 0
        _ScrollSpeed ("UV Scroll Speed (XY)", Vector) = (0, 0, 0, 0)
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 1
    }
    SubShader
    {
        // Direct GLSL port of Cygames StageAddLight1, StageAddLightV, StageLaser, and Additive StageUVScroll
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull Back
        ZWrite Off
        Blend [_SrcBlend] [_DstBlend]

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
                half4 beamColor : TEXCOORD1;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            half4 _Color;
            half4 _MulColor0;
            half4 _MulColor1;
            half _ColorPower;
            half _UseDualColor;
            float4 _ScrollSpeed;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex) + _ScrollSpeed.xy * _Time.y;

                if (_UseDualColor > 0.5)
                {
                    // Exact Cygames StageAddLightV vertex shader:
                    // lerp(_MulColor0, _MulColor1, in_COLOR0.w) * in_COLOR0.w * _ColorPower
                    half3 grad = lerp(_MulColor0.rgb, _MulColor1.rgb, v.color.a);
                    o.beamColor = half4(grad * (v.color.a * _ColorPower), v.color.a);
                }
                else
                {
                    // Exact Cygames StageAddLight1 / StageLaser vertex shader:
                    // _MulColor0.rgb * _ColorPower * in_COLOR0.rgb (independent of in_COLOR0.a!)
                    o.beamColor = half4(_MulColor0.rgb * _Color.rgb * (_ColorPower * v.color.rgb), v.color.a);
                }
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                half4 tex = tex2D(_MainTex, i.uv);
                return fixed4(saturate(tex.rgb * i.beamColor.rgb), saturate(tex.a * i.beamColor.a));
            }
            ENDCG
        }
    }
}
