#ifndef AIROOM_TOON_INPUT_INCLUDED
#define AIROOM_TOON_INPUT_INCLUDED

// SurfaceInput declares _BaseMap/_BumpMap/_EmissionMap plus the alpha helpers that URP's
// ShadowCaster/DepthOnly/DepthNormals passes call when _ALPHATEST_ON is enabled.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"

// Must stay identical in every pass for SRP Batcher compatibility.
CBUFFER_START(UnityPerMaterial)
float4 _BaseMap_ST;
float4 _BumpMap_ST;
float4 _EmissionMap_ST;
float _BumpScale;
float4 _BaseColor;
float _Cutoff;
float4 _ShadowColor;
float _ShadowThreshold;
float _ShadowSoftness;
float4 _RimColor;
float _RimPower;
float _RimIntensity;
float4 _SpecColor;
float _SpecIntensity;
float _SpecThreshold;
float _SpecSoftness;
float _SpecPower;
float4 _OutlineColor;
float _OutlineWidth;
float4 _EmissionColor;
float _EmissionIntensity;
float4 _AmbientColor;
float _AmbientIntensity;
CBUFFER_END

#endif
