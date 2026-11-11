#ifndef AIROOM_MTOON_INPUT_INCLUDED
#define AIROOM_MTOON_INPUT_INCLUDED

// Material inputs shared by every AIRoom/MToonURP pass.
//
// The names and semantics follow the VRM 0.x MToon material contract so UniVRM can import an
// avatar without touching its authored values. The lighting model itself lives in the shader and
// is written against URP's light, shadow and spherical-harmonic APIs; no BIRP MToon code is used.

TEXTURE2D(_MainTex);
SAMPLER(sampler_MainTex);
TEXTURE2D(_ShadeTexture);
SAMPLER(sampler_ShadeTexture);
TEXTURE2D(_BumpMap);
SAMPLER(sampler_BumpMap);
TEXTURE2D(_ReceiveShadowTexture);
SAMPLER(sampler_ReceiveShadowTexture);
TEXTURE2D(_ShadingGradeTexture);
SAMPLER(sampler_ShadingGradeTexture);
TEXTURE2D(_ShadingShiftTexture);
SAMPLER(sampler_ShadingShiftTexture);
TEXTURE2D(_RimTexture);
SAMPLER(sampler_RimTexture);
TEXTURE2D(_SphereAdd);
SAMPLER(sampler_SphereAdd);
TEXTURE2D(_EmissionMap);
SAMPLER(sampler_EmissionMap);
TEXTURE2D(_OutlineWidthTexture);
SAMPLER(sampler_OutlineWidthTexture);
TEXTURE2D(_UvAnimMaskTexture);
SAMPLER(sampler_UvAnimMaskTexture);

CBUFFER_START(UnityPerMaterial)
float4 _MainTex_ST;
float4 _Color;
float4 _ShadeColor;
float4 _RimColor;
float4 _SphereColor;
float4 _EmissionColor;
float4 _OutlineColor;
float _Cutoff;
float _BumpScale;
float _ReceiveShadowRate;
float _ReceiveShadowIgnore;
float _ShadingGradeRate;
float _ShadingShiftTextureScale;
float _ShadeAttenuationMode;
float _ShadeShift;
float _ShadeToony;
float _LightColorAttenuation;
float _IndirectLightIntensity;
float _RimLightingMix;
float _RimFresnelPower;
float _RimLift;
float _MatcapRimMode;
float _OutlineWidth;
float _OutlineWidthScale;
float _OutlineWidthTexUseGreen;
float _UvAnimMaskUseBlue;
float _OutlineScaledMaxDistance;
float _OutlineLightingMix;
float _UvAnimScrollX;
float _UvAnimScrollY;
float _UvAnimRotation;
float _MToonVersion;
float _DebugMode;
float _BlendMode;
float _OutlineWidthMode;
float _OutlineColorMode;
float _CullMode;
float _OutlineCullMode;
float _SrcBlend;
float _DstBlend;
float _ZWrite;
float _AlphaToMask;
CBUFFER_END

#endif // AIROOM_MTOON_INPUT_INCLUDED
