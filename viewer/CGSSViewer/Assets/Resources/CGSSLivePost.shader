Shader "CGSS/LivePost"
{
    Properties
    {
        _MainTex ("Base", 2D) = "white" {}
        _BloomTex ("Bloom", 2D) = "black" {}
        _BloomParams ("Threshold, Intensity, BlurStepX, BlurStepY", Vector) = (0.75, 0.25, 0.002, 0.002)
        _BloomWeight ("Bloom Dof Weight", Float) = 0.2

        _DofTex ("DoF Blurred Background", 2D) = "black" {}
        _DofEnable ("DoF Enable", Float) = 0
        _DofCurveParams ("InvStartCurve, InvEndCurve, FocalZ, ForegroundSize", Vector) = (0, 0, 0, 0)
        _DofBlurOffset ("BlurStepX, BlurStepY, 0, 0", Vector) = (0.002, 0, 0, 0)

        _Film1Params ("Mode, ColorType, Power, VignetteInv", Vector) = (0, 0, 0, 0)
        _Film1Offset ("OffsetX, OffsetY, 0, 0", Vector) = (0, 0, 0, 0)
        _Film1Option ("OptionX, OptionY, OptionZ, OptionW", Vector) = (0, 0, 0, 0)
        _Film1Color0 ("Film1 Color0", Color) = (0, 0, 0, 0)
        _Film1Color1 ("Film1 Color1", Color) = (0, 0, 0, 0)
        _Film1Color2 ("Film1 Color2", Color) = (0, 0, 0, 0)
        _Film1Color3 ("Film1 Color3", Color) = (0, 0, 0, 0)

        _Film2Params ("Mode, ColorType, Power, VignetteInv", Vector) = (0, 0, 0, 0)
        _Film2Offset ("OffsetX, OffsetY, 0, 0", Vector) = (0, 0, 0, 0)
        _Film2Option ("OptionX, OptionY, OptionZ, OptionW", Vector) = (0, 0, 0, 0)
        _Film2Color0 ("Film2 Color0", Color) = (0, 0, 0, 0)
        _Film2Color1 ("Film2 Color1", Color) = (0, 0, 0, 0)
        _Film2Color2 ("Film2 Color2", Color) = (0, 0, 0, 0)
        _Film2Color3 ("Film2 Color3", Color) = (0, 0, 0, 0)
    }
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex;
        float4 _MainTex_TexelSize;
        sampler2D _BloomTex;
        float4 _BloomParams;
        float _BloomWeight;

        sampler2D _CameraDepthTexture;
        sampler2D _DofTex;
        float _DofEnable;
        float4 _DofCurveParams;
        float4 _DofBlurOffset;

        float4 _Film1Params;
        float4 _Film1Offset;
        float4 _Film1Option;
        half4 _Film1Color0;
        half4 _Film1Color1;
        half4 _Film1Color2;
        half4 _Film1Color3;

        float4 _Film2Params;
        float4 _Film2Offset;
        float4 _Film2Option;
        half4 _Film2Color0;
        half4 _Film2Color1;
        half4 _Film2Color2;
        half4 _Film2Color3;

        struct v2f
        {
            float4 pos : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        v2f vert(appdata_img v)
        {
            v2f o;
            o.pos = UnityObjectToClipPos(v.vertex);
            o.uv = v.texcoord;
            return o;
        }

        // Exact GLSL port of Cygames/ImageEffects/Rich/PostDofBloom_Rich Pass 7 & Pass 8 CoC
        float EvalDofCoC(float2 uv)
        {
            float2 duv = uv;
            #if UNITY_UV_STARTS_AT_TOP
            if (_MainTex_TexelSize.y < 0.0)
                duv.y = 1.0 - duv.y;
            #endif
            float rawDepth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, duv);
            float d = Linear01Depth(rawDepth);
            float bg = saturate((d - _DofCurveParams.z) * _DofCurveParams.y);
            float fg = 0.0;
            if (_DofCurveParams.w > 0.0005 && d < _DofCurveParams.z)
                fg = saturate((_DofCurveParams.z - d) * _DofCurveParams.x) * _DofCurveParams.w;
            return saturate(max(fg, bg));
        }

        // Exact PostBlit_Rich 4-corner gradient evaluation with _PostFilmOffsetParam
        half4 EvalFilmGradient(int colorType, float2 uv, float2 offsetParam, half4 c0, half4 c1, half4 c2, half4 c3)
        {
            float2 fuv = saturate(uv + offsetParam);
            // PostColorType: 0=ColorAll, 1=Color2TopBottom (c0 top -> c1 bottom), 2=Color2LeftRight (c0 left -> c1 right), 3=Color4
            if (colorType == 1)
                return lerp(c1, c0, fuv.y);
            if (colorType == 2)
                return lerp(c0, c1, fuv.x);
            if (colorType == 3)
            {
                half4 top = lerp(c0, c1, fuv.x);
                half4 bot = lerp(c2, c3, fuv.x);
                return lerp(bot, top, fuv.y);
            }
            return c0;
        }

        // Direct GLSL port of Cygames/ImageEffects/Rich/PostBlit_Rich
        half3 ApplyPostFilm(half3 src, float2 uv, float4 p, float2 offsetParam, float4 optionParam, half4 c0, half4 c1, half4 c2, half4 c3)
        {
            int mode = (int)(p.x + 0.5);
            if (mode <= 0) return src;
            float pwr = max(0.0, p.z);

            // PostFilmMode 7 = Monochrome: luminance scaled by _PostFilmPower, blended by _PostFilmColor0.a
            if (mode == 7)
            {
                if (c0.a <= 0.0005) return src;
                half lum = (src.r + src.g + src.b) * 0.333333343 * pwr;
                return lerp(src, lum * c0.rgb, saturate(c0.a));
            }

            if (pwr <= 0.0005) return src;

            // PostFilmMode 8 = Noise
            if (mode == 8)
            {
                float ang = dot(uv * optionParam.xx, float2(12.9898005, 78.2332993));
                float n = frac(tan(ang) * 43758.5469) + optionParam.y;
                return lerp(src, src * n, saturate(pwr));
            }

            // PostFilmMode: 1=Lerp, 2=Add, 3=Mul (4-corner gradient with _PostFilmOffsetParam)
            if (mode <= 3)
            {
                int ctype = (int)(p.y + 0.5);
                half4 grad = EvalFilmGradient(ctype, uv, offsetParam, c0, c1, c2, c3);
                if (mode == 1) return lerp(src, grad.rgb, saturate(grad.a * pwr));
                if (mode == 2) return src + grad.rgb * (grad.a * pwr);
                if (mode == 3) return lerp(src, src * grad.rgb, saturate(pwr));
            }

            // PostFilmMode: 4=VignetteLerp, 5=VignetteAdd, 6=VignetteMul (+ InverseVignette)
            // Exact Cygames PostBlit_Rich rational vignette curve using _PostFilmOffsetParam & _PostFilmOptionParam.xy
            float2 vp = (uv + offsetParam - 0.5) * 2.0;
            float d2 = dot(vp, vp);
            float t = saturate(d2 * optionParam.x);
            float denom = t + (1.0 - t) * optionParam.y;
            float vig = (t > 1e-6) ? (t / max(denom, 1e-6)) : 0.0;
            if (p.w > 0.5) vig = 1.0 - vig;

            if (mode == 4) return lerp(src, c0.rgb, saturate(vig * pwr));
            if (mode == 5) return src + c0.rgb * (vig * pwr);
            if (mode == 6) return lerp(src, src * c0.rgb, saturate(vig * pwr));
            return src;
        }
        ENDCG

        // Pass 0: Downsample + FastBloom BrightFilter (max(0, c - threshold))
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragBright

            fixed4 fragBright(v2f i) : SV_Target
            {
                float2 d = _MainTex_TexelSize.xy;
                half3 c = tex2D(_MainTex, i.uv + float2(-d.x, -d.y)).rgb
                        + tex2D(_MainTex, i.uv + float2( d.x, -d.y)).rgb
                        + tex2D(_MainTex, i.uv + float2(-d.x,  d.y)).rgb
                        + tex2D(_MainTex, i.uv + float2( d.x,  d.y)).rgb;
                c *= 0.25;

                half thresh = max(0.05, _BloomParams.x);
                half3 bright = max(half3(0.0, 0.0, 0.0), c - half3(thresh, thresh, thresh));
                return fixed4(bright, 1.0);
            }
            ENDCG
        }

        // Pass 1: 9-tap Kawase / Tent Blur (Bloom)
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragBlur

            fixed4 fragBlur(v2f i) : SV_Target
            {
                float2 s = _BloomParams.zw;
                half3 sum = tex2D(_MainTex, i.uv).rgb * 0.25;
                sum += tex2D(_MainTex, i.uv + float2(-s.x,  0.0)).rgb * 0.125;
                sum += tex2D(_MainTex, i.uv + float2( s.x,  0.0)).rgb * 0.125;
                sum += tex2D(_MainTex, i.uv + float2( 0.0, -s.y)).rgb * 0.125;
                sum += tex2D(_MainTex, i.uv + float2( 0.0,  s.y)).rgb * 0.125;
                sum += tex2D(_MainTex, i.uv + float2(-s.x, -s.y)).rgb * 0.0625;
                sum += tex2D(_MainTex, i.uv + float2( s.x, -s.y)).rgb * 0.0625;
                sum += tex2D(_MainTex, i.uv + float2(-s.x,  s.y)).rgb * 0.0625;
                sum += tex2D(_MainTex, i.uv + float2( s.x,  s.y)).rgb * 0.0625;
                return fixed4(sum, 1.0);
            }
            ENDCG
        }

        // Pass 2: DoF Half-Res Downsample + CoC into Alpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDofDownsample

            fixed4 fragDofDownsample(v2f i) : SV_Target
            {
                float2 d = abs(_MainTex_TexelSize.xy) * 0.5;
                half3 c = tex2D(_MainTex, i.uv + float2(-d.x, -d.y)).rgb
                        + tex2D(_MainTex, i.uv + float2( d.x, -d.y)).rgb
                        + tex2D(_MainTex, i.uv + float2(-d.x,  d.y)).rgb
                        + tex2D(_MainTex, i.uv + float2( d.x,  d.y)).rgb;
                c *= 0.25;
                float coc = EvalDofCoC(i.uv);
                return fixed4(c, coc);
            }
            ENDCG
        }

        // Pass 3: CoC-Weighted Separable 7-tap Blur (Direct port of Cygames/ImageEffects/WeightedBlur)
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDofWeightedBlur

            fixed4 fragDofWeightedBlur(v2f i) : SV_Target
            {
                half4 center = tex2D(_MainTex, i.uv);
                half3 accRgb = center.rgb * center.a;
                half accW = center.a + 1e-5;

                float2 stepOff = _DofBlurOffset.xy;
                for (int k = 1; k <= 3; k++)
                {
                    float2 off = stepOff * (float)k;
                    half4 sPos = tex2D(_MainTex, i.uv + off);
                    half4 sNeg = tex2D(_MainTex, i.uv - off);
                    accRgb += sPos.rgb * sPos.a + sNeg.rgb * sNeg.a;
                    accW += sPos.a + sNeg.a;
                }

                return fixed4(accRgb / accW, center.a);
            }
            ENDCG
        }

        // Pass 4: Composite Scene + PostDofBloom_Rich (DoF + CoC-modulated Bloom) + PostFilm1 + PostFilm2
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragComposite

            fixed4 fragComposite(v2f i) : SV_Target
            {
                half3 col = tex2D(_MainTex, i.uv).rgb;
                half coc = 0.0;
                if (_DofEnable > 0.5)
                {
                    coc = EvalDofCoC(i.uv);
                    half3 blurred = tex2D(_DofTex, i.uv).rgb;
                    col = lerp(col, blurred, coc);
                }

                if (_BloomParams.y > 0.001)
                {
                    // Exact PostDofBloom_Rich: in-focus uses _bloomDofWeight, out-of-focus ramps to 1.0
                    half bWeight = _DofEnable > 0.5
                        ? lerp(max(0.0, _BloomWeight), 1.0, coc)
                        : max(0.0, _BloomWeight);
                    col += tex2D(_BloomTex, i.uv).rgb * (_BloomParams.y * bWeight);
                }

                col = ApplyPostFilm(col, i.uv, _Film1Params, _Film1Offset.xy, _Film1Option, _Film1Color0, _Film1Color1, _Film1Color2, _Film1Color3);
                col = ApplyPostFilm(col, i.uv, _Film2Params, _Film2Offset.xy, _Film2Option, _Film2Color0, _Film2Color1, _Film2Color2, _Film2Color3);
                return fixed4(saturate(col), 1.0);
            }
            ENDCG
        }
    }
}
