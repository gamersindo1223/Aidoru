Shader "CGSS/Opaque"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.25
        _ToonShadow ("Shadow Floor", Range(0.4, 1.0)) = 0.78
        _RimPower ("Rim Power", Range(1.0, 8.0)) = 3.6
        _RimStrength ("Rim Strength", Range(0.0, 0.5)) = 0.14
    }
    SubShader
    {
        Tags { "Queue" = "AlphaTest" "RenderType" = "TransparentCutout" "LightMode" = "ForwardBase" }
        Cull Off
        ZWrite On

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float3 worldView : TEXCOORD2;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            fixed _Cutoff;
            half _ToonShadow;
            half _RimPower;
            half _RimStrength;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                float3 wn = UnityObjectToWorldNormal(v.normal);
                o.worldNormal = length(wn) > 0.001 ? normalize(wn) : float3(0, 0, 1);
                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldView = normalize(_WorldSpaceCameraPos.xyz - wp);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv) * _Color;
                clip(tex.a - _Cutoff);

                float3 n = normalize(i.worldNormal);
                float3 v = normalize(i.worldView);
                // Flip normal on backfaces (double-sided skirts/ribbons)
                if (dot(n, v) < 0.0) n = -n;

                float3 lightDir = any(_WorldSpaceLightPos0.xyz)
                    ? normalize(_WorldSpaceLightPos0.xyz)
                    : normalize(float3(0.25, 0.65, 0.70));

                half ndl = dot(n, lightDir) * 0.5 + 0.5;
                half ramp = smoothstep(0.36, 0.62, ndl);
                // Warm pink-tinted anime shadow floor so skin/costumes stay vibrant
                half3 shadowTint = half3(_ToonShadow, _ToonShadow * 0.96, _ToonShadow * 0.99);
                half3 shade = lerp(shadowTint, half3(1.0, 1.0, 1.0), ramp);

                half lightLum = max(0.65, max(_LightColor0.r, max(_LightColor0.g, _LightColor0.b)));
                half gain = clamp(lightLum, 0.72, 1.35);

                half rim = pow(1.0 - saturate(dot(n, v)), _RimPower) * _RimStrength * ramp;
                half3 rgb = tex.rgb * shade * gain + rim * half3(1.0, 0.98, 1.0);
                return fixed4(saturate(rgb), 1.0);
            }
            ENDCG
        }
    }
}
