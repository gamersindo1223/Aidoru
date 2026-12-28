Shader "CGSS/GuestToon"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _ToonMap ("Shade", 2D) = "white" {}
        _TripleMaskMap ("Triple Mask (R=AO G=Spec B=Cutout)", 2D) = "white" {}
        _OptionMaskMap ("Option Mask (G=Env B=Rim)", 2D) = "black" {}
        _EnvMap ("Environment Matcap", 2D) = "black" {}
        _EmissiveTex ("Emissive", 2D) = "black" {}
        _MaskColorTex ("Mask Color Area", 2D) = "gray" {}
        _High0Tex ("Eye Highlight", 2D) = "black" {}
        _ZekkenNumberTex ("Zekken Number", 2D) = "black" {}
        _Color ("Base", Color) = (1,1,1,1)
        _CharaColor ("Stage", Color) = (1,1,1,1)
        _GuestLightDir ("Character Key Light", Vector) = (0.28,0.52,0.80,0)
        _SpecularColor ("Specular Color", Color) = (1,1,1,1)
        _SpecularPower ("Specular Power", Range(0,1)) = 0.2
        _EnvRate ("Env Rate", Range(0,1)) = 0.5
        _EnvBias ("Env Bias", Range(0,8)) = 1.0
        _RimColor ("Rim Color", Color) = (1,1,1,0.392)
        _RimStep ("Rim Step", Range(0,1)) = 0.5
        _RimFeather ("Rim Feather", Range(0.001,1)) = 0.3
        _EmissiveColor ("Emissive Color", Color) = (1,1,1,1)
        _EmissiveIntensity ("Emissive Intensity", Range(0,5)) = 1.0
        _OutlineWidth ("Outline Width", Range(0,5)) = 1.0
        _OutlineColor ("Outline Color", Color) = (0.125,0.047,0.0,0.196)
        _MaskColorR1 ("Mask R1", Color) = (1,1,1,1)
        _MaskColorR2 ("Mask R2", Color) = (1,1,1,1)
        _MaskColorG1 ("Mask G1", Color) = (1,1,1,1)
        _MaskColorG2 ("Mask G2", Color) = (1,1,1,1)
        _MaskColorB1 ("Mask B1", Color) = (1,1,1,1)
        _MaskColorB2 ("Mask B2", Color) = (1,1,1,1)
        _MaskToonColorR1 ("Mask Toon R1", Color) = (1,1,1,1)
        _MaskToonColorR2 ("Mask Toon R2", Color) = (1,1,1,1)
        _MaskToonColorG1 ("Mask Toon G1", Color) = (1,1,1,1)
        _MaskToonColorG2 ("Mask Toon G2", Color) = (1,1,1,1)
        _MaskToonColorB1 ("Mask Toon B1", Color) = (1,1,1,1)
        _MaskToonColorB2 ("Mask Toon B2", Color) = (1,1,1,1)
        _UseTripleMask ("Use triple mask", Float) = 0
        _TripleMaskCutout ("Use TripleMask.b cutout", Float) = 0
        _UseOptionMaskMap ("Use option mask", Float) = 0
        _HasEnvMap ("Has env map", Float) = 0
        _HasEmissive ("Has emissive", Float) = 0
        _UseOutline ("Use outline", Float) = 0
        _UseMaskColor ("Use mask color", Float) = 0
        _UseZekken ("Use zekken number", Float) = 0
        _EyeHi ("Use eye highlight", Float) = 0
        _CheekRate ("Cheek multiply rate", Range(0,1)) = 0
        _Shade ("Use shade map", Float) = 0
        _Shadows ("Character shadows", Range(0,1)) = 1
        _Face ("Face", Float) = 0
        _Mode ("Alpha mode (0=Opaque 1=Cutout 2=Fade 3=CheekMul)", Float) = 0
        _Cutoff ("Alpha clip", Range(0,1)) = 0.5
        _SrcBlend ("Source", Float) = 1
        _DstBlend ("Destination", Float) = 0
        _ZWrite ("Depth write", Float) = 1
        _Cull ("Culling", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            Name "GUEST_TOON"
            Tags { "LightMode"="ForwardBase" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            Blend [_SrcBlend] [_DstBlend]

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex, _ToonMap, _TripleMaskMap, _OptionMaskMap, _EnvMap, _EmissiveTex;
            sampler2D _MaskColorTex, _High0Tex, _ZekkenNumberTex;
            float4 _MainTex_ST, _GuestLightDir, _CGSSGlobalLightRates;
            half4 _Color, _CharaColor, _SpecularColor, _RimColor, _EmissiveColor;
            half4 _MaskColorR1, _MaskColorR2, _MaskColorG1, _MaskColorG2, _MaskColorB1, _MaskColorB2;
            half4 _MaskToonColorR1, _MaskToonColorR2, _MaskToonColorG1, _MaskToonColorG2, _MaskToonColorB1, _MaskToonColorB2;
            half _SpecularPower, _EnvRate, _EnvBias, _RimStep, _RimFeather, _EmissiveIntensity;
            half _UseTripleMask, _TripleMaskCutout, _UseOptionMaskMap, _HasEnvMap, _HasEmissive;
            half _UseMaskColor, _UseZekken, _EyeHi, _CheekRate, _Shade, _Shadows, _Face, _Mode, _Cutoff;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 normal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half4 c = tex2D(_MainTex, i.uv) * _Color;

                // Mode 3: Gallop DitherMultiplyCheek (Blend DstColor Zero)
                if (_Mode > 2.5h)
                {
                    half3 mulRgb = lerp(half3(1.0h, 1.0h, 1.0h), c.rgb, _CheekRate);
                    return half4(mulRgb, 1.0h);
                }

                if (_Mode > 0.5h && _Mode < 1.5h) clip(c.a - _Cutoff);

                half3 tm = half3(0.5h, 0.0h, 1.0h);
                if (_UseTripleMask > 0.5h)
                {
                    tm = tex2D(_TripleMaskMap, i.uv).rgb;
                    if (_TripleMaskCutout > 0.5h && _Cutoff > 0.001h)
                        clip(tm.b - _Cutoff);
                }

                half3 baseRgb = c.rgb;
                half3 toonRgb = lerp(c.rgb * half3(0.84, 0.80, 0.88), tex2D(_ToonMap, i.uv).rgb, _Shade);

                // Gallop _MaskColorTex neutral=0.5: <0.49 blends R1/G1/B1, >0.51 blends R2/G2/B2.
                if (_UseMaskColor > 0.5h)
                {
                    half3 m = tex2D(_MaskColorTex, i.uv).rgb;
                    half3 w1 = (0.49h - min(m, 0.49h)) * 2.0408163h;
                    half3 w2 = (max(m, 0.51h) - 0.51h) * 2.0408163h;
                    half3 mc = (1.0h + w1.r * (_MaskColorR1.rgb - 1.0h)) * (1.0h + w2.r * (_MaskColorR2.rgb - 1.0h))
                             * (1.0h + w1.g * (_MaskColorG1.rgb - 1.0h)) * (1.0h + w2.g * (_MaskColorG2.rgb - 1.0h))
                             * (1.0h + w1.b * (_MaskColorB1.rgb - 1.0h)) * (1.0h + w2.b * (_MaskColorB2.rgb - 1.0h));
                    half3 mt = (1.0h + w1.r * (_MaskToonColorR1.rgb - 1.0h)) * (1.0h + w2.r * (_MaskToonColorR2.rgb - 1.0h))
                             * (1.0h + w1.g * (_MaskToonColorG1.rgb - 1.0h)) * (1.0h + w2.g * (_MaskToonColorG2.rgb - 1.0h))
                             * (1.0h + w1.b * (_MaskToonColorB1.rgb - 1.0h)) * (1.0h + w2.b * (_MaskToonColorB2.rgb - 1.0h));
                    baseRgb *= mc;
                    toonRgb *= mt;
                }

                if (_UseZekken > 0.5h)
                {
                    half4 zek = tex2D(_ZekkenNumberTex, i.uv);
                    baseRgb = lerp(baseRgb, zek.rgb, zek.a);
                    toonRgb = lerp(toonRgb, zek.rgb * 0.84h, zek.a);
                }

                half3 n = normalize(i.normal);
                float3 light = _GuestLightDir.xyz;
                if (dot(light, light) < 0.01) light = float3(0.28, 0.52, 0.80);
                half3 ldir = normalize(light);
                half nl = dot(n, ldir);
                half specMask = 0.0h;

                if (_UseTripleMask > 0.5h)
                {
                    nl += (tm.r - 0.5h) * 0.65h;
                    specMask = tm.g;
                }

                // Gallop _OptionMaskMap (_ctrl): G = env/matcap reflection mask, B = rim mask (neutral 0.5).
                half envMask = 0.0h;
                half rimMask = 0.5h;
                if (_UseOptionMaskMap > 0.5h)
                {
                    half3 opt = tex2D(_OptionMaskMap, i.uv).rgb;
                    envMask = opt.g;
                    rimMask = opt.b;
                }

                half band = smoothstep(-0.18h, 0.05h, nl);
                half litMix = lerp(1.0h, lerp(band, 1.0h, 0.82h * _Face), _Shadows);
                half3 lit = lerp(toonRgb, baseRgb, litMix);

                half3 vdir = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                half3 hdir = normalize(ldir + vdir);

                if (specMask > 0.01h && _Face < 0.5h)
                {
                    half specExp = lerp(14.0h, 42.0h, saturate(_SpecularPower));
                    half spec = pow(saturate(dot(n, hdir)), specExp) * specMask * 0.22h;
                    lit = saturate(lit + spec * _SpecularColor.rgb);
                }

                // Gallop _EnvMap spheremap reflection modulated by _OptionMaskMap.g * _EnvRate
                if (envMask > 0.005h && _Face < 0.5h)
                {
                    if (_HasEnvMap > 0.5h)
                    {
                        half3 vn = normalize(mul((float3x3)UNITY_MATRIX_V, n));
                        half3 envCol = tex2D(_EnvMap, vn.xy * 0.5h + 0.5h).rgb;
                        lit = lerp(lit, lit * envCol * _EnvBias, saturate(envMask * _EnvRate));
                    }
                    else
                    {
                        // Subtle metallic sheen from _ctrl.g when no explicit _EnvMap is bound
                        half sheen = pow(saturate(dot(n, hdir)), 10.0h) * envMask * 0.18h;
                        lit = saturate(lit + sheen * _SpecularColor.rgb);
                    }
                }

                if (_EyeHi > 0.5h)
                {
                    half4 hi = tex2D(_High0Tex, i.uv);
                    lit = saturate(lit + hi.rgb * hi.a * 0.85h);
                }

                // Default Showcase key intensity is 1.15; keep default exposure at 1.00 to avoid white-clipping faces.
                half keyLum = any(_WorldSpaceLightPos0.xyz)
                    ? max(_LightColor0.r, max(_LightColor0.g, _LightColor0.b))
                    : 1.15h;
                half userExposure = (_CGSSGlobalLightRates.w < 0.5 && any(_WorldSpaceLightPos0.xyz))
                    ? clamp(1.0h + (keyLum - 1.15h) * 0.35h, 0.55h, 1.35h)
                    : 1.0h;

                // Anime silhouette rim on hair & outfits modulated by _OptionMaskMap.b (never on faces/eyes).
                if (_Face < 0.5h && _Mode < 1.5h && rimMask > 0.01h)
                {
                    half nv = 1.0h - saturate(dot(n, vdir));
                    half rimBand = smoothstep(saturate(_RimStep - _RimFeather * 0.5h), saturate(_RimStep + _RimFeather * 0.5h + 0.001h), nv);
                    half rim = rimBand * saturate(nl + 0.35h) * rimMask * 0.24h * max(_RimColor.a, 0.35h);
                    lit += rim * lerp(baseRgb, _RimColor.rgb, 0.55h);
                }

                // Gallop _EmissiveTex additive emission
                if (_HasEmissive > 0.5h)
                {
                    half3 em = tex2D(_EmissiveTex, i.uv).rgb * _EmissiveColor.rgb * _EmissiveIntensity;
                    lit += em;
                }

                half3 finalRgb = saturate(lit * _CharaColor.rgb * userExposure);
                half4 outCol = half4(finalRgb, _Mode > 1.5h ? c.a : 1.0h);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }

        // Pass 2: Gallop-faithful character outline (active only when _UseOutline > 0.5)
        Pass
        {
            Name "GUEST_OUTLINE"
            Cull Front
            ZWrite On
            ZTest Less

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vertOutline
            #pragma fragment fragOutline
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f_o
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_FOG_COORDS(1)
            };

            sampler2D _MainTex, _TripleMaskMap, _MaskColorTex;
            float4 _MainTex_ST;
            half4 _Color, _CharaColor, _OutlineColor;
            half4 _MaskColorR1, _MaskColorR2, _MaskColorG1, _MaskColorG2, _MaskColorB1, _MaskColorB2;
            half _UseOutline, _UseTripleMask, _TripleMaskCutout, _UseMaskColor, _Mode, _Cutoff;
            float _OutlineWidth, _CGSSCameraFov;

            v2f_o vertOutline(appdata v)
            {
                v2f_o o;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);

                // Uniform-only early discard: per-vertex early return to a constant clip pos
                // tears mixed-weight triangles across the viewport (e.g. Uma hair tips / lace edges).
                if (_UseOutline <= 0.5 || _OutlineWidth <= 0.0001)
                {
                    o.pos = float4(0.0, 0.0, 0.0, 0.0);
                    UNITY_TRANSFER_FOG(o, o.pos);
                    return o;
                }

                float weight = v.color.r * _OutlineWidth;

                float3 viewNormal = mul((float3x3)UNITY_MATRIX_IT_MV, v.normal);
                float2 projNormal = mul(UNITY_MATRIX_P, float4(viewNormal.xy, 0.0, 0.0)).xy;

                float activeFov = _CGSSCameraFov > 1.0 ? _CGSSCameraFov : 30.0;
                float fovScale = min(activeFov * 0.0333333351, 1.0);
                float widthScale = fovScale * 0.5 + 0.5;

                float4 clipPos = UnityObjectToClipPos(v.vertex);
                float outlineDelta = weight * 0.0024;
                clipPos.xy += projNormal * (widthScale * outlineDelta);

                // Slight depth push behind interior creases (matches CGSSOpaque)
                float zPush = 0.0004 * (1.0 - v.color.g * fovScale);
                #if defined(UNITY_REVERSED_Z)
                clipPos.z -= zPush;
                #else
                clipPos.z += zPush;
                #endif

                o.pos = clipPos;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 fragOutline(v2f_o i) : SV_Target
            {
                half4 c = tex2D(_MainTex, i.uv) * _Color;
                if (_Mode > 0.5h && _Mode < 1.5h) clip(c.a - _Cutoff);
                if (_UseTripleMask > 0.5h && _TripleMaskCutout > 0.5h && _Cutoff > 0.001h)
                    clip(tex2D(_TripleMaskMap, i.uv).b - _Cutoff);

                half3 baseRgb = c.rgb;
                if (_UseMaskColor > 0.5h)
                {
                    half3 m = tex2D(_MaskColorTex, i.uv).rgb;
                    half3 w1 = (0.49h - min(m, 0.49h)) * 2.0408163h;
                    half3 w2 = (max(m, 0.51h) - 0.51h) * 2.0408163h;
                    half3 mc = (1.0h + w1.r * (_MaskColorR1.rgb - 1.0h)) * (1.0h + w2.r * (_MaskColorR2.rgb - 1.0h))
                             * (1.0h + w1.g * (_MaskColorG1.rgb - 1.0h)) * (1.0h + w2.g * (_MaskColorG2.rgb - 1.0h))
                             * (1.0h + w1.b * (_MaskColorB1.rgb - 1.0h)) * (1.0h + w2.b * (_MaskColorB2.rgb - 1.0h));
                    baseRgb *= mc;
                }

                // Exact Gallop _OutlineColor ink blend
                half3 ink = _OutlineColor.a < 0.5h
                    ? lerp(_OutlineColor.rgb, baseRgb, _OutlineColor.a * 2.0h)
                    : lerp(baseRgb, baseRgb * _OutlineColor.rgb, (_OutlineColor.a - 0.5h) * 2.0h);

                half4 outCol = half4(saturate(ink * _CharaColor.rgb), 1.0h);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }

        // Pass 3: Depth-only ShadowCaster for Camera DepthTextureMode.Depth (PostDofBloom_Rich DoF)
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull [_Cull]
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #include "UnityCG.cginc"

            sampler2D _MainTex, _TripleMaskMap;
            float4 _MainTex_ST;
            half4 _Color;
            half _UseTripleMask, _TripleMaskCutout, _Mode, _Cutoff;

            struct v2f_d
            {
                V2F_SHADOW_CASTER;
                float2 uv : TEXCOORD1;
            };

            v2f_d vertDepth(appdata_base v)
            {
                v2f_d o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                return o;
            }

            float4 fragDepth(v2f_d i) : SV_Target
            {
                if (_Mode > 2.5h) discard;
                if (_Mode > 0.5h && _Mode < 1.5h)
                {
                    half a = tex2D(_MainTex, i.uv).a * _Color.a;
                    clip(a - _Cutoff);
                }
                else if (_Mode > 1.5h)
                {
                    // Write depth for opaque regions of Uma alpha garments (coats/capes/frills)
                    // so _CameraDepthTexture DoF blurs them seamlessly with the character body.
                    half a = tex2D(_MainTex, i.uv).a * _Color.a;
                    clip(a - 0.35h);
                }
                if (_UseTripleMask > 0.5h && _TripleMaskCutout > 0.5h && _Cutoff > 0.001h)
                    clip(tex2D(_TripleMaskMap, i.uv).b - _Cutoff);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
}
