// Built-in RP port of UmaViewer's OfflineZzz shader (Zenless Zone Zero)
// integrated with CGSS stage tint, userExposure, Unity fog, and DoF depth output.
Shader "CGSS/GuestZzz"
{
    Properties
    {
        [MainTexture] _BaseMap ("Diffuse", 2D) = "white" {}
        _LightTex ("Normal or face light map", 2D) = "gray" {}
        _Color ("Material tint", Color) = (1,1,1,1)
        _ShadowColor ("Material shade", Color) = (1,1,1,1)
        _SoftLightWidth ("Terminator width", Range(0,1)) = 0.1
        _LightMode ("Flat / body / face", Float) = 0
        _Shadows ("Character shadows", Range(0,1)) = 1
        _Cutoff ("Cutout", Range(0,1)) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [HideInInspector] _Transparent ("Transparent", Float) = 0
        [HideInInspector] _DstBlend ("Destination blend", Float) = 0
        [HideInInspector] _ZWrite ("Depth write", Float) = 1
        [HideInInspector] _CharaColor ("Stage color", Color) = (1,1,1,1)
        [HideInInspector] _GuestLightDir ("Character Key Light", Vector) = (0.28,0.52,0.80,0)
        [HideInInspector] _FaceLight ("Face light", Vector) = (1,0,0,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "GUEST_ZZZ"
            Tags { "LightMode"="ForwardBase" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            Blend One [_DstBlend]

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _BaseMap, _LightTex;
            float4 _Color, _ShadowColor, _CharaColor, _GuestLightDir, _FaceLight, _CGSSGlobalLightRates;
            float _LightMode, _Shadows, _SoftLightWidth, _Cutoff, _Transparent;

            struct Output
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float4 tangent : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            Output vert(appdata_full v)
            {
                Output o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.tangent = float4(UnityObjectToWorldDir(v.tangent.xyz), v.tangent.w * unity_WorldTransformParams.w);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag(Output i, float side : VFACE) : SV_Target
            {
                half4 base = tex2D(_BaseMap, i.uv) * _Color;
                if (_Cutoff > 0.0001) clip(base.a - _Cutoff);

                float shade = 0.0;
                float width = max(_SoftLightWidth, 0.001);
                float3 light = _GuestLightDir.xyz;
                if (dot(light, light) < 0.01) light = float3(0.28, 0.52, 0.80);

                if (_LightMode > 1.5)
                {
                    // Directional face shadow map (not tangent-space normal map).
                    float2 uv = i.uv;
                    if (_FaceLight.x < 0) uv.x = 1.0 - uv.x;
                    float edge = tex2D(_LightTex, uv).r;
                    shade = smoothstep(edge, edge + width, _FaceLight.y);
                }
                else if (_LightMode > 0.5)
                {
                    float2 xy = tex2D(_LightTex, i.uv).rg * 2.0 - 1.0;
                    float3 n = normalize(i.normal);
                    float3 t = normalize(i.tangent.xyz);
                    float3 b = cross(n, t) * i.tangent.w;
                    n = normalize(t * xy.x + b * xy.y + n * sqrt(saturate(1.0 - dot(xy, xy))));
                    float nl = dot(n, normalize(light)) * (side < 0 ? -1.0 : 1.0);
                    shade = 1.0 - smoothstep(-width, width, nl);
                }

                half keyLum = any(_WorldSpaceLightPos0.xyz)
                    ? max(_LightColor0.r, max(_LightColor0.g, _LightColor0.b))
                    : 1.15h;
                half userExposure = (_CGSSGlobalLightRates.w < 0.5 && any(_WorldSpaceLightPos0.xyz))
                    ? clamp(1.0h + (keyLum - 1.15h) * 0.35h, 0.55h, 1.35h)
                    : 1.0h;

                half3 rgb = base.rgb * lerp(1.0h, _ShadowColor.rgb, shade * _Shadows);
                rgb = saturate(rgb * _CharaColor.rgb * userExposure);

                half alpha = lerp(1.0h, base.a, _Transparent);
                half4 fogged = half4(rgb, 1.0h);
                UNITY_APPLY_FOG(i.fogCoord, fogged);
                return half4(fogged.rgb * alpha, alpha);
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
            float _Cutoff;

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
                if (_Cutoff > 0.0001) clip(tex2D(_BaseMap, i.uv).a * _Color.a - _Cutoff);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
}
