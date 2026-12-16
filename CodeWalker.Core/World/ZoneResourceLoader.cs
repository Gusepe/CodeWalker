using CodeWalker.GameFiles;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SharpDX;
using System.Threading;
using System.Threading.Tasks;

namespace CodeWalker.World
{
    /// <summary>Cooperates with the bounded, evicting viewport cache without changing its global scheduling.</summary>
    public static class ZoneResourceLoader
    {
        // Distinguish absent resources from files still queued/loading. A null
        // TryGetDrawable result conflates these states and used to omit big SLODs
        // after ten seconds, leaving only their small emissive proxy in the export.
        public static async Task<DrawableBase> LoadDrawableAsync(Archetype archetype,
            Func<uint, YddFile> getYdd, Func<uint, YdrFile> getYdr, Func<uint, YftFile> getYft,
            Action<string> progress, CancellationToken token, int timeoutMilliseconds = 45000, int pollMilliseconds = 100)
        {
            if (archetype == null) return null;
            uint hash = archetype.Hash;
            async Task<T> Load<T>(uint key, Func<uint, T> request, string name) where T : GameFile
            {
                var loaded = await LoadAsync(new[] { key }, request, h => name,
                    (done, total, pendingName) => progress?.Invoke(pendingName), token,
                    timeoutMilliseconds: timeoutMilliseconds, pollMilliseconds: pollMilliseconds);
                return loaded.Files.TryGetValue(key, out var file) ? file : null;
            }
            if (archetype.DrawableDict != 0)
            {
                var ydd = await Load(archetype.DrawableDict, getYdd, archetype.DrawableDict + ".ydd / " + archetype.Name);
                if (ydd != null)
                {
                    if (ydd.Dict != null && ydd.Dict.TryGetValue(hash, out var draw) && draw != null) return draw;
                    throw new InvalidDataException("Loaded drawable dictionary has no entry for " + archetype.Name
                        + ": " + (ydd.RpfFileEntry?.Path ?? archetype.DrawableDict + ".ydd"));
                }
            }
            var ydr = await Load(hash, getYdr, archetype.Name + ".ydr");
            if (ydr != null)
                return ydr.Drawable ?? throw new InvalidDataException("Loaded YDR has no drawable: " + archetype.Name);
            var yft = await Load(hash, getYft, archetype.Name + ".yft");
            if (yft != null)
                return yft.Fragment?.Drawable ?? throw new InvalidDataException("Loaded YFT has no drawable: " + archetype.Name);
            return null;
        }

        public static Task<ZonePackageExporter.Asset> LoadAssetAsync(YmapEntityDef entity, GameFileCache cache,
            ZoneClipper volume, Vector3 pivot, List<string> warnings, Action<string> progress, CancellationToken token, ZoneProjectSources sources = null)
            => LoadAssetAsync(entity, cache, volume, pivot, warnings, progress, token, sources, false);

