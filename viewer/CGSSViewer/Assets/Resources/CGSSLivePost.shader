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
        _Film1Offset ("OffsetX, OffsetY, ColorBlendFactor, 0", Vector) = (0, 0, 0, 0)
        _Film1Option ("OptionX, OptionY, OptionZ, OptionW", Vector) = (0, 0, 0, 0)
        _Film1Color0 ("Film1 Color0", Color) = (0, 0, 0, 0)
        _Film1Color1 ("Film1 Color1", Color) = (0, 0, 0, 0)
        _Film1Color2 ("Film1 Color2", Color) = (0, 0, 0, 0)
        _Film1Color3 ("Film1 Color3", Color) = (0, 0, 0, 0)
        _Film1Movie ("Film1 Movie", 2D) = "black" {}
        _Film1Mask ("Film1 Mask", 2D) = "white" {}

        _Film2Params ("Mode, ColorType, Power, VignetteInv", Vector) = (0, 0, 0, 0)
        _Film2Offset ("OffsetX, OffsetY, ColorBlendFactor, 0", Vector) = (0, 0, 0, 0)
        _Film2Option ("OptionX, OptionY, OptionZ, OptionW", Vector) = (0, 0, 0, 0)
        _Film2Color0 ("Film2 Color0", Color) = (0, 0, 0, 0)
        _Film2Color1 ("Film2 Color1", Color) = (0, 0, 0, 0)
        _Film2Color2 ("Film2 Color2", Color) = (0, 0, 0, 0)
        _Film2Color3 ("Film2 Color3", Color) = (0, 0, 0, 0)
        _Film2Movie ("Film2 Movie", 2D) = "black" {}
        _Film2Mask ("Film2 Mask", 2D) = "white" {}

        _Film3Params ("Mode, ColorType, Power, VignetteInv", Vector) = (0, 0, 0, 0)
        _Film3Offset ("OffsetX, OffsetY, ColorBlendFactor, 0", Vector) = (0, 0, 0, 0)
        _Film3Option ("OptionX, OptionY, OptionZ, OptionW", Vector) = (0, 0, 0, 0)
        _Film3Color0 ("Film3 Color0", Color) = (0, 0, 0, 0)
        _Film3Color1 ("Film3 Color1", Color) = (0, 0, 0, 0)
        _Film3Color2 ("Film3 Color2", Color) = (0, 0, 0, 0)
        _Film3Color3 ("Film3 Color3", Color) = (0, 0, 0, 0)
        _Film3Movie ("Film3 Movie", 2D) = "black" {}
        _Film3Mask ("Film3 Mask", 2D) = "white" {}

        _Film4Params ("Mode, ColorType, Power, VignetteInv", Vector) = (0, 0, 0, 0)
        _Film4Offset ("OffsetX, OffsetY, ColorBlendFactor, 0", Vector) = (0, 0, 0, 0)
        _Film4Option ("OptionX, OptionY, OptionZ, OptionW", Vector) = (0, 0, 0, 0)
        _Film4Color0 ("Film4 Color0", Color) = (0, 0, 0, 0)
        _Film4Color1 ("Film4 Color1", Color) = (0, 0, 0, 0)
        _Film4Color2 ("Film4 Color2", Color) = (0, 0, 0, 0)
        _Film4Color3 ("Film4 Color3", Color) = (0, 0, 0, 0)
        _Film4Movie ("Film4 Movie", 2D) = "black" {}
        _Film4Mask ("Film4 Mask", 2D) = "white" {}

        _CrossTex ("Crossfade camera", 2D) = "black" {}
        _CrossAlpha ("Crossfade alpha", Float) = 0
        _ScreenFade ("Screen Fade", Color) = (0, 0, 0, 0)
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
        float4 _Film1Control;
        float4 _Film1MovieST;
        sampler2D _Film1Movie;
        sampler2D _Film1Mask;

        float4 _Film2Params;
        float4 _Film2Offset;
        float4 _Film2Option;
        half4 _Film2Color0;
        half4 _Film2Color1;
        half4 _Film2Color2;
        half4 _Film2Color3;
        float4 _Film2Control;
        float4 _Film2MovieST;
        sampler2D _Film2Movie;
        sampler2D _Film2Mask;

        float4 _Film3Params;
        float4 _Film3Offset;
        float4 _Film3Option;
        half4 _Film3Color0;
        half4 _Film3Color1;
        half4 _Film3Color2;
        half4 _Film3Color3;
        float4 _Film3Control;
        float4 _Film3MovieST;
        sampler2D _Film3Movie;
        sampler2D _Film3Mask;

        float4 _Film4Params;
        float4 _Film4Offset;
        float4 _Film4Option;
        half4 _Film4Color0;
        half4 _Film4Color1;
        half4 _Film4Color2;
        half4 _Film4Color3;
        float4 _Film4Control;
        float4 _Film4MovieST;
        sampler2D _Film4Movie;
        sampler2D _Film4Mask;

        sampler2D _CrossTex;
        half _CrossAlpha;
        half4 _ScreenFade;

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

        float2 ScreenUV(float2 uv)
        {
            float2 duv = uv;
            #if UNITY_UV_STARTS_AT_TOP
            if (_MainTex_TexelSize.y < 0.0)
                duv.y = 1.0 - duv.y;
            #endif
            return duv;
        }

        float EvalDofCoC(float2 uv)
        {
            float d = Linear01Depth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, ScreenUV(uv)));
            float bg = saturate((d - _DofCurveParams.z) * _DofCurveParams.y);
            float fg = 0.0;
            if (_DofCurveParams.w > 0.0005 && d < _DofCurveParams.z)
                fg = saturate((_DofCurveParams.z - d) * _DofCurveParams.x) * _DofCurveParams.w;
            return bg - saturate(fg);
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
        // control: circle scale XY, 0=color or 1+movie colorBlend, normalized depth range.
        half3 ApplyPostFilm(half3 src, float2 uv, float depth, float4 p, float4 offsetParam, float4 optionParam,
                            half4 c0, half4 c1, half4 c2, half4 c3, float4 control,
                            sampler2D movie, sampler2D mask, float4 movieST)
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

            half coverage = control.w > 0.0 ? smoothstep(0.0, max(control.w, 1e-6), depth) : 1.0h;

            // PostFilmMode: 1=Lerp, 2=Add, 3=Mul
            if (mode <= 3)
            {
                int ctype = (int)(p.y + 0.5);
                half4 grad = EvalFilmGradient(ctype, uv, offsetParam.xy, c0, c1, c2, c3);
                if (control.z > 0.5)
                {
                    float2 movieUV = uv * movieST.xy + movieST.zw;
                    half4 frame = tex2D(movie, movieUV);
                    coverage *= tex2D(mask, movieUV).r;
                    if (control.z < 1.5) grad = frame;
                    else if (control.z < 2.5) grad.rgb = lerp(frame.rgb, grad.rgb, offsetParam.z);
                    else if (control.z < 3.5) grad.rgb = saturate(frame.rgb + grad.rgb * offsetParam.z);
                    else grad.rgb *= frame.rgb * offsetParam.z;
                }
                if (mode == 1) return lerp(src, grad.rgb, saturate(grad.a * pwr) * coverage);
                if (mode == 2) return src + grad.rgb * (grad.a * pwr * coverage);
                return lerp(src, src * max(grad.rgb * coverage, 1.0h - coverage), saturate(pwr));
            }

            // PostFilmMode: 4=VignetteLerp, 5=VignetteAdd, 6=VignetteMul (+ InverseVignette)
            // Exact Cygames PostBlit_Rich rational vignette curve using _PostFilmOffsetParam & _PostFilmOptionParam.xy
            float2 vp = (uv + offsetParam.xy - 0.5) * 2.0 * control.xy;
            float d2 = dot(vp, vp);
            float t = saturate(d2 * optionParam.x);
            float denom = t + (1.0 - t) * optionParam.y;
            float vig = (t > 1e-6) ? (t / max(denom, 1e-6)) : 0.0;
            if (p.w > 0.5) vig = 1.0 - vig;

            if (mode == 4) return lerp(src, c0.rgb, saturate(vig * pwr) * coverage);
            if (mode == 5) return src + c0.rgb * (vig * pwr * coverage);
            if (mode == 6) return lerp(src, src * max(c0.rgb * coverage, 1.0h - coverage), saturate(vig * pwr));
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
                return fixed4(c, _DofCurveParams.w > 0.0 ? saturate(-coc) : coc);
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
                // For foreground DoF, blur coverage with color across the silhouette.
                // Weighting only by CoC would exclude the in-focus pixels behind it.
                bool foreground = _DofCurveParams.w > 0.0;
                half4 acc = center;
                if (!foreground) acc.rgb *= acc.a;

                float2 stepOff = _DofBlurOffset.xy;
                for (int k = 1; k <= 3; k++)
                {
                    float2 off = stepOff * (float)k;
                    half4 sPos = tex2D(_MainTex, i.uv + off);
                    half4 sNeg = tex2D(_MainTex, i.uv - off);
                    if (!foreground)
                    {
                        sPos.rgb *= sPos.a;
                        sNeg.rgb *= sNeg.a;
                    }
                    acc += sPos + sNeg;
                }
                if (foreground) return acc / 7.0h;
                return fixed4(acc.rgb / max(acc.a, 1e-5h), center.a);
            }
            ENDCG
        }

        // Pass 4: Composite Scene + PostDofBloom_Rich (DoF + CoC-modulated Bloom) + PostFilm layers + screen fade
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragComposite
            #pragma target 3.5

            fixed4 fragComposite(v2f i) : SV_Target
            {
                half3 col = tex2D(_MainTex, i.uv).rgb;
                half coc = 0.0;
                if (_DofEnable > 0.5)
                {
                    half4 blurred = tex2D(_DofTex, i.uv);
                    half nearCoverage = _DofCurveParams.w > 0.0 ? saturate(blurred.a * 2.0h) : 0.0h;
                    coc = max(abs(EvalDofCoC(i.uv)), nearCoverage);
                    col = lerp(col, blurred.rgb, coc);
                }

                if (_BloomParams.y > 0.001)
                {
                    // Exact PostDofBloom_Rich: in-focus uses _bloomDofWeight, out-of-focus ramps to 1.0
                    half bWeight = _DofEnable > 0.5
                        ? lerp(max(0.0, _BloomWeight), 1.0, coc)
                        : max(0.0, _BloomWeight);
                    col += tex2D(_BloomTex, i.uv).rgb * (_BloomParams.y * bWeight);
                }

                float2 uv = ScreenUV(i.uv);
                float depth = 1.0;
                if (_Film1Control.w + _Film2Control.w + _Film3Control.w + _Film4Control.w > 0.0)
                    depth = Linear01Depth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv));
                col = ApplyPostFilm(col, uv, depth, _Film1Params, _Film1Offset, _Film1Option,
                    _Film1Color0, _Film1Color1, _Film1Color2, _Film1Color3, _Film1Control, _Film1Movie, _Film1Mask, _Film1MovieST);
                col = ApplyPostFilm(col, uv, depth, _Film2Params, _Film2Offset, _Film2Option,
                    _Film2Color0, _Film2Color1, _Film2Color2, _Film2Color3, _Film2Control, _Film2Movie, _Film2Mask, _Film2MovieST);
                col = ApplyPostFilm(col, uv, depth, _Film3Params, _Film3Offset, _Film3Option,
                    _Film3Color0, _Film3Color1, _Film3Color2, _Film3Color3, _Film3Control, _Film3Movie, _Film3Mask, _Film3MovieST);
                col = ApplyPostFilm(col, uv, depth, _Film4Params, _Film4Offset, _Film4Option,
                    _Film4Color0, _Film4Color1, _Film4Color2, _Film4Color3, _Film4Control, _Film4Movie, _Film4Mask, _Film4MovieST);
                if (_CrossAlpha > 0.0) col = lerp(col, tex2D(_CrossTex, uv).rgb, _CrossAlpha);
                col = lerp(col, _ScreenFade.rgb, saturate(_ScreenFade.a));
                return fixed4(saturate(col), 1.0);
            }
            ENDCG
        }

        // 5: Preserve previous camera color where the mask blocks the next shot.
        Pass
        {
            ColorMask 0
            ZWrite On
            ZTest LEqual
            CGPROGRAM
            #pragma vertex vertMask
            #pragma fragment fragMask
            float4 vertMask(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex); }
            fixed4 fragMask() : SV_Target { return 0; }
            ENDCG
        }
    }
}
