Shader "CGSS/Opaque"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _ControlMap ("Control Map (R:Spec G:Env B:Rim)", 2D) = "black" {}
        _HasControlMap ("Has Control Map", Float) = 0
        _SpecTex ("Specular Map", 2D) = "white" {}
        _HasSpecTex ("Has Specular Map", Float) = 0
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _CharaColor ("Character Light Tint", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.25
        _bSpecular ("Disable Specular", Float) = 0
        _SpecColor ("Specular Color", Color) = (1, 1, 1, 1)
        _SpecPower ("Specular Power", Float) = 15.0
        _SpecRate ("Specular Rate", Float) = 1.0
        _RimColor ("Rim Color", Color) = (1, 0.98, 1, 1)
        _RimPower ("Rim Power", Float) = 3.5
        _RimRate ("Rim Rate", Float) = 0.60
        _DefaultRimMask ("Fallback Rim Mask", Range(0, 1)) = 0.22
        _OutlineWidth ("Outline Width", Float) = 1.0
        _OutlineBrightness ("Outline Brightness", Range(0.1, 0.9)) = 0.50
    }
    SubShader
    {
        Tags { "Queue" = "AlphaTest" "RenderType" = "TransparentCutout" }

        // Pass 1: Authentic Cygames CharaDefaultRich anime forward pass
        Pass
        {
            Name "CHARA_MAIN"
            Tags { "LightMode" = "ForwardBase" }
            Cull Off
            ZWrite On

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
            sampler2D _ControlMap;
            sampler2D _SpecTex;
            half _HasControlMap;
            half _HasSpecTex;
            fixed4 _Color;
            fixed4 _CharaColor;
            fixed _Cutoff;
            half _bSpecular;
            // _SpecColor is already declared by Lighting.cginc
            half _SpecPower;
            half _SpecRate;
            fixed4 _RimColor;
            half _RimPower;
            half _RimRate;
            half _DefaultRimMask;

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
                fixed4 baseTex = tex2D(_MainTex, i.uv) * _Color;
                clip(baseTex.a - _Cutoff);

                float3 n = normalize(i.worldNormal);
                float3 v = normalize(i.worldView);
                if (dot(n, v) < 0.0) n = -n;

                float3 lightDir = any(_WorldSpaceLightPos0.xyz)
                    ? normalize(_WorldSpaceLightPos0.xyz)
                    : normalize(float3(0.22, 0.62, 0.75));

                // CGSS textures carry hand-painted soft anime shading; keep gain <= 1.0
                // so white skirts and lace never clip or wash out!
                half keyLum = max(_LightColor0.r, max(_LightColor0.g, _LightColor0.b));
                half lightScale = any(_WorldSpaceLightPos0.xyz)
                    ? clamp(0.84 + (keyLum - 1.0) * 0.20, 0.55, 1.00)
                    : 0.96;

                half ndlRaw = dot(n, lightDir);
                half wrap = smoothstep(-0.30, 0.45, ndlRaw);
                half3 shade = lerp(half3(0.91, 0.89, 0.93), half3(1.0, 1.0, 1.0), wrap) * lightScale;

                fixed4 ctrl = _HasControlMap > 0.5
                    ? tex2D(_ControlMap, i.uv)
                    : fixed4(0.0, 0.0, _DefaultRimMask, 1.0);

                half3 col = baseTex.rgb * shade;

                // CharaDefaultRich specular: lerp toward _SpecTex * _SpecColor masked by _ControlMap.r
                if (_bSpecular < 0.5 && _HasControlMap > 0.5 && _HasSpecTex > 0.5)
                {
                    float3 h = normalize(lightDir + v);
                    half ndh = max(0.0, dot(n, h));
                    half spec = saturate(pow(ndh, max(1.0, _SpecPower)) * _SpecRate * ctrl.r);
                    fixed3 specCol = tex2D(_SpecTex, i.uv).rgb * _SpecColor.rgb;
                    col = lerp(col, specCol, spec * 0.72);
                }

                // CharaDefaultRich rim light: masked by _ControlMap.b (0 on face/eyes to prevent washout)
                half rim = pow(1.0 - saturate(dot(n, v)), max(1.0, _RimPower + 1.0)) * _RimRate * ctrl.b;
                col += rim * (ndlRaw * 0.30 + 0.70) * _RimColor.rgb * 0.25;

                col *= _CharaColor.rgb;
                return fixed4(saturate(col), 1.0);
            }
            ENDCG
        }

        // Pass 2: Authentic Cygames vertex-color-weighted anime cel outline
        Pass
        {
            Name "CHARA_OUTLINE"
            Cull Front
            ZWrite On
            Offset 2, 2

            CGPROGRAM
            #pragma vertex vertOutline
            #pragma fragment fragOutline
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
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            fixed4 _CharaColor;
            fixed _Cutoff;
            half _OutlineWidth;
            half _OutlineBrightness;

            v2f vertOutline(appdata v)
            {
                v2f o;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);

                // Skip outline when disabled (e.g. eyebrows) or zero vertex weight
                float weight = v.color.r * _OutlineWidth;
                if (weight <= 0.001)
                {
                    o.pos = float4(0.0, 0.0, -2.0, 1.0);
                    return o;
                }

                float3 viewPos = UnityObjectToViewPos(v.vertex);
                float3 viewNormal = mul((float3x3)UNITY_MATRIX_IT_MV, v.normal);
                viewNormal.z = -0.06;
                float nLen = length(viewNormal);
                viewNormal = nLen > 1e-4 ? (viewNormal / nLen) : float3(0.0, 0.0, -1.0);

                float dist = max(0.25, -viewPos.z);
                float thickness = weight * lerp(0.0013, 0.0026, saturate((dist - 1.0) / 5.0));
                viewPos += viewNormal * thickness;
                o.pos = mul(UNITY_MATRIX_P, float4(viewPos, 1.0));
                return o;
            }

            fixed4 fragOutline(v2f i) : SV_Target
            {
                fixed4 baseTex = tex2D(_MainTex, i.uv) * _Color;
                clip(baseTex.a - _Cutoff);

                // Self-colored anime cel ink line; keeps crisp contrast even on pure white outfits
                half3 warmSlate = half3(0.48, 0.45, 0.52);
                half3 ink = baseTex.rgb * warmSlate * (_OutlineBrightness * 2.0);
                return fixed4(saturate(ink * _CharaColor.rgb), 1.0);
            }
            ENDCG
        }
    }
}
