Shader "CGSS/LivePost"
{
    Properties
    {
        _MainTex ("Base", 2D) = "white" {}
        _BloomTex ("Bloom", 2D) = "black" {}
        _BloomParams ("Threshold, Intensity, BlurStepX, BlurStepY", Vector) = (0.75, 0.25, 0.002, 0.002)
        _BloomWeight ("Bloom Dof Weight", Float) = 0.2

        _Film1Params ("Mode, ColorType, Power, VignetteInv", Vector) = (0, 0, 0, 0)
        _Film1Offset ("OffsetX, OffsetY, 0, 0", Vector) = (0, 0, 0, 0)
        _Film1Color0 ("Film1 Color0", Color) = (0, 0, 0, 0)
        _Film1Color1 ("Film1 Color1", Color) = (0, 0, 0, 0)
        _Film1Color2 ("Film1 Color2", Color) = (0, 0, 0, 0)
        _Film1Color3 ("Film1 Color3", Color) = (0, 0, 0, 0)

        _Film2Params ("Mode, ColorType, Power, VignetteInv", Vector) = (0, 0, 0, 0)
        _Film2Offset ("OffsetX, OffsetY, 0, 0", Vector) = (0, 0, 0, 0)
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

        float4 _Film1Params;
        float4 _Film1Offset;
        half4 _Film1Color0;
        half4 _Film1Color1;
        half4 _Film1Color2;
        half4 _Film1Color3;

        float4 _Film2Params;
        float4 _Film2Offset;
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
        half3 ApplyPostFilm(half3 src, float2 uv, float4 p, float2 offsetParam, half4 c0, half4 c1, half4 c2, half4 c3)
        {
            int mode = (int)(p.x + 0.5);
            if (mode <= 0) return src;
            float pwr = max(0.0, p.z);
            if (pwr <= 0.0005 && mode != 3 && mode != 6) return src;

            int ctype = (int)(p.y + 0.5);
            half4 grad = EvalFilmGradient(ctype, uv, offsetParam, c0, c1, c2, c3);
            float effPwr = saturate(grad.a * pwr);

            float2 centered = (uv - 0.5) * 2.0;
            float vig = saturate(dot(centered, centered) * 0.65);
            if (p.w > 0.5) vig = 1.0 - vig;

            // PostFilmMode: 1=Lerp, 2=Add, 3=Mul, 4=VignetteLerp, 5=VignetteAdd, 6=VignetteMul, 7=Monochrome
            if (mode == 1) return lerp(src, grad.rgb, effPwr);
            if (mode == 2) return src + grad.rgb * (grad.a * pwr);
            if (mode == 3) return lerp(src, src * grad.rgb, effPwr);
            if (mode == 4) return lerp(src, grad.rgb, saturate(vig * effPwr));
            if (mode == 5) return src + grad.rgb * (vig * grad.a * pwr);
            if (mode == 6) return lerp(src, src * grad.rgb, saturate(vig * effPwr));
            if (mode == 7)
            {
                half lum = dot(src, half3(0.299, 0.587, 0.114));
                return lerp(src, half3(lum, lum, lum) * (dot(grad.rgb, half3(1,1,1)) > 0.01 ? grad.rgb : half3(1,1,1)), effPwr);
            }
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

        // Pass 1: 9-tap Kawase / Tent Blur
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

        // Pass 2: Composite Scene + PostBloom_Rich (_bloomDofWeight) + PostFilm1 + PostFilm2
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragComposite

            fixed4 fragComposite(v2f i) : SV_Target
            {
                half3 col = tex2D(_MainTex, i.uv).rgb;
                if (_BloomParams.y > 0.001)
                {
                    half gain = _BloomParams.y * max(0.05, _BloomWeight);
                    col += tex2D(_BloomTex, i.uv).rgb * gain;
                }

                col = ApplyPostFilm(col, i.uv, _Film1Params, _Film1Offset.xy, _Film1Color0, _Film1Color1, _Film1Color2, _Film1Color3);
                col = ApplyPostFilm(col, i.uv, _Film2Params, _Film2Offset.xy, _Film2Color0, _Film2Color1, _Film2Color2, _Film2Color3);
                return fixed4(saturate(col), 1.0);
            }
            ENDCG
        }
    }
}
