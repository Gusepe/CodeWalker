using CodeWalker.GameFiles;
using CodeWalker.World;
using SharpDX;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodeWalker.Project.Panels
{
    public sealed class RageQuitZonePanel : UserControl
    {
        private readonly ProjectForm project;
        private WorldForm World => project.WorldForm;
        private readonly List<Vector2> points = new List<Vector2>();
        private readonly List<float> pointHeights = new List<float>();
        private readonly HashSet<YmapEntityDef> manual = new HashSet<YmapEntityDef>();
        private static (uint, int, uint) PlacementKey(YmapEntityDef e) =>
            (e.Ymap == null ? 0u : ZoneProjectSources.NameHash(e.Ymap), e.Index, e._CEntityDef.archetypeName.Hash);
        private readonly HashSet<(uint, int, uint)> excluded = new HashSet<(uint, int, uint)>();
        private readonly List<YmapEntityDef> entities = new List<YmapEntityDef>();
        private readonly List<YmapFile> maps = new List<YmapFile>();
        private readonly List<YbnFile> bounds = new List<YbnFile>();
        private readonly List<string> warnings = new List<string>();
        private ZoneProjectSources sources = new ZoneProjectSources(Array.Empty<GameFile>());
        private readonly TextBox nameBox = new TextBox { Text = "building_01", Width = 220 };
        private string PackageName => nameBox.Text.Trim();
        private readonly NumericUpDown minZ = Number(-100), maxZ = Number(300), planeZ = Number(0);
        private readonly NumericUpDown contourPrecision = new NumericUpDown { Minimum = .02m, Maximum = 5, DecimalPlaces = 2, Increment = .05m, Value = .1m, Width = 110 };
        private readonly NumericUpDown pointX = Number(0), pointY = Number(0), pointZ = Number(0);
        private readonly CheckBox surfaceClicks = new CheckBox { Text = "Place clicks on mesh surfaces", Checked = true, AutoSize = true };
        private readonly CheckBox buildBlend = new CheckBox { Text = "Generate .blend after export", AutoSize = true };
        private readonly TextBox blendLibrary = new TextBox { Width = 241 };
        private bool libraryEdited;
        private readonly Label pointLabel = new Label { AutoSize = true, Text = "No zone point selected" };
        private bool updatingPoint;
        private Vector3[] dragStart;
        private readonly Stack<Vector3[]> pointUndo = new Stack<Vector3[]>();
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new System.Drawing.Size(340, 0) };
        private readonly Label pivotLabel = new Label { AutoSize = true, Text = "Pivot: select a building, then Use selection as pivot." };
        private readonly ListBox items = new ListBox { Width = 340, Height = 220, SelectionMode = SelectionMode.MultiExtended };
        private readonly FlowLayoutPanel layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        private CancellationTokenSource cancellation;
        private Vector3 pivot;
        private YmapEntityDef pivotEntity;
        private readonly CheckBox keepPivotMesh = new CheckBox { Text = "Keep pivot building HD mesh whole", AutoSize = true };
        private bool hasPivot, scanned;
        public bool Drawing { get; private set; }
        public bool EditingPoints { get; private set; }
        public bool Interacting => Drawing || EditingPoints;
        public bool SurfaceClicks => surfaceClicks.Checked;
        public int SelectedPoint { get; private set; } = -1;
        public sealed class VisualState
        {
            public Vector3[] Points = new Vector3[0], Fill = new Vector3[0];
            public float MinZ, MaxZ;
            public int Selected = -1;
            public bool Valid;
        }
        public VisualState Visual { get; private set; } = new VisualState();
        public Vector3[] Outline { get; private set; } = new Vector3[0];
        public float OutlineMinZ { get; private set; }
        public float OutlineMaxZ { get; private set; }
        public float PlaneZ => (float)planeZ.Value;

        private static NumericUpDown Number(decimal value) => new NumericUpDown { Minimum = -10000, Maximum = 10000, DecimalPlaces = 2, Increment = 1, Value = value, Width = 110 };
        public RageQuitZonePanel(ProjectForm project)
        {
            this.project = project; Dock = DockStyle.Fill; Controls.Add(layout);
            AddLabel("ZONE PACKAGE — experimental v1.5.1\nRAGE binary + XML, with optional Blender asset files.\nSee REPORT.txt and LODS.txt.");
            string nameHint = $"Package name (1–{ZonePackageExporter.MaxPackageNameLength} characters, a–z, 0–9 or _)";
            var nameLabel = AddLabel(nameHint);
            layout.Controls.Add(nameBox);
            nameBox.TextChanged += (_, __) => nameLabel.Text = ZonePackageExporter.GetPackageNameError(PackageName) ?? nameHint;
            Button("Use selection as pivot", SetPivot);
            layout.Controls.Add(keepPivotMesh);
            pivotLabel.MaximumSize = new System.Drawing.Size(340, 0); layout.Controls.Add(pivotLabel);
            Row("Drawing plane Z", planeZ); Row("Minimum Z", minZ); Row("Maximum Z", maxZ);
            minZ.ValueChanged += (_, __) => ZoneChanged(); maxZ.ValueChanged += (_, __) => ZoneChanged();
            planeZ.ValueChanged += (_, __) => { for (int i = 0; i < pointHeights.Count; i++) pointHeights[i] = PlaneZ; ZoneChanged(); };
            Row("Contour precision (m)", contourPrecision);
            Button("Pre-draw from viewport selection", async () => { await Run(PreDraw); if (points.Count >= 3) BeginPointEditing(); });
            layout.Controls.Add(surfaceClicks);
            Button("Draw / continue polygon", () => { Drawing = true; EditingPoints = false; World.ActivateZoneSelection(); Status("Click: nearest mesh surface. Alt+click: drawing plane. Enter/right click: finish. Escape: exit."); });
            Button("Finish polygon", FinishDrawing);
            Button("Edit zone points", BeginPointEditing);
            Button("Exit zone editing / select objects", StopDrawing);
            layout.Controls.Add(pointLabel); Row("Point X", pointX); Row("Point Y", pointY); Row("Handle Z", pointZ);
            AddLabel("Drag blue points in XY. Shift+drag snaps to surfaces.\nHandle Z changes the handle height; zone height uses min/max Z.\nCtrl+click an edge to insert a point; Delete removes the selected point.");
            foreach (var field in new[] { pointX, pointY, pointZ }) field.ValueChanged += (_, __) =>
            { if (!updatingPoint && SelectedPoint >= 0) { SaveUndo(); MovePoint(SelectedPoint, new Vector3((float)pointX.Value, (float)pointY.Value, (float)pointZ.Value)); } };
            Button("Delete selected point", DeletePoint);
            Button("Undo zone point edit", UndoPoint);
            Button("Clear zone", () => { StopDrawing(); SaveUndo(); points.Clear(); pointHeights.Clear(); SelectedPoint = -1; entities.Clear(); manual.Clear(); excluded.Clear(); maps.Clear(); bounds.Clear(); ZoneChanged(); RefreshItems(); });
            Button("Scan zone", async () => await Run(Scan));
            Button("Add viewport selection", () => { foreach (var e in Selection()) { manual.Add(e); excluded.Remove(PlacementKey(e)); if (!entities.Contains(e)) entities.Add(e); } RefreshItems(); });
            Button("Exclude highlighted entries", () => { foreach (YmapEntityDef e in items.SelectedItems.Cast<YmapEntityDef>().ToArray()) { excluded.Add(PlacementKey(e)); manual.RemoveWhere(m => PlacementKey(m) == PlacementKey(e)); entities.Remove(e); } RefreshItems(); });
            items.FormattingEnabled = true; items.HorizontalScrollbar = true;
            items.Format += (_, args) => {
                if (!(args.ListItem is YmapEntityDef e)) return;
                args.Value = DescribeEntity(e);
            };
            layout.Controls.Add(items);
            Button("View scanned sources…", ShowScannedSources);
            layout.Controls.Add(buildBlend);
            AddLabel("Blender Asset Library (.blend output folder)");
            blendLibrary.Text = Properties.Settings.Default.ZoneBlendLibrary;
            if (string.IsNullOrWhiteSpace(blendLibrary.Text))
                blendLibrary.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CodeWalker Assets");
            var folderRow = new FlowLayoutPanel { Width = 340, Height = 32 };
            var browse = new Button { Text = "Browse…", AutoSize = true };
            folderRow.Controls.Add(blendLibrary); folderRow.Controls.Add(browse); layout.Controls.Add(folderRow);
            browse.Click += (_, __) => {
                using (var picker = new FolderBrowserDialog { Description = "Choose the shared Blender Asset Library folder", SelectedPath = blendLibrary.Text })
                    if (picker.ShowDialog(this) == DialogResult.OK) { blendLibrary.Text = picker.SelectedPath; SaveEditedLibrary(); }
            };
            blendLibrary.TextChanged += (_, __) => libraryEdited = true;
            blendLibrary.Validated += (_, __) => SaveEditedLibrary();
            Button("Open Blender file builder…", () => LaunchBlendBuilder(null, SaveBlendLibrary()));
            Button("Export new package…", async () => {
                if (ZonePackageExporter.GetPackageNameError(PackageName) != null)
                {
                    layout.ScrollControlIntoView(nameLabel);
                    nameBox.Focus();
                    return;
                }
                await Run(Export);
            });
            Button("Cancel current operation", () => cancellation?.Cancel());
            layout.Controls.Add(status);
            Status("Choose a pivot, draw a polygon, scan, then export. Navigation is available when drawing is stopped.");
        }
        private Label AddLabel(string text)
        {
            var label = new Label { AutoSize = true, Text = text, MaximumSize = new System.Drawing.Size(340, 0) };
            layout.Controls.Add(label);
            return label;
        }
        private void Row(string text, Control control)
        { var row = new FlowLayoutPanel { Width = 340, Height = 32 }; row.Controls.Add(new Label { Text = text, Width = 150, AutoSize = false }); row.Controls.Add(control); layout.Controls.Add(row); }
        private void Button(string text, Action action)
        { var b = new Button { Text = text, Width = 340, Height = 28 }; b.Click += (_, __) => { if (cancellation == null || text.StartsWith("Cancel")) { try { action(); } catch (Exception ex) { Status(ex.Message); } } }; layout.Controls.Add(b); }
        private void Status(string text) { if (!IsDisposed) status.Text = text; }
        private string SaveBlendLibrary()
        {
            string path = blendLibrary.Text.Trim();
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.Length < 3 || root.EndsWith(":"))
                throw new ArgumentException("Choose an absolute folder for the Blender Asset Library.");
            path = Path.GetFullPath(path);
            if (File.Exists(path)) throw new ArgumentException("Choose a folder for the Blender Asset Library.");
            if (libraryEdited || Properties.Settings.Default.ZoneBlendLibrary != path)
            {
                Properties.Settings.Default.ZoneBlendLibrary = path;
                Properties.Settings.Default.Save();
            }
            libraryEdited = false;
            return path;
        }
        private void SaveEditedLibrary()
        {
            if (!libraryEdited) return;
            try { SaveBlendLibrary(); }
            catch (Exception ex) { Status(ex.Message); }
        }
        private static void LaunchBlendBuilder(string package, string library)
        {
            string executable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"CodeWalker.ZoneBlendBuilder.exe");
            if (!File.Exists(executable)) throw new FileNotFoundException("Keep CodeWalker.ZoneBlendBuilder.exe beside CodeWalker.exe.",executable);
            // A final backslash would escape the closing quote on Windows.
            string FolderArg(string folder) => "\"" + Path.Combine(folder, ".") + "\"";
            string arguments = "--output " + FolderArg(library) + (package == null ? " --gui" : " --input " + FolderArg(package) + " --auto-start");
            Process.Start(new ProcessStartInfo(executable,arguments) {UseShellExecute = false});
        }
        private IEnumerable<YmapEntityDef> Selection()
        {
            var s = World.CurrentMapSelection;
            return s.MultipleSelectionItems?.Length > 0 ? s.MultipleSelectionItems.Where(i => i.EntityDef != null).Select(i => i.EntityDef)
                : s.EntityDef != null ? new[] { s.EntityDef } : Enumerable.Empty<YmapEntityDef>();
        }
        private void SetPivot()
        {
            var selected = Selection().ToArray();
            if (selected.Length != 1) throw new InvalidOperationException("Select exactly one building in the viewport.");
            pivot = selected[0].Position; hasPivot = true;
            pivotEntity = selected[0];
            nameBox.Text = new string(selected[0].Name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) && c < 128 ? c : '_').Take(ZonePackageExporter.MaxPackageNameLength).ToArray());
            pivotLabel.Text = "Pivot: " + selected[0].Name + " — " + pivot;
            planeZ.Value = Clamp(pivot.Z); minZ.Value = Clamp(pivot.Z - 10); maxZ.Value = Clamp(pivot.Z + 150);
            if (!selected[0].IsMlo) manual.Add(selected[0]);
            ZoneChanged();
        }
        private static decimal Clamp(float value) => Math.Max(-10000, Math.Min(10000, (decimal)value));
        public void AddPoint(Vector3 world)
        {
            if (!Drawing || cancellation != null) return;
            if (points.Count >= 256) { Status("Maximum 256 points."); return; }
            SaveUndo(); points.Add(new Vector2(world.X, world.Y)); pointHeights.Add(world.Z); SelectedPoint = points.Count - 1;
            ZoneChanged(); Status(points.Count + " points. Enter to finish; the blue handle is at the clicked surface.");
        }
        private void SaveUndo() => pointUndo.Push(Outline.ToArray());
        public void UndoPoint()
        {
            if (pointUndo.Count == 0) return;
            SetPoints(pointUndo.Pop()); Status("Zone edit undone.");
        }
        private void SetPoints(Vector3[] values)
        { points.Clear(); pointHeights.Clear(); points.AddRange(values.Select(p => new Vector2(p.X, p.Y))); pointHeights.AddRange(values.Select(p => p.Z)); SelectedPoint = -1; ZoneChanged(); }
        public void BeginPointEditing()
        { if (cancellation != null) return; Drawing = false; EditingPoints = true; World.ActivateZoneSelection(); Status("ZONE POINTS mode: click/drag blue handles. Escape returns to object selection."); }
        public void EndInteraction()
        { EndDrag(); Drawing = false; EditingPoints = false; }
        public void StopDrawing()
        { EndInteraction(); World.RestoreZoneSelection(); Status("Zone editing stopped. Object selection restored."); }
        public void FinishDrawing() { ValidateZone(); BeginPointEditing(); }
        public void SelectPoint(int index)
        { SelectedPoint = index >= 0 && index < points.Count ? index : -1; ZoneChanged(); }
        public void BeginDrag() { dragStart = Outline.ToArray(); }
        public void EndDrag(bool cancel = false)
        {
            if (dragStart == null) return;
            var old = dragStart; dragStart = null;
            if (cancel) SetPoints(old); else if (!old.SequenceEqual(Outline)) pointUndo.Push(old);
        }
        public void MovePoint(int index, Vector3 world)
        {
            if (index < 0 || index >= points.Count || cancellation != null) return;
            points[index] = new Vector2(world.X, world.Y); pointHeights[index] = world.Z; SelectedPoint = index; ZoneChanged();
            Status(Visual.Valid ? "Point " + (index + 1) + " moved. Zone updated." : "Invalid/open polygon (red): fix crossings or duplicate points before exporting.");
        }
        public void InsertPoint(int after, Vector3 world)
        {
            if (points.Count >= 256) return;
            SaveUndo(); points.Insert(after + 1, new Vector2(world.X, world.Y)); pointHeights.Insert(after + 1, world.Z); SelectedPoint = after + 1; ZoneChanged();
        }
        public void DeletePoint()
        {
            if (SelectedPoint < 0 || SelectedPoint >= points.Count) return;
            SaveUndo(); points.RemoveAt(SelectedPoint); pointHeights.RemoveAt(SelectedPoint); SelectedPoint = -1; ZoneChanged();
        }
        public void NoSurface() => Status("No mesh surface under this click. Alt+click explicitly uses the drawing plane.");
        private void ZoneChanged()
        {
            scanned = false; OutlineMinZ = (float)minZ.Value; OutlineMaxZ = (float)maxZ.Value;
            Outline = points.Select((p, i) => new Vector3(p.X, p.Y, i < pointHeights.Count ? pointHeights[i] : PlaneZ)).ToArray();
            var state = new VisualState { Points = Outline, MinZ = OutlineMinZ, MaxZ = OutlineMaxZ, Selected = SelectedPoint };
            try
            {
                var origin = points.Count > 0 ? points[0] : Vector2.Zero;
                var polygon = new ZoneClipper(points.Select(p => p - origin), 0, 1);
                state.Fill = polygon.GetTriangles().SelectMany(t => t.Select(p => new Vector3(p + origin, OutlineMinZ))).ToArray();
                state.Valid = OutlineMaxZ > OutlineMinZ;
            }
            catch (ArgumentException) { }
            Visual = state; // One immutable snapshot for the rendering thread.
            updatingPoint = true;
            if (SelectedPoint >= 0 && SelectedPoint < Outline.Length)
            {
                var p = Outline[SelectedPoint]; pointX.Value = Clamp(p.X); pointY.Value = Clamp(p.Y); pointZ.Value = Clamp(p.Z);
                pointLabel.Text = "Selected zone point: " + (SelectedPoint + 1);
            }
            else pointLabel.Text = "No zone point selected";
            updatingPoint = false;
        }
        private void ValidateZone() => new ZoneClipper(points.Select(p => p - new Vector2(pivot.X, pivot.Y)), (float)minZ.Value - pivot.Z, (float)maxZ.Value - pivot.Z);
        private void RefreshItems()
        { items.BeginUpdate(); items.Items.Clear(); items.Items.AddRange(entities.Cast<object>().ToArray()); items.EndUpdate(); Status(entities.Count + " candidate entities. HD props are kept whole."); }
        private string DescribeEntity(YmapEntityDef e)
        {
            var descriptions = new List<string> { e.Name + (e.IsMlo ? " [INT]" : ""),
                sources.DescribeVisual(e, World.GameFileCache), sources.Describe(e.Ymap), sources.Describe(e.Archetype?.Ytyp) };
            if (!e.IsMlo && e.Archetype != null && World.GameFileCache.IsInited)
                descriptions.AddRange(ZoneProjectSources.TextureHashes(e.Archetype, World.GameFileCache)
                    .Select(h => sources.Describe(sources.Find(GameFileType.Ytd, h))));
            return string.Join(" | ", descriptions.Where(d => d != null));
        }
        private void ShowScannedSources()
        {
            if (!scanned) { Status("Scan the zone to list its sources."); return; }
            var lines = entities.Select(DescribeEntity).Concat(new[] { "", "World collision candidates (before clipping)" })
                .Concat(bounds.Select(sources.Describe)).Concat(new[] { "", "Map candidates (before clipping)" })
                .Concat(maps.Select(sources.Describe));
            using (var dialog = new Form { Text = "Zone scan sources", Width = 920, Height = 510, StartPosition = FormStartPosition.CenterParent })
            {
                dialog.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, WordWrap = false,
                    ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Lines = lines.ToArray() });
                dialog.ShowDialog(this);
            }
        }
        private async Task Run(Func<CancellationToken, Task> action)
        {
            if (cancellation != null) return;
            StopDrawing(); cancellation = new CancellationTokenSource();
            foreach (Control control in layout.Controls) control.Enabled = control is Button button && button.Text.StartsWith("Cancel");
            try { await action(cancellation.Token); }
            catch (OperationCanceledException) { Status("Cancelled. Partial output, if any, is marked FAILED.txt."); }
            catch (Exception ex) { Status(ex.Message); MessageBox.Show(this, ex.Message, "Zone package", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { cancellation.Dispose(); cancellation = null; if (!IsDisposed) foreach (Control control in layout.Controls) control.Enabled = true; }
        }
        private async Task PreDraw(CancellationToken token)
        {
            var selected = Selection().Distinct().ToArray();
            if (selected.Length == 0) throw new InvalidOperationException("Select one or more static objects in the viewport first.");
            var sources = new List<Tuple<DrawableBase, Matrix>>();
            foreach (var entity in selected)
            {
                var watch = Stopwatch.StartNew(); DrawableBase draw;
                do
                {
                    token.ThrowIfCancellationRequested();
                    draw = entity.Archetype != null ? World.GameFileCache.TryGetDrawable(entity.Archetype) : null;
                    if (draw != null) break;
                    if (watch.Elapsed.TotalSeconds > 10) throw new InvalidOperationException("Mesh unavailable: " + entity.Name);
                    Status("Loading contour mesh: " + entity.Name); await Task.Delay(100, token);
                } while (true);
                if (entity.IsMlo || !(draw is Drawable)) throw new NotSupportedException("Pre-draw requires static YDR/YDD objects: " + entity.Name);
                sources.Add(Tuple.Create(draw, Matrix.Scaling(entity.Scale) * Matrix.RotationQuaternion(entity.Orientation) * Matrix.Translation(entity.Position)));
            }
            float precision = (float)contourPrecision.Value;
            Status("Projecting selected mesh triangles and tracing their contour…");
            var vertices = await Task.Run(() => sources.SelectMany(s => ZoneGeometry.Triangles(s.Item1, s.Item2, token)).ToArray(), token);
            var footprint = await Task.Run(() => ZoneGeometry.TraceFootprint(vertices, precision, token), token);
            SaveUndo();
            var lo = vertices.Aggregate(Vector3.Min); var hi = vertices.Aggregate(Vector3.Max);
            minZ.Value = Clamp(lo.Z - .05f); maxZ.Value = Clamp(hi.Z + .05f); planeZ.Value = Clamp(hi.Z);
            SetPoints(footprint.Points.Select(p => new Vector3(p, hi.Z)).ToArray());
            foreach (var e in selected) manual.Add(e);
            string note = footprint.Points.Length + " points; mesh contour grid " + footprint.CellSize.ToString("0.###") + " m, simplification " + footprint.Simplification.ToString("0.###") + " m.";
            if (footprint.BridgedIslands) note += " Separate/ambiguous contours enclosed by a convex hull; review the points.";
            if (footprint.IgnoredHoles > 0) note += " Interior holes filled (zone supports one outer contour).";
            Status(note);
            MessageBox.Show(this, note, "Pre-draw complete");
        }
        private GameFile[] ProjectFiles()
        {
            var open = project.CurrentProjectFile;
            return open == null ? Array.Empty<GameFile>() : open.YmapFiles.Cast<GameFile>().Concat(open.YbnFiles)
                .Concat(open.YtypFiles).Concat(open.YdrFiles).Concat(open.YddFiles).Concat(open.YftFiles).Concat(open.YtdFiles).ToArray();
        }
        private async Task Scan(CancellationToken token)
        {
            scanned = false;
            ValidateZone();
            if (!World.GameFileCache.IsInited || World.Space.MapDataStore == null || World.Space.BoundsStore == null) throw new InvalidOperationException("Wait for the world cache to finish loading.");
            var min = new Vector3(points.Min(p => p.X), points.Min(p => p.Y), (float)minZ.Value);
            var max = new Vector3(points.Max(p => p.X), points.Max(p => p.Y), (float)maxZ.Value);
            var origin = min;
            var volume = new ZoneClipper(points.Select(p => p - new Vector2(origin.X, origin.Y)), 0, max.Z - origin.Z);
            uint[] mapHashes, boundHashes;
            lock (World.Renderer.RenderSyncRoot)
            {
                mapHashes = World.Space.MapDataStore.GetItems(ref min, ref max).Select(n => n.Name.Hash).Distinct().Where(World.Space.IsYmapCurrentlyAvailable).ToArray();
                boundHashes = World.Space.BoundsStore.GetItems(ref min, ref max).Select(n => n.Name.Hash).Distinct().ToArray();
            }
            var cache = World.GameFileCache;
            // Apply project overrides before loading: an edited file need not wait for its game counterpart.
            var projectFiles = ProjectFiles();
            var projectMaps = projectFiles.OfType<YmapFile>().ToArray();
            var projectBounds = projectFiles.OfType<YbnFile>().ToArray();
            var projectSources = new ZoneProjectSources(projectFiles);
            string MapName(uint hash) => cache.GetYmapEntry(hash)?.Path ?? ("YMAP 0x" + hash.ToString("X8"));
            string BoundName(uint hash) => cache.GetYbnEntry(hash)?.Path ?? ("YBN 0x" + hash.ToString("X8"));
            var loadedMaps = await ZoneResourceLoader.LoadAsync(mapHashes.Where(h => !projectSources.OverridesMap(h)), cache.GetYmap, MapName,
                (done, total, file) => Status("Scan YMAP: " + done + "/" + total + "\n" + file), token);
            var loadedBounds = await ZoneResourceLoader.LoadAsync(boundHashes.Where(h => projectSources.Find(GameFileType.Ybn, h) == null), cache.GetYbn, BoundName,
                (done, total, file) => Status("Scan YBN: " + done + "/" + total + "\n" + file), token);
            var scanWarnings = new List<string>();
            scanWarnings.AddRange(loadedMaps.Missing.Select(h => "Indexed map not found: " + MapName(h)));
            scanWarnings.AddRange(loadedBounds.Missing.Select(h => "Indexed collision not found: " + BoundName(h)));
            var mapFiles = loadedMaps.Files.Values.Concat(projectMaps).Distinct().ToList();
            var boundFiles = loadedBounds.Files.Values.Concat(projectBounds).Distinct().ToList();
            var scanEntities = new List<YmapEntityDef>();
            var manualKeys = new HashSet<(uint, int, uint)>(manual.Select(PlacementKey));
            var scannedMapHashes = new HashSet<uint>(mapFiles.Select(ZoneProjectSources.NameHash));
            foreach (var map in mapFiles)
            {
                token.ThrowIfCancellationRequested();
                foreach (var entity in map.AllEntities ?? new YmapEntityDef[0])
                {
                    var archetype = projectSources.Archetype(entity._CEntityDef.archetypeName,cache);
                    lock (World.Renderer.RenderSyncRoot)
                        if (entity.Archetype != archetype) entity.SetArchetype(archetype);
                    if (entity.Archetype == null && !entity.IsMlo) { scanWarnings.Add(map.Name + ": missing archetype " + entity.Name); continue; }
                    var key = PlacementKey(entity);
                    var box = projectSources.ScanBounds(entity);
                    var a = box.Minimum; var b = box.Maximum;
                    if (!manualKeys.Contains(key) && (b.X < min.X || a.X > max.X || b.Y < min.Y || a.Y > max.Y ||
                        !volume.OverlapsBox(a - origin, b - origin))) continue;
                    scanEntities.Add(entity);
                }
            }
            foreach (var entity in manual)
            {
                var key = PlacementKey(entity);
                if (scannedMapHashes.Contains(key.Item1) || projectSources.OverridesMap(key.Item1)) continue;
                if (sources.IsProject(entity.Ymap) && !projectSources.IsProject(entity.Ymap)) continue;
                scanEntities.Add(entity);
            }
            var overrides = projectSources.PlacementOverrides(scanEntities);
            foreach (var pair in overrides)
                if (manualKeys.Contains(PlacementKey(pair.Key))) manualKeys.Add(PlacementKey(pair.Value));
            scanEntities.RemoveAll(e => overrides.ContainsKey(e) || excluded.Contains(PlacementKey(e)));
            // Interior bounds are local to their placement. Never feed one to the world-space YBN clipper.
            var localHashes = new HashSet<uint>();
            foreach (var a in projectFiles.OfType<YtypFile>().SelectMany(y=>y.AllArchetypes ?? Array.Empty<Archetype>()).OfType<MloArchetype>())
                foreach (var h in new uint[]{a.Hash,a.BaseArchetypeDef.name,a.BaseArchetypeDef.physicsDictionary}) localHashes.Add(h);
            foreach (var e in mapFiles.SelectMany(m=>m.AllEntities ?? Array.Empty<YmapEntityDef>()).Concat(manual).Where(e=>e.IsMlo))
                foreach (var h in ZoneProjectSources.InteriorHashes(e)) localHashes.Add(h);
            boundFiles.RemoveAll(b => {
                var stem = Path.GetFileNameWithoutExtension(b.FilePath ?? b.Name ?? b.RpfFileEntry?.Name) ?? "";
                var hash = JenkHash.GenHash(stem.Substring(ZonePackageExporter.CollisionPrefix(stem).Length).ToLowerInvariant());
                return localHashes.Contains(hash) || World.Space.IsInteriorBound(hash) || projectSources.Archetype(hash,cache) is MloArchetype;
            });
            foreach (var e in scanEntities.Where(e => e.IsMlo))
                await projectSources.InteriorCollision(e, cache.GetYbn, Status, token);
            // Commit only a complete scan. Cancellation/failure keeps the previous candidate list and the drawn zone.
            token.ThrowIfCancellationRequested();
            maps.Clear(); maps.AddRange(mapFiles); bounds.Clear(); bounds.AddRange(boundFiles);
            entities.Clear(); entities.AddRange(scanEntities); warnings.Clear(); warnings.AddRange(scanWarnings);
            manual.Clear(); manual.UnionWith(scanEntities.Where(e => manualKeys.Contains(PlacementKey(e))));
            sources = projectSources; scanned = true; RefreshItems();
            int missing = entities.Count(e => !e.IsMlo && sources.ProjectModel(e.Archetype).MissingEntry);
            Status(entities.Count + " candidates, " + maps.Count + " maps, " + bounds.Count + " collision files. "
                + (overrides.Count == 0 ? "" : overrides.Count + " overlapping game placements replaced by project placements. ")
                + (missing == 0 ? "Review candidates and exclude unwanted variants before export."
                    : missing + " placement(s) missing from project YDDs will be omitted. See View scanned sources."));
        }
        private async Task Export(CancellationToken token)
        {
            if (!hasPivot) throw new InvalidOperationException("Choose the pivot building first.");
            string library = buildBlend.Checked ? SaveBlendLibrary() : null;
            ValidateZone();
            bool sourcesChanged = scanned && !sources.Matches(ProjectFiles());
            if (!scanned || sourcesChanged || project.CurrentProjectFile != null) await Scan(token);
            if (sourcesChanged)
            {
                Status("The loaded project files changed since your scan. The source list has been refreshed. Review it, then export.");
                return;
            }
            string folder;
            using (var dialog = new FolderBrowserDialog { Description = "Choose the parent folder. A new folder with the package name will be created." })
            { if (dialog.ShowDialog(this) != DialogResult.OK) return; folder = dialog.SelectedPath; }
            var request = new ZonePackageExporter.Request { Name = PackageName, OutputDirectory = folder, Pivot = pivot,
                Polygon = points.ToArray(), MinZ = (float)minZ.Value, MaxZ = (float)maxZ.Value, Maps = maps.ToList(), Collisions = bounds.ToList(), Warnings = warnings.ToList(), Sources = sources };
            string importer = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "import_zone_package.py");
            if (File.Exists(importer)) request.ImporterPath = importer;
            var cache = World.GameFileCache;
            var volume = request.LocalVolume();
            foreach (var entity in entities.Distinct())
            {
                token.ThrowIfCancellationRequested();
                var current = sources.Archetype(entity._CEntityDef.archetypeName,cache);
                lock (World.Renderer.RenderSyncRoot) if (current != entity.Archetype) entity.SetArchetype(current);
                if (entity.Archetype == null && !entity.IsMlo) { request.Warnings.Add(entity.Name + ": missing archetype; omitted."); continue; }
                bool keepWhole = keepPivotMesh.Checked && pivotEntity != null && (PlacementKey(entity) == PlacementKey(pivotEntity)
                    || (sources.IsProject(entity.Ymap) && entity._CEntityDef.archetypeName == pivotEntity._CEntityDef.archetypeName
                        && entity.Position == pivot && entity.Scale == pivotEntity.Scale
                        && (entity.Orientation == pivotEntity.Orientation || entity.Orientation == -pivotEntity.Orientation)));
                var asset = await ZoneResourceLoader.LoadAssetAsync(entity, cache, volume, pivot, request.Warnings, Status, token, sources, keepWhole);
                asset.ManuallyIncludedInterior = entity.IsMlo && manual.Contains(entity);
                request.Assets.Add(asset);
            }
            if (!sources.Matches(ProjectFiles())) throw new InvalidOperationException("The loaded project files changed during export. Scan the zone again.");
            var exporter = new ZonePackageExporter(request, token);
            var progress = new Progress<string>(Status);
            var result = await Task.Run(() => exporter.Export(s => ((IProgress<string>)progress).Report(s)), token);
            string counts = result.References + " HD references, " + result.ClippedHd + " clipped HD, " + (result.Assets - result.ClippedHd) + " LOD drawables, " + result.Interiors + " interiors (" + result.InteriorEmpties + " empties).";
            Status(counts + " " + result.Warnings.Count + " warning(s). " + result.Directory);
            if (library != null) LaunchBlendBuilder(result.Directory, library);
            MessageBox.Show(this, "Package: " + result.Directory + "\n\n" + counts + "\n" + result.CollisionTriangles + " static world collision triangles\n" + result.CollisionPrimitives + " native collision primitives\n" + result.CutCollisionPrimitives + " primitives clipped\n" + result.OcclusionTriangles + " occlusion triangles\n\nRAGE binary + XML for every generated resource.\n" + result.Warnings.Count + " warning(s): read REPORT.txt before use."
                + (result.FinalizationNotice == null ? "" : "\n\n" + result.FinalizationNotice), "Zone package exported");
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { cancellation?.Cancel(); SaveEditedLibrary(); }
            base.Dispose(disposing);
        }
    }
}
