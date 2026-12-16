using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CodeWalker.ZoneBlendBuilder
{
    static class Program
    {
        public static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodeWalker","ZoneBlendBuilder","settings.json");
        public static BuildOptions Load()
        {
            try { if (File.Exists(SettingsPath)) return new JavaScriptSerializer().Deserialize<BuildOptions>(File.ReadAllText(SettingsPath)); }
            catch { }
            return new BuildOptions {Blender = DetectBlender(),Input = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"Nouveau dossier")};
        }
        public static void Save(BuildOptions options)
        { Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)); File.WriteAllText(SettingsPath,new JavaScriptSerializer().Serialize(options)); }
        static string DetectBlender()
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Blender Foundation");
            string tested = Path.Combine(root,"Blender 5.0","blender.exe");
            if (File.Exists(tested)) return tested;
            return Directory.Exists(root) ? Directory.GetDirectories(root).OrderByDescending(Builder.NaturalKey).Select(d=>Path.Combine(d,"blender.exe")).FirstOrDefault(File.Exists) ?? "" : "";
        }
        public static string DefaultOutput(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            string path = Path.GetFullPath(input);
            if (!string.Equals(path,Path.GetPathRoot(path),StringComparison.OrdinalIgnoreCase)) path = path.TrimEnd(Path.DirectorySeparatorChar);
            string folder = File.Exists(path) ? Path.GetDirectoryName(path) : path;
            if (File.Exists(Path.Combine(folder,"manifest.json"))) folder = Path.GetDirectoryName(folder);
            return Path.Combine(folder,"_blends");
        }
        [STAThread]
        static int Main(string[] args)
        {
            bool gui = args.Length == 0 || args.Contains("--auto-start") || args.Contains("--gui") || (args.Length == 1 && !args[0].StartsWith("--"));
            try
            {
                var options = Load();
                if (args.Length == 1 && !args[0].StartsWith("--")) options.Input = args[0];
                else for (int i=0;i<args.Length;i++)
                {
                    string Value() { if (++i >= args.Length) throw new ArgumentException("Valeur manquante pour " + args[i-1]); return args[i]; }
                    switch (args[i])
                    {
                        case "--input": options.Input = Value(); break;
                        case "--output": options.Output = Value(); break;
                        case "--blender": options.Blender = Value(); break;
                        case "--addons": options.Addons = Value(); break;
                        case "--originals": options.Originals = Value(); break;
                        case "--api": options.Api = Value(); break;
                        case "--no-previews": options.Previews = false; break;
                        case "--overwrite": options.SkipExisting = false; break;
                        case "--import-timeout": options.ImportTimeoutSeconds = int.Parse(Value()); break;
                        case "--preview-timeout": options.PreviewTimeoutSeconds = int.Parse(Value()); break;
                        case "--auto-start": break;
                        case "--gui": break;
                        case "--help": Console.WriteLine("CodeWalker.ZoneBlendBuilder.exe --input FOLDER_OR_MANIFEST [--output FOLDER] [--blender EXE] [--addons FOLDER] [--originals XML_FOLDER] [--api ADDRESS] [--no-previews] [--overwrite] [--import-timeout SECONDS] [--preview-timeout SECONDS]"); return 0;
                        default: throw new ArgumentException("Option inconnue : " + args[i]);
                    }
                }
                if (string.IsNullOrWhiteSpace(options.Output)) options.Output = DefaultOutput(options.Input);
                if (gui)
                {
                    Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new BuilderForm(options,args.Contains("--auto-start"))); return 0;
                }
                using (var cancel = new CancellationTokenSource())
                {
                    Console.CancelKeyPress += (_,e)=> {e.Cancel = true; cancel.Cancel();};
                    var result = Builder.RunAsync(options,Console.WriteLine,cancel.Token).GetAwaiter().GetResult();
                    return result.Cancelled ? 2 : result.Failed > 0 ? 1 : 0;
                }
            }
            catch (Exception ex) { if (gui) MessageBox.Show(ex.Message,"Zone Blend Builder",MessageBoxButtons.OK,MessageBoxIcon.Warning); else Console.Error.WriteLine(ex); return 1; }
        }
    }

    public sealed class BuilderForm : Form
    {
        readonly BuildOptions options;
        readonly TableLayoutPanel fields = new TableLayoutPanel {Dock = DockStyle.Top,AutoSize = true,ColumnCount = 3,Padding = new Padding(8)};
        readonly TextBox input = new TextBox(), output = new TextBox(), blender = new TextBox(), addons = new TextBox(), originals = new TextBox(), api = new TextBox();
        readonly CheckBox previews = new CheckBox {Text = "Générer les aperçus dans un processus séparé",AutoSize = true};
        readonly CheckBox skip = new CheckBox {Text = "Ignorer les .blend déjà présents",AutoSize = true};
        readonly NumericUpDown importLimit = new NumericUpDown {Minimum = 1,Maximum = 240,Width = 80};
        readonly NumericUpDown previewLimit = new NumericUpDown {Minimum = 10,Maximum = 600,Width = 80};
        readonly Button start = new Button {Text = "Générer les .blend",AutoSize = true}, stop = new Button {Text = "Annuler",Enabled = false,AutoSize = true};
        readonly TextBox log = new TextBox {Dock = DockStyle.Fill,Multiline = true,ScrollBars = ScrollBars.Both,ReadOnly = true,WordWrap = false};
        readonly Label status = new Label {Dock = DockStyle.Bottom,AutoSize = true,Padding = new Padding(8)};
        CancellationTokenSource cancellation;
        public BuilderForm(BuildOptions settings, bool autoStart = false)
        {
            options = settings; Text = "CodeWalker — Génération de fichiers Blender"; Size = new Size(980,720); MinimumSize = new Size(780,580);
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,180)); fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100)); fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,85));
            void PathRow(string label,TextBox text,bool executable = false)
            {
                text.Dock = DockStyle.Fill; int row = fields.RowCount++;
                fields.Controls.Add(new Label {Text = label,AutoSize = true,Anchor = AnchorStyles.Left},0,row); fields.Controls.Add(text,1,row);
                var browse = new Button {Text = "Choisir…",AutoSize = true}; fields.Controls.Add(browse,2,row);
                browse.Click += (_,e)=> {
                    if (executable) {using (var dialog = new OpenFileDialog {Filter = "Blender|blender.exe",FileName = text.Text}) if (dialog.ShowDialog(this) == DialogResult.OK) text.Text = dialog.FileName;}
                    else {using (var dialog = new FolderBrowserDialog {SelectedPath = Directory.Exists(text.Text) ? text.Text : ""}) if (dialog.ShowDialog(this) == DialogResult.OK) {text.Text = dialog.SelectedPath; if (text == input && string.IsNullOrWhiteSpace(output.Text)) output.Text = Program.DefaultOutput(text.Text);}}
                };
            }
            PathRow("Packages CodeWalker",input); PathRow("Sortie des .blend",output); PathRow("Exécutable Blender",blender,true);
            PathRow("Dossier addons (optionnel)",addons); PathRow("XML HD (sinon API RageQuit)",originals);
            int apiRow = fields.RowCount++; fields.Controls.Add(new Label {Text = "Adresse API RageQuit",AutoSize = true},0,apiRow); api.Dock = DockStyle.Fill; fields.Controls.Add(api,1,apiRow);
            var flags = new FlowLayoutPanel {AutoSize = true,Dock = DockStyle.Top,Padding = new Padding(8)};
            flags.Controls.AddRange(new Control[]{previews,skip,new Label{Text="Import : minutes",AutoSize=true},importLimit,new Label{Text="Aperçus : secondes",AutoSize=true},previewLimit});
            var actions = new FlowLayoutPanel {AutoSize = true,Dock = DockStyle.Top,Padding = new Padding(8)};
            var open = new Button {Text = "Ouvrir la sortie",AutoSize = true}; actions.Controls.AddRange(new Control[]{start,stop,open});
            var explanation = new Label {Dock = DockStyle.Top,AutoSize = true,Padding = new Padding(8),Text = "Un .blend par bâtiment : trois instances à la racine, sources modifiables et textures empaquetées.\nLe fichier est enregistré avant les aperçus. Sollumz et Blender doivent être installés."};
            var top = new Panel {Dock = DockStyle.Top,AutoSize = true}; top.Controls.Add(actions); top.Controls.Add(flags); top.Controls.Add(fields); top.Controls.Add(explanation);
            Controls.Add(log); Controls.Add(top); Controls.Add(status);
            input.Text = options.Input; output.Text = options.Output; blender.Text = options.Blender; addons.Text = options.Addons; originals.Text = options.Originals; api.Text = options.Api;
            previews.Checked = options.Previews; skip.Checked = options.SkipExisting;
            importLimit.Value = Math.Max(1,Math.Min(240,options.ImportTimeoutSeconds / 60)); previewLimit.Value = Math.Max(10,Math.Min(600,options.PreviewTimeoutSeconds));
            start.Click += async (_,e)=> await Build(); stop.Click += (_,e)=>cancellation?.Cancel();
            open.Click += (_,e)=> {if (Directory.Exists(output.Text)) Process.Start(new ProcessStartInfo(output.Text){UseShellExecute = true});};
            FormClosing += (_,e)=> { if (cancellation != null) {cancellation.Cancel(); e.Cancel = true; status.Text = "Arrêt du processus Blender… Fermer après l'arrêt.";} };
            if (autoStart) Shown += async (_,e)=> await Build();
            status.Text = "Prêt. L'API RageQuit est nécessaire si aucun dossier XML HD n'est sélectionné.";
        }
        async System.Threading.Tasks.Task Build()
        {
            if (cancellation != null) return;
            options.Input = input.Text; options.Output = output.Text; options.Blender = blender.Text; options.Addons = addons.Text; options.Originals = originals.Text; options.Api = api.Text;
            options.Previews = previews.Checked; options.SkipExisting = skip.Checked; options.ImportTimeoutSeconds = (int)importLimit.Value * 60; options.PreviewTimeoutSeconds = (int)previewLimit.Value;
            fields.Enabled = false; start.Enabled = false; stop.Enabled = true;
            using (cancellation = new CancellationTokenSource())
            {
                try
                {
                    Program.Save(options);
                    var progress = new Progress<string>(message=> {if (IsDisposed) return; if (log.TextLength > 180000) log.Text = log.Text.Substring(log.TextLength-90000); log.AppendText(message + Environment.NewLine); status.Text = message;});
                    var result = await Builder.RunAsync(options,message=>((IProgress<string>)progress).Report(message),cancellation.Token);
                    status.Text = (result.Cancelled ? "Annulé. " : "Terminé. ") + result.Built + " .blend disponibles, " + result.Failed + " échecs, " + result.Skipped + " ignorés.";
                }
                catch (OperationCanceledException) {status.Text = "Annulé.";}
                catch (Exception ex) {log.AppendText(ex + Environment.NewLine); status.Text = ex.Message;}
                finally {fields.Enabled = true; start.Enabled = true; stop.Enabled = false;}
            }
            cancellation = null;
        }
    }
}
