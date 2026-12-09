using System;
using System.Collections.Generic;
using System.IO;

namespace MochiCatPet
{
    public sealed class SkinEntry
    {
        public string Id;
        public string DisplayName;
        public string FilePath;
        public string ExprFolder;
        public bool IsDefault;
        public bool SupportsCheekBlush;
        public CatTextureSet CachedTextures;
    }

    public sealed class SkinManager
    {
        public static readonly string[] SupportedExtensions = new string[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };

        public readonly string AssetsDir;
        public readonly string SkinsDir;
        public readonly List<SkinEntry> Skins = new List<SkinEntry>();

        private readonly Dictionary<string, SkinEntry> _byId = new Dictionary<string, SkinEntry>(StringComparer.OrdinalIgnoreCase);

        public SkinManager(string assetsDir, string skinsDir)
        {
            AssetsDir = assetsDir;
            SkinsDir = skinsDir;
            if (!Directory.Exists(SkinsDir))
            {
                Directory.CreateDirectory(SkinsDir);
            }
            Refresh();
        }

        public void Refresh()
        {
            // Keep previously loaded texture caches when refreshing file list
            Dictionary<string, CatTextureSet> oldCache = new Dictionary<string, CatTextureSet>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Skins.Count; i++)
            {
                if (Skins[i].CachedTextures != null)
                {
                    oldCache[Skins[i].Id] = Skins[i].CachedTextures;
                }
            }

            Skins.Clear();
            _byId.Clear();

            // 1. Always register built-in Classic 软软wum first!
            SkinEntry def = new SkinEntry();
            def.Id = "default";
            def.DisplayName = "经典软软wum";
            def.FilePath = Path.Combine(AssetsDir, "cat_idle.png");
            def.ExprFolder = AssetsDir;
            def.IsDefault = true;
            def.SupportsCheekBlush = true;
            CatTextureSet cachedDef;
            if (oldCache.TryGetValue(def.Id, out cachedDef)) def.CachedTextures = cachedDef;
            Skins.Add(def);
            _byId[def.Id] = def;

            // 2. Scan skins/ directory for all PNG/JPG/BMP/GIF skin files
            if (Directory.Exists(SkinsDir))
            {
                string[] files = Directory.GetFiles(SkinsDir);
                Array.Sort(files, StringComparer.CurrentCultureIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    string f = files[i];
                    if (!IsSupportedImage(f)) continue;
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (string.IsNullOrEmpty(name) || _byId.ContainsKey(name)) continue;

                    SkinEntry entry = new SkinEntry();
                    entry.Id = name;
                    entry.DisplayName = name;
                    entry.FilePath = f;
                    entry.IsDefault = false;

                    // Check optional pre-generated expression sidecar folder (e.g. assets\skin_expr\樱wum\)
                    string exprDir = Path.Combine(Path.Combine(AssetsDir, "skin_expr"), name);
                    if (Directory.Exists(exprDir) && File.Exists(Path.Combine(exprDir, "idle.png")))
                    {
                        entry.ExprFolder = exprDir;
                        entry.SupportsCheekBlush = true;
                    }
                    else
                    {
                        entry.SupportsCheekBlush = false;
                    }

                    CatTextureSet cached;
                    if (oldCache.TryGetValue(entry.Id, out cached)) entry.CachedTextures = cached;
                    Skins.Add(entry);
                    _byId[entry.Id] = entry;
                }
            }
        }

        public SkinEntry GetByIdOrDefault(string id)
        {
            SkinEntry e;
            if (!string.IsNullOrEmpty(id) && _byId.TryGetValue(id, out e))
            {
                return e;
            }
            return Skins[0];
        }

        public SkinEntry GetRandomSkin(Random rng)
        {
            if (Skins.Count == 0) return null;
            return Skins[rng.Next(Skins.Count)];
        }

        public CatTextureSet LoadTextures(SkinEntry entry)
        {
            if (entry == null) entry = Skins[0];
            if (entry.CachedTextures != null) return entry.CachedTextures;

            if (entry.IsDefault)
            {
                entry.CachedTextures = CatTextureSet.Load(AssetsDir);
            }
            else if (!string.IsNullOrEmpty(entry.ExprFolder) && Directory.Exists(entry.ExprFolder))
            {
                entry.CachedTextures = CatTextureSet.LoadExpressionFolder(entry.ExprFolder, "", entry.SupportsCheekBlush);
            }
            else
            {
                PremulTexture tex = PremulTexture.LoadAndPrepareSkin(entry.FilePath);
                entry.CachedTextures = CatTextureSet.FromSingleTexture(tex, entry.SupportsCheekBlush);
            }
            return entry.CachedTextures;
        }

