Shader "CGSS/StageWater"
{
    Properties
    {
        _MainTex ("Main / Surf / Caustic A", 2D) = "white" {}
        _SubTex ("Sub / Caustic B", 2D) = "white" {}
        _BumpMap ("Wave Normal Map", 2D) = "bump" {}
        _ColorMapSea ("Sea Color Ramp", 2D) = "white" {}
        _HasColorMapSea ("Has Sea Color Map", Float) = 0
        _UnderSeaColor ("Under Sea Color", Color) = (0.08, 0.34, 0.56, 1)
        _ReflColor ("Reflection Color", Color) = (0.58, 0.82, 0.98, 1)
        _MulColor0 ("Caustic Tint", Color) = (1, 1, 1, 1)
        _ColorPower ("Color Power", Float) = 1.0
        _WaveScale ("Wave Scale", Float) = 0.06
        _WaveSpeed ("Wave Speed", Vector) = (1.2, 0.8, -0.9, -1.1)
        _ReflectionBias ("Reflection Bias", Float) = 0.35
        _WaterMode ("Mode (0=Sea 1=Caustics 2=Surf)", Float) = 0
        _ZWrite ("ZWrite", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 0
    }
    SubShader
    {
        // Direct port of Cygames StageSeaLite, StageSeaSunrise, StageUnderSea, StageCaustics, and StageSeaSurf
        Tags { "Queue" = "Geometry+10" "RenderType" = "Opaque" }
        Cull Off
        ZWrite [_ZWrite]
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
                float4 waveUv : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                fixed4 vcolor : COLOR;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _SubTex;
            float4 _SubTex_ST;
            sampler2D _BumpMap;
            sampler2D _ColorMapSea;
            half _HasColorMapSea;
            half4 _UnderSeaColor;
            half4 _ReflColor;
            half4 _MulColor0;
            half _ColorPower;
            float _WaveScale;
            float4 _WaveSpeed;
            float _ReflectionBias;
            half _WaterMode;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldPos = wp;

                float sc = max(0.002, _WaveScale);
                float4 anim = _WaveSpeed * (_Time.x * 0.35);
                o.waveUv = wp.xzzx * sc + anim;
                o.vcolor = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                // Mode 1: StageCaustics / StageCausticsColor (Blend DstColor SrcColor -> neutral = 0.5)
                if (_WaterMode > 0.5 && _WaterMode < 1.5)
                {
                    float2 uv0 = i.worldPos.xz * 0.45 + float2(sin(_Time.y * 0.9), cos(_Time.y * 0.7)) * 0.04;
                    float2 uv1 = i.worldPos.xz * 0.31 - float2(cos(_Time.y * 0.6), sin(_Time.y * 0.8)) * 0.04;
                    half c0 = tex2D(_MainTex, uv0).r;
                    half c1 = tex2D(_SubTex, uv1).r;
                    half caust = saturate(c0 * c1);
                    half3 tint = _MulColor0.rgb * _ColorPower;
                    return fixed4(saturate(caust * tint + 0.5), 0.5);
                }

                // Mode 2: StageSeaSurf shoreline foam (exact GLSL blend=(1, 5) One SrcAlpha: rgb=foam*a, alpha=1 -> adds foam over ocean/sand!)
                if (_WaterMode >= 1.5)
                {
                    float phase = sin(_Time.y * 1.6) * 0.06;
                    half4 surf = tex2D(_MainTex, i.uv + float2(0.0, phase));
                    return fixed4(surf.rgb * surf.a, 1.0);
                }

                // Mode 0: StageSeaLite / StageSeaSunrise / StageUnderSea
                half3 n1 = tex2D(_BumpMap, i.waveUv.xy).rgb * 2.0 - 1.0;
                half3 n2 = tex2D(_BumpMap, i.waveUv.zw).rgb * 2.0 - 1.0;
                float3 waveN = normalize(float3(n1.xy + n2.xy, 1.5));

                float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float fresnel = pow(saturate(1.0 - abs(viewDir.y) + waveN.x * 0.15), 3.0);
                float reflFactor = saturate(fresnel + _ReflectionBias * 0.5);

                half3 deepCol = _UnderSeaColor.rgb;
                if (_HasColorMapSea > 0.5)
                {
                    half3 ramp = tex2D(_ColorMapSea, float2(saturate(reflFactor), 0.5)).rgb;
                    deepCol = ramp;
                }

                float3 sunDir = normalize(float3(0.15, 0.45, 0.88));
                float3 worldWaveN = normalize(float3(waveN.x * 0.45, 1.0, waveN.y * 0.45));
                float spec = pow(max(0.0, dot(reflect(-sunDir, worldWaveN), viewDir)), 48.0) * 0.55;

                half3 skyRefl = max(_ReflColor.rgb, half3(0.45, 0.72, 0.94));
                half3 rgb = lerp(deepCol, skyRefl, reflFactor) + spec;
                half alpha = saturate(max(_UnderSeaColor.a, 0.82));
                return fixed4(saturate(rgb), alpha);
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Cull Off
            ZWrite [_ZWrite]
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #include "UnityCG.cginc"

            half _WaterMode;
            struct v2f_d { V2F_SHADOW_CASTER; };

            v2f_d vertDepth(appdata_base v)
            {
                v2f_d o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 fragDepth(v2f_d i) : SV_Target
            {
                if (_WaterMode > 0.5) discard;
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
}
