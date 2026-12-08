Shader "CGSS/Additive"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _NoiseTex ("Beam Noise Texture (StageBeamLight)", 2D) = "white" {}
        _HasNoiseTex ("Has Noise Texture", Float) = 0
        _NoiseSpeed ("Noise UV Speed (XY)", Vector) = (0, 0, 0, 0)
        _IsBeamLight ("Is Volumetric BeamLight", Float) = 0
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _MulColor0 ("Mul Color 0", Color) = (1, 1, 1, 1)
        _MulColor1 ("Mul Color 1", Color) = (1, 1, 1, 1)
        _ColorPower ("Color Power", Float) = 1.0
        _ColorPowerMultiply ("Beam Color Power Multiply", Float) = 1.0
        _UseDualColor ("Use Dual Color (StageAddLightV)", Float) = 0
        _ScrollSpeed ("UV Scroll Speed (XY)", Vector) = (0, 0, 0, 0)
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 1
    }
    SubShader
    {
        // Direct GLSL port of StageAddLight1, StageAddLightV, StageLaser, StageBeamLight, StageBlinkLight, StageNeonBack
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull [_Cull]
        ZWrite Off
        // Exact Cygames compiled pass state offset=(-1.0, -1.0) so coplanar FootLight / floor light decals never Z-fight
        Offset -1, -1
        Blend [_SrcBlend] [_DstBlend]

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
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 noiseUv : TEXCOORD1;
                half4 beamColor : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _NoiseTex;
            float4 _NoiseTex_ST;
            half _HasNoiseTex;
            float4 _NoiseSpeed;
            half _IsBeamLight;
            half4 _Color;
            half4 _MulColor0;
            half4 _MulColor1;
            half _ColorPower;
            half _ColorPowerMultiply;
            half _UseDualColor;
            float4 _ScrollSpeed;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex) + _ScrollSpeed.xy * _Time.y;
                o.noiseUv = TRANSFORM_TEX(v.uv, _NoiseTex) + _NoiseSpeed.xy * _Time.x;

                half pwr = max(0.0, _ColorPower * _ColorPowerMultiply);
                if (_IsBeamLight > 0.5)
                {
                    float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                    float3 worldN = UnityObjectToWorldNormal(v.normal);
                    float3 viewDir = normalize(_WorldSpaceCameraPos.xyz - worldPos);
                    float edgeFade = pow(saturate(abs(dot(viewDir, worldN))), 2.2);
                    float coneDecay = pow(saturate(1.0 - v.uv.y), 0.75);
                    pwr *= edgeFade * coneDecay * 0.45;
                }

                if (_UseDualColor > 0.5)
                {
                    // Exact Cygames StageAddLightV: lerp(_MulColor0, _MulColor1, v.color.a) * v.color.a * _ColorPower
                    half3 grad = lerp(_MulColor0.rgb, _MulColor1.rgb, v.color.a);
                    o.beamColor = half4(grad * (v.color.a * pwr), v.color.a);
                }
                else
                {
                    // Exact Cygames StageAddLight1: _MulColor0 * _ColorPower * v.color.rgb (alpha = v.color.a)
                    o.beamColor = half4(_MulColor0.rgb * _Color.rgb * (pwr * v.color.rgb), v.color.a);
                }

                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                half4 tex = tex2D(_MainTex, i.uv);
                if (_HasNoiseTex > 0.5)
                {
                    half4 n = tex2D(_NoiseTex, i.noiseUv);
                    tex *= lerp(n, half4(1.0, 1.0, 1.0, 1.0), 0.35);
                }
                half4 col = half4(max(tex.rgb * i.beamColor.rgb, 0.0) * saturate(tex.a * i.beamColor.a), saturate(tex.a * i.beamColor.a));
                // Additive passes fog toward black so distant spotlight cones attenuate without double-adding fogColor
                UNITY_APPLY_FOG_COLOR(i.fogCoord, col, fixed4(0, 0, 0, 0));
                return col;
            }
            ENDCG
        }
    }
}
