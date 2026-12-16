using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace MaskMapPacker
{
    internal enum MaskChannel
    {
        Red = 0,
        Green = 1,
        Blue = 2,
        Alpha = 3,
        Luminance = 4,
    }

    internal sealed class MaskMapPackerWindow : EditorWindow
    {
        const string kShaderPath = "Assets/MaskMapPacker/MaskMapPacker.shader";
        const string kDefaultFolder = "Assets/MaskMaps";

        static readonly string[] kChannelNames = { "R", "G", "B", "A", "Luminance" };
        static readonly string[] kResolutionNames = { "Auto (source size)", "256", "512", "1024", "2048", "4096" };
        static readonly int[] kResolutionValues = { 0, 256, 512, 1024, 2048, 4096 };

        [SerializeField] Texture2D m_Metallic;
        [SerializeField] MaskChannel m_MetallicChannel = MaskChannel.Red;
        [SerializeField] float m_MetallicFallback;

        [SerializeField] Texture2D m_Occlusion;
        [SerializeField] MaskChannel m_OcclusionChannel = MaskChannel.Green;
        [SerializeField] float m_OcclusionFallback = 1f;

        [SerializeField] Texture2D m_Smoothness;
        [SerializeField] MaskChannel m_SmoothnessChannel = MaskChannel.Alpha;
        [SerializeField] float m_SmoothnessFallback = 0.5f;

        [SerializeField] bool m_InvertSmoothness;
        [SerializeField] string m_OutputName = "MaskMap";
        [SerializeField] string m_OutputFolder = kDefaultFolder;
        [SerializeField] int m_ResolutionIndex;
        [SerializeField] bool m_Mipmaps = true;
        [SerializeField] bool m_Compress;

        Vector2 m_Scroll;
        Texture2D m_Preview;
        string m_Status = string.Empty;
        MessageType m_StatusType = MessageType.None;
        string m_LastSavedPath;

        [MenuItem("Tools/Mask Map Packer", false, 202)]
        internal static void Open()
        {
            var window = GetWindow<MaskMapPackerWindow>(false, "Mask Map Packer", true);
            window.minSize = new Vector2(360f, 560f);
            window.Show();
        }

        void OnDisable()
        {
            if (m_Preview != null)
            {
                DestroyImmediate(m_Preview);
                m_Preview = null;
            }
        }

        void OnGUI()
        {
            m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll);

            EditorGUILayout.HelpBox(
                "Packs three sources into one mask map:\n" +
                "R = Metallic    G = Occlusion    B = 0    A = Smoothness\n\n" +
                "Sources do not need Read/Write enabled. A missing source falls back to a constant value.",
                MessageType.None);

            EditorGUILayout.Space(4f);
            DrawSources();

            EditorGUILayout.Space(4f);
            DrawOutput();

            EditorGUILayout.Space(6f);
            DrawActions();

            if (!string.IsNullOrEmpty(m_Status))
            {
                EditorGUILayout.Space(4f);
                EditorGUILayout.HelpBox(m_Status, m_StatusType);
            }

            EditorGUILayout.Space(6f);
            DrawPreview();

            EditorGUILayout.EndScrollView();
        }

        #region GUI

        void DrawSources()
        {
            EditorGUILayout.LabelField("Sources", EditorStyles.boldLabel);

            DrawSlot("Metallic  →  R", ref m_Metallic, ref m_MetallicChannel, ref m_MetallicFallback, 0f);
            DrawSlot("Occlusion  →  G", ref m_Occlusion, ref m_OcclusionChannel, ref m_OcclusionFallback, 1f);
            DrawSlot("Smoothness  →  A", ref m_Smoothness, ref m_SmoothnessChannel, ref m_SmoothnessFallback, 0.5f);

            m_InvertSmoothness = EditorGUILayout.Toggle(
                new GUIContent("Invert Smoothness", "Turn a roughness map into a smoothness map (1 - value)."),
                m_InvertSmoothness);
        }

        static void DrawSlot(string title, ref Texture2D texture, ref MaskChannel channel, ref float fallback, float defaultValue)
        {
            EditorGUILayout.LabelField(title, EditorStyles.miniBoldLabel);

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                texture = (Texture2D)EditorGUILayout.ObjectField("Texture", texture, typeof(Texture2D), false);

                using (new EditorGUI.DisabledScope(texture == null))
                    channel = (MaskChannel)EditorGUILayout.Popup("Channel", (int)channel, kChannelNames);

                if (texture == null)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        fallback = EditorGUILayout.Slider("Value", fallback, 0f, 1f);
                        if (GUILayout.Button("Reset", GUILayout.Width(50f)))
                            fallback = defaultValue;
                    }
                }
                else
                {
                    EditorGUILayout.LabelField("Source", $"{texture.width} x {texture.height}, " +
                        (IsSRGB(texture) ? "sRGB" : "linear"), EditorStyles.miniLabel);
                }
            }
        }

        void DrawOutput()
        {
            EditorGUILayout.LabelField("Output", EditorStyles.boldLabel);

            m_OutputName = EditorGUILayout.TextField("File Name", m_OutputName);

            using (new EditorGUILayout.HorizontalScope())
            {
                m_OutputFolder = EditorGUILayout.TextField("Folder", m_OutputFolder);
                if (GUILayout.Button("...", GUILayout.Width(26f)))
                    BrowseFolder();
            }

            if (m_ResolutionIndex < 0 || m_ResolutionIndex >= kResolutionNames.Length)
                m_ResolutionIndex = 0;

            m_ResolutionIndex = EditorGUILayout.Popup("Resolution", m_ResolutionIndex, kResolutionNames);

            int size = ResolveSize();
            EditorGUILayout.LabelField("Result", $"{size} x {size} px, PNG");

            m_Mipmaps = EditorGUILayout.Toggle("Mipmaps", m_Mipmaps);
            m_Compress = EditorGUILayout.Toggle(
                new GUIContent("Compress", "BC7 on desktop. Uncompressed keeps the mask values exact."),
                m_Compress);
        }

        void DrawActions()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Preview", GUILayout.Height(26f)))
                    PreviewOnly();

                Color previous = GUI.backgroundColor;
                GUI.backgroundColor = new Color(0.55f, 0.85f, 0.6f);
                if (GUILayout.Button("Pack & Save", GUILayout.Height(26f)))
                    PackAndSave();
                GUI.backgroundColor = previous;
            }

            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(m_LastSavedPath)))
            {
                if (GUILayout.Button("Reveal Last Saved"))
                    EditorUtility.RevealInFinder(ToAbsolute(m_LastSavedPath));
            }
        }

        void DrawPreview()
        {
            EditorGUILayout.LabelField("Preview (RGB only, alpha = smoothness)", EditorStyles.miniBoldLabel);

            Rect rect = GUILayoutUtility.GetRect(64f, 160f, GUILayout.ExpandWidth(true));
            if (m_Preview != null)
            {
                EditorGUI.DrawPreviewTexture(rect, m_Preview, null, ScaleMode.ScaleToFit);
            }
            else
            {
                EditorGUI.HelpBox(rect, "No preview yet. Press Preview or Pack & Save.", MessageType.None);
            }
        }

        void BrowseFolder()
        {
            string start = AssetDatabase.IsValidFolder(m_OutputFolder)
                ? ToAbsolute(m_OutputFolder)
                : ToAbsolute("Assets");

            string chosen = EditorUtility.OpenFolderPanel("Mask Map Output Folder", start, string.Empty);
            if (string.IsNullOrEmpty(chosen))
                return;

            string relative = ToProjectRelative(chosen);
            if (string.IsNullOrEmpty(relative))
            {
                ShowStatus("The output folder must be inside the project (Assets/...).", MessageType.Warning);
                return;
            }

            m_OutputFolder = relative;
        }

        #endregion

        #region Packing

        void PreviewOnly()
        {
            int size = Mathf.Min(ResolveSize(), 512);
            var texture = RenderPacked(size);
            if (texture == null)
            {
                ShowStatus($"Packing failed. Is '{kShaderPath}' present and imported?", MessageType.Error);
                return;
            }

            try
            {
                UpdatePreview(texture);
                ShowStatus($"Preview rendered at {size} x {size} (not saved).", MessageType.Info);
            }
            finally
            {
                DestroyImmediate(texture);
            }
        }

        void PackAndSave()
        {
            string folder = NormalizeFolder(m_OutputFolder);
            if (!IsProjectFolder(folder))
            {
                ShowStatus("The output folder must be inside the project (Assets/...).", MessageType.Error);
                return;
            }

            int size = ResolveSize();
            var texture = RenderPacked(size);
            if (texture == null)
            {
                ShowStatus($"Packing failed. Is '{kShaderPath}' present and imported?", MessageType.Error);
                return;
            }

            try
            {
                byte[] png = texture.EncodeToPNG();
                if (png == null || png.Length == 0)
                {
                    ShowStatus("PNG encoding failed.", MessageType.Error);
                    return;
                }

                EnsureFolder(folder);

                string fileName = SanitizeFileName(string.IsNullOrWhiteSpace(m_OutputName) ? "MaskMap" : m_OutputName.Trim());
                string path = $"{folder}/{fileName}.png";

                File.WriteAllBytes(ToAbsolute(path), png);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                ConfigureImporter(path, size);

                UpdatePreview(texture);
                m_LastSavedPath = path;

                var asset = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                if (asset != null)
                {
                    Selection.activeObject = asset;
                    EditorGUIUtility.PingObject(asset);
                }

                ShowStatus($"Saved {path} ({size} x {size}).", MessageType.Info);
            }
            finally
            {
                DestroyImmediate(texture);
            }
        }

        Texture2D RenderPacked(int size)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(kShaderPath);
            if (shader == null)
                shader = Shader.Find("Hidden/MaskMapPacker/Pack");
            if (shader == null)
                return null;

            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            RenderTexture target = RenderTexture.GetTemporary(
                size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);

            RenderTexture previous = RenderTexture.active;
            Texture2D result = null;

            try
            {
                SetSlot(material, "_Metallic", m_Metallic, m_MetallicChannel, m_MetallicFallback);
                SetSlot(material, "_Occlusion", m_Occlusion, m_OcclusionChannel, m_OcclusionFallback);
                SetSlot(material, "_Smoothness", m_Smoothness, m_SmoothnessChannel, m_SmoothnessFallback);
                material.SetFloat("_SmoothnessInvert", m_InvertSmoothness ? 1f : 0f);

                Graphics.Blit(Texture2D.whiteTexture, target, material);

                RenderTexture.active = target;
                result = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                };
                result.ReadPixels(new Rect(0f, 0f, size, size), 0, 0, false);
                result.Apply(false, false);
            }
            catch (System.Exception exception)
            {
                Debug.LogException(exception);
                if (result != null)
                    DestroyImmediate(result);
                result = null;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                DestroyImmediate(material);
            }

            return result;
        }

        static void SetSlot(Material material, string prefix, Texture2D texture, MaskChannel channel, float fallback)
        {
            bool use = texture != null;

            material.SetTexture(prefix + "Tex", use ? texture : Texture2D.whiteTexture);
            material.SetVector(prefix + "Channel", ChannelMask(channel));
            material.SetFloat(prefix + "SRGB", use && IsSRGB(texture) ? 1f : 0f);
            material.SetFloat(prefix + "Use", use ? 1f : 0f);
            material.SetFloat(prefix + "Value", fallback);
        }

        static Vector4 ChannelMask(MaskChannel channel)
        {
            switch (channel)
            {
                case MaskChannel.Red: return new Vector4(1f, 0f, 0f, 0f);
                case MaskChannel.Green: return new Vector4(0f, 1f, 0f, 0f);
                case MaskChannel.Blue: return new Vector4(0f, 0f, 1f, 0f);
                case MaskChannel.Alpha: return new Vector4(0f, 0f, 0f, 1f);
                default: return new Vector4(0.299f, 0.587f, 0.114f, 0f);
            }
        }

        void UpdatePreview(Texture2D source)
        {
            if (m_Preview != null)
                DestroyImmediate(m_Preview);

            Color32[] pixels = source.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
                pixels[i].a = 255;

            var preview = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            preview.SetPixels32(pixels);
            preview.Apply(false, false);

            m_Preview = preview;
            Repaint();
        }

        void ConfigureImporter(string path, int size)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
                return;

            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = false;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.alphaIsTransparency = false;
            importer.mipmapEnabled = m_Mipmaps;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.anisoLevel = 1;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.maxTextureSize = Mathf.Clamp(Mathf.NextPowerOfTwo(size), 32, 8192);
            importer.textureCompression = m_Compress
                ? TextureImporterCompression.CompressedHQ
                : TextureImporterCompression.Uncompressed;

            importer.SaveAndReimport();
        }

        #endregion

        #region Helpers

        int ResolveSize()
        {
            if (m_ResolutionIndex < 0 || m_ResolutionIndex >= kResolutionValues.Length)
                m_ResolutionIndex = 0;

            int fixedSize = kResolutionValues[m_ResolutionIndex];
            if (fixedSize > 0)
                return fixedSize;

            int size = 0;
            size = Mathf.Max(size, MaxDimension(m_Metallic));
            size = Mathf.Max(size, MaxDimension(m_Occlusion));
            size = Mathf.Max(size, MaxDimension(m_Smoothness));

            if (size <= 0)
                size = 512;

            return Mathf.Clamp(size, 4, 8192);
        }

        static int MaxDimension(Texture2D texture)
        {
            return texture == null ? 0 : Mathf.Max(texture.width, texture.height);
        }

        static bool IsSRGB(Texture2D texture)
        {
            if (texture == null || QualitySettings.activeColorSpace != ColorSpace.Linear)
                return false;

            string path = AssetDatabase.GetAssetPath(texture);
            if (!string.IsNullOrEmpty(path))
            {
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer != null)
                    return importer.sRGBTexture;
            }

            return GraphicsFormatUtility.IsSRGBFormat(texture.graphicsFormat);
        }

        void ShowStatus(string message, MessageType type)
        {
            m_Status = message;
            m_StatusType = type;
            Repaint();
        }

        static string NormalizeFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
                return string.Empty;

            folder = folder.Trim().Replace('\\', '/').TrimEnd('/');
            return folder;
        }

        static bool IsProjectFolder(string folder)
        {
            return folder == "Assets" || folder.StartsWith("Assets/", System.StringComparison.Ordinal);
        }

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
                return;

            string parent = Path.GetDirectoryName(folder);
            if (string.IsNullOrEmpty(parent))
                return;

            parent = parent.Replace('\\', '/');
            EnsureFolder(parent);

            string name = Path.GetFileName(folder);
            if (!string.IsNullOrEmpty(name) && AssetDatabase.IsValidFolder(parent))
                AssetDatabase.CreateFolder(parent, name);
        }

        static string SanitizeFileName(string name)
        {
            foreach (char invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');

            return name;
        }

        static string ToAbsolute(string projectRelative)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            if (string.IsNullOrEmpty(projectRoot))
                return projectRelative;

            return Path.Combine(projectRoot, projectRelative.Replace('/', Path.DirectorySeparatorChar));
        }

        static string ToProjectRelative(string absolute)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            if (string.IsNullOrEmpty(projectRoot))
                return null;

            absolute = absolute.Replace('\\', '/').TrimEnd('/');
            projectRoot = projectRoot.Replace('\\', '/').TrimEnd('/');

            if (!absolute.StartsWith(projectRoot, System.StringComparison.OrdinalIgnoreCase))
                return null;

            if (absolute.Length == projectRoot.Length)
                return "Assets";

            string relative = absolute.Substring(projectRoot.Length + 1);
            return relative.StartsWith("Assets") ? relative : null;
        }

        #endregion
    }
}
