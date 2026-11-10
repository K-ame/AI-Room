Shader "AIRoom/Toon"
{
    Properties
    {
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Float) = 1
        _EmissionMap ("Emission Map", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5

        [HideInInspector] _CullMode ("Cull Mode", Float) = 2

        _ShadowColor ("Shadow Tint", Color) = (0.42, 0.36, 0.50, 1)
        _ShadowThreshold ("Shadow Threshold", Range(0, 1)) = 0.42
        _ShadowSoftness ("Shadow Softness", Range(0.001, 0.5)) = 0.06

        _RimColor ("Rim Color", Color) = (1, 0.88, 0.72, 1)
        _RimPower ("Rim Power", Range(0.5, 16)) = 5
        _RimIntensity ("Rim Intensity", Range(0, 4)) = 0.55

        _SpecColor ("Spec Color", Color) = (1, 1, 1, 1)
        _SpecIntensity ("Spec Intensity", Range(0, 4)) = 0.2
        _SpecThreshold ("Spec Threshold", Range(0, 1)) = 0.55
        _SpecSoftness ("Spec Softness", Range(0.001, 0.2)) = 0.05
        _SpecPower ("Spec Power", Range(1, 256)) = 24

        _OutlineColor ("Outline Color", Color) = (0.13, 0.10, 0.16, 1)
        _OutlineWidth ("Outline Width", Range(0, 0.05)) = 0.01

        _EmissionColor ("Emission Color", Color) = (0, 0, 0, 1)
        _EmissionIntensity ("Emission Intensity", Range(0, 4)) = 0
        _AmbientColor ("Ambient Color", Color) = (1, 1, 1, 1)
        _AmbientIntensity ("Ambient Intensity", Range(0, 4)) = 0.35
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }
        LOD 300

        Pass
        {
            Name "ToonForward"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_CullMode]
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.0
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _ALPHATEST_ON
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/AmbientOcclusion.hlsl"
            #include "AIRoomToonInput.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                float4 shadowCoord : TEXCOORD3;
                float fogFactor : TEXCOORD4;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs positionInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS);

                output.positionCS = positionInputs.positionCS;
                output.positionWS = positionInputs.positionWS;
                output.normalWS = normalInputs.normalWS;
                // Raw UVs. Each map applies its own transform in the fragment stage; baking
                // _BaseMap_ST here would double-transform normal and emission maps.
                output.uv = input.uv;
                output.shadowCoord = GetShadowCoord(positionInputs);
                output.fogFactor = ComputeFogFactor(positionInputs.positionCS.z);
                return output;
            }

            float3 ToonDiffuseMain(float3 albedo, float3 normalWS, float3 lightDirection,
                float3 lightColor, float shadowAttenuation)
            {
                float ndl = saturate(dot(normalWS, lightDirection));
                float ramp = smoothstep(_ShadowThreshold - _ShadowSoftness, _ShadowThreshold + _ShadowSoftness, ndl);
                // Shadow attenuation selects the tint instead of multiplying to black.
                // A room lit this way keeps readable blue-violet shadows, which is the
                // reference look; the old multiply left nothing but ambient.
                float lit = ramp * shadowAttenuation;
                float3 shade = lerp(_ShadowColor.rgb, float3(1.0, 1.0, 1.0), lit);
                return albedo * shade * lightColor;
            }

            float3 SmoothDiffuse(float3 albedo, float3 normalWS, float3 lightDirection,
                float3 lightColor, float attenuation)
            {
                // Practicals keep their physical falloff. Quantising every point light in a
                // furnished room paints concentric bands on the walls instead of pools of light.
                float ndl = saturate(dot(normalWS, lightDirection));
                return albedo * ndl * lightColor * attenuation;
            }

            float3 ToonSpecular(float3 normalWS, float3 viewDirection, float3 lightDirection, float3 lightColor, float attenuation)
            {
                float3 halfDirection = normalize(lightDirection + viewDirection);
                float highlight = pow(saturate(dot(normalWS, halfDirection)), _SpecPower);
                float hard = smoothstep(_SpecThreshold - _SpecSoftness, _SpecThreshold + _SpecSoftness, highlight);
                return _SpecColor.rgb * hard * _SpecIntensity * lightColor * attenuation;
            }

            // Tangent-free normal mapping: derivative TBN. Imported glTF meshes do not
            // always carry tangents, and a missing tangent attribute would bias the map.
            float3 ApplyNormalMap(float3 normalWS, float3 positionWS, float2 uv, float3 normalTS)
            {
                float3 dp1 = ddx(positionWS);
                float3 dp2 = ddy(positionWS);
                float2 duv1 = ddx(uv);
                float2 duv2 = ddy(uv);

                float3 dp2perp = cross(dp2, normalWS);
                float3 dp1perp = cross(normalWS, dp1);
                float3 tangent = dp2perp * duv1.x + dp1perp * duv1.y;
                float3 bitangent = dp2perp * duv2.x + dp1perp * duv2.y;

                float invmax = rsqrt(max(dot(tangent, tangent), dot(bitangent, bitangent)));
                return normalize(mul(normalTS, float3x3(tangent * invmax, bitangent * invmax, normalWS)));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 geometricNormalWS = normalize(input.normalWS);
                float2 baseUv = TRANSFORM_TEX(input.uv, _BaseMap);
                float2 bumpUv = TRANSFORM_TEX(input.uv, _BumpMap);
                float2 emissionUv = TRANSFORM_TEX(input.uv, _EmissionMap);
                float3 normalTS = UnpackNormalScale(
                    SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, bumpUv), _BumpScale);
                float3 normalWS = ApplyNormalMap(geometricNormalWS, input.positionWS, bumpUv, normalTS);
                float3 viewDirection = normalize(_WorldSpaceCameraPos.xyz - input.positionWS);
                float4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, baseUv) * _BaseColor;
                float3 emissionMap = SAMPLE_TEXTURE2D(
                    _EmissionMap, sampler_EmissionMap, emissionUv).rgb;
                #if defined(_ALPHATEST_ON)
                    clip(albedo.a - _Cutoff);
                #endif

                // Ambient comes from the look profile alone; sampling the scene
                // probe here double-counts the environment and washes shadows out.
                // Screen-space AO must still apply to it: the renderer feature was enabled
                // but this shader ignored the occlusion texture, so furniture floated and
                // the room read flat.
                AmbientOcclusionFactor aoFactor =
                    GetScreenSpaceAmbientOcclusion(GetNormalizedScreenSpaceUV(input.positionCS));
                float3 ambient = albedo.rgb * _AmbientColor.rgb * _AmbientIntensity *
                                 aoFactor.indirectAmbientOcclusion;
                float3 color = ambient;

                Light mainLight = GetMainLight(input.shadowCoord);
                color += ToonDiffuseMain(albedo.rgb, normalWS, mainLight.direction,
                    mainLight.color * mainLight.distanceAttenuation, mainLight.shadowAttenuation);
                color += ToonSpecular(normalWS, viewDirection, mainLight.direction, mainLight.color,
                    mainLight.distanceAttenuation * mainLight.shadowAttenuation);

                #if defined(_ADDITIONAL_LIGHTS)
                uint lightCount = GetAdditionalLightsCount();
                for (uint index = 0u; index < lightCount; index++)
                {
                    Light light = GetAdditionalLight(index, input.positionWS);
                    float attenuation = light.distanceAttenuation * light.shadowAttenuation;
                    color += SmoothDiffuse(albedo.rgb, normalWS, light.direction, light.color, attenuation) *
                             lerp(1.0, aoFactor.directAmbientOcclusion, 0.5);
                }
                #endif

                float rim = pow(1.0 - saturate(dot(normalWS, viewDirection)), _RimPower);
                color += _RimColor.rgb * rim * _RimIntensity;
                color += emissionMap * _EmissionColor.rgb * _EmissionIntensity;
                color = MixFog(color, input.fogFactor);
                return half4(color, albedo.a);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Front
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.0

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "AIRoomToonInput.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                positionWS += normalWS * _OutlineWidth;
                output.positionCS = TransformWorldToHClip(positionWS);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                return _OutlineColor;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_CullMode]

            HLSLPROGRAM
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma target 3.0
            #pragma multi_compile _ _ALPHATEST_ON
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_instancing

            #include "AIRoomToonInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask 0
            Cull [_CullMode]

            HLSLPROGRAM
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma target 3.0
            #pragma multi_compile _ _ALPHATEST_ON
            #pragma multi_compile_instancing

            #include "AIRoomToonInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull [_CullMode]

            HLSLPROGRAM
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma target 3.0
            #pragma multi_compile _ _ALPHATEST_ON
            #pragma multi_compile_instancing

            #include "AIRoomToonInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
