// Water for rivers, lakes and the sea (URP 17).
//  * depth-based absorption + refraction (camera depth & opaque textures)
//  * two scrolling detail normal maps; rivers flow along UV.x (metres along the river)
//  * Gerstner swell for the sea (vertex), shoreline / crest foam
//  * Fresnel reflection: environment cube when available, analytic sky otherwise
//  * soft shore transition (alpha from water depth)
Shader "CityBuilder/Water"
{
    Properties
    {
        _ShallowTint("Shallow tint", Color) = (0.75, 0.88, 0.85, 1)
        _DeepColor("Deep colour", Color) = (0.02, 0.07, 0.10, 1)
        _Absorption("Absorption per metre (RGB)", Vector) = (0.45, 0.12, 0.09, 0)
        [Normal] _NormalA("Detail normal A", 2D) = "bump" {}
        [Normal] _NormalB("Detail normal B", 2D) = "bump" {}
        _NormalScaleA("Normal A tiling (1/m)", Float) = 0.05
        _NormalScaleB("Normal B tiling (1/m)", Float) = 0.013
        _NormalStrength("Normal strength", Range(0, 2)) = 0.6
        _FlowAlongUV("Flow along UV.x (rivers)", Float) = 0
        _FlowSpeed("Flow speed (m/s)", Float) = 0.6
        _FoamTex("Foam noise", 2D) = "gray" {}
        _FoamAmount("Foam amount", Range(0, 2)) = 0.5
        _FoamDepth("Shore foam depth (m)", Float) = 1.0
        _Refraction("Refraction strength", Range(0, 0.2)) = 0.04
        _Smoothness("Smoothness", Range(0, 1)) = 0.94
        _SwellHeight("Swell height (m, sea only)", Float) = 0
        _SwellLength("Swell wave length (m)", Float) = 60
        _EdgeSoftness("Shore edge softness (m)", Float) = 0.35
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-10" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "WaterForward"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _ShallowTint;
                half4 _DeepColor;
                float4 _Absorption;
                float4 _NormalA_ST;
                float4 _NormalB_ST;
                float4 _FoamTex_ST;
                float _NormalScaleA;
                float _NormalScaleB;
                half _NormalStrength;
                float _FlowAlongUV;
                float _FlowSpeed;
                half _FoamAmount;
                float _FoamDepth;
                half _Refraction;
                half _Smoothness;
                float _SwellHeight;
                float _SwellLength;
                float _EdgeSoftness;
            CBUFFER_END

            TEXTURE2D(_NormalA); SAMPLER(sampler_NormalA);
            TEXTURE2D(_NormalB); SAMPLER(sampler_NormalB);
            TEXTURE2D(_FoamTex); SAMPLER(sampler_FoamTex);

            // Set by EnvironmentController (analytic sky used for reflections).
            half4 _CBSkyZenith;
            half4 _CBSkyHorizon;
            float4 _CBWind;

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
                float3 positionWS : TEXCOORD0;
                float2 uv         : TEXCOORD1;
                half3 swellNormal : TEXCOORD2;
                half crest        : TEXCOORD3;
                half fogFactor    : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // One Gerstner wave: returns displacement, accumulates tangent/binormal.
            float3 Gerstner(float2 dir, float steepness, float wavelength, float3 p, inout float3 tangent, inout float3 binormal)
            {
                float k = 2.0 * PI / wavelength;
                float c = sqrt(9.8 / k);
                float2 d = normalize(dir);
                float f = k * (dot(d, p.xz) - c * _Time.y);
                float a = steepness / k;
                tangent += float3(-d.x * d.x * (steepness * sin(f)), d.x * (steepness * cos(f)), -d.x * d.y * (steepness * sin(f)));
                binormal += float3(-d.x * d.y * (steepness * sin(f)), d.y * (steepness * cos(f)), -d.y * d.y * (steepness * sin(f)));
                return float3(d.x * (a * cos(f)), a * sin(f), d.y * (a * cos(f)));
            }

            Varyings Vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 tangent = float3(1, 0, 0);
                float3 binormal = float3(0, 0, 1);
                float crest = 0;
                if (_SwellHeight > 0.001)
                {
                    float3 p = positionWS;
                    // fade the swell out far away (coarse outer skirt) to avoid aliasing
                    float fade = saturate(1.0 - distance(p, GetCameraPositionWS()) / 2500.0);
                    float s = saturate(_SwellHeight * 2.0 * PI / max(1.0, _SwellLength)) * fade;
                    float3 disp = Gerstner(float2(0.3, -1.0), s, _SwellLength, p, tangent, binormal);
                    disp += Gerstner(float2(-0.5, -0.8), s * 0.6, _SwellLength * 0.61, p, tangent, binormal);
                    disp += Gerstner(float2(0.9, -0.6), s * 0.35, _SwellLength * 0.37, p, tangent, binormal);
                    positionWS += disp;
                    crest = saturate(disp.y / max(0.01, _SwellHeight) * 0.6);
                }
                o.swellNormal = normalize(cross(binormal, tangent));
                o.crest = crest;
                o.positionWS = positionWS;
                o.positionCS = TransformWorldToHClip(positionWS);
                o.uv = input.uv;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half3 SkyColor(half3 dir)
            {
                half up = saturate(dir.y);
                half3 zenith = _CBSkyZenith.a > 0 ? _CBSkyZenith.rgb : half3(0.25, 0.45, 0.75);
                half3 horizon = _CBSkyHorizon.a > 0 ? _CBSkyHorizon.rgb : half3(0.70, 0.78, 0.86);
                return lerp(horizon, zenith, pow(up, 0.45));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float3 positionWS = input.positionWS;
                half3 viewDir = GetWorldSpaceNormalizeViewDir(positionWS);
                float t = _Time.y;

                // ---- detail normals -------------------------------------------------
                float2 uvA, uvB;
                if (_FlowAlongUV > 0.5)
                {
                    float2 flowUV = float2(input.uv.x - t * _FlowSpeed, input.uv.y);
                    uvA = flowUV * _NormalScaleA;
                    uvB = float2(input.uv.x - t * _FlowSpeed * 0.6, input.uv.y * 1.3) * _NormalScaleB;
                }
                else
                {
                    float2 w = _CBWind.xy;
                    if (dot(w, w) < 1e-4) w = float2(0.8, 0.6);
                    uvA = positionWS.xz * _NormalScaleA + w * (t * 0.02);
                    uvB = positionWS.xz * _NormalScaleB - float2(w.y, -w.x) * (t * 0.011);
                }
                half3 nA = UnpackNormal(SAMPLE_TEXTURE2D(_NormalA, sampler_NormalA, uvA));
                half3 nB = UnpackNormal(SAMPLE_TEXTURE2D(_NormalB, sampler_NormalB, uvB));
                half3 nTS = normalize(half3(nA.xy + nB.xy, nA.z * nB.z));
                nTS.xy *= _NormalStrength;
                half3 baseN = normalize(input.swellNormal);
                // tangent space -> world: water lies in XZ, so TS x->X, y->Z, z->Y (around the swell normal)
                half3 normalWS = normalize(baseN + half3(nTS.x, 0, nTS.y));

                // ---- depth & refraction -----------------------------------------------
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float surfaceEye = LinearEyeDepth(positionWS, GetWorldToViewMatrix());
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float waterDepth = max(0.0, sceneEye - surfaceEye);

                float2 offset = normalWS.xz * _Refraction * saturate(waterDepth * 0.5);
                float2 refrUV = screenUV + offset;
                float refrEye = LinearEyeDepth(SampleSceneDepth(refrUV), _ZBufferParams);
                if (refrEye < surfaceEye) { refrUV = screenUV; refrEye = sceneEye; }
                float thickness = max(0.0, refrEye - surfaceEye);
                half3 sceneColor = SampleSceneColor(refrUV);

                // ---- lighting -----------------------------------------------------------
                float4 shadowCoord = TransformWorldToShadowCoord(positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half shadow = mainLight.shadowAttenuation;
                half3 sunColor = mainLight.color;
                half3 ambient = SampleSH(half3(0, 1, 0));
                half NdotL = saturate(dot(normalWS, mainLight.direction));

                half3 transmittance = exp(-_Absorption.rgb * thickness);
                half3 deepLit = _DeepColor.rgb * (ambient + sunColor * (0.35 + 0.65 * NdotL) * lerp(0.6, 1.0, shadow));
                half3 under = sceneColor * _ShallowTint.rgb * transmittance + deepLit * (1.0 - transmittance);

                // reflection: environment probe if one exists, analytic sky otherwise
                half3 R = reflect(-viewDir, normalWS);
                R.y = abs(R.y);
                half perceptualRoughness = 1.0 - _Smoothness;
                half3 env = GlossyEnvironmentReflection(R, positionWS, perceptualRoughness, 1.0, screenUV);
                half3 sky = SkyColor(R);
                half envValid = saturate(dot(env, half3(0.3, 0.6, 0.1)) * 20.0);
                half3 reflection = lerp(sky, env, envValid * 0.6);

                half NdotV = saturate(dot(normalWS, viewDir));
                half fresnel = 0.02 + 0.98 * pow(1.0 - NdotV, 5.0);

                // sun glint (two lobes: sharp + broad)
                half3 H = normalize(mainLight.direction + viewDir);
                half NdotH = saturate(dot(normalWS, H));
                half spec = pow(NdotH, 900.0) * 18.0 + pow(NdotH, 120.0) * 0.6;
                half3 specular = sunColor * spec * shadow * mainLight.distanceAttenuation;

                half3 color = lerp(under, reflection, fresnel) + specular;

                // ---- foam -------------------------------------------------------------------
                float2 foamUV = (_FlowAlongUV > 0.5 ? float2(input.uv.x - t * _FlowSpeed, input.uv.y) : positionWS.xz) * 0.08;
                half foamNoise = SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, foamUV).r;
                half foamNoise2 = SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, foamUV * 2.3 + t * 0.013).r;
                half shore = 1.0 - saturate(waterDepth / max(0.01, _FoamDepth));
                half foamMask = saturate(shore * 1.4 * foamNoise * 2.0 - 0.35) + saturate(input.crest * foamNoise2 * 2.0 - 0.8);
                foamMask = saturate(foamMask * _FoamAmount);
                half3 foamColor = (ambient + sunColor * (0.4 + 0.6 * shadow)) * 0.9;
                color = lerp(color, foamColor, foamMask);

                color = MixFog(color, input.fogFactor);
                half alpha = saturate(waterDepth / max(0.01, _EdgeSoftness));
                return half4(color, alpha);
            }
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
