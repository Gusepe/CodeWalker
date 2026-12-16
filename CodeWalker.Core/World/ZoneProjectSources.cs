using CodeWalker.GameFiles;
using SharpDX;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace CodeWalker.World
{
    // A scan binds to the open project's in-memory files, including unsaved edits.
    public sealed class ZoneProjectSources
    {
        readonly HashSet<GameFile> files;
        readonly Dictionary<GameFileCacheKey, GameFile> byName = new Dictionary<GameFileCacheKey, GameFile>();
        readonly Dictionary<uint, Archetype> archetypes = new Dictionary<uint, Archetype>();
        readonly Dictionary<uint, YbnFile> interiorBounds = new Dictionary<uint, YbnFile>();
        readonly HashSet<uint> mapNames = new HashSet<uint>();
        readonly ConditionalWeakTable<DrawableBase, StrongBox<BoundingBox>> meshBounds = new ConditionalWeakTable<DrawableBase, StrongBox<BoundingBox>>();
        public ZoneProjectSources(IEnumerable<GameFile> inputs)
        {
            files = new HashSet<GameFile>(inputs);
            foreach (var file in files)
            {
                var stem = Path.GetFileNameWithoutExtension(file.FilePath ?? file.Name ?? file.RpfFileEntry?.Name);
                if (!string.IsNullOrEmpty(stem)) JenkIndex.Ensure(stem.ToLowerInvariant());
                var key = new GameFileCacheKey(NameHash(file), file.Type);
                if (byName.TryGetValue(key, out var other))
                    throw new InvalidDataException("Two project files override the same resource: " + Describe(other) + " and " + Describe(file));
                byName.Add(key, file);
                if (file is YmapFile map && map._CMapData.name.Hash != 0) mapNames.Add(map._CMapData.name);
                if (file is YtypFile types)
                    foreach (var a in types.AllArchetypes ?? Array.Empty<Archetype>())
                    {
                        uint name = a.BaseArchetypeDef.name;
                        if (archetypes.TryGetValue(name, out var previous) && previous != a)
                            throw new InvalidDataException("Duplicate project archetype " + a.Name + ": " + Describe(previous.Ytyp) + " and " + Describe(types));
                        archetypes[name] = a;
                    }
            }
        }
        public static uint NameHash(GameFile f)
        {
            var name = Path.GetFileNameWithoutExtension(f.FilePath ?? f.Name ?? f.RpfFileEntry?.Name);
            return string.IsNullOrEmpty(name) ? f.RpfFileEntry?.ShortNameHash ?? 0 : JenkHash.GenHash(name.ToLowerInvariant());
        }
        public bool IsProject(GameFile file) => file != null && files.Contains(file);
        public bool Matches(IEnumerable<GameFile> current) => files.SetEquals(current) &&
            files.All(f => Find(f.Type, NameHash(f)) == f);
        public string Describe(GameFile file) => file == null ? null : IsProject(file)
            ? "project: " + (file.FilePath ?? file.RpfFileEntry?.Path ?? file.Name)
            : "game: " + (file.RpfFileEntry?.Path ?? file.Name);
        public GameFile Find(GameFileType type, uint hash) => byName.TryGetValue(new GameFileCacheKey(hash,type),out var f) ? f : null;
        public bool OverridesMap(uint hash) => mapNames.Contains(hash) || Find(GameFileType.Ymap, hash) != null;
        // Differently named project and game YMAPs can contribute the same world placement.
        public Dictionary<YmapEntityDef, YmapEntityDef> PlacementOverrides(IEnumerable<YmapEntityDef> candidates)
        {
            (uint, Vector3, Quaternion, Vector3, int, bool) Key(YmapEntityDef e)
            {
                var q = e.Orientation;
                // q and -q encode the same rotation, including 180-degree turns.
                var sign = q.W != 0 ? q.W : q.X != 0 ? q.X : q.Y != 0 ? q.Y : q.Z;
                return (e._CEntityDef.archetypeName.Hash, e.Position, sign < 0 ? -q : q, e.Scale,
                    ZonePackageExporter.IsHd(e) ? 0 : (int)e._CEntityDef.lodLevel, e.IsMlo);
            }
            var authored = candidates.Where(e => IsProject(e.Ymap)).ToLookup(Key);
            var overrides = new Dictionary<YmapEntityDef,YmapEntityDef>();
            if (authored.Count == 0) return overrides;
            foreach (var e in candidates.Where(e => e.Ymap != null && !IsProject(e.Ymap)))
            {
                var replacement = authored[Key(e)].FirstOrDefault();
                if (replacement != null) overrides[e] = replacement;
            }
            return overrides;
        }
        public Archetype Archetype(uint hash, GameFileCache cache)
        {
            if (archetypes.TryGetValue(hash, out var a)) return a;
            a = cache.GetGameArchetype(hash);
            // Replacing a YTYP can also remove a vanilla definition.
            if (a?.Ytyp != null && !IsProject(a.Ytyp) && Find(GameFileType.Ytyp, NameHash(a.Ytyp)) != null) return null;
            return a;
        }
        public static IEnumerable<uint> InteriorHashes(YmapEntityDef e)
        {
            var a = e.Archetype;
            // GTA uses the interior archetype name for the mover bound. Authored
            // resources can also bind their local collision through the dictionary.
            return new uint[] { e._CEntityDef.archetypeName.Hash, a?.BaseArchetypeDef.physicsDictionary.Hash ?? 0, a?.Hash.Hash ?? 0 }
                .Where(h => h != 0).Distinct();
        }
        public static IEnumerable<uint> TextureHashes(Archetype a, GameFileCache cache)
        {
            var seen = new HashSet<uint>();
            for (uint hash = a.TextureDict; hash != 0 && seen.Add(hash); hash = cache.TryGetParentYtdHash(hash))
                yield return hash;
        }
        public (GameFile File, DrawableBase Drawable, bool MissingEntry) ProjectModel(Archetype a)
        {
            if (a == null) return default;
            var dictionary = a.DrawableDict.Hash != 0 ? Find(GameFileType.Ydd, a.DrawableDict) as YddFile : null;
            if (dictionary != null)
            {
                if (dictionary.Dict != null)
                {
                    if (dictionary.Dict.TryGetValue(a.Hash, out var entry)) return (dictionary, entry, false);
                }
                else
                {
                    var raw = dictionary.DrawableDict;
                    if (raw == null) return (dictionary, null, false);
                    var hashes = raw.Hashes ?? Array.Empty<uint>();
                    var drawables = raw.Drawables?.data_items ?? Array.Empty<Drawable>();
                    if (hashes.Length != drawables.Length || raw.HashesCount1 > hashes.Length ||
                        raw.DrawablesCount1 > drawables.Length) return (dictionary, null, false);
                    int index = Array.IndexOf(hashes, a.Hash.Hash);
                    if (index >= 0) return (dictionary, drawables[index], false);
                }
            }
            // A mod can remove a dictionary member or provide it as a loose model.
            // Only accept the same asset hash from the project in that case.
            var type = a.BaseArchetypeDef.assetType == rage__fwArchetypeDef__eAssetType.ASSET_TYPE_FRAGMENT ? GameFileType.Yft : GameFileType.Ydr;
            var file = Find(type, a.Hash);
            if (file is YdrFile ydr) return (file, ydr.Drawable, false);
            if (file is YftFile yft) return (file, yft.Fragment?.Drawable, false);
            return (dictionary, null, dictionary != null);
        }
        // Some vanilla terrain YDRs have an offset header box. Use the mesh in
        // its local frame and share the measurement across placements in this scan.
        internal BoundingBox VisualBounds(DrawableBase drawable) =>
            meshBounds.GetValue(drawable, d => new StrongBox<BoundingBox>(MeasureVisualBounds(d))).Value;

        internal static BoundingBox MeasureVisualBounds(DrawableBase drawable)
        {
            var declared = new BoundingBox(drawable.BoundingBoxMin, drawable.BoundingBoxMax);
            if (!(drawable is Drawable) || drawable.Skeleton != null || drawable.AllModels == null)
                return declared;
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var model in drawable.AllModels)
            {
                if (model.HasSkin != 0) return declared;
                foreach (var geom in model.Geometries ?? Array.Empty<DrawableGeometry>())
                {
                    var data = geom.VertexData;
                    var type = data?.Info?.GetComponentType(0);
                    if (data?.VertexBytes == null || (type != VertexComponentType.Float3 && type != VertexComponentType.Float4))
                    {
                        min = Vector3.Min(min, (Vector3)geom.AABB.Min);
                        max = Vector3.Max(max, (Vector3)geom.AABB.Max);
                        continue;
                    }
                    for (int i = 0; i < data.VertexCount; i++)
                    {
                        var p = data.GetVector3(i, 0);
                        min = Vector3.Min(min, p);
                        max = Vector3.Max(max, p);
                    }
                }
            }
            return min.X <= max.X ? new BoundingBox(min, max) : declared;
        }

        public BoundingBox ScanBounds(YmapEntityDef entity)
        {
            // MLOs are placement markers. Their viewport bounds can fall back to the streaming distance.
            if (entity.IsMlo || entity.Archetype == null) return new BoundingBox(entity.Position, entity.Position);
            var box = new BoundingBox(entity.BBMin, entity.BBMax);
            var drawable = ProjectModel(entity.Archetype).Drawable;
            if (drawable == null) return box;
            var placement = Matrix.Scaling(entity.Scale) * Matrix.RotationQuaternion(entity.Orientation) * Matrix.Translation(entity.Position);
            var edited = VisualBounds(drawable).Transform(placement);
            return new BoundingBox(Vector3.Min(box.Minimum, edited.Minimum), Vector3.Max(box.Maximum, edited.Maximum));
        }
        public string DescribeVisual(YmapEntityDef entity, GameFileCache cache)
        {
            if (entity.IsMlo)
                return interiorBounds.TryGetValue(entity._CEntityDef.archetypeName, out var bound)
                    ? Describe(bound) ?? "no standard YBN (Empty)" : "scan to resolve interior";
            var a = entity.Archetype;
            var model = ProjectModel(a);
            if (model.MissingEntry) return "Missing project YDD entry " + a.Hash.Hash + " (omitted) | " + Describe(model.File);
            if (model.File != null) return (model.Drawable == null ? "Unreadable drawable | " : "") + Describe(model.File);
            if (a == null || !cache.IsInited) return "unresolved model";
            var entry = a.DrawableDict.Hash == 0 ? null : cache.GetYddEntry(a.DrawableDict);
            entry = entry ?? cache.GetYdrEntry(a.Hash) ?? cache.GetYftEntry(a.Hash);
            return entry == null ? "unresolved model" : "game: " + entry.Path;
        }
        public static bool Standard(YbnFile file) => ZonePackageExporter.CollisionPrefix(Path.GetFileName(file.FilePath ?? file.Name ?? file.RpfFileEntry?.Name)) == "";
        public async Task<YbnFile> InteriorCollision(YmapEntityDef e, Func<uint,YbnFile> getGame, Action<string> progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            uint name = e._CEntityDef.archetypeName;
            if (interiorBounds.TryGetValue(name, out var cached)) return cached;
            var hashes = InteriorHashes(e).ToArray();
            var local = hashes.Select(h => Find(GameFileType.Ybn,h) as YbnFile).FirstOrDefault(f => f != null && Standard(f));
            if (local != null)
            {
                if (local.Bounds == null) throw new InvalidDataException("Unreadable MLO collision: " + Describe(local));
                return interiorBounds[name] = local;
            }
            foreach (var hash in hashes)
            {
                var result = await ZoneResourceLoader.LoadAsync(new[]{hash},getGame,h => "MLO " + e.Name + ".ybn",
                    (n,total,s) => progress?.Invoke(s),token);
                if (result.Files.TryGetValue(hash,out var file) && Standard(file))
                {
                    if (file.Bounds == null) throw new InvalidDataException("Unreadable MLO collision: " + Describe(file));
                    return interiorBounds[name] = file;
                }
            }
            return interiorBounds[name] = null;
        }
    }
}
