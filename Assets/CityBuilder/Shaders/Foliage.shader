// Foliage / vegetation shader for URP (Unity 6, URP 17).
//  * alpha-tested cards (trees, grass) and scanned shrubs, GPU instancing
//  * wind sway (global _CBWind set by EnvironmentController) + leaf flutter
//  * per-instance colour variation, height based AO, back-light translucency
//  * dithered distance fade (used for grass / far LOD culling)
Shader "CityBuilder/Foliage"
{
    Properties
    {
        [MainTexture] _BaseMap("Albedo (A = cutout)", 2D) = "white" {}
        [MainColor] _BaseColor("Tint", Color) = (1,1,1,1)
        [Normal] _BumpMap("Normal map", 2D) = "bump" {}
        _BumpScale("Normal strength", Float) = 1
        _MaskMap("Mask (R metal, G AO, A smoothness)", 2D) = "white" {}
        _Cutoff("Alpha cutoff", Range(0, 1)) = 0.4
        _Smoothness("Smoothness", Range(0, 1)) = 0.2
        _Translucency("Translucency", Range(0, 3)) = 0.7
        _TranslucencyColor("Translucency colour", Color) = (0.55, 0.75, 0.25, 1)
        _AOFromHeight("AO from height", Range(0, 1)) = 0.35
        _ObjectHeight("Object height (m)", Float) = 10
        _WindStrength("Wind sway", Range(0, 3)) = 1
        _WindFlutter("Leaf flutter", Range(0, 3)) = 1
        _ColorVariation("Instance colour variation", Range(0, 0.5)) = 0.12
        _FadeStart("Distance fade start (0 = off)", Float) = 0
        _FadeEnd("Distance fade end", Float) = 0
        _BackfaceFlip("Flip normals on back faces", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 0
        [Toggle(_ALPHATEST_ON)] _AlphaClip("Alpha clip", Float) = 1
        [Toggle(_NORMALMAP)] _UseNormalMap("Use normal map", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half _BumpScale;
            half _Cutoff;
            half _Smoothness;
            half _Translucency;
            half4 _TranslucencyColor;
            half _AOFromHeight;
            float _ObjectHeight;
            half _WindStrength;
            half _WindFlutter;
            half _ColorVariation;
            float _FadeStart;
            float _FadeEnd;
            half _BackfaceFlip;
            half _Cull;
            half _AlphaClip;
            half _UseNormalMap;
        CBUFFER_END

        TEXTURE2D(_BaseMap);    SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap);    SAMPLER(sampler_BumpMap);
        TEXTURE2D(_MaskMap);    SAMPLER(sampler_MaskMap);

        // x,y = wind direction (XZ), z = strength, w = speed. Set globally by EnvironmentController.
        float4 _CBWind;

        float CB_Hash12(float2 p)
        {
            float3 p3 = frac(float3(p.xyx) * 0.1031);
            p3 += dot(p3, p3.yzx + 33.33);
            return frac((p3.x + p3.y) * p3.z);
        }

        float3 CB_InstanceOrigin()
        {
            return float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23);
        }

        float CB_InstanceScale()
        {
            return length(float3(UNITY_MATRIX_M._m01, UNITY_MATRIX_M._m11, UNITY_MATRIX_M._m21));
        }

        // Returns the animated world position; heightNorm = 0 at the base, 1 at the top.
        float3 CB_ApplyWind(float3 positionWS, out float heightNorm)
        {
            float3 origin = CB_InstanceOrigin();
            float scale = max(CB_InstanceScale(), 1e-3);
            float h = max(0.0, positionWS.y - origin.y);
            float objH = max(0.1, _ObjectHeight * scale);
            heightNorm = saturate(h / objH);
            float bend = heightNorm * heightNorm;
            float phase = dot(origin.xz, float2(0.071, 0.053));
            float t = _Time.y * max(_CBWind.w, 0.0);
            float strength = _CBWind.z;
            float sway = (sin(t + phase) * 0.6 + sin(t * 2.31 + phase * 1.7) * 0.25 + 0.55) * strength * _WindStrength;
            float2 dir = _CBWind.xy;
            positionWS.xz += dir * (sway * bend * 0.02 * objH);
            positionWS.y -= sway * bend * 0.004 * objH;
            float flutterPhase = dot(positionWS, float3(1.31, 0.77, 1.13));
            float flutter = sin(t * 6.7 + flutterPhase) * sin(t * 3.1 + flutterPhase * 0.7);
            positionWS += float3(dir.x, 0.4, dir.y) * (flutter * 0.035 * _WindFlutter * strength * heightNorm);
            return positionWS;
        }

        half3 CB_InstanceTint()
        {
            float3 o = CB_InstanceOrigin();
            float a = CB_Hash12(o.xz * 0.37);
            float b = CB_Hash12(o.zx * 0.71 + 13.1);
            half3 v = half3(a - 0.5, (b - 0.5) * 0.6, (a - 0.5) * 0.5) * 2.0 * _ColorVariation;
            return 1.0 + v - (b - 0.5) * _ColorVariation * 0.6;
        }

        void CB_DistanceFade(float3 positionWS, float4 positionCS)
        {
            if (_FadeEnd > _FadeStart && _FadeEnd > 0.0)
            {
                float dist = distance(positionWS, GetCameraPositionWS());
                float fade = saturate((_FadeEnd - dist) / max(1e-3, _FadeEnd - _FadeStart));
                float2 p = positionCS.xy;
                float dither = frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
                clip(fade - dither - 0.001);
            }
        }

        half CB_Alpha(float2 uv)
        {
            return SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).a * _BaseColor.a;
        }
        ENDHLSL

        // ------------------------------------------------------------------
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]
            ZWrite On
            AlphaToMask Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local _NORMALMAP
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                half4 color       : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS    : TEXCOORD2;
                half4 tangentWS   : TEXCOORD3;
                half4 colorAO     : TEXCOORD4; // rgb instance tint, a = ambient occlusion
                half fogFactor    : TEXCOORD5;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float heightNorm;
                float3 positionWS = CB_ApplyWind(TransformObjectToWorld(input.positionOS.xyz), heightNorm);
                VertexNormalInputs n = GetVertexNormalInputs(input.normalOS, input.tangentOS);
                o.positionWS = positionWS;
                o.positionCS = TransformWorldToHClip(positionWS);
                o.normalWS = n.normalWS;
                real sign = input.tangentOS.w * GetOddNegativeScale();
                o.tangentWS = half4(n.tangentWS, sign);
                o.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                half ao = lerp(1.0, saturate(0.3 + heightNorm * 0.9), _AOFromHeight) * input.color.r;
                o.colorAO = half4(CB_InstanceTint(), ao);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings input, FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor;
                #if defined(_ALPHATEST_ON)
                    clip(albedo.a - _Cutoff);
                #endif
                CB_DistanceFade(input.positionWS, input.positionCS);

                half4 mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, input.uv);
                half3 normalWS = normalize(input.normalWS);
                half faceSign = IS_FRONT_VFACE(frontFace, 1.0, -1.0);
                if (_BackfaceFlip > 0.5)
                    normalWS *= faceSign;

                #if defined(_NORMALMAP)
                    half3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv), _BumpScale);
                    half3 bitangent = input.tangentWS.w * cross(input.normalWS, input.tangentWS.xyz);
                    half3x3 tbn = half3x3(input.tangentWS.xyz, bitangent, input.normalWS);
                    normalWS = NormalizeNormalPerPixel(TransformTangentToWorld(normalTS, tbn));
                    if (_BackfaceFlip > 0.5 && faceSign < 0)
                        normalWS = -normalWS;
                #endif

                float3 positionWS = input.positionWS;
                half3 viewDirWS = GetWorldSpaceNormalizeViewDir(positionWS);

                InputData inputData = (InputData)0;
                inputData.positionWS = positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = viewDirWS;
                inputData.shadowCoord = TransformWorldToShadowCoord(positionWS);
                inputData.fogCoord = input.fogFactor;
                inputData.vertexLighting = half3(0, 0, 0);
                inputData.bakedGI = SampleSH(normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                half3 baseColor = saturate(albedo.rgb * input.colorAO.rgb);
                SurfaceData surface = (SurfaceData)0;
                surface.albedo = baseColor;
                surface.metallic = 0;
                surface.specular = half3(0, 0, 0);
                surface.smoothness = _Smoothness * mask.a;
                surface.normalTS = half3(0, 0, 1);
                surface.occlusion = input.colorAO.a * mask.g;
                surface.emission = half3(0, 0, 0);
                surface.alpha = 1;

                half4 color = UniversalFragmentPBR(inputData, surface);

                // back-light translucency from the sun
                Light mainLight = GetMainLight(inputData.shadowCoord);
                half3 L = mainLight.direction;
                half back = pow(saturate(dot(viewDirWS, -L)), 4.0) * 0.75 + 0.25 * saturate(dot(-normalWS, L));
                half atten = mainLight.shadowAttenuation * mainLight.distanceAttenuation;
                color.rgb += baseColor * _TranslucencyColor.rgb * mainLight.color * (back * atten * _Translucency * surface.occlusion);

                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                color.a = 1;
                return color;
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings ShadowVert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float heightNorm;
                float3 positionWS = CB_ApplyWind(TransformObjectToWorld(input.positionOS.xyz), heightNorm);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
                #else
                    float3 lightDirectionWS = _LightDirection;
                #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
                o.positionCS = ApplyShadowClamping(positionCS);
                o.positionWS = positionWS;
                o.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return o;
            }

            half4 ShadowFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                #if defined(_ALPHATEST_ON)
                    clip(CB_Alpha(input.uv) - _Cutoff);
                #endif
                return 0;
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings DepthVert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float heightNorm;
                float3 positionWS = CB_ApplyWind(TransformObjectToWorld(input.positionOS.xyz), heightNorm);
                o.positionWS = positionWS;
                o.positionCS = TransformWorldToHClip(positionWS);
                o.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return o;
            }

            half DepthFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                #if defined(_ALPHATEST_ON)
                    clip(CB_Alpha(input.uv) - _Cutoff);
                #endif
                CB_DistanceFade(input.positionWS, input.positionCS);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DNVert
            #pragma fragment DNFrag
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS    : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings DNVert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float heightNorm;
                float3 positionWS = CB_ApplyWind(TransformObjectToWorld(input.positionOS.xyz), heightNorm);
                o.positionWS = positionWS;
                o.positionCS = TransformWorldToHClip(positionWS);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return o;
            }

            half4 DNFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                #if defined(_ALPHATEST_ON)
                    clip(CB_Alpha(input.uv) - _Cutoff);
                #endif
                CB_DistanceFade(input.positionWS, input.positionCS);
                return half4(NormalizeNormalPerPixel(input.normalWS), 0.0);
            }
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
