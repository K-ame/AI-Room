using UniGLTF;
using UnityEngine;
using VRM;

namespace AIRoom.Unity
{
    /// <summary>
    /// Material generator for VRM 0.x avatars.
    ///
    /// MToon materials are rebuilt on AIRoom/MToonURP with their authored shade color, shade
    /// texture, rim, matcap, outline and alpha settings intact. Materials that are not MToon fall
    /// back to UniVRM's URP-compatible importers; the Built-in RP generator is never used because
    /// its Standard shader renders magenta under URP.
    /// </summary>
    internal sealed class AirRoomVrmMaterialGenerator : IMaterialDescriptorGenerator
    {
        public const string MToonShaderName = "AIRoom/MToonURP";

        /// <summary>Legacy VRM shader that UniVRM 0.88+ migrates to MToon (transparent, Z-write).</summary>
        private const string LegacyZWriteShaderName =
            BuiltInVrmUnlitTransparentZWriteMaterialImporter.UnlitTransparentZWriteShaderName;

        private readonly glTF_VRM_extensions _vrm;
        private readonly BuiltInVrmMToonMaterialImporter _mtoon;
        private readonly Shader _mtoonShader;
        private readonly BuiltInVrmUnlitTransparentZWriteMaterialImporter _legacyZWrite =
            new BuiltInVrmUnlitTransparentZWriteMaterialImporter();
        private readonly BuiltInGltfUnlitMaterialImporter _unlit = new BuiltInGltfUnlitMaterialImporter();
        private readonly UrpGltfPbrMaterialImporter _pbr = new UrpGltfPbrMaterialImporter();
        private readonly UrpGltfDefaultMaterialImporter _default = new UrpGltfDefaultMaterialImporter();

        public AirRoomVrmMaterialGenerator(glTF_VRM_extensions vrm, Shader mtoonShader)
        {
            _vrm = vrm;
            _mtoonShader = mtoonShader;
            // Passing null here would make UniVRM fall back to the Built-in RP "VRM/MToon" shader,
            // which cannot render correctly under URP. Without our shader we deliberately degrade
            // to unlit/pbr instead of producing magenta materials.
            _mtoon = mtoonShader != null ? new BuiltInVrmMToonMaterialImporter(mtoonShader) : null;
        }

        public MaterialDescriptor Get(GltfData data, int i)
        {
            // BuiltInVrmMToonMaterialImporter also maps legacy VRM unlit shaders to Built-in RP
            // shaders. Those do not render under URP, so only route actual MToon materials here
            // and let the URP unlit importer handle the rest.
            if (_mtoon != null &&
                IsMToonMaterial(i) &&
                _mtoon.TryCreateParam(data, _vrm, i, out MaterialDescriptor mtoon) &&
                mtoon.Shader != null)
                return mtoon;

            // VRM/UnlitTransparentZWrite is a legacy 0.x shader with no glTF equivalent. UniVRM
            // migrates it to MToon's transparent Z-write mode; our importer must do the same or
            // the avatar imports as plain blended unlit, which draws hair and face overlays over
            // each other without depth testing (a blue shard across the face).
            if (_mtoonShader != null &&
                IsLegacyZWriteMaterial(i) &&
                _legacyZWrite.TryCreateParam(data, _vrm, i, out MaterialDescriptor legacy))
                return new MaterialDescriptor(
                    legacy.Name, _mtoonShader, legacy.RenderQueue,
                    legacy.TextureSlots, legacy.FloatValues, legacy.Colors, legacy.Vectors,
                    legacy.Actions, legacy.AsyncActions);

            if (_unlit.TryCreateParam(data, i, out MaterialDescriptor unlit)) return unlit;
            if (_pbr.TryCreateParam(data, i, out MaterialDescriptor pbr)) return pbr;
            return _default.CreateParam(GltfMaterialImportUtils.ImportMaterialName(i, null));
        }

        private bool IsMToonMaterial(int index)
        {
            if (_vrm == null || _vrm.materialProperties == null) return false;
            if (index < 0 || index >= _vrm.materialProperties.Count) return false;
            return string.Equals(_vrm.materialProperties[index].shader, "VRM/MToon",
                System.StringComparison.Ordinal);
        }

        private bool IsLegacyZWriteMaterial(int index)
        {
            if (_vrm == null || _vrm.materialProperties == null) return false;
            if (index < 0 || index >= _vrm.materialProperties.Count) return false;
            return string.Equals(_vrm.materialProperties[index].shader, LegacyZWriteShaderName,
                System.StringComparison.Ordinal);
        }

        public MaterialDescriptor GetGltfDefault(string materialName = null)
        {
            return _default.CreateParam(materialName);
        }
    }
}
