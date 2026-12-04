using UnityEngine;

namespace ArchScada.DigitalTwin
{
    [RequireComponent(typeof(Renderer))]
    public class FloorTexture : MonoBehaviour
    {
        [SerializeField] private Texture2D landscapeTexture;
        [SerializeField] private Vector2 tiling = new Vector2(20f, 20f);
        [SerializeField] private Vector2 offset = Vector2.zero;
        [SerializeField] private float roughness = 0.7f;
        [SerializeField] private float metalness = 0.1f;
        [SerializeField] private Color baseTint = Color.white;
        [SerializeField] private Texture2D normalMap;
        [SerializeField] private float normalStrength = 0.5f;
        [SerializeField] private bool animateTexture = false;
        [SerializeField] private float animationSpeed = 0.01f;

        private Material _material;
        private Renderer _renderer;

        private void OnEnable()
        {
            _renderer = GetComponent<Renderer>();
            InitializeMaterial();
            ApplyAllParameters();
        }

        private void Update()
        {
            if (animateTexture)
            {
                offset += new Vector2(animationSpeed * Time.deltaTime, animationSpeed * Time.deltaTime);
                ApplyOffset();
            }
        }

        private Material InitializeMaterial()
        {
            _material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            _material.hideFlags = HideFlags.DontSave;
            return _material;
        }

        private void ApplyAllParameters()
        {
            if (_material == null) return;
            ApplyTiling();
            ApplyOffset();
            ApplyRoughness();
            ApplyMetalness();
            ApplyBaseTint();
            ApplyNormalStrength();
        }

        public void ApplyTiling()
        {
            if (_material == null) return;
            _material.SetTextureScale("_MainMap", tiling);
        }

        public void ApplyOffset()
        {
            if (_material == null) return;
            _material.SetTextureOffset("_MainMap", offset);
        }

        public void ApplyRoughness()
        {
            if (_material == null) return;
            _material.SetFloat("_Roughness", roughness);
        }

        public void ApplyMetalness()
        {
            if (_material == null) return;
            _material.SetFloat("_Metalness", metalness);
        }

        public void ApplyBaseTint()
        {
            if (_material == null) return;
            _material.SetColor("_Color", baseTint);
        }

        public void ApplyNormalStrength()
        {
            if (_material == null) return;
            if (normalMap != null)
            {
                _material.SetTexture("_BumpMap", normalMap);
            }
            _material.SetFloat("_BumpScale", normalStrength);
        }
    }
}