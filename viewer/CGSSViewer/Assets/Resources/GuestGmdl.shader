// Built-in RP port of UmaViewer's OfflineGmdl shader (Star Rail, WuWa, Silver Palace)
// integrated with CGSS stage tint, userExposure, Unity fog, and DoF depth output.
Shader "CGSS/GuestGmdl"
{
    Properties
    {
        [MainTexture] _BaseMap ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _BackColor ("Back tint", Color) = (1,1,1,1)
        _ShadowColor ("Shade tint", Color) = (1,1,1,1)
        _LightMap ("Occlusion and ramp ID", 2D) = "gray" {}
        _EyeMask ("Eye exclusion", 2D) = "black" {}
        _Ramp ("Shade ramp", 2D) = "white" {}
        _RampBands ("Light map bands", Float) = 0
        _RampRow ("Fixed row", Float) = 0
        _RampOffset ("Ramp offset", Float) = 0
        _RampStrength ("Ramp strength", Float) = 0
        _Threshold ("Half-Lambert threshold", Float) = 0.5
        _HalfWidth ("Transition half width", Float) = 0
        _Shadows ("Character shadows", Range(0,1)) = 1
        _Flat ("Unshaded eyes", Float) = 0
        _ViewUV ("View normal UV", Float) = 0
        _Intensity ("Texture intensity", Float) = 1
        _Cutoff ("Cutout", Range(0,1)) = 0
        _Opacity ("Opacity", Float) = 1
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [HideInInspector] _ColorMask ("Color mask", Float) = 15
        [HideInInspector] _ZWrite ("Depth write", Float) = 1
        [HideInInspector] _SrcBlend ("Source blend", Float) = 1
        [HideInInspector] _DstBlend ("Destination blend", Float) = 0
        [HideInInspector] _Transparent ("Transparent", Float) = 0
        [HideInInspector] _Modulate ("Modulate", Float) = 0
        [HideInInspector] _ShadowOverlay ("Shadow overlay", Float) = 0
        [HideInInspector] _CharaColor ("Stage color", Color) = (1,1,1,1)
        [HideInInspector] _GuestLightDir ("Character Key Light", Vector) = (0.28,0.52,0.80,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "GUEST_GMDL"
            Tags { "LightMode"="ForwardBase" }
            Cull [_Cull]
            ColorMask [_ColorMask]
            ZWrite [_ZWrite]
            Blend [_SrcBlend] [_DstBlend]

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _BaseMap, _LightMap, _EyeMask, _Ramp;
            float4 _Color, _BackColor, _ShadowColor, _Ramp_TexelSize;
            float _RampBands, _RampRow, _RampOffset, _RampStrength, _Threshold, _HalfWidth;
            float _Shadows, _Flat, _ViewUV, _Intensity, _Cutoff, _Opacity, _Transparent, _Modulate, _ShadowOverlay;
            float _DstBlend;
            float4 _CharaColor, _GuestLightDir, _CGSSGlobalLightRates;

            struct Output
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float3 view : TEXCOORD2;
                float occlusion : TEXCOORD3;
                UNITY_FOG_COORDS(4)
            };

            Output vert(appdata_full v)
            {
                Output o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.view = WorldSpaceViewDir(v.vertex);
                o.occlusion = v.color.r;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            float3 Shade(Output i, float3 rgb, float3 n, float3 light)
            {
                float nl = dot(n, normalize(light));
                float h = saturate(nl * 0.5 + 0.5);
                float row = _RampRow;
                if (_RampBands > 0)
                {
                    // StarRailCharacterBody/Hair: G is half-scale AO, A selects the material ID.
                    float4 lm = tex2D(_LightMap, i.uv);
                    h *= 2.0 * lm.g * i.occlusion;
                    row = (min(floor(lm.a * _RampBands), _RampBands - 1.0) + 0.5) / _RampBands;
                }
                float width = max(_HalfWidth, fwidth(h) * 0.5);
                float lit = width > 0 ? smoothstep(_Threshold - width, _Threshold + width, h) : step(_Threshold, h);
                float3 dark = rgb * _ShadowColor.rgb;
                if (_RampStrength > 0)
                {
                    float u = _RampBands > 0 && _Threshold > 0 ? h / _Threshold : lit + _RampOffset;
                    float inset = _Ramp_TexelSize.x * 0.5;
                    float3 ramp = tex2Dlod(_Ramp, float4(clamp(u, inset, 1.0 - inset), row, 0, 0)).rgb;
                    dark *= lerp(1.0, ramp, _RampStrength);
                }
                float3 result = lerp(dark, rgb, lit);
                return lerp(rgb, result, _Shadows * (1.0 - tex2D(_EyeMask, i.uv).r));
            }

            float4 frag(Output i, float side : VFACE) : SV_Target
            {
                float3 n = normalize(i.normal) * (side < 0 ? -1.0 : 1.0);
                float3 viewNormal = mul((float3x3)UNITY_MATRIX_V, n);
                float2 uv = _ViewUV > 0 ? viewNormal.xy * 0.5 + 0.5 : i.uv;
                float4 surface = tex2D(_BaseMap, uv) * _Color;
                float coverage = saturate(surface.a * _Opacity);
                if (_Cutoff > 0.0001) clip(coverage - _Cutoff);

                float3 rgb = surface.rgb * _Intensity;
                if (side < 0) rgb *= _BackColor.rgb;

                // Destination already carries stage tint and fog; a lash shadow must not apply it twice.
                if (_Modulate > 0) return float4(lerp(1.0, rgb, coverage * _Shadows), 1.0);

                float3 light = _GuestLightDir.xyz;
                if (dot(light, light) < 0.01) light = float3(0.28, 0.52, 0.80);
                float3 ldir = normalize(light);
                if (_Flat == 0 && _Shadows > 0) rgb = Shade(i, rgb, n, ldir);

                // Subtle anime rim on opaque hair & outfits (skipped on eyes/faces/transparent).
                if (_Flat == 0 && _Transparent < 0.5 && _RampBands >= 0)
                {
                    float eyeMask = tex2D(_EyeMask, i.uv).r;
                    float3 vdir = normalize(i.view);
                    float fresnel = pow(1.0 - saturate(dot(n, vdir)), 3.6);
                    float rim = fresnel * saturate(dot(n, ldir) + 0.35) * 0.08 * (1.0 - eyeMask);
                    rgb += rim * lerp(rgb, float3(1.0, 1.0, 1.0), 0.35);
                }

                // Default Showcase key intensity is 1.15; keep default exposure at 1.00 to preserve face skin tones.
                half keyLum = any(_WorldSpaceLightPos0.xyz)
                    ? max(_LightColor0.r, max(_LightColor0.g, _LightColor0.b))
                    : 1.15h;
                half userExposure = (_CGSSGlobalLightRates.w < 0.5 && any(_WorldSpaceLightPos0.xyz))
                    ? clamp(1.0h + (keyLum - 1.15h) * 0.35h, 0.55h, 1.35h)
                    : 1.0h;

                rgb = saturate(rgb * _CharaColor.rgb * userExposure);

                float alpha = _Transparent > 0 ? coverage : 1.0;
                if (_ShadowOverlay > 0) alpha *= _Shadows;

                // Apply fog before premultiplying alpha so transparent layers never produce bright halos.
                float4 fogged = float4(rgb, 1.0);
                if (_Transparent > 0 && abs(_DstBlend - 1.0) < 0.25)
                {
                    UNITY_APPLY_FOG_COLOR(i.fogCoord, fogged, fixed4(0, 0, 0, 0));
                }
                else
                {
                    UNITY_APPLY_FOG(i.fogCoord, fogged);
                }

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