        public SkinEntry ImportSingleFile(string sourcePath, out string errorMsg)
        {
            errorMsg = null;
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
            {
                errorMsg = "文件不存在。";
                return null;
            }
            if (!IsSupportedImage(sourcePath))
            {
                errorMsg = "仅支持 PNG / JPG / BMP / GIF 图片格式。";
                return null;
            }

            try
            {
                // Validate image can actually be decoded before copying
                PremulTexture testTex = PremulTexture.LoadAndPrepareSkin(sourcePath);
                if (testTex == null || testTex.Width < 8 || testTex.Height < 8)
                {
                    errorMsg = "无法读取该图片内容。";
                    return null;
                }

                string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
                string baseName = SanitizeName(Path.GetFileNameWithoutExtension(sourcePath));
                string destPath = Path.Combine(SkinsDir, baseName + ext);

                // If source is already inside SkinsDir, just use it directly
                string fullSrc = Path.GetFullPath(sourcePath);
                string fullDest = Path.GetFullPath(destPath);
                if (!string.Equals(fullSrc, fullDest, StringComparison.OrdinalIgnoreCase))
                {
                    // Avoid silently clobbering a different skin with same base name if extensions differ
                    int suffix = 2;
                    while (File.Exists(destPath) && !FilesLookIdentical(fullSrc, destPath))
                    {
                        destPath = Path.Combine(SkinsDir, baseName + "_" + suffix + ext);
                        suffix++;
                    }
                    File.Copy(fullSrc, destPath, true);
                }

                string finalId = Path.GetFileNameWithoutExtension(destPath);
                Refresh();
                SkinEntry imported = GetByIdOrDefault(finalId);
                if (imported != null && imported.CachedTextures == null && string.IsNullOrEmpty(imported.ExprFolder))
                {
                    imported.CachedTextures = CatTextureSet.FromSingleTexture(testTex, imported.SupportsCheekBlush);
                }
                return imported;
            }
            catch (Exception ex)
            {
                errorMsg = "导入皮肤失败：" + ex.Message;
                return null;
            }
        }

        public int ImportFolder(string folderPath, out SkinEntry firstImported, out int skippedCount)
        {
            firstImported = null;
            skippedCount = 0;
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return 0;

            string[] files = Directory.GetFiles(folderPath);
            Array.Sort(files, StringComparer.CurrentCultureIgnoreCase);
            int importedCount = 0;

            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i];
                if (!IsSupportedImage(f)) continue;

                // Skip if an identical filename already exists in SkinsDir
                string fileName = Path.GetFileName(f);
                string existingDest = Path.Combine(SkinsDir, fileName);
                if (File.Exists(existingDest) && FilesLookIdentical(f, existingDest))
                {
                    skippedCount++;
                    if (firstImported == null)
                    {
                        firstImported = GetByIdOrDefault(Path.GetFileNameWithoutExtension(existingDest));
                    }
                    continue;
                }

                string err;
                SkinEntry entry = ImportSingleFile(f, out err);
                if (entry != null)
                {
                    importedCount++;
                    if (firstImported == null) firstImported = entry;
                }
                else
                {
                    skippedCount++;
                }
            }

            Refresh();
            return importedCount;
        }

        public static bool IsSupportedImage(string path)
        {
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            for (int i = 0; i < SupportedExtensions.Length; i++)
            {
                if (string.Equals(ext, SupportedExtensions[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string SanitizeName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "custom_wum";
            char[] invalid = Path.GetInvalidFileNameChars();
            string cleaned = raw.Trim();
            for (int i = 0; i < invalid.Length; i++)
            {
                cleaned = cleaned.Replace(invalid[i], '_');
            }
            if (string.Equals(cleaned, "default", StringComparison.OrdinalIgnoreCase))
                cleaned = "custom_default";
            return cleaned;
        }

        private static bool FilesLookIdentical(string pathA, string pathB)
        {
            try
            {
                FileInfo a = new FileInfo(pathA);
                FileInfo b = new FileInfo(pathB);
                if (a.Length != b.Length) return false;
                byte[] ba = File.ReadAllBytes(pathA);
                byte[] bb = File.ReadAllBytes(pathB);
                for (int i = 0; i < ba.Length; i++)
                {
                    if (ba[i] != bb[i]) return false;
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
