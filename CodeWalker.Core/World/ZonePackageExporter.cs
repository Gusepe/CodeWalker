using CodeWalker.GameFiles;
using SharpDX;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace CodeWalker.World
{
    /// <summary>Experimental static-world exporter. All edits are made on independent resource copies.</summary>
    public sealed class ZonePackageExporter
    {
        public sealed class Asset
        {
            public YmapEntityDef Entity;
            public Drawable Drawable;
            public FragDrawable FragmentDrawable;
            public List<Texture> Textures = new List<Texture>();
            public GameFile ModelFile;
            public HashSet<YtdFile> TextureFiles = new HashSet<YtdFile>();
            public YbnFile InteriorCollision;
            public bool ManuallyIncludedInterior;
            public bool PackageOriginal;
            public bool KeepHdWhole;
            public string OmissionReason;
        }
        public sealed class Request
        {
            public string Name, OutputDirectory, ImporterPath;
            public Vector3 Pivot;
            public Vector2[] Polygon;
            public float MinZ, MaxZ;
            public List<Asset> Assets = new List<Asset>();
            public List<YbnFile> Collisions = new List<YbnFile>();
            public List<YmapFile> Maps = new List<YmapFile>();
            public List<string> Warnings = new List<string>();
            public ZoneProjectSources Sources = new ZoneProjectSources(Array.Empty<GameFile>());
            public ZoneClipper LocalVolume() => new ZoneClipper(Polygon.Select(p => p - new Vector2(Pivot.X, Pivot.Y)), MinZ - Pivot.Z, MaxZ - Pivot.Z);
        }
        public sealed class Result
        {
            public string Directory, FinalizationNotice;
            public int Assets, ClippedHd, References, CollisionTriangles, OcclusionTriangles, OcclusionBoxes;
            public int Interiors, InteriorEmpties;
            public int CollisionPrimitives, CutCollisionPrimitives;
            // Retained for existing readers of the result and v4 manifest.
            public readonly int PropCollisionParts = 0;
            public List<string> Warnings = new List<string>();
        }

        private readonly Request request;
        private readonly Result result = new Result();
        private readonly ZoneClipper clipper;
        private readonly CancellationToken token;
        private readonly List<string> manifestAssets = new List<string>();
        private readonly List<(YmapEntityDef Entity, string Fields)> manifestReferences = new List<(YmapEntityDef, string)>();
        private readonly Dictionary<Archetype,int> archetypeIds = new Dictionary<Archetype,int>();
        private readonly Dictionary<YtypFile,Dictionary<uint,XElement>> sourceYtyps = new Dictionary<YtypFile,Dictionary<uint,XElement>>();
        private readonly XElement archetypeTable = new XElement("archetypes");
        private readonly List<string> interiors = new List<string>();
        private readonly Dictionary<YbnFile,string> interiorFiles = new Dictionary<YbnFile,string>();
        private readonly Dictionary<(DrawableBase, uint),string> originals = new Dictionary<(DrawableBase, uint),string>();
        private readonly Dictionary<int,HashSet<string>> lodSources = new Dictionary<int,HashSet<string>>();
        private readonly Dictionary<string,HashSet<string>> collisionSources = new Dictionary<string,HashSet<string>>();
        private readonly HashSet<string> occlusionSources = new HashSet<string>();
        private readonly Dictionary<string, List<Bounds>> collisionLayers = new Dictionary<string, List<Bounds>> {
            { "", new List<Bounds>() }, { "hi@", new List<Bounds>() }, { "ma@", new List<Bounds>() } };
        private string collisionPrefix = "";
        private List<Bounds> collisionChildren => collisionLayers[collisionPrefix];
        private readonly List<string> manifestCollisions = new List<string>();
        private readonly List<YmapOccludeModel> occluders = new List<YmapOccludeModel>();
        private readonly List<string> collisionReport = new List<string>();
        private readonly List<string> lodReport = new List<string>();
        private string stage;
        private string operation = "Starting zone export";

        public const int MaxPackageNameLength = 48;

        public static string GetPackageNameError(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Enter a package name, for example beach_house_01.";
            if (name.Length > MaxPackageNameLength)
                return $"Package name has {name.Length} characters. Shorten it to {MaxPackageNameLength} or fewer.";
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_') continue;
                if (c >= 'A' && c <= 'Z')
                    return $"Package name has uppercase '{c}' at position {i + 1}. Use '{char.ToLowerInvariant(c)}'.";
                if (char.IsWhiteSpace(c))
                    return $"Package name has whitespace at position {i + 1}. Use an underscore instead.";
                return $"Package name contains an unsupported character at position {i + 1}. Use aâ€“z, 0â€“9 or _.";
            }
            return null;
        }

        public ZonePackageExporter(Request request, CancellationToken token)
        {
            this.request = request; this.token = token;
            var nameError = GetPackageNameError(request.Name);
            if (nameError != null) throw new ArgumentException(nameError);
            clipper = request.LocalVolume();
            result.Warnings.AddRange(request.Warnings);
        }

        public Result Export(Action<string> progress = null)
        {
            string destination = Path.Combine(request.OutputDirectory, request.Name);
            if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("Choose a new package name: the output path already exists.");
            stage = Path.Combine(request.OutputDirectory, request.Name + ".partial-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(stage);
            result.Directory = stage;
            try
            {
                var map = NewMap(request.Name);
                var occlusionMap = NewMap(request.Name + "_occl");
                var types = new YtypFile { Name = request.Name + ".ytyp", NameHash = JenkHash.GenHash(request.Name) };
                types._CMapTypes.name = types.NameHash;
                var lods = new Dictionary<int, List<Drawable>>();
                var usedNames = new HashSet<uint>(request.Assets.Select(a => a.Entity._CEntityDef.archetypeName.Hash));
                int hdNumber = 0;
                var overrides = request.Sources.PlacementOverrides(request.Assets.Select(a => a.Entity));
                foreach (var asset in request.Assets)
                {
                    token.ThrowIfCancellationRequested();
                    var entity = asset.Entity;
                    if (overrides.ContainsKey(entity)) continue;
                    operation = "Processing " + entity.Name;
                    progress?.Invoke(operation);
                    if (asset.OmissionReason != null) { Warn(asset.OmissionReason); continue; }
                    if (entity.IsMlo)
                    {
                        if (asset.ManuallyIncludedInterior || clipper.Contains(entity.Position - request.Pivot)) WriteInterior(asset);
                        continue;
                    }
                    if (IsHd(entity))
                    {
                        var action = HdAction(asset, clipper, request.Pivot, request.Sources);
                        if (action == HdExport.Reference) { WriteReference(asset, map); continue; }
                        if (action == HdExport.Outside) continue;
                        if (action == HdExport.Unsupported)
                        { Warn(entity.Name + ": crosses the zone but has no supported static drawable to clip; HD visual omitted."); continue; }
                    }
                    if (asset.Drawable == null || asset.Drawable.Skeleton != null)
                    { Warn(entity.Name + ": fragment or skeletal drawable cannot be clipped; omitted."); continue; }
                    if (entity.Scale.X <= 0 || entity.Scale.Y <= 0 || entity.Scale.Z <= 0)
                    { Warn(entity.Name + ": non-positive scale not supported; omitted."); continue; }
                    if ((entity.Extensions?.Length ?? 0) > 0)
                        Warn(entity.Name + ": placement extensions omitted from the generated YMAP entity.");
                    if (!IsHd(entity) && (entity.Archetype is TimeArchetype || (entity.Archetype?.Extensions?.Length ?? 0) > 0))
                        Warn(entity.Name + ": the merged LOD uses its own static archetype.");
                    var draw = CloneDrawable(asset);
                    var transform = Matrix.Scaling(entity.Scale) * Matrix.RotationQuaternion(entity.Orientation) * Matrix.Translation(entity.Position - request.Pivot);
                    // Generated visual meshes are independent of the static world YBN layers.
                    draw.Bound = null;
                    ClipDrawable(draw, transform);
                    if (IsHd(entity))
                    {
                        if (draw.AllModels.Length == 0 && (draw.LightAttributes?.data_items?.Length ?? 0) == 0) continue;
                        string name;
                        do { name = request.Name + "_hd_" + (++hdNumber).ToString("D4", CultureInfo.InvariantCulture); }
                        while (!usedNames.Add(JenkHash.GenHash(name)));
                        WriteAsset(name, draw, map, types, entity._CEntityDef, "base", entity.Name, Sources(asset), asset.Drawable.Bound != null, entity);
                        result.ClippedHd++;
                        continue;
                    }
                    int level = (int)entity._CEntityDef.lodLevel;
                    var models = draw.DrawableModels.High ?? draw.DrawableModels.Med ?? draw.DrawableModels.Low ?? draw.DrawableModels.VLow ?? new DrawableModel[0];
                    int triangles = models.Sum(m => (m.Geometries ?? new DrawableGeometry[0]).Sum(g => (g.IndexBuffer?.Indices?.Length ?? 0) / 3));
                    lodReport.Add(entity._CEntityDef.lodLevel + " | " + entity.Ymap?.Name + " #" + entity.Index + " | " + entity.Name
                        + " | dictionary=" + entity.Archetype?.DrawableDict + " | " + triangles + " triangles after clipping");
                    if (draw.AllModels.Length == 0 && (draw.LightAttributes?.data_items?.Length ?? 0) == 0) continue;
                    if (!lods.TryGetValue(level, out var list)) lods[level] = list = new List<Drawable>();
                    list.Add(draw);
                    if (!lodSources.TryGetValue(level,out var origins)) lodSources[level] = origins = new HashSet<string>();
                    origins.UnionWith(Sources(asset));
                }
                foreach (var pair in lods.OrderBy(p => p.Key))
                {
                    token.ThrowIfCancellationRequested();
                    string suffix = pair.Key == 1 ? "lod" : "slod" + (pair.Key == 6 ? 4 : pair.Key - 1);
                    operation = "Merging " + request.Name + "_" + suffix;
                    var definition = new CEntityDef { lodLevel = (rage__eLodType)pair.Key, lodDist = pair.Key == 1 ? 700 : 2500, childLodDist = 350, scaleXY = 1, scaleZ = 1 };
                    WriteAsset(request.Name + "_" + suffix, Merge(pair.Value), map, types, definition, suffix, "merged and clipped", lodSources[pair.Key]);
                }
                BuildLodLinks(map);
                foreach (var ybn in request.Collisions)
                {
                    token.ThrowIfCancellationRequested(); operation = "Clipping collision " + ybn.Name; progress?.Invoke(operation);
                    if (ybn.Bounds == null && request.Sources.IsProject(ybn))
                        throw new InvalidDataException("Unreadable project collision: " + request.Sources.Describe(ybn));
                    collisionPrefix = CollisionPrefix(ybn.Name ?? ybn.RpfFileEntry?.Name);
                    int trianglesBefore = result.CollisionTriangles, nativeBefore = result.CollisionPrimitives;
                    ClipBounds(ybn.Bounds, Matrix.Translation(-request.Pivot), ybn.Name);
                    if (result.CollisionTriangles != trianglesBefore || result.CollisionPrimitives != nativeBefore)
                        AddCollisionSources(new[] { request.Sources.Describe(ybn) });
                    collisionReport.Add(ybn.Name + ": " + (result.CollisionTriangles - trianglesBefore) + " triangles, " + (result.CollisionPrimitives - nativeBefore) + " native primitives -> " + collisionPrefix + request.Name + ".ybn.");
                }
                collisionPrefix = "";
                foreach (var source in request.Maps)
                {
                    token.ThrowIfCancellationRequested();
                    operation = "Clipping occlusion from " + source.Name;
                    int before = result.OcclusionTriangles + result.OcclusionBoxes;
                    if ((source.LODLights?.LodLights?.Length ?? 0) > 0 || source.DistantLODLights != null)
                        Warn(source.Name + ": map LOD lights are not exported in v1 (drawable lights are retained).");
                    foreach (var box in source.BoxOccluders ?? new YmapBoxOccluder[0])
                        ExportBoxOccluder(box, occlusionMap);
                    foreach (var model in source.OccludeModels ?? new YmapOccludeModel[0])
                        ClipOcclusion((model.GetTriangleVertices() ?? new EditorVertex[0]).Select(v => v.Position), model._OccludeModel.flags, occlusionMap);
                    if (result.OcclusionTriangles + result.OcclusionBoxes != before) occlusionSources.Add(request.Sources.Describe(source));
                }
                occlusionMap.OccludeModels = occluders.ToArray();
                WriteMap(map, request.Name);
                WriteMap(occlusionMap, request.Name + "_occl");
                operation = "Writing " + request.Name + ".ytyp";
                var typeBytes = types.Save(); var verifyTypes = new YtypFile(); verifyTypes.Load(typeBytes);
                if ((verifyTypes.AllArchetypes?.Length ?? 0) != (types.AllArchetypes?.Length ?? 0)) throw new InvalidDataException("YTYP verification failed.");
                File.WriteAllBytes(Path.Combine(stage, request.Name + ".ytyp"), typeBytes);
                File.WriteAllText(Path.Combine(stage, request.Name + ".ytyp.xml"), MetaXml.GetXml(verifyTypes, out string typeXmlName));
                foreach (var layer in collisionLayers.Where(l => l.Value.Count > 0))
                {
                    string filename = layer.Key + request.Name + ".ybn";
                    operation = "Writing " + filename;
                    var root = new BoundComposite { Type = BoundsType.Composite, Children = new ResourcePointerArray64<Bounds> { data_items = layer.Value.ToArray() } };
                    foreach (var child in layer.Value) child.Parent = root;
                    var worldBoxes = layer.Value.Select(c => new BoundingBox(c.BoxMin, c.BoxMax).Transform(c.Transform)).ToArray();
                    root.BoxMin = worldBoxes.Select(b => b.Minimum).Aggregate(Vector3.Min);
                    root.BoxMax = worldBoxes.Select(b => b.Maximum).Aggregate(Vector3.Max);
                    root.BoxCenter = root.SphereCenter = (root.BoxMin + root.BoxMax) * 0.5f;
                    root.SphereRadius = (root.BoxMax - root.BoxCenter).Length();
                    root.UpdateChildrenFlags(); root.UpdateChildrenTransformations(); root.UpdateChildrenBounds(); root.BuildBVH();
                    var ybn = new YbnFile { Bounds = root };
                    var bytes = ybn.Save(); var check = new YbnFile(); check.Load(bytes);
                    if (!(check.Bounds is BoundComposite)) throw new InvalidDataException("YBN verification failed.");
                    int Count(Bounds b, bool triangles) => b is BoundComposite c ? (c.Children?.data_items ?? new Bounds[0]).Sum(child => Count(child, triangles))
                        : b is BoundGeometry g ? (g.Polygons ?? new BoundPolygon[0]).Count(p => (p is BoundPolygonTriangle) == triangles) : (triangles ? 0 : 1);
                    int triangleCount = Count(root, true), primitives = Count(root, false);
                    if (Count(check.Bounds, true) != triangleCount || Count(check.Bounds, false) != primitives)
                        throw new InvalidDataException("YBN verification failed: collision primitives or triangles were lost during serialization.");
                    VerifyCollisionCopy(root, check.Bounds);
                    File.WriteAllBytes(Path.Combine(stage, filename), bytes);
                    File.WriteAllText(Path.Combine(stage, filename + ".xml"), YbnXml.GetXml(ybn));
                    string role = layer.Key == "hi@" ? "high" : layer.Key == "ma@" ? "material" : "standard";
                    manifestCollisions.Add("{\"file\":" + Q(filename) + ",\"xml\":" + Q(filename + ".xml") + ",\"role\":" + Q(role)
                        + ",\"sources\":" + SourceArray(collisionSources[layer.Key]) + ",\"triangles\":" + triangleCount + ",\"native_primitives\":" + primitives + "}");
                    collisionReport.Add("Output " + filename + ": " + triangleCount + " triangles, " + primitives + " native primitives; local bounds " + V(root.BoxMin) + " .. " + V(root.BoxMax));
                }
                if (manifestCollisions.Count == 0) Warn("No collision geometry remains in the zone; no YBN was generated.");
                if (result.Assets == 0 && result.References == 0 && interiors.Count == 0 && occluders.Count == 0 && result.OcclusionBoxes == 0 && manifestCollisions.Count == 0)
                    throw new InvalidOperationException("The zone contains no exportable geometry. See the report in " + stage);
                operation = "Finalizing " + request.Name;
                if (!string.IsNullOrEmpty(request.ImporterPath))
                    File.Copy(request.ImporterPath, Path.Combine(stage, "import_zone_package.py"));
                WriteManifest();
                File.WriteAllText(Path.Combine(stage, "REPORT.txt"), Report());
                File.WriteAllText(Path.Combine(stage, "COLLISIONS.txt"), "Static world YBN contributions after clipping:\r\n" + string.Join("\r\n", collisionReport));
                File.WriteAllText(Path.Combine(stage, "LODS.txt"), "LOD contributions after clipping (levels from YMAP, not filename suffixes):\r\n" + string.Join("\r\n", lodReport));
                if (ZonePackageFinalizer.TryRename(stage, destination, token, progress)) result.Directory = destination;
                else
                {
                    result.FinalizationNotice = "Export finished, but Windows blocked the folder rename. Use this folder as the completed package despite its .partial suffix: " + stage
                        + "\nThe resource warnings in REPORT.txt still apply. No new export is required.";
                    File.WriteAllText(Path.Combine(stage, "FINALIZATION.txt"), result.FinalizationNotice);
                    progress?.Invoke(result.FinalizationNotice);
                }
                return result;
            }
            catch (Exception ex)
            {
                string report = Path.Combine(stage, "FAILED.txt");
                File.WriteAllText(report, "Operation: " + operation + Environment.NewLine + ex + Environment.NewLine + Report());
                if (ex is OperationCanceledException) throw;
                throw new InvalidOperationException(operation + "\n" + ex.Message + "\nDetails: " + report, ex);
            }
        }

        private void Warn(string message) { if (!result.Warnings.Contains(message)) result.Warnings.Add(message); }
        public static void VerifyCollisionCopy(Bounds expected, Bounds actual)
            => VerifyCollisionCopy(expected, actual, "root");

        private static void VerifyCollisionCopy(Bounds expected, Bounds actual, string path)
        {
            if (expected == null && actual == null) return;
            if (expected == null || actual == null || expected.Type != actual.Type) throw new InvalidDataException("YBN verification failed: bound type changed.");
            var axes = new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
            foreach (var axis in axes)
                if ((Vector3.TransformCoordinate(axis, expected.Transform) - Vector3.TransformCoordinate(axis, actual.Transform)).Length() > .0001f)
                    throw new InvalidDataException("YBN verification failed: collision placement changed.");
            if (expected is BoundComposite composite)
            {
                var a = composite.Children.data_items; var b = ((BoundComposite)actual).Children.data_items;
                if (a.Length != b.Length) throw new InvalidDataException("YBN verification failed: bound count changed.");
                for (int i = 0; i < a.Length; i++) VerifyCollisionCopy(a[i], b[i], path + "/" + i);
            }
            else if (expected is BoundGeometry geometry)
            {
                var other = (BoundGeometry)actual;
                if (geometry.Vertices.Length != other.Vertices.Length) throw new InvalidDataException("YBN verification failed: vertex count changed.");
                float tolerance = Math.Max(.0001f, other.Quantum.Length() * 2);
                for (int i = 0; i < geometry.Vertices.Length; i++)
                {
                    // A small primitive can still have a kilometre-scale world center.
                    // Adding that center in float before subtracting it introduces a
                    // false error larger than the actual 16-bit quantization error.
                    var v = geometry.Vertices[i]; var w = other.Vertices[i];
                    double dx = ((double)v.X - w.X) + ((double)geometry.CenterGeom.X - other.CenterGeom.X);
                    double dy = ((double)v.Y - w.Y) + ((double)geometry.CenterGeom.Y - other.CenterGeom.Y);
                    double dz = ((double)v.Z - w.Z) + ((double)geometry.CenterGeom.Z - other.CenterGeom.Z);
                    double error = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (double.IsNaN(error) || double.IsInfinity(error) || error > tolerance)
                        throw new InvalidDataException("YBN verification failed: collision vertices moved during quantization. Bound " + path
                            + ", vertex " + i + ", error=" + error.ToString("R", CultureInfo.InvariantCulture) + ", tolerance=" + F(tolerance)
                            + ", expected=" + V(geometry.Vertices[i]) + ", actual=" + V(other.Vertices[i])
                            + ", center=" + V(geometry.CenterGeom) + ", reloaded center=" + V(other.CenterGeom) + ", quantum=" + V(other.Quantum));
                }
            }
        }
        public static string CollisionPrefix(string name)
        {
            name = Path.GetFileName(name ?? "");
            return name.StartsWith("hi@", StringComparison.OrdinalIgnoreCase) ? "hi@" : name.StartsWith("ma@", StringComparison.OrdinalIgnoreCase) ? "ma@" : "";
        }
        public static bool IsHd(YmapEntityDef entity) => (int)entity._CEntityDef.lodLevel == 0 || (int)entity._CEntityDef.lodLevel == 5;
        public enum HdExport { Reference, Clip, Outside, Unsupported }
        // Same archetype-name rules as RageQuit's api_entities_auto_check.
        private static readonly string[] PropKeywords = { "prop_", "_prop", "csx_", "cs_x_", "v_res_", "v_club_", "v_corp_",
            "v_serv_", "v_ret_", "v_ind_", "v_ilev_", "v_med_" };
        public static bool IsProp(YmapEntityDef entity) =>
            PropKeywords.Any(word => entity.Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
        public static HdExport HdAction(Asset asset, ZoneClipper volume, Vector3 pivot) => HdAction(asset, volume, pivot, null);
        internal static HdExport HdAction(Asset asset, ZoneClipper volume, Vector3 pivot, ZoneProjectSources sources)
        {
            if (asset.KeepHdWhole && IsHd(asset.Entity)) return HdExport.Reference;
            var e = asset.Entity;
            var draw = asset.Drawable;
            var transform = Matrix.Scaling(e.Scale) * Matrix.RotationQuaternion(e.Orientation) * Matrix.Translation(e.Position - pivot);
            // Fragments may also have child drawables positioned by their archetype.
            var box = draw != null ? (sources?.VisualBounds(draw) ?? ZoneProjectSources.MeasureVisualBounds(draw)).Transform(transform)
                : new BoundingBox(e.BBMin - pivot, e.BBMax - pivot);
            if (draw == null && e.Archetype == null) return HdExport.Reference;
            var lights = draw?.LightAttributes?.data_items ?? new LightAttributes[0];
            var insideLights = lights.Count(l => volume.Contains(Vector3.TransformCoordinate(l.Position, transform)));
            if (volume.ContainsBox(box.Minimum, box.Maximum) && insideLights == lights.Length) return HdExport.Reference;
            if (!volume.OverlapsBox(box.Minimum, box.Maximum) && insideLights == 0) return HdExport.Outside;
            if (IsProp(e)) return HdExport.Reference;
            if (volume.IsConvex && insideLights == lights.Length && VisualFits(asset, transform, volume)) return HdExport.Reference;
            return draw != null && draw.Skeleton == null && draw.AllModels.All(m => m.HasSkin == 0) ? HdExport.Clip : HdExport.Unsupported;
        }

        // A rotated prop can fit by millimetres even when its world AABB crosses the boundary.
        // In a convex prism it suffices to test vertices of every visual LOD in its rest pose.
        private static bool VisualFits(Asset asset, Matrix placement, ZoneClipper volume)
        {
            var fragment = asset.FragmentDrawable?.OwnerFragment;
            var visual = (DrawableBase)asset.Drawable ?? asset.FragmentDrawable;
            if (visual?.AllModels == null || visual.AllModels.Length == 0) return false;
            var poses = fragment?.BoneTransforms?.Items;
            if (fragment != null)
            {
                var physics = fragment.PhysicsLODGroup;
                if (fragment.DrawableCloth != null || (fragment.DrawableArray?.data_items?.Length ?? 0) != 0 ||
                    (fragment.LightAttributes?.data_items?.Length ?? 0) != 0 ||
                    new[] { physics?.PhysicsLOD1, physics?.PhysicsLOD2, physics?.PhysicsLOD3 }
                        .SelectMany(l => l?.Children?.data_items ?? Array.Empty<FragPhysTypeChild>())
                        .Any(c => (c?.Drawable1?.AllModels?.Length ?? 0) > 0 || (c?.Drawable2?.AllModels?.Length ?? 0) > 0)) return false;
            }
            foreach (var model in visual.AllModels)
            {
                if (model.HasSkin != 0) return false;
                var transform = placement;
                if (visual.Skeleton != null)
                {
                    if (poses == null || model.BoneIndex >= poses.Length) return false;
                    transform = poses[model.BoneIndex].ToMatrix() * placement;
                }
                foreach (var geometry in model.Geometries)
                {
                    var data = geometry.VertexData;
                    if (data == null) return false;
                    for (int i = 0; i < data.VertexCount; i++)
                        if (!volume.Contains(Vector3.TransformCoordinate(data.GetVector3(i, 0), transform))) return false;
                }
            }
            return true;
        }
        private string Report() => "Experimental zone package v1.5.1\r\n" + result.Interiors + " MLO placements (" + result.InteriorEmpties + " without standard collision).\r\n" + result.ClippedHd + " clipped HD drawables, " + (result.Assets - result.ClippedHd) + " LOD drawables, " + result.References + " HD references, " + result.CollisionTriangles + " collision triangles, " + result.OcclusionBoxes + " native occlusion boxes, " + result.OcclusionTriangles + " occlusion triangles.\r\n"
            + "Static world YBNs: " + result.CollisionPrimitives + " native collision primitives retained, " + result.CutCollisionPrimitives + " primitives converted/clipped.\r\n" + string.Join("\r\n", result.Warnings);
        private static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        private static string Q(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";
        private static string V(Vector3 v) => "[" + F(v.X) + "," + F(v.Y) + "," + F(v.Z) + "]";
        private void WriteManifest()
        {
            if (archetypeIds.Count > 0) archetypeTable.Save(Path.Combine(stage, "archetypes.xml"));
            string json = "{\n\"schema\":\"ragequit.zone-package\",\"version\":4,\"name\":" + Q(request.Name)
                + ",\"status\":" + Q(result.Warnings.Count == 0 ? "complete" : "incomplete")
                + ",\"pivot_world\":" + V(request.Pivot) + ",\"min_z_world\":" + F(request.MinZ) + ",\"max_z_world\":" + F(request.MaxZ)
                + ",\"polygon_world\":[" + string.Join(",", request.Polygon.Select(p => "[" + F(p.X) + "," + F(p.Y) + "]")) + "]"
                + (archetypeIds.Count > 0 ? ",\"archetype_definitions\":\"archetypes.xml\"" : "")
                + ",\"assets\":[" + string.Join(",\n", manifestAssets) + "]"
                + ",\"references\":[" + string.Join(",\n", manifestReferences.Select(r =>
                    "{\"ymap_entity_index\":" + r.Entity.Index + "," + r.Fields + "}")) + "]"
                + ",\"interiors\":[" + string.Join(",\n", interiors) + "]"
                + ",\"occlusion_sources\":" + SourceArray(occlusionSources)
                + ",\"collision\":" + (collisionChildren.Count > 0 ? Q(request.Name + ".ybn") : "null")
                + ",\"collisions\":[" + string.Join(",", manifestCollisions) + "]"
                + ",\"collision_stats\":{\"triangles\":" + result.CollisionTriangles + ",\"native_primitives\":" + result.CollisionPrimitives + ",\"clipped_primitives\":" + result.CutCollisionPrimitives + ",\"prop_parts\":" + result.PropCollisionParts + "}"
                + ",\"entities\":" + Q(request.Name + ".ymap") + ",\"occlusion\":" + Q(request.Name + "_occl.ymap")
                + ",\"warnings\":[" + string.Join(",", result.Warnings.Select(Q)) + "]\n}";
            File.WriteAllText(Path.Combine(stage, "manifest.json"), json, new UTF8Encoding(false));
        }

        private IEnumerable<string> Sources(Asset a) => new GameFile[] { a.Entity.Ymap, a.Entity.Archetype?.Ytyp, a.ModelFile, a.InteriorCollision }
            .Concat(a.TextureFiles).Where(f => f != null).Select(request.Sources.Describe);
        private static string SourceArray(IEnumerable<string> sources) => "[" + string.Join(",",sources.Where(s=>s != null).Distinct().OrderBy(s=>s,StringComparer.Ordinal).Select(Q)) + "]";
        private void AddCollisionSources(IEnumerable<string> sources)
        {
            if (!collisionSources.TryGetValue(collisionPrefix,out var origins)) collisionSources[collisionPrefix] = origins = new HashSet<string>();
            origins.UnionWith(sources);
        }
        private string Placement(YmapEntityDef e)
        {
            var r = e.Orientation;
            return "\"position\":" + V(e.Position - request.Pivot) + ",\"rotation_xyzw\":[" + F(r.X) + "," + F(r.Y) + "," + F(r.Z) + "," + F(r.W) + "],\"scale\":" + V(e.Scale);
        }
        private void WriteInterior(Asset asset)
        {
            var file = asset.InteriorCollision;
            string binary = null;
            if (file != null)
            {
                if (!ZoneProjectSources.Standard(file) || file.Bounds == null) throw new InvalidDataException("Invalid standard MLO collision: " + file.Name);
                if (!interiorFiles.TryGetValue(file,out binary))
                {
                    binary = "zone_sources/interior_" + (interiorFiles.Count + 1) + ".ybn";
                    var path = Path.Combine(stage,binary);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string xml = YbnXml.GetXml(file);
                    var bytes = XmlYbn.GetYbn(xml).Save();
                    var check = new YbnFile(); check.Load(bytes);
                    if (check.Bounds == null) throw new InvalidDataException("MLO YBN verification failed.");
                    File.WriteAllBytes(path,bytes); File.WriteAllText(path + ".xml",xml);
                    interiorFiles.Add(file,binary);
                }
            }
            else result.InteriorEmpties++;
            interiors.Add("{\"archetype\":" + Q(asset.Entity.Name) + "," + Placement(asset.Entity) + ",\"sources\":" + SourceArray(Sources(asset))
                + ",\"selection\":" + Q(asset.ManuallyIncludedInterior ? "manual" : "zone")
                + ",\"collision_xml\":" + (binary == null ? "null" : Q(binary + ".xml")) + "}");
            result.Interiors++;
        }
        private string SaveOriginal(Asset asset)
        {
            var visual = (DrawableBase)asset.Drawable ?? asset.FragmentDrawable;
            if (visual == null) throw new InvalidDataException("Missing original from project: " + asset.Entity.Name);
            var key = (visual, asset.Entity.Archetype.TextureDict.Hash);
            if (originals.TryGetValue(key,out var xmlFile)) return xmlFile;
            string modelName = asset.Entity.Archetype.AssetName;
            if (string.IsNullOrEmpty(modelName) || modelName == "0") modelName = asset.Entity.Name;
            if (modelName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || modelName == "." || modelName == "..")
                throw new InvalidDataException("Invalid project model name: " + modelName);
            string relative = "zone_sources/model_" + (originals.Count + 1) + "/" + modelName;
            string textureFolder = Path.Combine(stage,relative); Directory.CreateDirectory(textureFolder);
            string file; string xml; byte[] bytes;
            if (asset.Drawable != null)
            {
                var copy = new YdrFile { Drawable = CloneDrawable(asset, textureFolder) };
                file = relative + ".ydr"; xml = YdrXml.GetXml(copy,textureFolder); bytes = copy.Save();
            }
            else
            {
                var original = asset.ModelFile as YftFile ?? asset.FragmentDrawable.OwnerFragment?.Yft;
                if (original == null) throw new InvalidDataException("Project fragment is unavailable: " + modelName);
                var copy = XmlYft.GetYft(YftXml.GetXml(original,textureFolder),textureFolder);
                if (copy.Fragment.Drawable.ShaderGroup != null)
                    copy.Fragment.Drawable.ShaderGroup.TextureDictionary = TextureDictionary(asset,copy.Fragment.Drawable);
                file = relative + ".yft"; xml = YftXml.GetXml(copy,textureFolder);
                bytes = XmlYft.GetYft(xml,textureFolder).Save();
            }
            File.WriteAllText(Path.Combine(stage,file + ".xml"),xml); File.WriteAllBytes(Path.Combine(stage,file),bytes);
            return originals[key] = file + ".xml";
        }
        private string ArchetypeField(Archetype arch)
        {
            if (arch?.Ytyp == null || arch is MloArchetype) return "";
            if (!archetypeIds.TryGetValue(arch, out int id))
            {
                var file = arch.Ytyp;
                XElement item;
                if (file.Meta != null && !file.HasChanged)
                {
                    if (!sourceYtyps.TryGetValue(file, out var definitions))
                    {
                        var root = XDocument.Parse(MetaXml.GetXml(file, out string filename)).Root;
                        definitions = root.Element("archetypes").Elements("Item").GroupBy(n => XmlMeta.GetHash((string)n.Element("name")).Hash)
                            .ToDictionary(g => g.Key, g => g.Last());
                        sourceYtyps.Add(file, definitions);
                    }
                    item = definitions[arch.BaseArchetypeDef.name];
                }
                else
                {
                    var builder = new MetaBuilder();
                    builder.EnsureBlock(arch.Type);
                    var definition = arch.BaseArchetypeDef;
                    definition.extensions = builder.AddWrapperArrayPtr(arch.Extensions);
                    builder.AddStructureInfo(MetaName.CBaseArchetypeDef);
                    builder.AddEnumInfo(MetaName.rage__fwArchetypeDef__eAssetType);
                    if (arch is TimeArchetype time)
                    {
                        var timed = time.TimeArchetypeDef;
                        timed._BaseArchetypeDef = definition;
                        builder.AddStructureInfo(arch.Type);
                        builder.AddItem(arch.Type, timed);
                    }
                    else builder.AddItem(arch.Type, definition);
                    var node = XDocument.Parse(MetaXml.GetXml(builder.GetMeta())).Root;
                    item = new XElement("Item", new XAttribute("type", arch.Type), node.Elements());
                }
                id = archetypeIds.Count;
                archetypeIds.Add(arch, id);
                archetypeTable.Add(new XElement("definition", new XAttribute("source", request.Sources.Describe(file)), item));
            }
            return ",\"archetype_def\":" + id;
        }

        private void WriteReference(Asset asset, YmapFile map)
        {
            var source = asset.Entity;
            var def = source._CEntityDef;
            def.position = source.Position - request.Pivot;
            def.parentIndex = -1; def.numChildren = 0; def.extensions = new Array_StructurePointer();
            var entity = new YmapEntityDef(map, 0, ref def) { Extensions = source.Extensions?.ToArray() };
            entity.SetArchetype(source.Archetype);
            map.AddEntity(entity);
            bool fragment = asset.ModelFile != null ? asset.ModelFile is YftFile :
                source.Archetype?.BaseArchetypeDef.assetType == rage__fwArchetypeDef__eAssetType.ASSET_TYPE_FRAGMENT;
            // BuildLodLinks assigns the final package index after all references are added.
            manifestReferences.Add((entity, "\"archetype\":" + Q(source.Name) + ",\"archetype_hash\":" + source._CEntityDef.archetypeName.Hash
                + ",\"asset_name\":" + Q(source.Archetype?.AssetName ?? source.Name)
                + ",\"asset_type\":" + Q(fragment ? "fragment" : "drawable")
                + ArchetypeField(source.Archetype)
                + ",\"entity_placement\":" + EntityPlacement(source._CEntityDef)
                + "," + Placement(source) + ",\"sources\":" + SourceArray(Sources(asset)) + ",\"model_source\":" + Q(request.Sources.Describe(asset.ModelFile))
                + (asset.PackageOriginal ? ",\"package_xml\":" + Q(SaveOriginal(asset)) : "") + ",\"role\":\"base\""));
            result.References++;
        }

        private static string PlacementExtensions(YmapEntityDef source)
        {
            if ((source.Extensions?.Length ?? 0) == 0) return "";
            var builder = new MetaBuilder();
            builder.EnsureBlock(MetaName.CEntityDef);
            var definition = source._CEntityDef;
            definition.extensions = builder.AddWrapperArrayPtr(source.Extensions);
            builder.AddStructureInfo(MetaName.CEntityDef);
            builder.AddItem(MetaName.CEntityDef, definition);
            var extensions = XDocument.Parse(MetaXml.GetXml(builder.GetMeta())).Root.Element("extensions");
            return ",\"entity_extensions_xml\":" + Q(extensions.ToString(SaveOptions.DisableFormatting));
        }

        private static string EntityPlacement(CEntityDef e) =>
            "{\"flags\":" + e.flags + ",\"guid\":" + Q(e.guid.ToString(CultureInfo.InvariantCulture))
            + ",\"parentIndex\":" + e.parentIndex + ",\"numChildren\":" + e.numChildren
            + ",\"lodDist\":" + F(e.lodDist) + ",\"childLodDist\":" + F(e.childLodDist)
            + ",\"lodLevel\":" + Q(e.lodLevel.ToString()) + ",\"priorityLevel\":" + Q(e.priorityLevel.ToString())
            + ",\"ambientOcclusionMultiplier\":" + e.ambientOcclusionMultiplier
            + ",\"artificialAmbientOcclusion\":" + e.artificialAmbientOcclusion + ",\"tintValue\":" + e.tintValue + "}";

        private static TextureDictionary TextureDictionary(Asset asset, DrawableBase drawable)
        {
            var textures = asset.Textures.Concat(drawable.ShaderGroup?.TextureDictionary?.Textures?.data_items ?? new Texture[0])
                .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).ToList();
            var dict = new TextureDictionary(); dict.BuildFromTextureList(textures); return dict;
        }
        private Drawable CloneDrawable(Asset asset, string folder = null)
        {
            // XML roundtrip deep-copies geometry, lights, bounds and shader data, including DDS payloads.
            var temporary = (Drawable)asset.Drawable.ShallowCopy();
            temporary.ShaderGroup = new ShaderGroup { Shaders = asset.Drawable.ShaderGroup?.Shaders, TextureDictionary = TextureDictionary(asset,asset.Drawable) };
            folder = folder ?? Path.Combine(stage, "textures"); Directory.CreateDirectory(folder);
            return XmlYdr.GetYdr(YdrXml.GetXml(new YdrFile { Drawable = temporary }, folder), folder).Drawable;
        }

        private void ClipDrawable(Drawable draw, Matrix transform)
        {
            var normalMatrix = Matrix.Transpose(Matrix.Invert(transform));
            DrawableModel[] ClipModels(DrawableModel[] models)
            {
                var output = new List<DrawableModel>();
                foreach (var model in models ?? new DrawableModel[0])
                {
                    if (model.HasSkin != 0) throw new NotSupportedException("Skinned geometry cannot be clipped by the static exporter.");
                    var geometries = new List<DrawableGeometry>();
                    foreach (var geom in model.Geometries ?? new DrawableGeometry[0])
                    {
                        token.ThrowIfCancellationRequested();
                        var data = geom.VertexData;
                        if (data == null || geom.IndexBuffer?.Indices == null) continue;
                        var offsets = new Dictionary<int, int>(); int width = 0;
                        for (int c = 0; c < 16; c++) if ((data.Info.Flags & (1u << c)) != 0)
                        { offsets[c] = width; width += VertexComponentTypes.GetComponentCount(data.Info.GetComponentType(c)); }
                        if (!offsets.ContainsKey(0)) throw new InvalidDataException("Vertex declaration has no position.");
                        var vertices = new ZoneClipper.Vertex[data.VertexCount];
                        for (int i = 0; i < vertices.Length; i++)
                        {
                            var values = new List<float>();
                            foreach (int c in offsets.Keys.OrderBy(c => c)) values.AddRange(data.GetString(i, c, " ").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, CultureInfo.InvariantCulture)));
                            var attr = values.ToArray();
                            Vector3 Read(int o) => new Vector3(attr[o], attr[o + 1], attr[o + 2]);
                            void Write(int o, Vector3 p) { attr[o] = p.X; attr[o + 1] = p.Y; attr[o + 2] = p.Z; }
                            var position = Vector3.TransformCoordinate(Read(offsets[0]), transform); Write(offsets[0], position);
                            if (offsets.TryGetValue(3, out int normal)) Write(normal, Vector3.Normalize(Vector3.TransformNormal(Read(normal), normalMatrix)));
                            if (offsets.TryGetValue(14, out int tangent)) Write(tangent, Vector3.Normalize(Vector3.TransformNormal(Read(tangent), transform)));
                            vertices[i] = new ZoneClipper.Vertex(position, attr);
                        }
                        var clipped = new List<ZoneClipper.Vertex>();
                        var cutter = new ZoneClipper.MeshCutter(clipper);
                        var indexByVertex = new Dictionary<ZoneClipper.Vertex, ushort>();
                        var outputIndices = new List<ushort>();
                        void Flush()
                        {
                            if (clipped.Count == 0) return;
                            var vd = new VertexData { Info = data.Info, VertexStride = data.Info.Stride, VertexType = data.VertexType }; vd.AllocateData(clipped.Count);
                            for (int i = 0; i < clipped.Count; i++)
                            {
                                var attr = clipped[i].Attributes;
                                foreach (var pair in offsets)
                                {
                                    var type = data.Info.GetComponentType(pair.Key);
                                    int count = VertexComponentTypes.GetComponentCount(type), offset = pair.Value;
                                    if ((pair.Key == 3 || pair.Key == 14) && count >= 3)
                                    {
                                        var n = new Vector3(attr[offset], attr[offset + 1], attr[offset + 2]);
                                        if (n.LengthSquared() > 1e-12f) { n.Normalize(); attr[offset] = n.X; attr[offset + 1] = n.Y; attr[offset + 2] = n.Z; }
                                    }
                                    var strings = new string[count];
                                    for (int j = 0; j < count; j++) strings[j] = type == VertexComponentType.Colour || type == VertexComponentType.UByte4
                                        ? Math.Max(0, Math.Min(255, (int)Math.Round(attr[offset + j]))).ToString(CultureInfo.InvariantCulture) : F(attr[offset + j]);
                                    int start = 0; vd.SetString(i, pair.Key, strings, ref start);
                                }
                            }
                            var min = clipped.Select(v => v.Position).Aggregate(Vector3.Min); var max = clipped.Select(v => v.Position).Aggregate(Vector3.Max);
                            geometries.Add(new DrawableGeometry { ShaderID = geom.ShaderID, VertexData = vd,
                                VertexBuffer = new VertexBuffer { Info = data.Info, Data1 = vd, Data2 = vd, VertexStride = data.Info.Stride, VertexCount = (uint)clipped.Count },
                                IndexBuffer = new IndexBuffer { Indices = outputIndices.ToArray(), IndicesCount = (uint)outputIndices.Count },
                                AABB = new AABB_s { Min = new Vector4(min, 0), Max = new Vector4(max, 0) } });
                            clipped.Clear();
                            indexByVertex.Clear();
                            outputIndices.Clear();
                        }
                        var indices = geom.IndexBuffer.Indices;
                        for (int i = 0; i + 2 < indices.Length; i += 3)
                        {
                            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                            foreach (var triangle in cutter.Clip(vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]]))
                            {
                                if (outputIndices.Count + 3 > 60000) Flush();
                                foreach (var vertex in triangle)
                                {
                                    if (!indexByVertex.TryGetValue(vertex, out var index))
                                    {
                                        index = (ushort)clipped.Count;
                                        indexByVertex.Add(vertex, index);
                                        clipped.Add(vertex);
                                    }
                                    outputIndices.Add(index);
                                }
                            }
                        }
                        Flush();
                    }
                    if (geometries.Count == 0) continue;
                    model.Geometries = geometries.ToArray();
                    RebuildModel(model); output.Add(model);
                }
                return output.Count == 0 ? null : output.ToArray();
            }
            draw.DrawableModels.High = ClipModels(draw.DrawableModels.High);
            draw.DrawableModels.Med = ClipModels(draw.DrawableModels.Med);
            draw.DrawableModels.Low = ClipModels(draw.DrawableModels.Low);
            draw.DrawableModels.VLow = ClipModels(draw.DrawableModels.VLow);
            draw.DrawableModels.Extra = ClipModels(draw.DrawableModels.Extra);
            var lights = new List<LightAttributes>();
            foreach (var light in draw.LightAttributes?.data_items ?? new LightAttributes[0])
            {
                light.Position = Vector3.TransformCoordinate(light.Position, transform);
                if (!clipper.Contains(light.Position)) continue;
                light.Direction = Vector3.TransformNormal(light.Direction, transform);
                light.Tangent = Vector3.TransformNormal(light.Tangent, transform);
                if (light.Direction.LengthSquared() > 0) light.Direction = Vector3.Normalize(light.Direction);
                if (light.Tangent.LengthSquared() > 0) light.Tangent = Vector3.Normalize(light.Tangent);
                if (light.CullingPlaneNormal.LengthSquared() > 0) Warn("Drawable light culling planes require review after recentering.");
                lights.Add(light);
            }
            draw.LightAttributes = new ResourceSimpleList64<LightAttributes> { data_items = lights.ToArray() };
            RefreshDrawable(draw);
        }

        private static void RebuildModel(DrawableModel model)
        {
            // ResourceBuilder reads BlockLength/GetParts BEFORE Write(), which is too late to fix these counts.
            // Clipping can remove geometries or split one geometry into several vertex-buffer chunks.
            int count = model.Geometries.Length;
            if (count > ushort.MaxValue) throw new InvalidDataException("Too many geometries in a clipped model.");
            model.GeometriesCount1 = model.GeometriesCount2 = model.GeometriesCount3 = (ushort)count;
            model.GeometryPointers = new ulong[count];
            var boxes = model.Geometries.Select(g => g.AABB).ToList();
            if (boxes.Count > 1) boxes.Insert(0, new AABB_s { Min = boxes.Select(b => b.Min).Aggregate(Vector4.Min), Max = boxes.Select(b => b.Max).Aggregate(Vector4.Max) });
            model.BoundsData = boxes.ToArray(); model.ShaderMapping = model.Geometries.Select(g => g.ShaderID).ToArray();
        }
        private static void RefreshDrawable(Drawable d)
        {
            d.BuildAllModels(); d.BuildRenderMasks(); d.BuildVertexDecls(); d.AssignGeometryShaders(d.ShaderGroup);
            var boxes = d.AllModels.SelectMany(m => m.Geometries).Select(g => g.AABB).ToArray();
            d.BoundingBoxMin = boxes.Length > 0 ? boxes.Select(b => b.Min.XYZ()).Aggregate(Vector3.Min) : Vector3.Zero;
            d.BoundingBoxMax = boxes.Length > 0 ? boxes.Select(b => b.Max.XYZ()).Aggregate(Vector3.Max) : Vector3.Zero;
            d.BoundingCenter = (d.BoundingBoxMin + d.BoundingBoxMax) * 0.5f;
            d.BoundingSphereRadius = (d.BoundingBoxMax - d.BoundingCenter).Length();
        }
        private Drawable Merge(List<Drawable> draws)
        {
            var merged = draws[0]; var shaders = new List<ShaderFX>(); var models = new List<DrawableModel>(); var textures = new List<Texture>();
            var variants = new Dictionary<string, List<Texture>>(StringComparer.OrdinalIgnoreCase);
            var reservedHashes = new HashSet<uint>(draws.SelectMany(d =>
                (d.ShaderGroup.TextureDictionary?.Textures?.data_items ?? new Texture[0]).Cast<TextureBase>()
                .Concat(TextureParameters(d).Select(p => (TextureBase)p.Data))).Select(t => JenkHash.GenHash(t.Name.ToLowerInvariant())));
            var usedHashes = new HashSet<uint>();
            int rename = 0;
            foreach (var d in draws)
            {
                // Capture old bindings before renaming: XML loading can share the texture object
                // between the dictionary and several shader parameters.
                var bindings = TextureParameters(d).Select(p => new { Parameter = p, Name = ((TextureBase)p.Data).Name }).ToArray();
                var replacements = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
                foreach (var texture in d.ShaderGroup.TextureDictionary?.Textures?.data_items ?? new Texture[0])
                {
                    string originalName = texture.Name;
                    if (!variants.TryGetValue(originalName, out var sameName)) variants[originalName] = sameName = new List<Texture>();
                    var target = sameName.FirstOrDefault(t => SameTexture(t, texture));
                    if (target == null)
                    {
                        uint hash = JenkHash.GenHash(originalName.ToLowerInvariant());
                        if (sameName.Count > 0 || usedHashes.Contains(hash))
                        {
                            string unique;
                            do { unique = "rq_tex_" + (++rename).ToString("D4"); hash = JenkHash.GenHash(unique); }
                            while (!reservedHashes.Add(hash));
                            texture.Name = unique;
                        }
                        texture.NameHash = hash; usedHashes.Add(hash);
                        target = texture; sameName.Add(target); textures.Add(target);
                    }
                    replacements[originalName] = target;
                }
                foreach (var binding in bindings)
                    if (replacements.TryGetValue(binding.Name, out var replacement)) binding.Parameter.Data = replacement;
                int offset = shaders.Count;
                shaders.AddRange(d.ShaderGroup.Shaders?.data_items ?? new ShaderFX[0]);
                if (shaders.Count > ushort.MaxValue) throw new InvalidDataException("Too many shaders in merged LOD.");
                // Map LOD resources normally put their geometry in High; retain the best available internal level.
                foreach (var m in d.DrawableModels.High ?? d.DrawableModels.Med ?? d.DrawableModels.Low ?? d.DrawableModels.VLow ?? new DrawableModel[0])
                { foreach (var g in m.Geometries) g.ShaderID = (ushort)(g.ShaderID + offset); RebuildModel(m); models.Add(m); }
            }
            var dict = new TextureDictionary(); dict.BuildFromTextureList(textures);
            merged.ShaderGroup = new ShaderGroup { Shaders = new ResourcePointerArray64<ShaderFX> { data_items = shaders.ToArray() }, TextureDictionary = dict };
            merged.DrawableModels = new DrawableModelsBlock { High = models.ToArray() };
            merged.LightAttributes = new ResourceSimpleList64<LightAttributes> { data_items = draws.SelectMany(d => d.LightAttributes?.data_items ?? new LightAttributes[0]).ToArray() };
            RefreshDrawable(merged); return merged;
        }

        private static IEnumerable<ShaderParameter> TextureParameters(Drawable draw) =>
            (draw.ShaderGroup.Shaders?.data_items ?? new ShaderFX[0]).SelectMany(s => s.ParametersList?.Parameters ?? new ShaderParameter[0])
                .Where(p => p.DataType == 0 && p.Data is TextureBase);

        private static bool SameTexture(Texture a, Texture b) =>
            a.Width == b.Width && a.Height == b.Height && a.Depth == b.Depth && a.Levels == b.Levels && a.Stride == b.Stride
            && a.Format == b.Format && a.UsageData == b.UsageData && a.ExtraFlags == b.ExtraFlags
            && (a.Data?.FullData ?? new byte[0]).SequenceEqual(b.Data?.FullData ?? new byte[0]);

        private void WriteAsset(string name, Drawable draw, YmapFile map, YtypFile types, CEntityDef original, string role, string source, IEnumerable<string> origins, bool sourceBounds = false, YmapEntityDef sourceEntity = null)
        {
            operation = "Writing " + name + ".ydr (source: " + source + ")";
            token.ThrowIfCancellationRequested(); JenkIndex.Ensure(name); draw.Name = name;
            var file = new YdrFile { Drawable = draw }; var bytes = file.Save(); var verify = new YdrFile(); verify.Load(bytes);
            if (verify.Drawable == null) throw new InvalidDataException("Drawable roundtrip failed: " + name);
            var expected = draw.AllModels; var actual = verify.Drawable.AllModels;
            if (expected.Length != actual.Length) throw new InvalidDataException("YDR model count changed during serialization: " + name);
            for (int m = 0; m < expected.Length; m++)
            {
                var eg = expected[m].Geometries; var ag = actual[m].Geometries;
                if (eg.Length != ag.Length) throw new InvalidDataException("YDR geometry count changed during serialization: " + name);
                for (int g = 0; g < eg.Length; g++)
                    if (eg[g].VertexData.VertexCount != ag[g].VertexData.VertexCount || eg[g].IndexBuffer.Indices.Length != ag[g].IndexBuffer.Indices.Length || eg[g].ShaderID != ag[g].ShaderID)
                        throw new InvalidDataException("YDR geometry buffers changed during serialization: " + name);
            }
            File.WriteAllBytes(Path.Combine(stage, name + ".ydr"), bytes);
            string textures = Path.Combine(stage, name); Directory.CreateDirectory(textures);
            File.WriteAllText(Path.Combine(stage, name + ".ydr.xml"), YdrXml.GetXml(file, textures));
            var definition = new CBaseArchetypeDef { name = JenkHash.GenHash(name), assetName = JenkHash.GenHash(name),
                assetType = rage__fwArchetypeDef__eAssetType.ASSET_TYPE_DRAWABLE, bbMin = draw.BoundingBoxMin, bbMax = draw.BoundingBoxMax,
                bsCentre = draw.BoundingCenter, bsRadius = draw.BoundingSphereRadius, lodDist = Math.Max(200, original.lodDist), hdTextureDist = 15 };
            var archetype = new Archetype(); archetype.Init(types, ref definition); types.AddArchetype(archetype);
            var def = original; def.archetypeName = definition.name; def.position = Vector3.Zero; def.rotation = new Vector4(0, 0, 0, 1);
            def.scaleXY = def.scaleZ = 1; def.parentIndex = -1; def.numChildren = 0; def.extensions = new Array_StructurePointer(); def.flags &= ~8u;
            var ent = new YmapEntityDef(map, 0, ref def); ent.SetArchetype(archetype); map.AddEntity(ent);
            manifestAssets.Add("{\"file\":" + Q(name + ".ydr") + ",\"xml\":" + Q(name + ".ydr.xml") + ",\"role\":" + Q(role) + ",\"source\":" + Q(source)
                + (sourceEntity != null ? ArchetypeField(sourceEntity.Archetype) + ",\"entity_placement\":" + EntityPlacement(sourceEntity._CEntityDef) + PlacementExtensions(sourceEntity) + ",\"source_placement\":{" + Placement(sourceEntity) + "}" : "") + ",\"sources\":" + SourceArray(origins) + (sourceBounds ? ",\"source_bounds\":true" : "") + "}"); result.Assets++;
        }

        private static YmapFile NewMap(string name)
        { JenkIndex.Ensure(name); var m = new YmapFile { Name = name + ".ymap", Loaded = true }; m._CMapData.name = JenkHash.GenHash(name); return m; }
        private void WriteMap(YmapFile map, string name)
        {
            operation = "Writing " + name + ".ymap";
            map.CalcFlags(); map.CalcExtents();
            if ((map.AllEntities?.Length ?? 0) == 0 && (map.OccludeModels?.Length ?? 0) == 0 && (map.BoxOccluders?.Length ?? 0) == 0)
            { map._CMapData.entitiesExtentsMin = map._CMapData.entitiesExtentsMax = Vector3.Zero; map._CMapData.streamingExtentsMin = map._CMapData.streamingExtentsMax = Vector3.Zero; }
            var bytes = map.Save(); var verify = new YmapFile(); verify.Load(bytes);
            if ((verify.AllEntities?.Length ?? 0) != (map.AllEntities?.Length ?? 0) || (verify.OccludeModels?.Length ?? 0) != (map.OccludeModels?.Length ?? 0)
                || (verify.BoxOccluders?.Length ?? 0) != (map.BoxOccluders?.Length ?? 0))
                throw new InvalidDataException("YMAP verification failed: " + name);
            File.WriteAllBytes(Path.Combine(stage, name + ".ymap"), bytes);
            File.WriteAllText(Path.Combine(stage, name + ".ymap.xml"), MetaXml.GetXml(verify, out string xmlName));
        }
        private static void BuildLodLinks(YmapFile map)
        {
            var entities = (map.AllEntities ?? new YmapEntityDef[0]).OrderByDescending(e => (int)e._CEntityDef.lodLevel == 5 ? 0 : (int)e._CEntityDef.lodLevel).ToArray();
            map.AllEntities = entities;
            for (int i = 0; i < entities.Length; i++)
            {
                var e = entities[i]; e.Index = i; int level = (int)e._CEntityDef.lodLevel; if (level == 5) level = 0;
                int parent = -1;
                for (int j = i - 1; j >= 0; j--) { int l = (int)entities[j]._CEntityDef.lodLevel; if (l != 5 && l > level) { parent = j; break; } }
                e._CEntityDef.parentIndex = parent; e._CEntityDef.flags &= ~8u;
                if (parent >= 0) { entities[parent]._CEntityDef.numChildren++; e.Parent = entities[parent]; }
            }
            map.RootEntities = entities.Where(e => e.Parent == null).ToArray();
        }

        private static void CopyCollisionMetadata(Bounds output, Bounds original)
        {
            output.CopyFrom(original);
            output.CompositeFlags1 = original.CompositeFlags1; output.CompositeFlags2 = original.CompositeFlags2;
        }

        // BoundBVH's base GetReferences rebuilds from polygon.BoxMin/Max, which use
        // GetVertexPos and thus Transform. Build these local boxes before restoring placement.
        private sealed class NativePrimitiveGeometry : BoundBVH
        {
            public override IResourceBlock[] GetReferences()
            {
                var transform = Transform; Transform = Matrix.Identity;
                try { return base.GetReferences(); }
                finally { Transform = transform; }
            }
        }

        private void PreservePolygons(BoundGeometry geometry, List<BoundPolygon> polygons, Matrix transform)
        {
            // Split by material to stay below the byte-sized material table limit.
            foreach (var group in polygons.GroupBy(p => p.Material))
            {
                var originals = group.ToArray();
                for (int start = 0; start < originals.Length; start += 6000)
                {
                    var selected = originals.Skip(start).Take(6000).ToArray();
                    var indices = selected.SelectMany(p => p.VertexIndices).Distinct().ToArray();
                    var remap = indices.Select((id, i) => new { id, i }).ToDictionary(p => p.id, p => p.i);
                    var output = new NativePrimitiveGeometry { Type = BoundsType.GeometryBVH };
                    CopyCollisionMetadata(output, geometry);
                    var positions = indices.Select(geometry.GetVertex).ToArray();
                    // Quantization is signed 16-bit, relative to CenterGeom. A subset's
                    // extent no longer covers offsets from the original district center.
                    var center = (positions.Aggregate(Vector3.Min) + positions.Aggregate(Vector3.Max)) * .5f;
                    output.CenterGeom = geometry.CenterGeom + center;
                    output.Vertices = positions.Select(p => p - center).ToArray();
                    output.VertexColours = geometry.VertexColours == null ? null : indices.Select(geometry.GetVertexColour).ToArray();
                    output.MaterialColours = geometry.MaterialColours?.ToArray();
                    var copies = new List<BoundPolygon>();
                    foreach (var polygon in selected)
                    {
                        BoundPolygon copy = polygon is BoundPolygonSphere ? (BoundPolygon)new BoundPolygonSphere() : polygon is BoundPolygonCapsule ? new BoundPolygonCapsule()
                            : polygon is BoundPolygonCylinder ? (BoundPolygon)new BoundPolygonCylinder() : new BoundPolygonBox();
                        using (var stream = new MemoryStream())
                        { using (var writer = new BinaryWriter(stream, Encoding.UTF8, true)) polygon.Write(writer); copy.Read(stream.ToArray(), 0); }
                        copy.VertexIndices = polygon.VertexIndices.Select(i => remap[i]).ToArray();
                        copy.Owner = output; copy.Index = copies.Count; copy.Material = polygon.Material;
                        copies.Add(copy);
                    }
                    output.Polygons = copies.ToArray(); output.BuildMaterials(); output.BuildBVH(false); output.CalculateQuantum();
                    output.Transform = transform; output.TransformInv = Matrix.Invert(transform);
                    collisionChildren.Add(output); result.CollisionPrimitives += copies.Count;
                }
            }
        }

        private void ClipBounds(Bounds bounds, Matrix parent, string source)
        {
            if (bounds == null) return;
            var transform = bounds.Transform * parent;
            if (bounds is BoundComposite composite)
            { foreach (var child in composite.Children?.data_items ?? new Bounds[0]) ClipBounds(child, transform, source); return; }
            var geometry = bounds as BoundGeometry;
            var shape = geometry == null ? ZoneCollisionGeometry.FromBound(bounds) : null;
            if (geometry == null && shape == null) { Warn(source + ": collision type " + bounds.Type + " is not supported."); return; }
            if (shape != null)
            {
                if (shape.IsOutside(clipper, transform)) return;
                if (shape.IsInside(clipper, transform))
                {
                    var copy = XmlYbn.GetYbn(YbnXml.GetXml(new YbnFile { Bounds = bounds })).Bounds;
                    CopyCollisionMetadata(copy, bounds);
                    copy.Transform = transform; copy.TransformInv = Matrix.Invert(transform);
                    collisionChildren.Add(copy); result.CollisionPrimitives++; return;
                }
            }
            var verts = new List<Vector3>(); var materials = new List<BoundMaterial_s>();
            void Flush()
            {
                if (verts.Count == 0) return;
                // A separate bound per material avoids overflowing the byte material-index table.
                foreach (var group in Enumerable.Range(0, materials.Count).GroupBy(i => materials[i]))
                {
                    var positions = group.SelectMany(i => verts.Skip(i * 3).Take(3)).ToArray();
                    var center = (positions.Aggregate(Vector3.Min) + positions.Aggregate(Vector3.Max)) * 0.5f;
                    var output = new BoundBVH { Type = BoundsType.GeometryBVH, CenterGeom = center, Vertices = positions.Select(p => p - center).ToArray() };
                    CopyCollisionMetadata(output, bounds);
                    output.MaterialColours = geometry?.MaterialColours?.ToArray();
                    var polys = new List<BoundPolygon>();
                    for (int i = 0; i < positions.Length; i += 3) polys.Add(new BoundPolygonTriangle { Type = BoundPolygonType.Triangle, Owner = output, Index = i / 3,
                        triIndex1 = (ushort)i, triIndex2 = (ushort)(i + 1), triIndex3 = (ushort)(i + 2), Material = group.Key, edgeIndex1 = 65535, edgeIndex2 = 65535, edgeIndex3 = 65535 });
                    output.Polygons = polys.ToArray(); output.CalculateMinMax(); output.BuildMaterials(); output.UpdateEdgeIndices(); output.UpdateTriangleAreas();
                    output.CalculateVertsShrunk(); output.CalculateQuantum(); output.BuildBVH(false);
                    collisionChildren.Add(output); result.CollisionTriangles += polys.Count;
                }
                verts.Clear(); materials.Clear();
            }
            void Emit(Vector3[] triangle, BoundMaterial_s material)
            { if (verts.Count + 3 > 30000) Flush(); verts.AddRange(triangle); materials.Add(material); }
            void CutPrimitive(ZoneCollisionGeometry.Shape primitive, BoundMaterial_s material)
            {
                int before = result.CollisionTriangles + materials.Count;
                foreach (var triangle in ZoneCollisionGeometry.Cut(primitive, transform, clipper)) { token.ThrowIfCancellationRequested(); Emit(triangle, material); }
                if (result.CollisionTriangles + materials.Count > before) result.CutCollisionPrimitives++;
            }
            if (shape != null)
            {
                var material = new BoundMaterial_s { Type = bounds.MaterialIndex, MaterialColorIndex = bounds.MaterialColorIndex, ProceduralId = bounds.ProceduralId,
                    RoomId = bounds.RoomId, PedDensity = bounds.PedDensity, Flags = (EBoundMaterialFlags)bounds.PolyFlags };
                CutPrimitive(shape, material); Flush(); return;
            }
            var preserved = new List<BoundPolygon>();
            foreach (var polygon in geometry.Polygons ?? new BoundPolygon[0])
            {
                token.ThrowIfCancellationRequested();
                if (!(polygon is BoundPolygonTriangle triangle))
                {
                    var primitive = ZoneCollisionGeometry.FromPolygon(geometry, polygon);
                    if (primitive == null) { Warn(source + ": collision polygon type " + polygon.Type + " is not supported."); continue; }
                    if (primitive.IsOutside(clipper, transform)) continue;
                    if (primitive.IsInside(clipper, transform)) preserved.Add(polygon);
                    else CutPrimitive(primitive, polygon.Material);
                    continue;
                }
                Vector3 P(int i) => Vector3.TransformCoordinate(geometry.GetVertex(i) + geometry.CenterGeom, transform);
                var a = P(triangle.vertIndex1); var b = P(triangle.vertIndex2); var c = P(triangle.vertIndex3);
                foreach (var t in clipper.Clip(new ZoneClipper.Vertex(a), new ZoneClipper.Vertex(b), new ZoneClipper.Vertex(c)))
                {
                    var positions = t.Select(v => v.Position).ToArray();
                    if (transform.Determinant() < 0) { var swap = positions[1]; positions[1] = positions[2]; positions[2] = swap; }
                    Emit(positions, polygon.Material);
                }
            }
            Flush();
            PreservePolygons(geometry, preserved, transform);
        }

        private void ExportBoxOccluder(YmapBoxOccluder box, YmapFile map)
        {
            var points = box.GetTriangleVertices().Select(v => v.Position).ToArray();
            var center = box.Position - request.Pivot;
            bool Encodable(float value) => value * 4 == Math.Round(value * 4) &&
                value * 4 >= short.MinValue && value * 4 <= short.MaxValue;
            if (Encodable(center.X) && Encodable(center.Y) && Encodable(center.Z) &&
                Encodable(box.Size.X) && Encodable(box.Size.Y) && Encodable(box.Size.Z) &&
                BoxFitsVolume(points))
            {
                var local = new YmapBoxOccluder(map, box.Box) { Position = center, Orientation = box.Orientation };
                local.SetSize(box.Size);
                map.AddBoxOccluder(local);
                result.OcclusionBoxes++;
                return;
            }
            // A partial box or a center off the local quarter-metre grid needs full vertex precision.
            ClipOcclusion(points, 0, map);
        }

        private bool BoxFitsVolume(Vector3[] world)
        {
            var points = world.Select(p => p - request.Pivot).ToArray();
            if (!points.All(clipper.Contains)) return false;
            if (clipper.IsConvex) return true;
            // In a concave zone a notch can run between two inside corners.
            var cutter = new ZoneClipper.MeshCutter(clipper);
            for (int i = 0; i < points.Length; i += 3)
            {
                var a = points[i]; var b = points[i + 1]; var c = points[i + 2];
                var area = Vector3.Cross(b - a, c - a).Length();
                if (area == 0) continue;
                var kept = cutter.Clip(new ZoneClipper.Vertex(a), new ZoneClipper.Vertex(b), new ZoneClipper.Vertex(c))
                    .Sum(tri => Vector3.Cross(tri[1].Position - tri[0].Position, tri[2].Position - tri[0].Position).Length());
                if (Math.Abs(kept - area) > area * 1e-6) return false;
            }
            return true;
        }

        private void ClipOcclusion(IEnumerable<Vector3> source, uint flags, YmapFile map)
        {
            var points = source.ToArray(); var output = new List<Vector3>();
            void Flush()
            {
                if (output.Count == 0) return;
                var model = new YmapOccludeModel(map, new OccludeModel { flags = flags }) { Index = occluders.Count,
                    Vertices = output.ToArray(), Indices = Enumerable.Range(0, output.Count).Select(i => (byte)i).ToArray() };
                model.BuildTriangles(); model.BuildData(); occluders.Add(model); result.OcclusionTriangles += output.Count / 3; output.Clear();
            }
            for (int i = 0; i + 2 < points.Length; i += 3)
            {
                token.ThrowIfCancellationRequested();
                foreach (var triangle in clipper.Clip(new ZoneClipper.Vertex(points[i] - request.Pivot), new ZoneClipper.Vertex(points[i + 1] - request.Pivot), new ZoneClipper.Vertex(points[i + 2] - request.Pivot)))
                { if (output.Count + 3 > 255) Flush(); output.AddRange(triangle.Select(v => v.Position)); }
            }
            Flush();
        }
    }
}
