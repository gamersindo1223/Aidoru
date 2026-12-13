Shader "CGSS/StageSplat"
{
    Properties
    {
        _MainTex ("Base Texture", 2D) = "white" {}
        _CtrlTex ("Control / Splat Map", 2D) = "black" {}
        _TileTexR ("Tile / Channel R", 2D) = "white" {}
        _TileTexG ("Tile / Channel G", 2D) = "white" {}
        _TileTexB ("Tile / Channel B", 2D) = "white" {}
        _AmbientColor ("Stage Ambient", Color) = (1, 1, 1, 1)
        _UseAmbient ("Use Stage Ambient", Float) = 1
        _IsSplatTexture ("Is StageSplatTexture (vcolor UV)", Float) = 0
    }
    SubShader
    {
        // Direct GLSL port of Cygames/3DLive/Stage/StageSplatting & StageSplatTexture
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" }
        Cull Back
        ZWrite On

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
                float2 uvMain : TEXCOORD0;
                float2 uvCtrl : TEXCOORD1;
                float2 uvR : TEXCOORD2;
                float2 uvG : TEXCOORD3;
                float2 uvB : TEXCOORD4;
                fixed4 vcolor : COLOR;
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _CtrlTex;
            float4 _CtrlTex_ST;
            sampler2D _TileTexR;
            float4 _TileTexR_ST;
            sampler2D _TileTexG;
            float4 _TileTexG_ST;
            sampler2D _TileTexB;
            float4 _TileTexB_ST;
            half4 _AmbientColor;
            half _UseAmbient;
            half _IsSplatTexture;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uvMain = TRANSFORM_TEX(v.uv, _MainTex);
                o.uvCtrl = TRANSFORM_TEX(v.uv, _CtrlTex);
                o.uvR = TRANSFORM_TEX(v.uv, _TileTexR);
                o.uvG = TRANSFORM_TEX(v.uv, _TileTexG);
                o.uvB = TRANSFORM_TEX(v.uv, _TileTexB);
                o.vcolor = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                half3 amb = lerp(half3(1.0, 1.0, 1.0), _AmbientColor.rgb, _UseAmbient);

                if (_IsSplatTexture > 0.5)
                {
                    // StageSplatTexture: _SplatMap sampled at vertex color XY, lerping _ChannelR -> G -> B
                    half2 splat = tex2D(_CtrlTex, i.vcolor.xy).gb;
                    half4 cR = tex2D(_TileTexR, i.uvR);
                    half4 cG = tex2D(_TileTexG, i.uvG);
                    half4 cB = tex2D(_TileTexB, i.uvB);
                    half4 c = lerp(cR, cG, splat.x);
                    c = lerp(c, cB, splat.y);
                    return fixed4(saturate(c.rgb * amb), 1.0);
                }

                // StageSplatting: _MainTex lerped with _TileTexR/G/B via _CtrlTex.rgb
                half3 ctrl = tex2D(_CtrlTex, i.uvCtrl).rgb;
                half4 col = tex2D(_MainTex, i.uvMain);
                col = lerp(col, tex2D(_TileTexR, i.uvR), ctrl.r);
                col = lerp(col, tex2D(_TileTexG, i.uvG), ctrl.g);
                col = lerp(col, tex2D(_TileTexB, i.uvB), ctrl.b);
                return fixed4(saturate(col.rgb * i.vcolor.rgb * amb), 1.0);
            }
            ENDCG
        }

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
