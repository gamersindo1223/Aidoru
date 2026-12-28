Shader "CGSS/Opaque"
{
    Properties
    {
        _MainTex ("Diffuse Texture", 2D) = "white" {}
        _ControlMap ("_ControlMap (R:Spec G:Env B:Rim)", 2D) = "black" {}
        _HasControlMap ("Has Control Map", Float) = 0
        _SpecTex ("_SpecTex", 2D) = "white" {}
        _HasSpecTex ("Has Specular Map", Float) = 0
        _GlobalEnvTex ("_GlobalEnvTex", 2D) = "black" {}
        _HasEnvTex ("Has Env Map", Float) = 0
        _OutlineTex ("_OutlineTex", 2D) = "white" {}
        _HasOutlineTex ("Has Outline Tex", Float) = 0

        _IsRich ("Is Rich Shader", Float) = 1
        _UseTangentNormal ("Use Tangent Shading Normal", Float) = 1
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _CharaColor ("_CharaColor", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.0

        _RimNormalAdjust ("_RimNormalAdjust", Range(-2, 2)) = 0.0
        _RimPower ("_RimPower", Range(1, 16)) = 3.0
        _RimRate ("_RimRate", Range(0, 2)) = 1.0
        _RimColor ("_RimColor", Color) = (1, 1, 1, 1)
        _RimColorMulti ("_RimColorMulti", Color) = (1, 1, 1, 1)
        _RimShadow ("_RimShadow", Range(0, 2)) = 0.0
        _RimSpecRate ("_RimSpecRate", Range(0, 1)) = 0.0
        _DefaultRimMask ("Fallback Rim Mask", Range(0, 1)) = 0.0

        _bSpecular ("Disable Specular", Float) = 0
        _SpecPower ("_SpecPower", Range(1, 200)) = 32.0
        _SpecRate ("_SpecRate", Range(0, 2)) = 1.0
        _SpecColor ("_SpecColor", Color) = (1, 1, 1, 1)

        _EnvRate ("_EnvRate", Range(0, 1)) = 0.5
        _EnvBias ("_EnvBias", Range(0, 8)) = 1.5
        _GlobalEnvColor ("_GlobalEnvColor", Color) = (1, 1, 1, 1)
        _GlobalEnvRate ("_GlobalEnvRate", Float) = 1.0
        _GlobalSpecRate ("_GlobalSpecRate", Float) = 1.0
        _GlobalRimRate ("_GlobalRimRate", Float) = 1.0
        _GlobalRimShadowRate ("_GlobalRimShadowRate", Float) = 1.0

        _OutlineWidth ("Outline Width", Float) = 1.0
        _OutlineDarkness ("Outline Darkness", Float) = 0.65
        _outlineZOffset ("Outline Z Offset", Float) = 0.0015
        _CameraFov ("Camera FOV", Float) = 26.0

        // CharaTexFlake (view-dependent micro-facet sequin glitter)
        _IsFlake ("Is CharaTexFlake", Float) = 0
        _FlakeDecrease ("Flake Threshold", Float) = 0.2
        _FlakePower ("Flake Power", Float) = 2.0
        _FlakeCalcedColor ("Flake Calced Color", Color) = (1, 1, 1, 1)

        // CharaTexLuminous (animated emissive scanline / glow)
        _IsLuminous ("Is CharaTexLuminous", Float) = 0
        _LumBaseColor ("Luminous Base Color", Color) = (0, 0, 0, 1)
        _LumChGColor ("Luminous ControlG Color", Color) = (1, 1, 1, 1)
        _LumRange ("Luminous Range", Float) = 0.5
        _LumHighLight ("Luminous Highlight Width", Float) = 0.0
        _LumScrPos ("Luminous Scroll Position", Float) = 0.0
        _LumScrollAxis ("Luminous Axis (0=Y, 1=X)", Float) = 0.0
    }
    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" }

        // Pass 1: Direct GLSL port of Cygames/3DLive/Chara/CharaDefaultRich & CharaDefault
        Pass
        {
            Name "CHARA_MAIN"
            Tags { "LightMode" = "ForwardBase" }
            Cull Back
            ZWrite On

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float4 tangent : TANGENT;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float2 viewNormalXY : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ControlMap;
            sampler2D _SpecTex;
            sampler2D _GlobalEnvTex;
            half _HasControlMap;
            half _HasSpecTex;
            half _HasEnvTex;
            half _IsRich;
            half _UseTangentNormal;
            half4 _Color;
            half4 _CharaColor;
            half _Cutoff;

            float _RimNormalAdjust;
            float _RimPower;
            float _RimRate;
            half4 _RimColor;
            half4 _RimColorMulti;
            float _RimShadow;
            float _RimSpecRate;
            half _DefaultRimMask;

            half _bSpecular;
            // _SpecColor declared by Lighting.cginc
            float _SpecPower;
            float _SpecRate;

            half _EnvRate;
            half _EnvBias;
            half4 _GlobalEnvColor;
            half _GlobalEnvRate;
            half _GlobalSpecRate;
            half _GlobalRimRate;
            half _GlobalRimShadowRate;
            float4 _CGSSGlobalLightDir;
            float4 _CGSSGlobalLightRates; // x=rimRate, y=rimShadowRate, z=rimSpecRate, w=activeFlag

            half _IsFlake;
            float _FlakeDecrease;
            float _FlakePower;
            half4 _FlakeCalcedColor;

            half _IsLuminous;
            half4 _LumBaseColor;
            half4 _LumChGColor;
            float _LumRange;
            float _LumHighLight;
            float _LumScrPos;
            half _LumScrollAxis;

            half3 ApplyCharaLuminous(half3 rgb, float2 uv, half ctrlG)
            {
                float coord = _LumScrollAxis > 0.5 ? uv.x : uv.y;
                float dist = abs(_LumScrPos - coord) - _LumHighLight;
                float t = 1.0 - saturate(dist * _LumRange);
                float denom = t + (1.0 - t) * _LumRange;
                float glow = (t / max(denom, 1e-5)) * step(1e-6, t);
                half3 lumCol = lerp(_LumBaseColor.rgb, _LumChGColor.rgb, _HasControlMap > 0.5 ? ctrlG : 0.0);
                return rgb + (glow * _IsLuminous) * lumCol;
            }

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);

                // In Cygames Rich (_hq) meshes, in_TANGENT0.xyz stores the true surface lighting normal,
                // while in_NORMAL0.xyz stores the welded/averaged outline extrusion normal!
                float tanLenSq = dot(v.tangent.xyz, v.tangent.xyz);
                float3 objN = (_UseTangentNormal > 0.5 && tanLenSq > 0.01) ? v.tangent.xyz : v.normal;

                float3 worldN = mul((float3x3)unity_ObjectToWorld, objN);
                float wLen = length(worldN);
                worldN = wLen > 1e-4 ? (worldN / wLen) : float3(0, 0, 1);

                o.worldNormal = worldN;
                o.viewNormalXY = mul((float3x3)UNITY_MATRIX_V, worldN).xy;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                half4 mainSample = tex2D(_MainTex, i.uv) * _Color;
                if (_Cutoff > 0.001)
                    clip(mainSample.a - _Cutoff);

                // Adjust slightly only if user manually moved key light intensity slider in Light & Cam
                half keyLum = any(_WorldSpaceLightPos0.xyz)
                    ? max(_LightColor0.r, max(_LightColor0.g, _LightColor0.b))
                    : 1.0;
                // In Live MV (when Cutt GlobalLight is active), exposure comes strictly from _CharaColor
                half userExposure = (_CGSSGlobalLightRates.w < 0.5 && any(_WorldSpaceLightPos0.xyz))
                    ? clamp(1.0 + (keyLum - 1.0) * 0.35, 0.55, 1.35)
                    : 1.0;

                half3 ctrl = _HasControlMap > 0.5
                    ? tex2D(_ControlMap, i.uv).rgb
                    : half3(0.0, 0.0, _DefaultRimMask);

                // CharaDefault (SD) / CharaMayuRich / CharaUnlit / SD CharaTexLuminous
                if (_IsRich < 0.5)
                {
                    half3 sdRgb = mainSample.rgb * _CharaColor.rgb * userExposure;
                    if (_IsLuminous > 0.5)
                        sdRgb = ApplyCharaLuminous(sdRgb, i.uv, ctrl.g);
                    half4 sdCol = half4(saturate(sdRgb), 1.0);
                    UNITY_APPLY_FOG(i.fogCoord, sdCol);
                    return sdCol;
                }

                float3 worldN = normalize(i.worldNormal);
                // Row 2 of UNITY_MATRIX_V equals GLSL hlslcc_mtx4x4unity_MatrixV[0..2].z (camera-facing axis)
                float3 viewAxis = normalize(UNITY_MATRIX_V[2].xyz);
                float ndv = saturate(dot(viewAxis, worldN));

                half3 specTex = _HasSpecTex > 0.5
                    ? tex2D(_SpecTex, i.uv).rgb
                    : half3(1.0, 1.0, 1.0);

                // 1. Rim term (masked by _ControlMap.b)
                float rimFactor = pow(max(1.0 - ndv, 0.0), max(1.0, _RimPower + 1.0)) * _RimRate * ctrl.b;
                float3 rimTint = lerp(specTex, _RimColor.rgb, _RimSpecRate);
                float3 rimTerm = rimFactor * rimTint;

                // 2. Rim-normal-adjusted light dot product (Cutt GlobalLight overrides default when active)
                float3 adjN = normalize(worldN + viewAxis * _RimNormalAdjust);
                float3 lightDir = _CGSSGlobalLightRates.w > 0.5
                    ? normalize(_CGSSGlobalLightDir.xyz)
                    : (any(_WorldSpaceLightPos0.xyz)
                        ? normalize(_WorldSpaceLightPos0.xyz)
                        : normalize(float3(0.0, 0.9659, 0.2588)));
                float ndl = max(dot(lightDir, adjN), 0.0);

                // 3. Metallic / SphereMap Environment reflection (_GlobalEnvTex, masked by _ControlMap.g)
                float envWeight = (_HasControlMap > 0.5 && _HasEnvTex > 0.5)
                    ? saturate(ctrl.g * _EnvRate * _GlobalEnvRate)
                    : 0.0;
                float2 envUv = saturate(i.viewNormalXY * 0.5 + 0.5);
                half3 envTex = _HasEnvTex > 0.5
                    ? (tex2D(_GlobalEnvTex, envUv).rgb * _GlobalEnvColor.rgb)
                    : half3(1.0, 1.0, 1.0);
                half3 afterEnv = lerp(mainSample.rgb, envTex * mainSample.rgb * _EnvBias, envWeight);

                // 4. Specular highlight (_SpecTex * _SpecColor, masked by _ControlMap.r)
                //    Skipped for CharaTexFlake where _SpecTex stores micro-facet flake normals!
                half effSpecRate = _CGSSGlobalLightRates.w > 0.5 ? _CGSSGlobalLightRates.z : _GlobalSpecRate;
                float specWeight = (_IsFlake < 0.5 && _bSpecular < 0.5 && _HasControlMap > 0.5)
                    ? saturate(pow(max(ndl, 1e-5), max(1.0, _SpecPower)) * _SpecRate * ctrl.r * effSpecRate)
                    : 0.0;
                half3 afterSpec = lerp(afterEnv, specTex * _SpecColor.rgb, specWeight);

                // 5. Final combine with RimShadow & _CharaColor
                half effRimRate = _CGSSGlobalLightRates.w > 0.5 ? _CGSSGlobalLightRates.x : _GlobalRimRate;
                half effRimShadow = _CGSSGlobalLightRates.w > 0.5 ? _CGSSGlobalLightRates.y : _GlobalRimShadowRate;
                float rimShadow = saturate(ndl + _RimShadow + effRimShadow);
                half3 finalRgb = afterSpec + rimTerm * rimShadow * _RimColorMulti.rgb * effRimRate;
                finalRgb = finalRgb * _CharaColor.rgb * userExposure;

                // 6. Exact Cygames/3DLive/Chara/CharaTexFlake sequin sparkle reflection
                if (_IsFlake > 0.5 && _HasSpecTex > 0.5)
                {
                    float3 flakeN = specTex * 2.0 - 1.0;
                    float3 refl = flakeN - worldN * (2.0 * dot(flakeN, worldN));
                    float fd = dot(refl, viewAxis);
                    float fDenom = fd + (1.0 - fd) * _FlakePower;
                    float fVal = (abs(fDenom) > 1e-5) ? saturate(fd / fDenom) : 0.0;
                    float flakeMask = (fVal >= _FlakeDecrease) ? (_HasControlMap > 0.5 ? ctrl.g : 1.0) : 0.0;
                    finalRgb = lerp(finalRgb, _FlakeCalcedColor.rgb, flakeMask);
                }

                // 7. Exact Cygames/3DLive/Chara/CharaTexLuminous scanline / emissive glow
                if (_IsLuminous > 0.5)
                {
                    finalRgb = ApplyCharaLuminous(finalRgb, i.uv, ctrl.g);
                }

                half4 outCol = half4(saturate(finalRgb), 1.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }

        // Pass 2: Direct GLSL port of Hidden/CharaOutline
        Pass
        {
            Name "CHARA_OUTLINE"
            Cull Front
            ZWrite On
            ZTest Less

            CGPROGRAM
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

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_FOG_COORDS(1)
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _OutlineTex;
            half _HasOutlineTex;
            half4 _Color;
            half4 _CharaColor;
            half _Cutoff;
            float _OutlineWidth;
            half _OutlineDarkness;
            float _outlineZOffset;
            float _CameraFov;
            float _CGSSCameraFov;

            v2f vertOutline(appdata v)
            {
                v2f o;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);

                // Uniform-only early discard: never teleport per-vertex zero-weight verts
                // to a fixed clip coordinate or mixed-weight triangles streak to screen center.
                if (_OutlineWidth <= 0.0001)
                {
                    o.pos = float4(0.0, 0.0, 0.0, 0.0);
                    UNITY_TRANSFER_FOG(o, o.pos);
                    return o;
                }

                float weight = v.color.r * _OutlineWidth;

                // Preserve baked length of v.normal (DO NOT normalize: Cygames scales edge normals by crease weight!)
                float3 viewNormal = mul((float3x3)UNITY_MATRIX_IT_MV, v.normal);
                float2 projNormal = mul(UNITY_MATRIX_P, float4(viewNormal.xy, 0.0, 0.0)).xy;

                float activeFov = _CGSSCameraFov > 1.0 ? _CGSSCameraFov : _CameraFov;
                float fovScale = min(activeFov * 0.0333333351, 1.0);
                float widthScale = fovScale * 0.5 + 0.5;
                float zScale = 1.0 - v.color.g * fovScale;

                float4 clipPos = UnityObjectToClipPos(v.vertex);
                float outlineDelta = weight * 0.0028;
                clipPos.xy += projNormal * (widthScale * outlineDelta);

                // Push outline behind interior creases in clip space (GLES3 +Z == D3D11 Reversed-Z -Z)
                #if defined(UNITY_REVERSED_Z)
                clipPos.z -= _outlineZOffset * zScale;
                #else
                clipPos.z += _outlineZOffset * zScale;
                #endif

                o.pos = clipPos;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 fragOutline(v2f i) : SV_Target
            {
                half4 sampleTex = _HasOutlineTex > 0.5
                    ? tex2D(_OutlineTex, i.uv)
                    : (tex2D(_MainTex, i.uv) * _Color);
                if (_Cutoff > 0.001)
                    clip(sampleTex.a - _Cutoff);

                // Exact Hidden/CharaOutline ink formula: _OutlineTex * (_CharaColor * _outlineParam.y)
                half3 ink = sampleTex.rgb * (_CharaColor.rgb * _OutlineDarkness);
                half4 outCol = half4(saturate(ink), 1.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }

        // Pass 3: Depth-only ShadowCaster for Camera DepthTextureMode.Depth (PostDofBloom_Rich DoF)
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Cull Back
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #include "UnityCG.cginc"

            struct v2f_d { V2F_SHADOW_CASTER; };

            v2f_d vertDepth(appdata_base v)
            {
                v2f_d o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 fragDepth(v2f_d i) : SV_Target
            {
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
}
