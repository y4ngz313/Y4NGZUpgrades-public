using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Y4NGZUpgrades.Gui;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>The coin's renderer and the space the hovering, spinning coin sweeps, in the coin root's space.</summary>
    internal readonly struct TokenCoinVisualResult
    {
        internal TokenCoinVisualResult(MeshRenderer renderer, Bounds localBounds)
        {
            Renderer = renderer;
            LocalBounds = localBounds;
        }

        internal MeshRenderer Renderer { get; }
        internal Bounds LocalBounds { get; }
    }

    /// <summary>
    /// Builds a coin's look from the loose files in <c>Assets/TokenCoins</c>: one real-size mesh
    /// (0.15 m across, face up, centred on its origin) and one normal map shared by every coin, an
    /// albedo per metal, and a glow in the material tinted per metal (no light). The visual lies face
    /// up on the floor below the root, the pose the pop-up's hologram shows; <see cref="TokenCoinHover"/>
    /// stands a landed world coin on its edge above the floor. <see cref="TryLoadAssets"/> loads every coin file, the
    /// pick-up sounds too, before any coin is built, and no coin is built when one of them is missing
    /// or unreadable.
    /// </summary>
    internal static class TokenCoinVisual
    {
        /// <summary>The coin root rests this far above the floor, so vanilla's grab linecast to the
        /// root clears the floor collider.</summary>
        internal const float RootGroundOffset = 0.12f;

        // The glow is this times the metal's glow colour times the albedo (_AlbedoAffectEmissive), display-referred
        // (exposure weight 0) so it reads the same in a dark facility and outside.
        private const float GlowIntensity = 0.5f;
        private const string AssetFolder = "TokenCoins";
        private const string MeshFileName = "token_coin.mesh";
        private const string NormalFileName = "token_coin_normal.png";

        private static readonly Dictionary<string, Texture2D> Albedos = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private static Mesh _mesh;
        private static Texture2D _normal;
        private static Shader _shader;

        private readonly struct MetalLook
        {
            internal MetalLook(Color tint, float metallic, float smoothness, Color glow)
            {
                Tint = tint;
                Metallic = metallic;
                Smoothness = smoothness;
                Glow = glow;
            }

            internal Color Tint { get; }
            internal float Metallic { get; }
            internal float Smoothness { get; }
            internal Color Glow { get; }
        }

        private static readonly MetalLook Bronze = new MetalLook(new Color(0.72f, 0.45f, 0.22f, 1f), 0.75f, 0.48f, new Color(1f, 0.55f, 0.25f, 1f));
        private static readonly MetalLook Silver = new MetalLook(new Color(0.78f, 0.78f, 0.8f, 1f), 0.75f, 0.55f, new Color(0.7f, 0.82f, 1f, 1f));
        private static readonly MetalLook Gold = new MetalLook(new Color(0.95f, 0.75f, 0.27f, 1f), 0.78f, 0.55f, new Color(1f, 0.8f, 0.32f, 1f));

        /// <summary>
        /// Loads the mesh, the normal map and every metal's albedo, and finds a lit shader. False when
        /// any of them fails: <paramref name="problem"/> names each missing or unreadable file, and
        /// nothing loaded is kept.
        /// </summary>
        internal static bool TryLoadAssets(out string problem)
        {
            var problems = new List<string>();
            _mesh = LoadMesh(problems);
            _normal = LoadPng(NormalFileName, linear: true, problems);
            for (int i = 0; i < TokenCoinRules.Denominations.Length; i++)
            {
                string id = TokenCoinRules.Denominations[i].Id;
                Texture2D albedo = LoadPng(id + "_albedo.png", linear: false, problems);
                if (albedo != null)
                    Albedos[id] = albedo;
            }

            TokenCoinSound.Load(AssetFolder, problems);
            _shader = FindLitShader();
            if (_shader == null)
                problems.Add("no lit shader (HDRP/Lit, Universal Render Pipeline/Lit or Standard)");

            if (problems.Count == 0)
            {
                problem = null;
                return true;
            }

            ReleaseAssets();
            problem = string.Join("; ", problems);
            return false;
        }

        /// <summary>The coin's mesh and material under <paramref name="root"/>, lying face up on the floor
        /// below the root, with the hover that stands a world coin on its edge above the floor. The bounds
        /// are the space the hovering coin sweeps. Needs a successful <see cref="TryLoadAssets"/>.</summary>
        internal static TokenCoinVisualResult Build(GameObject root, TokenCoinDenomination denomination)
        {
            var visual = new GameObject("Y4NGZ_" + denomination.Id + "_Visual");
            visual.transform.SetParent(root.transform, false);
            visual.layer = root.layer;
            visual.AddComponent<MeshFilter>().sharedMesh = _mesh;
            MeshRenderer renderer = visual.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = BuildMaterial(denomination);

            // Flat, its lowest point on the floor: an offset measured from the renderers stays RootGroundOffset.
            Vector3 extents = _mesh.bounds.extents;
            visual.transform.localPosition = new Vector3(0f, extents.y - RootGroundOffset, 0f);
            visual.AddComponent<TokenCoinHover>().Radius = extents.z;

            // On its edge the coin's radius is its half-height; its spin sweeps the radius and half the thickness.
            float centreHeight = TokenCoinHover.HoverGap + extents.z - RootGroundOffset;
            float width = 2f * Mathf.Sqrt(extents.x * extents.x + extents.y * extents.y);
            var hoverBounds = new Bounds(
                new Vector3(0f, centreHeight, 0f),
                new Vector3(width, 2f * (extents.z + TokenCoinHover.BobAmplitude), width));
            return new TokenCoinVisualResult(renderer, hoverBounds);
        }

        /// <summary>A 2x2 sprite in the coin's metal. A coin never enters a slot, so this only
        /// fills the Item's icon for code that expects one.</summary>
        internal static Sprite Icon(TokenCoinDenomination denomination)
        {
            Color tint = LookFor(denomination.Id).Tint;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                name = "Y4NGZ_" + denomination.Id + "_IconTexture",
                hideFlags = HideFlags.HideAndDontSave,
            };
            texture.SetPixels(new[] { tint, tint, tint, tint });
            texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, 2f, 2f), new Vector2(0.5f, 0.5f), 100f);
            sprite.name = "Y4NGZ_" + denomination.Id + "_Icon";
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        private static MetalLook LookFor(string denominationId)
        {
            switch (denominationId)
            {
                case TokenCoinRules.BronzeId: return Bronze;
                case TokenCoinRules.SilverId: return Silver;
                default: return Gold;
            }
        }

        private static Material BuildMaterial(TokenCoinDenomination denomination)
        {
            MetalLook look = LookFor(denomination.Id);
            Texture2D albedo = Albedos[denomination.Id];
            var material = new Material(_shader)
            {
                name = "Y4NGZ_" + denomination.Id + "_Mat",
                hideFlags = HideFlags.HideAndDontSave,
            };

            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
            if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
            if (material.HasProperty("_BaseColorMap")) material.SetTexture("_BaseColorMap", albedo);
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", albedo);
            if (material.HasProperty("_NormalMap"))
            {
                material.SetTexture("_NormalMap", _normal);
                material.EnableKeyword("_NORMALMAP");
            }
            if (material.HasProperty("_BumpMap")) material.SetTexture("_BumpMap", _normal);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", look.Metallic);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", look.Smoothness);
            if (material.HasProperty("_EmissiveColor"))
            {
                material.SetColor("_EmissiveColor", look.Glow * GlowIntensity);
                material.SetFloat("_AlbedoAffectEmissive", 1f);
                material.SetFloat("_EmissiveExposureWeight", 0f);
            }
            return material;
        }

        private static Shader FindLitShader()
        {
            Shader shader = Shader.Find("HDRP/Lit");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
                shader = Shader.Find("Standard");
            return shader;
        }

        private static Mesh LoadMesh(List<string> problems)
        {
            string meshPath = UpgradeIconLoader.FindAssetPath(MeshFileName, AssetFolder);
            try
            {
                switch (Y4NGZMeshFile.TryRead(meshPath, "Y4NGZ_TokenCoin", "Token coin", out Mesh mesh))
                {
                    case Y4NGZMeshFileStatus.Loaded:
                        // The hover spins the mesh about its origin; an off-centre mesh would orbit out of its grab box.
                        if (mesh.bounds.center.magnitude > 0.002f)
                        {
                            UnityEngine.Object.Destroy(mesh);
                            problems.Add(MeshFileName + " is not centred on its origin");
                            return null;
                        }
                        // The face relief is a tangent-space normal map; the file carries no tangents.
                        mesh.RecalculateTangents();
                        return mesh;
                    case Y4NGZMeshFileStatus.Missing:
                        problems.Add(MeshFileName + " not found");
                        return null;
                    default:
                        problems.Add(MeshFileName + " has an invalid magic value");
                        return null;
                }
            }
            catch (Exception e)
            {
                problems.Add($"{MeshFileName} could not be read ({e.Message})");
                return null;
            }
        }

        private static Texture2D LoadPng(string fileName, bool linear, List<string> problems)
        {
            string path = UpgradeIconLoader.FindAssetPath(fileName, AssetFolder);
            if (path == null)
            {
                problems.Add(fileName + " not found");
                return null;
            }

            Texture2D texture = null;
            try
            {
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear)
                {
                    name = Path.GetFileNameWithoutExtension(fileName),
                    hideFlags = HideFlags.HideAndDontSave,
                };
                if (texture.LoadImage(File.ReadAllBytes(path), markNonReadable: true))
                    return texture;

                problems.Add(fileName + " is not a readable PNG");
            }
            catch (Exception e)
            {
                problems.Add($"{fileName} could not be read ({e.Message})");
            }

            if (texture != null)
                UnityEngine.Object.Destroy(texture);
            return null;
        }

        private static void ReleaseAssets()
        {
            if (_mesh != null)
                UnityEngine.Object.Destroy(_mesh);
            if (_normal != null)
                UnityEngine.Object.Destroy(_normal);
            foreach (Texture2D albedo in Albedos.Values)
                UnityEngine.Object.Destroy(albedo);

            Albedos.Clear();
            TokenCoinSound.Release();
            _mesh = null;
            _normal = null;
            _shader = null;
        }
    }
}
