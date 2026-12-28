// Built-in RP Genshin Impact character shader integrated with CGSS stage tint,
// userExposure, Unity fog, directional face SDF shadows, daytime packed ramps,
// backface UV2 linings, and DoF depth output.
Shader "CGSS/GuestGenshin"
{
    Properties
    {
        [MainTexture] _BaseMap ("Albedo", 2D) = "white" {}
        _LightMap ("LightMap (R=Metal G=AO B=Spec A=RampID)", 2D) = "gray" {}
        _FaceMap ("Face Shadow SDF", 2D) = "white" {}
        _Ramp ("Packed Shadow Ramp", 2D) = "white" {}
        _MTMap ("Metal Matcap", 2D) = "gray" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _ShadowColor ("Shadow Tint", Color) = (0.88,0.78,0.78,1)
        _MTLightColor ("Metal Light", Color) = (1,1,1,1)
        _MTDarkColor ("Metal Dark", Color) = (0.62,0.45,0.30,1)
        _GenshinMode ("0=Flat 1=Body/Hair 2=Face", Float) = 1
        _HasRamp ("Has Packed Ramp", Float) = 0
        _HasMTMap ("Has Metal Matcap", Float) = 0
        _BackFaceUV2 ("Use UV2 on BackFace", Float) = 0
        _Threshold ("Light Area", Range(0,1)) = 0.55
        _HalfWidth ("Shadow Softness", Range(0,0.5)) = 0.04
        _Shadows ("Character Shadows", Range(0,1)) = 1
        _Cutoff ("Cutout", Range(0,1)) = 0
        _Opacity ("Opacity", Float) = 1
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [HideInInspector] _ZWrite ("Depth write", Float) = 1
        [HideInInspector] _SrcBlend ("Source blend", Float) = 1
        [HideInInspector] _DstBlend ("Destination blend", Float) = 0
        [HideInInspector] _Transparent ("Transparent", Float) = 0
        [HideInInspector] _CharaColor ("Stage color", Color) = (1,1,1,1)
        [HideInInspector] _GuestLightDir ("Character Key Light", Vector) = (0.28,0.52,0.80,0)
        [HideInInspector] _FaceLight ("Face light", Vector) = (1,0,0,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "GUEST_GENSHIN"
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

            sampler2D _BaseMap, _LightMap, _FaceMap, _Ramp, _MTMap;
            float4 _Color, _ShadowColor, _MTLightColor, _MTDarkColor, _Ramp_TexelSize;
            float _GenshinMode, _HasRamp, _HasMTMap, _BackFaceUV2;
            float _Threshold, _HalfWidth, _Shadows, _Cutoff, _Opacity, _Transparent;
            float4 _CharaColor, _GuestLightDir, _FaceLight, _CGSSGlobalLightRates;

            struct Output
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                float3 normal : TEXCOORD2;
                float3 view : TEXCOORD3;
                float occlusion : TEXCOORD4;
                UNITY_FOG_COORDS(5)
            };

            Output vert(appdata_full v)
            {
                Output o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.uv2 = v.texcoord1.xy;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.view = WorldSpaceViewDir(v.vertex);
                o.occlusion = v.color.r;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            float4 frag(Output i, float side : VFACE) : SV_Target
            {
                float2 uv = (side < 0 && _BackFaceUV2 > 0.5) ? i.uv2 : i.uv;
                float4 surface = tex2D(_BaseMap, uv) * _Color;
                float coverage = saturate(surface.a * _Opacity);
                if (_Cutoff > 0.0001) clip(coverage - _Cutoff);

                float3 rgb = surface.rgb;
                float nSq = dot(i.normal, i.normal);
                float3 n = (nSq > 1e-8 ? i.normal * rsqrt(nSq) : float3(0.0, 1.0, 0.0)) * (side < 0 ? -1.0 : 1.0);
                float3 light = _GuestLightDir.xyz;
                if (dot(light, light) < 0.01) light = float3(0.28, 0.52, 0.80);
                float3 ldir = normalize(light);

                if (_GenshinMode > 1.5 && _Shadows > 0.001)
                {
                    // Genshin directional face SDF shadow masked by _LightMapTex.r so eyes/brows/mouth stay crisp.
                    float2 sdfUv = i.uv;
                    if (_FaceLight.x < 0) sdfUv.x = 1.0 - sdfUv.x;
                    float sdf = tex2D(_FaceMap, sdfUv).a;
                    float skinMask = tex2D(_LightMap, i.uv).r;
                    float faceAngle = saturate(_FaceLight.y * 0.92 - 0.04);
                    float w = max(0.03, fwidth(sdf) * 1.5);
                    float faceShade = smoothstep(sdf - w, sdf + w, faceAngle) * skinMask;
                    rgb *= lerp(float3(1.0, 1.0, 1.0), _ShadowColor.rgb, faceShade * _Shadows);
                }
                else if (_GenshinMode > 0.5 && _Shadows > 0.001)
                {
                    float4 lm = tex2D(_LightMap, uv);
                    float halfLambert = saturate(dot(n, ldir) * 0.5 + 0.5);
                    float ao = saturate(lm.g * 2.0) * saturate(i.occlusion);
                    float shadeVal = halfLambert * lerp(0.55, 1.0, ao);
                    if (lm.g < 0.08) shadeVal = 0.0;
                    else if (lm.g > 0.92) shadeVal = 1.0;

                    float w = max(_HalfWidth, fwidth(shadeVal) * 0.75);
                    float lit = smoothstep(_Threshold - w, _Threshold + w, shadeVal);

                    float3 dark = rgb * _ShadowColor.rgb;
                    if (_HasRamp > 0.5)
                    {
                        // Top 5 rows (v = 0.5..1.0) of 256x20 _PackedShadowRampTex are daytime warm ramps.
                        float band = clamp(floor(lm.a * 4.99), 0.0, 4.0);
                        float row = 1.0 - (band + 0.5) * 0.1;
                        float inset = _Ramp_TexelSize.x * 0.5;
                        float u = clamp(shadeVal / max(_Threshold, 0.01), inset, 1.0 - inset);
                        float3 ramp = tex2Dlod(_Ramp, float4(u, row, 0, 0)).rgb;
                        dark = rgb * ramp;
                    }
                    rgb = lerp(rgb, lerp(dark, rgb, lit), _Shadows);

                    // Subtle metallic trim matcap for gold ornaments, visions, and armor.
                    if (_HasMTMap > 0.5)
                    {
                        float metalMask = smoothstep(0.78, 0.92, lm.r);
                        if (metalMask > 0.01)
                        {
                            float2 mcUv = mul((float3x3)UNITY_MATRIX_V, n).xy * 0.5 + 0.5;
                            float mc = tex2Dlod(_MTMap, float4(mcUv, 0, 0)).r;
                            float3 mCol = lerp(_MTDarkColor.rgb, _MTLightColor.rgb, mc);
                            rgb = lerp(rgb, rgb * lerp(0.85, 1.32, mc) * lerp(float3(1.0, 1.0, 1.0), mCol, 0.35), metalMask * 0.55);
                        }
                    }

                    // Soft anime rim highlight on opaque hair and outfits.
                    if (_Transparent < 0.5)
                    {
                        float vSq = dot(i.view, i.view);
                        float3 vdir = vSq > 1e-8 ? i.view * rsqrt(vSq) : float3(0.0, 0.0, 1.0);
                        float fresnel = pow(max(1e-5, 1.0 - saturate(dot(n, vdir))), 3.8);
                        float rim = fresnel * saturate(dot(n, ldir) + 0.35) * 0.08;
                        rgb += rim * lerp(rgb, float3(1.0, 1.0, 1.0), 0.35);
                    }
                }

                half keyLum = any(_WorldSpaceLightPos0.xyz)
                    ? max(_LightColor0.r, max(_LightColor0.g, _LightColor0.b))
                    : 1.15h;
                half userExposure = (_CGSSGlobalLightRates.w < 0.5 && any(_WorldSpaceLightPos0.xyz))
                    ? clamp(1.0h + (keyLum - 1.15h) * 0.35h, 0.55h, 1.35h)
                    : 1.0h;

                rgb = saturate(rgb * _CharaColor.rgb * userExposure);
                float alpha = _Transparent > 0.5 ? coverage : 1.0;

                float4 fogged = float4(rgb, 1.0);
                UNITY_APPLY_FOG(i.fogCoord, fogged);
                return float4(fogged.rgb * alpha, alpha);
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #include "UnityCG.cginc"

            sampler2D _BaseMap;
            float4 _Color;
            float _Opacity, _Cutoff;

            struct v2f_d
            {
                V2F_SHADOW_CASTER;
                float2 uv : TEXCOORD1;
            };

            v2f_d vertDepth(appdata_base v)
            {
                v2f_d o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                o.uv = v.texcoord.xy;
                return o;
            }

            float4 fragDepth(v2f_d i) : SV_Target
            {
                if (_Cutoff > 0.0001)
                {
                    float coverage = saturate(tex2D(_BaseMap, i.uv).a * _Color.a * _Opacity);
                    clip(coverage - _Cutoff);
                }
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
}
