using CodeWalker.GameFiles;
using CodeWalker.World;
using SharpDX;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

static class ZoneProjectSourceTests
{
    public static void YddGap(string mapPath, string dictionaryPath, string modelName, string game, string output)
    {
        GTA5Keys.LoadFromPath(game);
        var cache = new GameFileCache(2L * 1024 * 1024 * 1024, 60, game, false, "", false, "");
        cache.Init(s => {}, Console.WriteLine);
        var map = new YmapFile { FilePath = mapPath, RpfFileEntry = new RpfResourceFileEntry { Name = Path.GetFileName(mapPath) } };
        map.Load(File.ReadAllBytes(mapPath));
        var dict = new YddFile { FilePath = dictionaryPath, RpfFileEntry = new RpfResourceFileEntry { Name = Path.GetFileName(dictionaryPath) } };
        dict.Load(File.ReadAllBytes(dictionaryPath));
        var sources = new ZoneProjectSources(new GameFile[] { map, dict });
        JenkIndex.Ensure(modelName);
        var missing = map.AllEntities.First(e => e._CEntityDef.archetypeName.Hash == JenkHash.GenHash(modelName));
        foreach (var e in map.AllEntities) e.SetArchetype(sources.Archetype(e._CEntityDef.archetypeName, cache));
        var sibling = map.AllEntities.First(e => sources.ProjectModel(e.Archetype).Drawable != null);
        var a = sources.ScanBounds(missing);
        var b = sources.ScanBounds(sibling);
        if (a.Minimum != missing.BBMin || a.Maximum != missing.BBMax || !sources.ProjectModel(missing.Archetype).MissingEntry)
            throw new Exception("Scan lost the YTYP extent or did not identify the missing member.");
        var min = Vector3.Min(a.Minimum, b.Minimum) - Vector3.One;
        var max = Vector3.Max(a.Maximum, b.Maximum) + Vector3.One;
        var request = new ZonePackageExporter.Request {
            Name = "project_ydd_gap", OutputDirectory = output, Sources = sources, Pivot = missing.Position,
            Polygon = new[] { new Vector2(min.X,min.Y), new Vector2(max.X,min.Y), new Vector2(max.X,max.Y), new Vector2(min.X,max.Y) },
            MinZ = min.Z, MaxZ = max.Z
        };
        using (var cancel = new CancellationTokenSource())
        {
            var worker = Task.Run(() => { while (!cancel.IsCancellationRequested) { cache.ContentThreadProc(); Thread.Sleep(1); } });
            try
            {
                foreach (var e in new[] { missing, sibling })
                    request.Assets.Add(ZoneResourceLoader.LoadAssetAsync(e, cache, request.LocalVolume(), request.Pivot,
                        request.Warnings, null, cancel.Token, sources).GetAwaiter().GetResult());
            }
            finally { cancel.Cancel(); worker.Wait(); }
        }
        if (request.Assets[0].OmissionReason == null || request.Assets[1].ModelFile != dict || request.Assets[1].Drawable == null)
            throw new Exception("Incorrect resolution of missing/present members.");
        var result = new ZonePackageExporter(request, CancellationToken.None).Export();
        if (result.Assets + result.References != 1 || !result.Warnings.Any(w => w.Contains(modelName) && w.Contains(dictionaryPath)))
            throw new Exception("Expected one surviving model and a sourced omission.");
        Console.WriteLine("PASS: " + modelName + " at " + missing.Position + " reported missing, sibling " + sibling.Name
            + " exported from " + dict.Name + ". Package: " + result.Directory);
    }
    // Integration test with a streamed MLO (one YMAP/YTYP/YBN), the installed game,
    // and an edited in-memory prop whose name also exists in vanilla.
    public static void Run(string stream, string game, string cubeXml, string output)
    {
        void Require(bool ok, string reason) { if (!ok) throw new Exception(reason); }
        GTA5Keys.LoadFromPath(game);
        var cache = new GameFileCache(2L * 1024 * 1024 * 1024, 60, game, false, "", false, "");
        cache.Init(s => {}, Console.WriteLine);
        T Read<T>(T file, string ext, Action<byte[]> load) where T : GameFile
        {
            string path = Directory.GetFiles(stream, "*." + ext).Single();
            string name = Path.GetFileName(path);
            JenkIndex.Ensure(Path.GetFileNameWithoutExtension(path));
            file.RpfFileEntry = new RpfResourceFileEntry { Name = name };
            file.FilePath = path;
            load(File.ReadAllBytes(path));
            return file;
        }
        var types = new YtypFile(); Read(types, "ytyp", types.Load);
        var map = new YmapFile(); Read(map, "ymap", map.Load);
        var standard = new YbnFile(); Read(standard, "ybn", standard.Load);
        var model = XmlYdr.GetYdr(File.ReadAllText(cubeXml), Path.Combine(Path.GetDirectoryName(cubeXml), "sollumz_cube"));
        const string prop = "prop_roadcone02a";
        string edits = Path.Combine(output, "in_memory_edits");
        model.FilePath = Path.Combine(edits, prop + ".ydr");
        model.Name = prop + ".ydr"; model.Loaded = true;
        var hi = new YbnFile { FilePath = Path.Combine(edits, "hi@missing_interior.ybn"), Bounds = standard.Bounds };
        var propHash = JenkHash.GenHash(prop);
        var vanilla = cache.GetArchetype(propHash);
        Require(cache.GetYdrEntry(propHash) != null && vanilla != null, "Test requires a vanilla HD asset of the same name");
        var projectTypes = new YtypFile { FilePath = Path.Combine(edits, "project_prop.ytyp") };
        var propDef = vanilla.BaseArchetypeDef;
        propDef.textureDictionary = JenkHash.GenHash("project_textures");
        var textures = new YtdFile { FilePath = Path.Combine(edits, "project_textures.ytd"), TextureDict = model.Drawable.ShaderGroup.TextureDictionary };
        model.Drawable.ShaderGroup.TextureDictionary = null;
        var archetype = new Archetype(); archetype.Init(projectTypes, ref propDef);
        projectTypes.AllArchetypes = new[] { archetype };
        var exterior = new YbnFile { Name = "hw1_23_0.ybn", FilePath = Path.Combine(edits, "hw1_23_0.ybn") };
        var sources = new ZoneProjectSources(new GameFile[] { map, types, model, standard, exterior, hi, projectTypes, textures });
        var mlo = map.AllEntities.First(e => e.IsMlo);
        mlo.SetArchetype(sources.Archetype(mlo._CEntityDef.archetypeName, cache));
        Require(mlo.Archetype?.Ytyp == types, "Streamed MLO definition lost");
        var noCancel = CancellationToken.None;
        Require(sources.InteriorCollision(mlo, h => throw new Exception("Read vanilla before the project"), null, noCancel).Result == standard, "Missing project standard YBN");
        Require(sources.DescribeVisual(mlo, cache) == "project: " + standard.FilePath, "Scan lost the MLO source");
        var pivot = mlo.Position - new Vector3(1, 2, 3);
        exterior.Bounds = new BoundBox { Type = BoundsType.Box, BoxMin = -Vector3.One, BoxMax = Vector3.One,
            SphereRadius = 1.75f, Transform = Matrix.Translation(pivot) };
        uint exteriorHash = ZoneProjectSources.NameHash(exterior);
        Require(cache.GetYbnEntry(exteriorHash) != null, "Test requires a vanilla world YBN of the same name");
        var request = new ZonePackageExporter.Request {
            Name = "project_mlo", OutputDirectory = output, Pivot = pivot, Sources = sources,
            Polygon = new[] {new Vector2(-10,-10), new Vector2(10,-10), new Vector2(10,10), new Vector2(-10,10)}
                .Select(p => p + new Vector2(pivot.X,pivot.Y)).ToArray(), MinZ = pivot.Z - 10, MaxZ = pivot.Z + 10
        };
        var volume = request.LocalVolume();
        ZonePackageExporter.Asset Load(YmapEntityDef e) => ZoneResourceLoader.LoadAssetAsync(e, cache, volume, pivot,
            request.Warnings, null, noCancel, sources).GetAwaiter().GetResult();
        request.Assets.Add(Load(mlo));
        var second = mlo.MloInstance.Instance;
        var placement = second.CEntityDef;
        placement.position = pivot + new Vector3(2, 3, 4);
        placement.rotation = new Vector4(0,0,.70710678f,.70710678f);
        placement.scaleXY = 1.25f; placement.scaleZ = 2;
        second.CEntityDef = placement;
        var rotated = new YmapEntityDef(map, 20, ref second) { Archetype = mlo.Archetype };
        request.Assets.Add(Load(rotated));
        JenkIndex.Ensure("missing_interior");
        placement.archetypeName = JenkHash.GenHash("missing_interior");
        second.CEntityDef = placement;
        request.Assets.Add(Load(new YmapEntityDef(map, 21, ref second)));
        placement.position = pivot + new Vector3(50, 50, 0);
        second.CEntityDef = placement;
        var outside = Load(new YmapEntityDef(map, 22, ref second));
        request.Assets.Add(outside);
        var def = new CEntityDef { archetypeName = propHash, position = pivot, rotation = new Vector4(0,0,0,1), scaleXY = 1, scaleZ = 1, parentIndex = -1 };
        request.Collisions.Add((YbnFile)sources.Find(GameFileType.Ybn, exteriorHash));
        for (int i = 0; i < 2; i++)
        {
            def.position += new Vector3(2, 0, 0);
            var entity = new YmapEntityDef(map, 30 + i, ref def);
            entity.SetArchetype(sources.Archetype(propHash, cache));
            var asset = Load(entity);
            Require(asset.ModelFile == model && asset.PackageOriginal && asset.Entity.Archetype == archetype, "Failed to pin project override");
            Require(asset.TextureFiles.Contains(textures), "Project texture dictionary not used");
            request.Assets.Add(asset);
        }
        var result = new ZonePackageExporter(request, noCancel).Export(Console.WriteLine);
        Require(result.Interiors == 3 && result.InteriorEmpties == 1 && result.References == 2, "Incorrect packaged placement counts");
        string saved = Path.Combine(result.Directory, "zone_sources");
        Require(Directory.GetFiles(saved, "*.ydr", SearchOption.AllDirectories).Length == 1 &&
            Directory.GetFiles(saved, "*.ybn").Length == 1, "Repeated placements duplicated a resource");
        Require(File.ReadAllText(Directory.GetFiles(saved, "*.ybn.xml").Single()) == YbnXml.GetXml(standard), "Standard MLO collision was clipped or transformed");
        outside.ManuallyIncludedInterior = true;
        request.Name += "_manual";
        var forced = new ZonePackageExporter(request, noCancel).Export();
        Require(forced.Interiors == result.Interiors + 1 && forced.InteriorEmpties == result.InteriorEmpties + 1, "Manual MLO addition outside the zone was lost");
        Console.WriteLine("PASS: streamed MLO and vanilla overrides. Package: " + result.Directory);
    }
}
