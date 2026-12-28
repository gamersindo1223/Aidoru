// Built-in RP port of UmaViewer's OfflineSekai shader (Project SEKAI)
// integrated with CGSS stage tint, userExposure, Unity fog, and DoF depth output.
Shader "CGSS/GuestSekai"
{
    Properties
    {
        _MainTex ("Color", 2D) = "white" {}
        _ShadowTex ("Shadow color", 2D) = "white" {}
        _ValueTex ("Skin and light bias", 2D) = "gray" {}
        _FaceShadowTex ("Face SDF", 2D) = "white" {}
        _Skin ("Skin", Color) = (1,1,1,1)
        _Shadow1 ("Skin shade", Color) = (1,1,1,1)
        _Shadow2 ("Skin dark shade", Color) = (1,1,1,1)
        _UseFaceSDF ("Use face map", Float) = 0
        _Shadows ("Character shadows", Range(0,1)) = 1
        _EyeHighlight ("Eye highlight mask", Float) = 0
        _Threshold ("Eye highlight threshold", Range(0,1)) = 0.5
        _Cutoff ("Cutout", Range(0,1)) = 0
        [HideInInspector] _CharaColor ("Stage color", Color) = (1,1,1,1)
        [HideInInspector] _GuestLightDir ("Character Key Light", Vector) = (0.28,0.52,0.80,0)
        [HideInInspector] _FaceLight ("Head light", Vector) = (1,0,0,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "GUEST_SEKAI"
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            ZWrite On

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex, _ShadowTex, _ValueTex, _FaceShadowTex;
            float4 _CharaColor, _GuestLightDir, _FaceLight, _CGSSGlobalLightRates;
            float4 _Skin, _Shadow1, _Shadow2;
            float _EyeHighlight, _Threshold, _UseFaceSDF, _Shadows, _Cutoff;

            struct Output
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 face : TEXCOORD1;
                float3 normal : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            Output vert(appdata_full v)
            {
                Output o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.face = v.texcoord1.xy;
                o.normal = UnityObjectToWorldNormal(v.normal);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag(Output i) : SV_Target
            {
                half4 main = tex2D(_MainTex, i.uv);
                // Sekai/Live/Character/Eye-Highlight stores coverage in red, not alpha.
                if (_EyeHighlight > 0.5) clip(main.r - _Threshold);
                else if (_Cutoff > 0.0001) clip(main.a - _Cutoff);

                half3 color = main.rgb;
                if (_Shadows > 0)
                {
                    float3 ldir = _GuestLightDir.xyz;
                    if (dot(ldir, ldir) < 0.01) ldir = float3(0.28, 0.52, 0.80);

                    half3 value = tex2D(_ValueTex, i.uv).rgb;
                    float light = dot(normalize(i.normal), normalize(ldir)) * 0.5 + 0.5;
                    float amount = 1.0 - smoothstep(0.45, 0.55, light + value.b * 2.0 - 1.0);
                    if (_UseFaceSDF > 0)
                    {
                        float2 uv = float2(frac(i.face.x), i.face.y);
                        if (_FaceLight.x <= 0) uv.x = 1.0 - uv.x;
                        float edge = tex2D(_FaceShadowTex, uv).r;
                        amount = smoothstep(edge, max(edge + 0.001, lerp(edge, 1.0, 0.08)), _FaceLight.y);
                    }
                    half3 shade = tex2D(_ShadowTex, i.uv).rgb;
                    color = lerp(color, shade, amount * _Shadows);
                    if (value.r >= 0.5)
                    {
                        half s = lerp(main.r, shade.r, amount * _Shadows);
                        half3 hi = lerp(_Shadow1.rgb, _Skin.rgb, saturate(s * 2.0 - 1.0));
                        color = lerp(_Shadow2.rgb, hi, saturate(s * 2.0));
                    }
                }

                half keyLum = any(_WorldSpaceLightPos0.xyz)
                    ? max(_LightColor0.r, max(_LightColor0.g, _LightColor0.b))
                    : 1.15h;
                half userExposure = (_CGSSGlobalLightRates.w < 0.5 && any(_WorldSpaceLightPos0.xyz))
                    ? clamp(1.0h + (keyLum - 1.15h) * 0.35h, 0.55h, 1.35h)
                    : 1.0h;

                half4 outCol = half4(saturate(color * _CharaColor.rgb * userExposure), 1.0h);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Off
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _EyeHighlight, _Threshold, _Cutoff;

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
                half4 main = tex2D(_MainTex, i.uv);
                if (_EyeHighlight > 0.5) clip(main.r - _Threshold);
                else if (_Cutoff > 0.0001) clip(main.a - _Cutoff);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
}
