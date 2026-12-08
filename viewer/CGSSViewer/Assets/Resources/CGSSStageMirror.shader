Shader "CGSS/StageMirror"
{
    Properties
    {
        _MainTex ("Mirror Mask / Floor Texture", 2D) = "white" {}
        _ReflectionTex ("Planar Reflection RT", 2D) = "black" {}
        _Color ("Mirror Tint", Color) = (1, 1, 1, 1)
        _ReflectionRate ("Reflection Rate", Range(0, 1)) = 0.2
    }
    SubShader
    {
        // Direct GLSL port of FX/MirrorReflection (probe_frags_out.txt lines 183-219):
        // Non-depth-writing alpha blend over the stage floor so coplanar mirror planes NEVER Z-fight!
        Tags { "Queue" = "Geometry+25" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull Back
        ZWrite Off
        ZTest LEqual
        Offset -1, -1
        Blend SrcAlpha OneMinusSrcAlpha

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
                float2 uv : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
                fixed4 vcolor : COLOR;
                UNITY_FOG_COORDS(2)
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ReflectionTex;
            half4 _Color;
            half _ReflectionRate;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.screenPos = ComputeScreenPos(o.pos);
                o.vcolor = v.color;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 reflUv = i.screenPos.xy / max(1e-5, i.screenPos.w);
                half3 refl = tex2D(_ReflectionTex, reflUv).rgb;
                half3 mask = tex2D(_MainTex, i.uv).rgb;
                half4 col = half4(refl * mask * _Color.rgb, saturate(i.vcolor.a * _ReflectionRate));
                UNITY_APPLY_FOG(i.fogCoord, col);
                return col;
            }
            ENDCG
        }
    }
}