        public static async Task<ZonePackageExporter.Asset> LoadAssetAsync(YmapEntityDef entity, GameFileCache cache,
            ZoneClipper volume, Vector3 pivot, List<string> warnings, Action<string> progress, CancellationToken token, ZoneProjectSources sources, bool keepHdWhole)
        {
            sources = sources ?? new ZoneProjectSources(Array.Empty<GameFile>());
            var asset = new ZonePackageExporter.Asset { Entity = entity, KeepHdWhole = keepHdWhole };
            if (entity.IsMlo)
            {
                asset.InteriorCollision = await sources.InteriorCollision(entity,cache.GetYbn,progress,token);
                return asset;
            }
            var model = sources.ProjectModel(entity.Archetype);
            if (model.MissingEntry)
            {
                asset.ModelFile = model.File;
                asset.OmissionReason = "Omitted " + entity.Name + " (asset hash " + entity.Archetype.Hash.Hash + ") at "
                    + sources.Describe(entity.Ymap) + " #" + entity.Index + ": missing entry in " + sources.Describe(model.File);
                return asset;
            }
            var drawable = model.File != null ? model.Drawable ?? throw new InvalidDataException(
                "Unreadable project drawable " + entity.Name + " in " + sources.Describe(model.File))
                : await LoadDrawableAsync(entity.Archetype, cache.GetYdd, cache.GetYdr, cache.GetYft,
                    file => progress?.Invoke("Loading drawable " + entity.Name + "…\n" + file), token);
            asset.ModelFile = model.File ?? drawable?.Owner as GameFile;
            asset.Drawable = drawable as Drawable;
            asset.FragmentDrawable = drawable as FragDrawable;
            var textureHashes = ZoneProjectSources.TextureHashes(entity.Archetype, cache).ToList();
            // An individual YDD member cannot be fetched as a standalone YDR through the Blender API.
            asset.PackageOriginal = sources.IsProject(asset.ModelFile) || asset.ModelFile is YddFile || sources.IsProject(entity.Archetype.Ytyp)
                || textureHashes.Any(h => sources.Find(GameFileType.Ytd,h) != null);
            if (ZonePackageExporter.IsHd(entity))
            {
                if (drawable == null) warnings.Add(entity.Name + ": HD drawable unavailable.");
                var action = ZonePackageExporter.HdAction(asset, volume, pivot, sources);
                if (action != ZonePackageExporter.HdExport.Clip && !(action == ZonePackageExporter.HdExport.Reference && asset.PackageOriginal)) return asset;
            }
            if (drawable == null) throw new InvalidOperationException(entity.Name + ": required drawable could not be loaded for export.");
            var gameTextureHashes = textureHashes.Where(h => sources.Find(GameFileType.Ytd, h) == null);
            var texturesLoaded = await LoadAsync(gameTextureHashes, cache.GetYtd,
                h => cache.GetYtdEntry(h)?.Path ?? ("YTD 0x" + h.ToString("X8")),
                (done, total, file) => progress?.Invoke("Textures for " + entity.Name + ": " + done + "/" + total + "\n" + file), token);
            var txds = new List<YtdFile>();
            foreach (var hash in textureHashes)
            {
                if (sources.Find(GameFileType.Ytd, hash) is YtdFile projectTextures)
                {
                    if (projectTextures.TextureDict == null) throw new InvalidDataException("Unreadable texture dictionary: " + sources.Describe(projectTextures));
                    txds.Add(projectTextures);
                }
                else if (texturesLoaded.Files.TryGetValue(hash, out var gameTextures)) txds.Add(gameTextures);
            }
            foreach (uint missing in texturesLoaded.Missing) warnings.Add(entity.Name + ": texture dictionary not found: 0x" + missing.ToString("X8"));
            foreach (var texture in drawable.ShaderGroup?.Shaders?.data_items?.SelectMany(s => s.ParametersList?.Parameters ?? new ShaderParameter[0]).Where(p => p.DataType == 0).Select(p => p.Data as TextureBase).Where(t => t != null) ?? Enumerable.Empty<TextureBase>())
            {
                uint hash = JenkHash.GenHash(texture.Name.ToLowerInvariant());
                var resolved = drawable.ShaderGroup?.TextureDictionary?.Lookup(hash);
                var owner = resolved == null ? txds.FirstOrDefault(t => t.TextureDict?.Lookup(hash) != null) : null;
                if (owner != null) resolved = owner.TextureDict.Lookup(hash);
                if (resolved == null)
                {
                    var fallback = await ZoneResourceLoader.LoadAsync(new[] { hash }, cache.TryGetTextureDictForTexture,
                        h => "texture lookup: " + texture.Name + " (0x" + h.ToString("X8") + ")",
                        (done, total, file) => progress?.Invoke("Resolving " + file), token);
                    if (fallback.Files.TryGetValue(hash, out var txd)) { owner = txd; resolved = txd.TextureDict?.Lookup(hash); }
                }
                if (resolved == null) warnings.Add(entity.Name + ": texture not resolved: " + texture.Name);
                else { asset.Textures.Add(resolved); if (owner != null) asset.TextureFiles.Add(owner); }
            }
            return asset;
        }

        public sealed class Result<T> where T : GameFile
        {
            // Keep strong references to completed files for the whole scan/export.
            public Dictionary<uint, T> Files { get; } = new Dictionary<uint, T>();
            public List<uint> Missing { get; } = new List<uint>();
        }
        private sealed class Pending<T> where T : GameFile
        {
            public uint Hash;
            public T File;
            public Stopwatch Watch = Stopwatch.StartNew();
        }

        public static async Task<Result<T>> LoadAsync<T>(IEnumerable<uint> hashes, Func<uint, T> request,
            Func<uint, string> describe, Action<int, int, string> progress, CancellationToken token,
            int concurrency = 4, int timeoutMilliseconds = 45000, int pollMilliseconds = 100) where T : GameFile
        {
            if (concurrency < 1 || concurrency > 4 || timeoutMilliseconds < 1 || pollMilliseconds < 1)
                throw new ArgumentOutOfRangeException("Use 1â€“4 pending requests and positive timing values.");
            var queue = new Queue<uint>(hashes.Distinct());
            int total = queue.Count;
            var pending = new List<Pending<T>>();
            var result = new Result<T>();
            while (queue.Count > 0 || pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                while (queue.Count > 0 && pending.Count < concurrency) pending.Add(new Pending<T> { Hash = queue.Dequeue() });
                foreach (var item in pending.ToArray())
                {
                    token.ThrowIfCancellationRequested();
                    // GetYmap/GetYbn/GetYtd must be called again: a full queue silently rejects requests,
                    // and eviction may replace an unloaded object. Watching the original reference alone can never finish.
                    if (item.File == null || !item.File.Loaded) item.File = request(item.Hash);
                    if (item.File == null)
                    { result.Missing.Add(item.Hash); pending.Remove(item); }
                    else if (item.File.Loaded)
                    { result.Files.Add(item.Hash, item.File); pending.Remove(item); }
                    else if (item.Watch.ElapsedMilliseconds >= timeoutMilliseconds)
                    {
                        throw new TimeoutException("Zone resource did not load after repeated requests: " + describe(item.Hash)
                            + "\nCompleted: " + result.Files.Count + "/" + total
                            + ". The scan/export has stopped; this file has not been silently omitted."
                            + "\nCheck the CodeWalker error log or cache capacity, then retry.");
                    }
                }
                progress?.Invoke(result.Files.Count + result.Missing.Count, total, pending.Count > 0 ? describe(pending[0].Hash) : "");
                if (pending.Count > 0) await Task.Delay(pollMilliseconds, token);
            }
            return result;
        }
    }
}
