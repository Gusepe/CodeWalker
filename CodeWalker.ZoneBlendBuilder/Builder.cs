using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CodeWalker.ZoneBlendBuilder
{
    public sealed class BuildOptions
    {
        public string Input = "", Output = "", Blender = "", Addons = "", Originals = "", Api = "127.0.0.1:5555";
        public bool Previews = true, SkipExisting = true;
        public int ImportTimeoutSeconds = 1800, PreviewTimeoutSeconds = 90;
    }
    public sealed class BuildItem
    {
        public string Name, Manifest, Blend, Status, Phase, Warning, ImportLog, PreviewLog;
        public double ImportSeconds, PreviewSeconds;
        public int Objects, PackedImages;
    }
    public sealed class BuildReport
    {
        public string StartedUtc = DateTime.UtcNow.ToString("o"), Output;
        public bool Cancelled;
        public List<BuildItem> Items = new List<BuildItem>();
        public int Built => Items.Count(i => i.Status == "built" || i.Status == "built_with_warnings");
        public int Failed => Items.Count(i => i.Status == "failed");
        public int Skipped => Items.Count(i => i.Status == "skipped");
    }
    public sealed class PhaseRequest
    {
        public string Executable, Arguments, Log;
        public int TimeoutSeconds;
    }
    public interface IPhaseRunner
    {
        Task RunAsync(PhaseRequest phase, Action<string> log, CancellationToken token);
    }
    public sealed class BlenderPhaseRunner : IPhaseRunner
    {
        public async Task RunAsync(PhaseRequest phase, Action<string> log, CancellationToken token)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(phase.Log));
            var gate = new object();
            using (var writer = new StreamWriter(phase.Log, false, new UTF8Encoding(false)) { AutoFlush = true })
            using (var process = new Process { StartInfo = new ProcessStartInfo(phase.Executable, phase.Arguments) {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 } })
            {
                process.StartInfo.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                process.StartInfo.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
                var watch = Stopwatch.StartNew();
                token.ThrowIfCancellationRequested();
                process.Start();
                async Task Pump(StreamReader reader)
                {
                    string line;
                    while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        lock (gate) writer.WriteLine(line);
                        if (line.StartsWith("[Zone ") || line.StartsWith("Error:") || line.StartsWith("Traceback")
                            || line.StartsWith("RuntimeError:") || line.StartsWith("ValueError:")) log?.Invoke(line);
                    }
                }
                var output = Pump(process.StandardOutput); var error = Pump(process.StandardError);
                try
                {
                    while (!process.HasExited)
                    {
                        token.ThrowIfCancellationRequested();
                        if (watch.Elapsed.TotalSeconds > phase.TimeoutSeconds)
                            throw new TimeoutException("Blender a dépassé le délai de " + phase.TimeoutSeconds + " s. Journal : " + phase.Log);
                        await Task.Delay(200, token).ConfigureAwait(false);
                    }
                    await Task.WhenAll(output,error).ConfigureAwait(false);
                    if (process.ExitCode != 0) throw new InvalidOperationException("Blender s'est arrêté (code " + process.ExitCode + "). Journal : " + phase.Log);
                }
                catch
                {
                    if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
                    await Task.WhenAll(output,error).ConfigureAwait(false);
                    throw;
                }
            }
        }
    }

    public static class Builder
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        public static string Quote(string value)
        {
            var result = new StringBuilder("\""); int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes); result.Append(c); slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }
        static string Arguments(IEnumerable<string> args) => string.Join(" ",args.Select(Quote));
        public static string NaturalKey(string value) => Regex.Replace(value.ToLowerInvariant(), @"\d+", m=>m.Value.PadLeft(20,'0'));
        static Dictionary<string,object> ReadJson(string path) => Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
        static void WriteJson(string path, object value)
        {
            var temp = path + ".tmp"; var contents = Json.Serialize(value);
            File.WriteAllText(temp,contents,new UTF8Encoding(false));
            try {Publish(temp,path);}
            catch (IOException) {File.WriteAllText(path,contents,new UTF8Encoding(false));}
            catch (UnauthorizedAccessException) {File.WriteAllText(path,contents,new UTF8Encoding(false));}
        }
        static BuildItem ReadPackage(string manifest)
        {
            var data = ReadJson(manifest);
            if (!data.TryGetValue("schema",out var schema) || (string)schema != "ragequit.zone-package"
                || !data.TryGetValue("version",out var version) || Convert.ToInt32(version) < 1 || Convert.ToInt32(version) > 4)
                throw new InvalidDataException("Manifeste de zone incompatible.");
            var name = (string)data["name"];
            if (!Regex.IsMatch(name,@"\A[a-z0-9_]{1,48}\z")) throw new InvalidDataException("Nom de package invalide.");
            return new BuildItem {Name = name,Manifest = Path.GetFullPath(manifest),Status = "pending"};
        }
        public static List<BuildItem> Discover(string input, string output)
        {
            input = Path.GetFullPath(input); output = Path.GetFullPath(output).TrimEnd(Path.DirectorySeparatorChar);
            var items = new List<BuildItem>();
            void Visit(string folder)
            {
                string current = folder.TrimEnd(Path.DirectorySeparatorChar);
                if (string.Equals(current,output,StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(current,input.TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase)) return;
                if (string.Equals(current,Path.Combine(output,"logs"),StringComparison.OrdinalIgnoreCase)) return;
                var manifest = Path.Combine(folder,"manifest.json");
                if (File.Exists(Path.Combine(folder,"FAILED.txt")))
                { items.Add(new BuildItem {Name = Path.GetFileName(folder),Manifest = manifest,Status = "skipped",Warning = "Export incomplet : FAILED.txt"}); return; }
                if (File.Exists(manifest))
                {
                    try { items.Add(ReadPackage(manifest)); }
                    catch (Exception ex) { items.Add(new BuildItem {Name = Path.GetFileName(folder),Manifest = manifest,Status = "failed",Warning = ex.Message}); }
                }
                foreach (var child in Directory.EnumerateDirectories(folder))
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) Visit(child);
            }
            if (File.Exists(input))
            {
                var directory = Path.GetDirectoryName(input);
                if (File.Exists(Path.Combine(directory,"FAILED.txt")))
                    items.Add(new BuildItem {Name = Path.GetFileName(directory),Manifest = input,Status = "skipped",Warning = "Export incomplet : FAILED.txt"});
                else items.Add(ReadPackage(input));
            }
            else if (Directory.Exists(input)) Visit(input);
            else throw new DirectoryNotFoundException("Dossier ou manifeste introuvable : " + input);
            return items.OrderBy(i=>NaturalKey(i.Name)).ThenBy(i=>i.Manifest,StringComparer.OrdinalIgnoreCase).ToList();
        }
        static string ExtractWorkerFiles(string directory)
        {
            Directory.CreateDirectory(directory);
            foreach (string name in new[] {"build_zone_blend.py","import_zone_package.py","zone_workspace.blend"})
                using (var source = typeof(Builder).Assembly.GetManifestResourceStream(name))
                using (var target = File.Create(Path.Combine(directory,name))) source.CopyTo(target);
            return Path.Combine(directory,"build_zone_blend.py");
        }
        static void Publish(string source, string destination)
        {
            for (int attempt=0;;attempt++)
            {
                try
                {
                    if (File.Exists(destination)) File.Replace(source,destination,null); else File.Move(source,destination);
                    return;
                }
                catch (IOException) when (attempt < 11 && File.Exists(source)) {Thread.Sleep(125);}
                catch (UnauthorizedAccessException) when (attempt < 11 && File.Exists(source)) {Thread.Sleep(125);}
            }
        }
        static string ExistingCatalogId(string contents, string name)
        {
            var lines = contents.Split('\n').Select(l=>l.Trim()).Where(l=>l.Length > 0 && !l.StartsWith("#")).ToArray();
            if (lines.Length > 0 && lines[0] != "VERSION 1")
                throw new InvalidDataException("Format inconnu dans blender_assets.cats.txt.");
            foreach (string line in lines.Skip(1))
            {
                var fields = line.Split(new[] {':'},3);
                if (fields.Length == 3 && fields[1] == "CodeWalker/" + name) return Guid.Parse(fields[0]).ToString();
            }
            return "";
        }
        static void UpdateCatalog(string path, string name, string id)
        {
            id = Guid.Parse(id).ToString();
            using (var stream = new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read))
            {
                string contents;
                using (var reader = new StreamReader(stream,Encoding.UTF8,true,4096,true)) contents = reader.ReadToEnd();
                var existing = ExistingCatalogId(contents,name);
                if (existing != "" && existing != id)
                    throw new IOException("Le catalogue a changé pendant la génération. Relancer pour reprendre son identifiant.");
                if (contents.Split('\n').Any(line=>line.TrimStart().StartsWith(id + ":",StringComparison.OrdinalIgnoreCase))) return;
                string header = contents.Split('\n').Any(l=>l.Trim() == "VERSION 1") ? "" : "# Blender Asset Catalog Definition\nVERSION 1\n\n";
                string newline = contents.Contains("\r\n") ? "\r\n" : "\n";
                var entry = header + id + ":CodeWalker/" + name + ":" + name + "\n";
                var bytes = Encoding.UTF8.GetBytes((contents.Length > 0 && !contents.EndsWith("\n") ? newline : "") + entry.Replace("\n",newline));
                long end = stream.Length;
                try { stream.Position = end; stream.Write(bytes,0,bytes.Length); stream.Flush(true); }
                catch { stream.SetLength(end); throw; }
            }
        }
        static Dictionary<string,object> PhaseResult(string path, string blend)
        {
            if (!File.Exists(path)) throw new InvalidDataException("Blender n'a pas confirmé la fin de cette étape.");
            var data = ReadJson(path);
            if (!data.TryGetValue("success",out var success) || !Convert.ToBoolean(success))
                throw new InvalidDataException(data.TryGetValue("error",out var error) ? error.ToString() : "Échec du worker Blender.");
            if (!File.Exists(blend) || new FileInfo(blend).Length == 0) throw new InvalidDataException("Le fichier .blend n'a pas été enregistré.");
            return data;
        }

        public static async Task<BuildReport> RunAsync(BuildOptions options, Action<string> log, CancellationToken token, IPhaseRunner runner = null)
        {
            if (string.IsNullOrWhiteSpace(options.Output)) throw new ArgumentException("Sélectionne un dossier de sortie.");
            string logs = Path.Combine(Path.GetFullPath(options.Output),"logs"); Directory.CreateDirectory(logs);
            FileStream lease;
            bool waiting = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try { lease = new FileStream(Path.Combine(logs,"builder.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); break; }
                catch (IOException ex) when ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33)
                {
                    if (!waiting) log?.Invoke("Une conversion utilise ce dossier. Mise en attente pour limiter la mémoire utilisée.");
                    waiting = true; await Task.Delay(500,token).ConfigureAwait(false);
                }
            }
            using (lease) return await RunLockedAsync(options,log,token,runner).ConfigureAwait(false);
        }
        static async Task<BuildReport> RunLockedAsync(BuildOptions options, Action<string> log, CancellationToken token, IPhaseRunner runner)
        {
            if (!File.Exists(options.Blender)) throw new FileNotFoundException("Sélectionne blender.exe.",options.Blender);
            if (options.ImportTimeoutSeconds <= 0 || options.PreviewTimeoutSeconds <= 0) throw new ArgumentException("Les délais doivent être positifs.");
            if (string.IsNullOrWhiteSpace(options.Output)) throw new ArgumentException("Sélectionne un dossier de sortie.");
            string output = Path.GetFullPath(options.Output); Directory.CreateDirectory(output);
            var report = new BuildReport {Output = output,Items = Discover(options.Input,output)};
            var reportPath = Path.Combine(output,"build-report.json");
            if (report.Items.Count == 0) throw new InvalidDataException("Aucun package CodeWalker trouvé dans ce dossier.");
            string run = Path.Combine(output,"logs",DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0,8));
            string script = ExtractWorkerFiles(Path.Combine(run,"scripts"));
            runner = runner ?? new BlenderPhaseRunner();
            WriteJson(reportPath,report);
            try
            {
                foreach (var item in report.Items)
                {
                    token.ThrowIfCancellationRequested();
                    if (item.Status != "pending") continue;
                    item.Blend = Path.Combine(output,item.Name + ".blend");
                    if (File.Exists(item.Blend) && options.SkipExisting)
                    { item.Status = "skipped"; item.Warning = "Fichier .blend déjà présent."; WriteJson(reportPath,report); continue; }
                    string stage = Path.Combine(run,item.Name + "-" + Guid.NewGuid().ToString("N").Substring(0,8));
                    Directory.CreateDirectory(stage);
                    string catalogPath = Path.Combine(output,"blender_assets.cats.txt"), catalogId = "";
                    async Task<Dictionary<string,object>> Phase(string phase, string input, string target, int seconds)
                    {
                        string result = Path.Combine(stage,phase + ".json"), phaseLog = Path.Combine(stage,phase + ".log");
                        if (phase == "import") item.ImportLog = phaseLog; else item.PreviewLog = phaseLog;
                        item.Phase = phase; WriteJson(reportPath,report);
                        var args = new[] {"--background","--factory-startup","--python-exit-code","1","--python",script,"--",
                            "--phase",phase,"--input",input,"--output",target,"--result",result,
                            "--addons",options.Addons,"--originals",options.Originals,"--api",options.Api,"--catalog-id",catalogId};
                        var watch = Stopwatch.StartNew();
                        log?.Invoke(item.Name + " : " + (phase == "import" ? "import et enregistrement" : "aperçus"));
                        try {await runner.RunAsync(new PhaseRequest {Executable = options.Blender,Arguments = Arguments(args),Log = phaseLog,TimeoutSeconds = seconds},log,token).ConfigureAwait(false);}
                        catch (OperationCanceledException) {throw;}
                        catch (Exception ex)
                        {
                            string detail = null;
                            if (File.Exists(result))
                            {
                                try {var failed = ReadJson(result); if (failed.TryGetValue("error",out var text)) detail = text.ToString();}
                                catch { }
                            }
                            if (detail != null) throw new InvalidOperationException(detail + "\nJournal : " + phaseLog,ex);
                            throw;
                        }
                        if (phase == "import") item.ImportSeconds = watch.Elapsed.TotalSeconds; else item.PreviewSeconds = watch.Elapsed.TotalSeconds;
                        return PhaseResult(result,target);
                    }
                    try
                    {
                        string stagedBlend = Path.Combine(stage,"asset.blend");
                        if (File.Exists(catalogPath)) catalogId = ExistingCatalogId(File.ReadAllText(catalogPath),item.Name);
                        var imported = await Phase("import",item.Manifest,stagedBlend,options.ImportTimeoutSeconds).ConfigureAwait(false);
                        UpdateCatalog(catalogPath,item.Name,(string)imported["catalog_id"]);
                        Publish(stagedBlend,item.Blend);
                        item.Status = "built";
                        item.Objects = Convert.ToInt32(imported["objects"]); item.PackedImages = Convert.ToInt32(imported["packed_images"]);
                        var warnings = ((System.Collections.IEnumerable)imported["warnings"]).Cast<object>().Select(w=>w.ToString()).ToArray();
                        if (warnings.Length > 0) { item.Warning = string.Join("\n",warnings); item.Status = "built_with_warnings"; }
                        WriteJson(reportPath,report);
                        log?.Invoke("Enregistré : " + item.Blend);
                        if (options.Previews)
                        {
                            try
                            {
                                string previewBlend = Path.Combine(stage,"with-previews.blend");
                                var previews = await Phase("previews",item.Blend,previewBlend,options.PreviewTimeoutSeconds).ConfigureAwait(false);
                                Publish(previewBlend,item.Blend);
                                var notes = ((System.Collections.IEnumerable)previews["warnings"]).Cast<object>().ToArray();
                                if (notes.Length > 0) { item.Warning += "\nAperçus : " + string.Join("; ",notes); item.Status = "built_with_warnings"; }
                            }
                            catch (OperationCanceledException) { item.Warning += "\nAperçus annulés ; .blend enregistré conservé."; item.Status = "built_with_warnings"; throw; }
                            catch (Exception ex) { item.Warning += "\nAperçus non terminés ; .blend enregistré conservé. " + ex.Message; item.Status = "built_with_warnings"; log?.Invoke(item.Warning); }
                        }
                    }
                    catch (OperationCanceledException) { if (item.Status == "pending") item.Status = "cancelled"; throw; }
                    catch (Exception ex)
                    {
                        bool published = item.Status == "built" || item.Status == "built_with_warnings";
                        item.Status = published ? "built_with_warnings" : "failed";
                        item.Warning = ex.Message;
                        log?.Invoke(item.Name + " : " + ex.Message);
                    }
                    item.Phase = "finished";
                    WriteJson(reportPath,report);
                }
            }
            catch (OperationCanceledException) { report.Cancelled = true; }
            finally { WriteJson(reportPath,report); }
            log?.Invoke(report.Built + " .blend créés, " + report.Skipped + " ignorés, " + report.Failed + " échecs. Rapport : " + reportPath);
            return report;
        }
    }
}
