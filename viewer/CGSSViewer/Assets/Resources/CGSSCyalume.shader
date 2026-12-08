Shader "CGSS/Cyalume"
{
    Properties
    {
        _MainTex ("Diffuse Texture", 2D) = "black" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        // Exact Cygames CyalumeDefault_hq blend state: Soft Additive (OneMinusDstColor, One)
        Blend OneMinusDstColor One
        ZWrite Off
        Cull Off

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
                fixed4 vcolor : COLOR;
                float3 worldPos : TEXCOORD1;
                UNITY_FOG_COORDS(2)
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            half4 _Color;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.vcolor = v.color;
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                // Discard any audience penlight row situated between the camera and the stage center (0,y,0)
                // or within CyalumeController3D._AudienceZposMargin (5m) of the camera lens so penlights
                // never float in front of the idols during wide shots while lighting up the full stadium
                // bowl whenever looking out toward the stands.
                float2 toCam = _WorldSpaceCameraPos.xz - i.worldPos.xz;
                float2 toStage = -i.worldPos.xz;
                if (dot(toCam, toStage) < 0.0)
                    discard;

                float camDistSq = dot(_WorldSpaceCameraPos - i.worldPos, _WorldSpaceCameraPos - i.worldPos);
                if (camDistSq < 20.25) // 4.5m margin
                    discard;

                half3 tex = tex2D(_MainTex, i.uv).rgb;
                if (dot(tex, tex) < 0.000004)
                    discard;

                half3 rgb = tex * i.vcolor.rgb * _Color.rgb;
                half4 outCol = half4(rgb, 0.1);
                UNITY_APPLY_FOG_COLOR(i.fogCoord, outCol, fixed4(0, 0, 0, 0));
                return outCol;
            }
            ENDCG
        }
    }
}
