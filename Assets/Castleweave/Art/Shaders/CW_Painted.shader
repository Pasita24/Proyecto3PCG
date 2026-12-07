Shader "Castleweave/CW_Painted"
{
    Properties
    {
        [IntRange] _Family ("Surface family index", Range(0,8)) = 0
        _BaseColor ("Base color", Color) = (.79,.73,.63,1)
        _Accent ("Tint / weathered color", Color) = (.56,.61,.56,1)
        _Mortar ("Mortar / recess color", Color) = (.38,.34,.28,1)
        _MossColor ("Moss", Color) = (.35,.51,.28,1)
        _Pattern ("Width (m), height (m), radius mode, seed", Vector) = (.8,.33,0,0)
        _Grout ("Joint width", Range(.015,.18)) = .065
        _Variation ("Color variation", Range(0,1)) = .23
        _Wear ("Weathering", Range(0,1)) = .32
        _Moss ("Moss amount", Range(0,1)) = .38
        _MossHeight ("Moss base range (m)", Float) = 2.1
        _Roughness ("Roughness", Range(.12,1)) = .82
        _Height ("Local gradient height (m)", Float) = 3
        [HDR] _Emission ("Emission tint", Color) = (1,.7,.3,1)
        _Glow ("Emission strength", Range(0,3)) = 0
        _Pulse ("Emission pulse", Range(0,1)) = 0
        [NoScaleOffset] _Mark ("Optional motif (R)", 2D) = "white" {}
        _Motif ("Use motif in UV0", Range(0,1)) = 0
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor, _Accent, _Mortar, _MossColor, _Pattern, _Emission;
            float _Family, _Grout, _Variation, _Wear, _Moss, _MossHeight, _Roughness, _Height, _Glow, _Pulse, _Motif;
        CBUFFER_END
        TEXTURE2D(_Mark); SAMPLER(sampler_Mark);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 world : TEXCOORD0;
            float3 local : TEXCOORD1;
            half3 normal : TEXCOORD2;
            float2 uv : TEXCOORD3;
            half fog : TEXCOORD4;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings Vertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            output.world = TransformObjectToWorld(input.positionOS.xyz);
            output.local = input.positionOS.xyz;
            output.positionCS = TransformWorldToHClip(output.world);
            output.normal = TransformObjectToWorldNormal(input.normalOS);
            output.uv = input.uv;
            output.fog = ComputeFogFactor(output.positionCS.z);
            return output;
        }

        float Hash(float2 p)
        {
            float3 q = frac(float3(p.xyx) * float3(.1031,.1099,.1379));
            q += dot(q, q.yzx + 33.33);
            return frac((q.x + q.y) * q.z);
        }

        float Stroke(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            f = f*f*(3-2*f);
            return lerp(lerp(Hash(i), Hash(i+float2(1,0)), f.x),
                        lerp(Hash(i+float2(0,1)), Hash(i+1), f.x), f.y);
        }

        // Returns masonry face mask, bevel tone, and one paint value per block.
        float3 Courses(float2 p, float jitter)
        {
            float2 q = p / max(_Pattern.xy, .04);
            float course = floor(q.y);
            q.x *= lerp(.89, 1.13, Hash(float2(course, _Pattern.w+19)));
            q.x += .5*fmod(abs(course), 2) + .14*Hash(float2(course, _Pattern.w));
            q += jitter * float2(.044,.052);
            float2 cell = floor(q);
            float2 s = frac(q);
            float2 d = min(s, 1-s);
            float edge = min(d.x, d.y);
            float aa = min(.21, max(.012, max(fwidth(q.x), fwidth(q.y))*.48));
            float face = smoothstep(_Grout-aa, _Grout+aa, edge);
            float bevel = smoothstep(_Grout, _Grout+.17, min(s.y, 1-s.x));
            return float3(face, bevel, Hash(cell + _Pattern.w));
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 Fragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 n = normalize(input.normal);
                float3 p = input.world;
                float3 l = input.local;
                float localHeight = saturate(l.y / max(.05,_Height));
                float broad = Stroke((p.xz + p.y*float2(.23,.39))*.64 + _Pattern.w);
                float brush = Stroke(float2(p.x+p.z*.42,p.y+p.z*.3)*3.5);
                float damp = saturate(1-max(0,p.y)/max(.05,_MossHeight));
                float patch = smoothstep(.43,.77, broad*.72 + brush*.28);
                float moss = saturate(_Moss * patch * (.23*max(n.y,0) + 1.9*damp));
                half3 color = lerp(_BaseColor.rgb, _Accent.rgb, saturate((broad*.5 + brush*.18)*_Wear));
                half sheen = 1;
                half3 emission = 0;

                if (_Family < .5)
                {
                    float3 w = abs(n);
                    w *= w;
                    w *= w;
                    w /= max(.001, w.x+w.y+w.z);
                    float3 stone = Courses(p.zy, brush) * w.x + Courses(p.xz, brush) * w.y + Courses(p.xy, brush) * w.z;
                    color *= 1 + (stone.z-.5)*_Variation;
                    color *= lerp(.79,1.05,stone.y) * lerp(.88,1.04,saturate(p.y*.18));
                    color = lerp(_Mortar.rgb, color, lerp(.32, 1, stone.x));
                    color = lerp(color, _MossColor.rgb * lerp(.74,1.16,brush), moss);
                    sheen = lerp(.42,1,stone.x);
                }
                else if (_Family < 1.5)
                {
                    float3 roofNormal = normalize(TransformWorldToObjectDir(n));
                    float u = abs(roofNormal.x) > abs(roofNormal.z) ? l.z : l.x;
                    if (_Pattern.z > .5)
                        u = atan2(-l.x,-l.z) * (max(4, round(6.283 / max(_Pattern.x,.04))) * _Pattern.x / 6.283);
                    float3 tiles = Courses(float2(u,l.y), brush*.6);
                    color *= (1 + (tiles.z-.5)*_Variation) * lerp(.80,1.11,tiles.y);
                    color = lerp(_Mortar.rgb, color, lerp(.22,1,tiles.x));
                    color = lerp(color, _MossColor.rgb, _Moss * patch * (1-localHeight)*.42);
                }
                else if (_Family < 2.5)
                    color = lerp(color, _Accent.rgb, damp*_Wear*patch*.65) * (1+(brush-.5)*.08);
                else if (_Family < 3.5)
                {
                    float grain = Stroke(float2((l.x+l.z*.7)*16, l.y*.9)+_Pattern.w);
                    color *= .83 + .27*grain + .12*localHeight;
                }
                else if (_Family < 4.5)
                {
                    float mask = 1;
                    if (_Motif > .01)
                        mask = lerp(1, SAMPLE_TEXTURE2D(_Mark, sampler_Mark, input.uv).r, _Motif);
                    emission = _Emission.rgb * (_Glow * mask * (1-_Pulse*.24 + _Pulse*.24*sin(_Time.y*1.8+_Pattern.w)));
                    color *= lerp(.75,1.18,saturate(localHeight));
                }
                else if (_Family < 5.5)
                    color = lerp(_Accent.rgb, _BaseColor.rgb, saturate(.30 + localHeight*.58 + (broad-.5)*_Variation)) *
                            lerp(.87,1.08,brush);
                else if (_Family < 6.5)
                {
                    color = lerp(color, _Accent.rgb, smoothstep(.42,.76,broad)*_Wear);
                    color *= .88 + .20*Stroke(p.xz*.30) + .10*brush;
                }
                else
                    color *= .85 + .17*brush;

                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                    float4 shadow = ComputeScreenPos(TransformWorldToHClip(p));
                #else
                    float4 shadow = TransformWorldToShadowCoord(p);
                #endif
                Light light = GetMainLight(shadow);
                half lambert = saturate((dot(n,light.direction)+.25)/1.25);
                half3 ambient = max(SampleSH(n), half3(.15,.18,.20));
                half3 view = GetWorldSpaceNormalizeViewDir(p);
                half spec = pow(saturate(dot(n, SafeNormalize(view+light.direction))), lerp(75,5,_Roughness)) *
                            (1-_Roughness)*.32*sheen;
                half3 lit = color * (ambient + light.color*lambert*light.shadowAttenuation*light.distanceAttenuation) +
                            light.color*spec*light.shadowAttenuation + emission;
                return half4(MixFog(lit, input.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma vertex ShadowVertex
            #pragma fragment DepthFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection, _LightPosition;
            Varyings ShadowVertex(Attributes input)
            {
                Varyings output = Vertex(input);
                float3 lightDir = _LightDirection;
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    lightDir = normalize(_LightPosition-output.world);
                #endif
                output.positionCS = ApplyShadowClamping(TransformWorldToHClip(
                    ApplyShadowBias(output.world, output.normal, lightDir)));
                return output;
            }
            half4 DepthFragment(Varyings input) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment DepthFragment
            #pragma multi_compile_instancing
            half4 DepthFragment(Varyings input) : SV_Target { return input.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment NormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            half4 NormalsFragment(Varyings input) : SV_Target
            {
                float3 n = normalize(input.normal);
                #if defined(_GBUFFER_NORMALS_OCT)
                    return half4(PackFloat2To888(saturate(PackNormalOctQuadEncode(n)*.5+.5)),0);
                #else
                    return half4(n,0);
                #endif
            }
            ENDHLSL
        }
    }
}