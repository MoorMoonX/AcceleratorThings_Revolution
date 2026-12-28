using UnityEngine;

namespace AcceleratorThings
{
    // Cached shader property IDs shared by material colour swaps. Only the three colour
    // properties used by HDRP/Lit and Standard materials are kept here.
    internal static class MaterialIds
    {
        internal static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        internal static readonly int Color = Shader.PropertyToID("_Color");
        internal static readonly int EmissiveColor = Shader.PropertyToID("_EmissiveColor");
    }
}
