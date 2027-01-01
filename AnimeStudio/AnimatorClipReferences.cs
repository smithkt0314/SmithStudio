using System;
using System.Collections.Generic;

namespace AnimeStudio
{
    public static class AnimatorClipReferences
    {
        // Read controller references without instantiating every AnimationClip.
        public static IReadOnlyCollection<CatalogAssetReference> Read(Animator animator)
        {
            var result = new HashSet<CatalogAssetReference>();
            if (!animator.m_Controller.TryGet(out var controller)) return result;
            CatalogAssetReference Reference(PPtr<AnimationClip> pointer, SerializedFile file)
            {
                if (pointer.m_PathID == 0) return null;
                var name = pointer.m_FileID == 0 ? file.fileName
                    : pointer.m_FileID > 0 && pointer.m_FileID <= file.m_Externals.Count ? file.m_Externals[pointer.m_FileID - 1].fileName : null;
                return name == null ? null : new(name, pointer.m_PathID);
            }
            AnimatorController baseController = controller as AnimatorController;
            var overrides = controller as AnimatorOverrideController;
            if (overrides != null) overrides.m_Controller.TryGet(out baseController);
            var replacements = new Dictionary<CatalogAssetReference, CatalogAssetReference>();
            if (overrides != null)
                foreach (var pair in overrides.m_Clips)
                {
                    var original = Reference(pair.m_OriginalClip, overrides.assetsFile);
                    var replacement = Reference(pair.m_OverrideClip, overrides.assetsFile);
                    if (original != null && replacement != null) replacements[original] = replacement;
                }
            if (baseController != null)
                foreach (var pointer in baseController.m_AnimationClips)
                {
                    var reference = Reference(pointer, baseController.assetsFile);
                    if (reference != null) result.Add(replacements.GetValueOrDefault(reference, reference));
                }
            return result;
        }
    }
}
