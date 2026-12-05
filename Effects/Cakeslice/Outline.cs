using UnityEngine;

namespace cakeslice
{
    // Marks one renderer for the outline halo. color is the colour slot (OutlineHaloStyle) and
    // opacity the target's scan-node envelope level, 0..1, which OutlineEffectBridge writes.
    [RequireComponent(typeof(Renderer))]
    public sealed class Outline : MonoBehaviour
    {
        private MeshFilter _meshFilter;
        private SkinnedMeshRenderer _skinnedMeshRenderer;
        private SpriteRenderer _spriteRenderer;
        private int _materialCount = -1;

        public Renderer Renderer { get; private set; }

        public int color;
        public float opacity = 1f;

        // Submeshes the renderer draws: one per material slot, bounded by the mesh.
        internal int SubmeshCount
        {
            get
            {
                if (Renderer == null)
                    return 0;

                if (_materialCount < 0)
                    _materialCount = Renderer.sharedMaterials.Length;

                Mesh mesh = null;
                if (_meshFilter != null)
                    mesh = _meshFilter.sharedMesh;
                else if (_skinnedMeshRenderer != null)
                    mesh = _skinnedMeshRenderer.sharedMesh;

                if (mesh != null)
                    return Mathf.Min(_materialCount, mesh.subMeshCount);

                return _spriteRenderer != null && _materialCount > 0 ? 1 : 0;
            }
        }

        private void Awake()
        {
            Renderer = GetComponent<Renderer>();
            _meshFilter = GetComponent<MeshFilter>();
            _skinnedMeshRenderer = GetComponent<SkinnedMeshRenderer>();
            _spriteRenderer = GetComponent<SpriteRenderer>();
        }

        private void OnEnable()
        {
            OutlineEffect effect = OutlineEffect.Instance;
            if (effect != null)
                effect.AddOutline(this);
        }

        private void OnDisable()
        {
            OutlineEffect effect = OutlineEffect.Instance;
            if (effect != null)
                effect.RemoveOutline(this);
        }
    }
}
