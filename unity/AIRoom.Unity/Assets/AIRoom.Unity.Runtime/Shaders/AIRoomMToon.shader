Shader "AIRoom/MToonURP"
{
    // URP counterpart of the VRM 0.x MToon material contract.
    //
    // This is a clean-room implementation: the property names, texture slots and keywords match
    // VRM/MToon so UniVRM's importer can feed an avatar without losing authored values, while
    // lighting, shadows, indirect light, rim, matcap and outlines use URP's own shader library.
    // It deliberately does not reproduce BIRP forward-add passes or Unity's built-in shadow macros.
    Properties
    {
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
        _Color ("Lit Color + Alpha", Color) = (1,1,1,1)
        _ShadeColor ("Shade Color", Color) = (0.97, 0.81, 0.86, 1)
        [NoScaleOffset] _MainTex ("Lit Texture + Alpha", 2D) = "white" {}
        [NoScaleOffset] _ShadeTexture ("Shade Texture", 2D) = "white" {}
        _BumpScale ("Normal Scale", Float) = 1.0
        [Normal] _BumpMap ("Normal Texture", 2D) = "bump" {}
        _ReceiveShadowRate ("Receive Shadow", Range(0, 1)) = 1
        [NoScaleOffset] _ReceiveShadowTexture ("Receive Shadow Texture", 2D) = "white" {}
        // AIRoom extension, outside the MToon contract: 1 makes the material ignore the
        // realtime shadow that falls on it. An imported avatar keeps 0, which reproduces
        // MToon 0.x exactly. See CharacterLook for why a cel-shaded avatar opts out.
        _ReceiveShadowIgnore ("Ignore Receive Shadow", Range(0, 1)) = 0
        _ShadingGradeRate ("Shading Grade", Range(0, 1)) = 1
        [NoScaleOffset] _ShadingGradeTexture ("Shading Grade Texture", 2D) = "white" {}
        [NoScaleOffset] _ShadingShiftTexture ("Shading Shift Texture", 2D) = "black" {}
        _ShadingShiftTextureScale ("Shading Shift Texture Scale", Float) = 0
        _ShadeAttenuationMode ("Shade Attenuation Mode", Float) = 0
        _ShadeShift ("Shade Shift", Range(-1, 1)) = 0
        _ShadeToony ("Shade Toony", Range(0, 1)) = 0.9
        _LightColorAttenuation ("Light Color Attenuation", Range(0, 1)) = 0
        _IndirectLightIntensity ("Indirect Light Intensity", Range(0, 1)) = 0.1
        [HDR] _RimColor ("Rim Color", Color) = (0,0,0)
        [NoScaleOffset] _RimTexture ("Rim Texture", 2D) = "white" {}
        _RimLightingMix ("Rim Lighting Mix", Range(0, 1)) = 0
        [PowerSlider(4.0)] _RimFresnelPower ("Rim Fresnel Power", Range(0, 100)) = 1
        _RimLift ("Rim Lift", Range(0, 1)) = 0
        [HDR] _SphereColor ("Matcap Color", Color) = (1,1,1,1)
        [NoScaleOffset] _SphereAdd ("Sphere Texture(Add)", 2D) = "black" {}
        _MatcapRimMode ("Matcap Rim Mode", Float) = 0
        [HDR] _EmissionColor ("Color", Color) = (0,0,0)
        [NoScaleOffset] _EmissionMap ("Emission", 2D) = "white" {}
        [NoScaleOffset] _OutlineWidthTexture ("Outline Width Tex", 2D) = "white" {}
        _OutlineWidth ("Outline Width", Range(0, 1)) = 0.5
        _OutlineWidthScale ("Outline Width Scale", Float) = 0.01
        _OutlineWidthTexUseGreen ("Outline Width Tex Uses G", Float) = 0
        _OutlineScaledMaxDistance ("Outline Scaled Max Distance", Range(1, 10)) = 1
        _OutlineColor ("Outline Color", Color) = (0,0,0,1)
        _OutlineLightingMix ("Outline Lighting Mix", Range(0, 1)) = 1
        [NoScaleOffset] _UvAnimMaskTexture ("UV Animation Mask", 2D) = "white" {}
        _UvAnimMaskUseBlue ("UV Animation Mask Uses B", Float) = 0
        _UvAnimScrollX ("UV Animation Scroll X", Float) = 0
        _UvAnimScrollY ("UV Animation Scroll Y", Float) = 0
        _UvAnimRotation ("UV Animation Rotation", Float) = 0

        [HideInInspector] _MToonVersion ("_MToonVersion", Float) = 39
        [HideInInspector] _DebugMode ("_DebugMode", Float) = 0.0
        [HideInInspector] _BlendMode ("_BlendMode", Float) = 0.0
        [HideInInspector] _OutlineWidthMode ("_OutlineWidthMode", Float) = 0.0
        [HideInInspector] _OutlineColorMode ("_OutlineColorMode", Float) = 0.0
        [HideInInspector] _CullMode ("_CullMode", Float) = 2.0
        [HideInInspector] _OutlineCullMode ("_OutlineCullMode", Float) = 1.0
        [HideInInspector] _SrcBlend ("_SrcBlend", Float) = 1.0
        [HideInInspector] _DstBlend ("_DstBlend", Float) = 0.0
        [HideInInspector] _ZWrite ("_ZWrite", Float) = 1.0
        [HideInInspector] _AlphaToMask ("_AlphaToMask", Float) = 0.0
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

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
        #include "AIRoomMToonInput.hlsl"

        static const half MToonEpsilon = 0.0009765625h;
        static const float MToonTwoPi = 6.28318530718f;

        // MToon's authored UV animation: translate then rotate around the texture centre.
        float2 MToonMainUv(float2 uv)
        {
            float2 mainUv = TRANSFORM_TEX(uv, _MainTex);
            half4 maskSample = SAMPLE_TEXTURE2D(_UvAnimMaskTexture, sampler_UvAnimMaskTexture, mainUv);
            // VRM 0.x masks with red; MToon 1.0 packs the mask into blue.
            float mask = lerp(maskSample.r, maskSample.b, _UvAnimMaskUseBlue);
            float time = _Time.y * mask;
            mainUv += float2(_UvAnimScrollX, _UvAnimScrollY) * time;
            float angle = _UvAnimRotation * MToonTwoPi * time;
            float2x2 rotation = float2x2(cos(angle), -sin(angle), sin(angle), cos(angle));
            return mul(rotation, mainUv - 0.5) + 0.5;
        }

        half3 MToonAttenuateColor(half3 lightColor)
        {
            half brightest = max(lightColor.r, max(lightColor.g, lightColor.b));
            return lerp(lightColor, half3(brightest, brightest, brightest), _LightColorAttenuation);
        }

        // Map the N.L range through shadow, shading grade and the authored shade thresholds.
        // The per-texel shift is MToon 1.0's shadingShiftTexture; it is zero for VRM 0.x
        // materials because their _ShadingShiftTextureScale defaults to 0.
        //
        // VRM 0.x multiplies the shadow attenuation into the ramp input, which moves the shade
        // threshold under shadow. MToon 1.0 ramps the raw N.L and multiplies the result by the
        // attenuation instead; _ShadeAttenuationMode selects between the two.
        half MToonShadeRamp(half ndl, half attenuation, half shadingGrade, half shift)
        {
            half intensity = ndl * 0.5h + 0.5h;
            half intensity0 = intensity * attenuation * shadingGrade;
            half intensity1 = intensity * shadingGrade;
            intensity0 = intensity0 * 2.0h - 1.0h + shift;
            intensity1 = intensity1 * 2.0h - 1.0h + shift;

            half lower = _ShadeShift;
            half upper = lerp(1.0h, _ShadeShift, _ShadeToony);
            half denominator = max(MToonEpsilon, upper - lower);
            half ramp0 = saturate((intensity0 - lower) / denominator);
            half ramp1 = saturate((intensity1 - lower) / denominator) * attenuation;
            return lerp(ramp0, ramp1, _ShadeAttenuationMode);
        }

        half3 MToonIndirectLight(half3 normalWS)
        {
            half3 sky = SampleSH(half3(0.0h, 1.0h, 0.0h));
            half3 ground = SampleSH(half3(0.0h, -1.0h, 0.0h));
            half3 tooned = 0.5h * (sky + ground);
            half3 sampled = SampleSH(normalWS);
            return MToonAttenuateColor(lerp(tooned, sampled, _IndirectLightIntensity));
        }

        // Build a tangent frame for meshes that were imported without tangents or with a zero
        // tangent sign.
        void MToonTangentFrame(half3 normalWS, inout half3 tangentWS, inout half3 bitangentWS)
        {
            if (dot(tangentWS, tangentWS) < 1e-6h || dot(bitangentWS, bitangentWS) < 1e-6h)
            {
                half3 up = abs(normalWS.y) < 0.999h ? half3(0.0h, 1.0h, 0.0h) : half3(1.0h, 0.0h, 0.0h);
                tangentWS = normalize(cross(up, normalWS));
                bitangentWS = cross(normalWS, tangentWS);
            }
        }
        ENDHLSL

        Pass
        {
            Name "MToonForward"
            Tags { "LightMode" = "UniversalForward" }

            Cull [_CullMode]
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            ZTest LEqual
            AlphaToMask [_AlphaToMask]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex MToonForwardVertex
            #pragma fragment MToonForwardFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog
            #pragma multi_compile _ _ALPHATEST_ON _ALPHABLEND_ON
            #pragma multi_compile _ _NORMALMAP
            #pragma multi_compile _ MTOON_DEBUG_NORMAL MTOON_DEBUG_LITSHADERATE

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half3 tangentWS : TEXCOORD2;
                half3 bitangentWS : TEXCOORD3;
                float2 uv : TEXCOORD4;
                float4 shadowCoord : TEXCOORD5;
                half fogFactor : TEXCOORD6;
            };

            Varyings MToonForwardVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                VertexPositionInputs positionInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS, input.tangentOS);

                output.positionCS = positionInputs.positionCS;
                output.positionWS = positionInputs.positionWS;
                output.normalWS = normalInputs.normalWS;
                output.tangentWS = normalInputs.tangentWS;
                output.bitangentWS = normalInputs.bitangentWS;
                output.uv = input.uv;
                output.shadowCoord = GetShadowCoord(positionInputs);
                output.fogFactor = ComputeFogFactor(positionInputs.positionCS.z);
                return output;
            }

            half4 MToonForwardFragment(Varyings input) : SV_Target
            {
                float2 mainUv = MToonMainUv(input.uv);
                half shadeShift = SAMPLE_TEXTURE2D(
                    _ShadingShiftTexture, sampler_ShadingShiftTexture, mainUv).r *
                    _ShadingShiftTextureScale;

                half4 mainTex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, mainUv);
                half4 shadeTex = SAMPLE_TEXTURE2D(_ShadeTexture, sampler_ShadeTexture, mainUv);

                half alpha = 1.0h;
                #if defined(_ALPHATEST_ON) || defined(_ALPHABLEND_ON)
                    alpha = _Color.a * mainTex.a;
                #endif
                #if defined(_ALPHATEST_ON)
                    clip(alpha - _Cutoff);
                    // Keep the clipped alpha: with alpha-to-coverage enabled it becomes the MSAA
                    // coverage mask, which is what smooths anime hair and lash cutouts.
                #endif

                half3 normalWS = normalize(input.normalWS);
                half3 tangentWS = input.tangentWS;
                half3 bitangentWS = input.bitangentWS;
                MToonTangentFrame(normalWS, tangentWS, bitangentWS);
                tangentWS = normalize(tangentWS);
                bitangentWS = normalize(bitangentWS);
                #if defined(_NORMALMAP)
                    half3 normalTS = UnpackNormalScale(
                        SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, mainUv), _BumpScale);
                    normalWS = normalize(TransformTangentToWorld(
                        normalTS, half3x3(tangentWS, bitangentWS, normalWS)));
                #endif

                float3 viewDir = normalize(lerp(_WorldSpaceCameraPos.xyz - input.positionWS,
                    UNITY_MATRIX_V[2].xyz, unity_OrthoParams.w));
                // Back faces use the flipped normal so two-sided materials shade like the front.
                normalWS *= step(0.0h, dot(viewDir, normalWS)) * 2.0h - 1.0h;
                normalWS = normalize(normalWS);

                half4 lit = _Color * mainTex;
                half3 shade = _ShadeColor.rgb * shadeTex.rgb;

                half receiveShadow = _ReceiveShadowRate *
                    SAMPLE_TEXTURE2D(_ReceiveShadowTexture, sampler_ReceiveShadowTexture, mainUv).r;
                half shadingGrade = 1.0h - _ShadingGradeRate *
                    (1.0h - SAMPLE_TEXTURE2D(_ShadingGradeTexture, sampler_ShadingGradeTexture, mainUv).r);

                Light mainLight = GetMainLight(input.shadowCoord);
                half shadowAttenuation = mainLight.shadowAttenuation;
                // MToon 0.x folds the shadow into the ramp input, and the receive rate only
                // squares it; the AIRoom ignore flag is the opt-out (see the property comment).
                half lightAttenuation = shadowAttenuation *
                    lerp(1.0h, shadowAttenuation, receiveShadow);
                lightAttenuation = lerp(lightAttenuation, 1.0h, _ReceiveShadowIgnore);
                half ramp = MToonShadeRamp(
                    dot(normalWS, mainLight.direction), lightAttenuation, shadingGrade, shadeShift);
                half3 albedo = lerp(shade, lit.rgb, ramp);

                half3 directColor = MToonAttenuateColor(mainLight.color);
                half3 color = albedo * directColor;

                half3 indirectLighting = MToonIndirectLight(normalWS);
                color += indirectLighting * lit.rgb;
                color = min(color, lit.rgb);

                half3 rimLighting = lerp(half3(1.0h, 1.0h, 1.0h), directColor + indirectLighting,
                    _RimLightingMix);
                half rim = pow(saturate(1.0h - dot(normalWS, viewDir) + _RimLift),
                    max(_RimFresnelPower, MToonEpsilon));
                half3 rimTexture = SAMPLE_TEXTURE2D(_RimTexture, sampler_RimTexture, mainUv).rgb;
                half3 parametricRim = rim * _RimColor.rgb;

                half3 cameraUp = normalize(UNITY_MATRIX_V[1].xyz);
                half3 viewUp = normalize(cameraUp - viewDir * dot(viewDir, cameraUp));
                half3 viewRight = normalize(cross(viewDir, viewUp));
                half2 matcapUv = half2(dot(viewRight, normalWS), dot(viewUp, normalWS)) * 0.5h + 0.5h;
                half3 matcap = SAMPLE_TEXTURE2D(_SphereAdd, sampler_SphereAdd, matcapUv).rgb *
                    _SphereColor.rgb;

                // VRM 0.x adds the matcap on its own; MToon 1.0 folds matcap and rim together
                // and multiplies both by the rim texture and the rim lighting mix.
                half3 vrm0Rim = parametricRim * rimTexture * rimLighting + matcap;
                half3 vrm1Rim = (parametricRim + matcap) * rimTexture * rimLighting;
                color += lerp(vrm0Rim, vrm1Rim, _MatcapRimMode);

                color += SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, mainUv).rgb * _EmissionColor.rgb;

                #if defined(_ADDITIONAL_LIGHTS)
                    uint lightCount = GetAdditionalLightsCount();
                    for (uint index = 0u; index < lightCount; ++index)
                    {
                        Light light = GetAdditionalLight(index, input.positionWS);
                        half ndl = dot(normalWS, light.direction);
                        // MToon's forward-add pass ramps with the raw N.L; distance and shadow
                        // attenuation multiply the final color once, not the shade threshold.
                        half additionalRamp = MToonShadeRamp(ndl, 1.0h, shadingGrade, shadeShift);
                        half3 additionalAlbedo = lerp(shade, lit.rgb, additionalRamp);
                        half3 additionalColor = MToonAttenuateColor(light.color);
                        additionalColor *= 0.5h;
                        additionalColor *= min(0.0h, ndl) + 1.0h;
                        #if defined(_ALPHABLEND_ON)
                            additionalColor *= step(0.0h, ndl);
                        #endif
                        additionalColor *= light.distanceAttenuation;
                        additionalColor *= lerp(light.shadowAttenuation, 1.0h, _ReceiveShadowIgnore);
                        color += additionalAlbedo * additionalColor;
                    }
                #endif

                #if defined(MTOON_DEBUG_NORMAL)
                    color = normalWS * 0.5h + 0.5h;
                #elif defined(MTOON_DEBUG_LITSHADERATE)
                    color = ramp * directColor;
                #endif

                color = MixFog(color, input.fogFactor);
                return half4(color, alpha);
            }
            ENDHLSL
        }

        Pass
        {
            Name "MToonOutline"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            Cull [_OutlineCullMode]
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            ZTest LEqual
            Offset 1, 1
            AlphaToMask [_AlphaToMask]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex MToonOutlineVertex
            #pragma fragment MToonOutlineFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fog
            #pragma multi_compile _ _ALPHATEST_ON _ALPHABLEND_ON
            #pragma multi_compile _ MTOON_OUTLINE_WIDTH_WORLD MTOON_OUTLINE_WIDTH_SCREEN
            #pragma multi_compile _ MTOON_OUTLINE_COLOR_FIXED MTOON_OUTLINE_COLOR_MIXED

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
                half3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                half fogFactor : TEXCOORD3;
            };

            Varyings MToonOutlineVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                half3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                float2 staticUv = TRANSFORM_TEX(input.uv, _MainTex);
                half4 outlineSample = SAMPLE_TEXTURE2D_LOD(
                    _OutlineWidthTexture, sampler_OutlineWidthTexture, staticUv, 0);
                // VRM 0.x widths live in red; MToon 1.0 multiplies in green.
                half outlineWidth = lerp(outlineSample.r, outlineSample.g, _OutlineWidthTexUseGreen);

                #if defined(MTOON_OUTLINE_WIDTH_WORLD)
                    positionWS += normalWS * (_OutlineWidthScale * _OutlineWidth * outlineWidth);
                    output.positionCS = TransformWorldToHClip(positionWS);
                #elif defined(MTOON_OUTLINE_WIDTH_SCREEN)
                    float4 positionCS = TransformWorldToHClip(positionWS);
                    half3 viewNormal = TransformWorldToViewDir(normalWS, true);
                    half3 clipNormal = mul((float3x3)UNITY_MATRIX_P, viewNormal);
                    half2 projected = normalize(clipNormal.xy + half2(1e-6h, 1e-6h));
                    // P[0][0]/P[1][1] is height/width; scaling x by it keeps the outline round in pixels.
                    half aspect = abs(UNITY_MATRIX_P[0][0] / max(MToonEpsilon, abs(UNITY_MATRIX_P[1][1])));
                    projected.x *= aspect;
                    projected *= min(positionCS.w, _OutlineScaledMaxDistance);
                    positionCS.xy += _OutlineWidthScale * _OutlineWidth * outlineWidth * projected *
                        saturate(1.0h - abs(viewNormal.z));
                    output.positionCS = positionCS;
                #else
                    output.positionCS = TransformWorldToHClip(positionWS);
                #endif

                output.positionWS = positionWS;
                output.normalWS = normalWS;
                output.uv = input.uv;
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 MToonOutlineFragment(Varyings input) : SV_Target
            {
                #if !defined(MTOON_OUTLINE_WIDTH_WORLD) && !defined(MTOON_OUTLINE_WIDTH_SCREEN)
                    clip(-1);
                #endif

                float2 mainUv = MToonMainUv(input.uv);
                half4 mainTex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, mainUv);

                half alpha = 1.0h;
                #if defined(_ALPHATEST_ON) || defined(_ALPHABLEND_ON)
                    alpha = _Color.a * mainTex.a;
                #endif
                #if defined(_ALPHATEST_ON)
                    clip(alpha - _Cutoff);
                    // Clip alpha doubles as the alpha-to-coverage mask (see the forward pass).
                #endif

                half3 color = _OutlineColor.rgb;
                #if defined(MTOON_OUTLINE_COLOR_MIXED)
                    half shadeShift = SAMPLE_TEXTURE2D(
                        _ShadingShiftTexture, sampler_ShadingShiftTexture, mainUv).r *
                        _ShadingShiftTextureScale;
                    half3 normalWS = normalize(input.normalWS);
                    Light mainLight = GetMainLight();
                    half ramp = MToonShadeRamp(
                        dot(normalWS, mainLight.direction), 1.0h, 1.0h, shadeShift);
                    half3 lit = _Color.rgb * mainTex.rgb;
                    half3 shade = _ShadeColor.rgb *
                        SAMPLE_TEXTURE2D(_ShadeTexture, sampler_ShadeTexture, mainUv).rgb;
                    half3 litColor = lerp(shade, lit, ramp);
                    litColor *= MToonAttenuateColor(mainLight.color);
                    litColor += MToonIndirectLight(normalWS) * lit;
                    color = _OutlineColor.rgb * lerp(half3(1.0h, 1.0h, 1.0h), litColor,
                        _OutlineLightingMix);
                #endif

                color = MixFog(color, input.fogFactor);
                return half4(color, alpha);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            Cull [_CullMode]
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex MToonShadowVertex
            #pragma fragment MToonShadowFragment
            #pragma multi_compile _ _ALPHATEST_ON
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                #if defined(_ALPHATEST_ON)
                    float2 uv : TEXCOORD0;
                #endif
            };

            Varyings MToonShadowVertex(Attributes input)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                half3 normalWS = TransformObjectToWorldNormal(input.normalOS);

                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
                #else
                    float3 lightDirectionWS = _LightDirection;
                #endif

                output.positionCS = TransformWorldToHClip(
                    ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
                output.positionCS = ApplyShadowClamping(output.positionCS);
                #if defined(_ALPHATEST_ON)
                    output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                #endif
                return output;
            }

            half4 MToonShadowFragment(Varyings input) : SV_Target
            {
                #if defined(_ALPHATEST_ON)
                    half alpha = _Color.a * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a;
                    clip(alpha - _Cutoff);
                #endif
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            Cull [_CullMode]
            ZWrite On
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex MToonDepthVertex
            #pragma fragment MToonDepthFragment
            #pragma multi_compile _ _ALPHATEST_ON

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                #if defined(_ALPHATEST_ON)
                    float2 uv : TEXCOORD0;
                #endif
            };

            Varyings MToonDepthVertex(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                #if defined(_ALPHATEST_ON)
                    output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                #endif
                return output;
            }

            half4 MToonDepthFragment(Varyings input) : SV_Target
            {
                #if defined(_ALPHATEST_ON)
                    half alpha = _Color.a * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a;
                    clip(alpha - _Cutoff);
                #endif
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            Cull [_CullMode]
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex MToonDepthNormalsVertex
            #pragma fragment MToonDepthNormalsFragment
            #pragma multi_compile _ _ALPHATEST_ON
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS : TEXCOORD0;
                #if defined(_ALPHATEST_ON)
                    float2 uv : TEXCOORD1;
                #endif
            };

            Varyings MToonDepthNormalsVertex(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                #if defined(_ALPHATEST_ON)
                    output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                #endif
                return output;
            }

            half4 MToonDepthNormalsFragment(Varyings input) : SV_Target
            {
                #if defined(_ALPHATEST_ON)
                    half alpha = _Color.a * SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a;
                    clip(alpha - _Cutoff);
                #endif

                half3 normalWS = normalize(input.normalWS);
                #if defined(_GBUFFER_NORMALS_OCT)
                    half2 octNormalWS = PackNormalOctQuadEncode(normalWS);
                    half2 remapped = saturate(octNormalWS * 0.5h + 0.5h);
                    half3 packedNormalWS = PackFloat2To888(remapped);
                    return half4(packedNormalWS, 0.0h);
                #else
                    return half4(normalWS, 0.0h);
                #endif
            }
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
