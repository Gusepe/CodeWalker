using CodeWalker.ZoneBlendBuilder;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

static class Program
{
    static int checks;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static void Check(bool condition,string message) { if (!condition) throw new Exception(message); checks++; }
    [DllImport("shell32.dll",SetLastError = true)] static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)]string command,out int count);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr pointer);
    static string[] Parse(string arguments)
    {
        var pointer = CommandLineToArgvW("test " + arguments,out int count);
        try {return Enumerable.Range(1,count-1).Select(i=>Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer,i*IntPtr.Size))).ToArray();}
        finally {LocalFree(pointer);}
    }
    sealed class FakeRunner : IPhaseRunner
    {
        public bool PreviewFail,ImportFail,CancelPreview; public int Calls; public CancellationTokenSource Cancel;
        public string LockReport; public FileStream Lease;
        public async Task RunAsync(PhaseRequest phase,Action<string> log,CancellationToken token)
        {
            Calls++;
            var args = Parse(phase.Arguments);
            string Arg(string key) => args[Array.IndexOf(args,key)+1];
            string mode = Arg("--phase");
            if (mode == "previews" && LockReport != null) Lease = new FileStream(LockReport,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            if (mode == "import" && ImportFail)
            {File.WriteAllText(Arg("--result"),"{\"success\":false,\"error\":\"Actionable worker error\"}");throw new InvalidOperationException("Import failed before save");}
            if (mode == "previews" && PreviewFail) throw new TimeoutException("Preview timed out");
            if (mode == "previews" && CancelPreview) {Cancel.Cancel();token.ThrowIfCancellationRequested();}
            await Task.Delay(20,token);
            File.WriteAllText(Arg("--output"),mode == "import" ? "valid imported asset" : "valid asset with previews");
            File.WriteAllText(Arg("--result"),Json.Serialize(new {success = true,objects = 9,packed_images = 3,catalog_id = Arg("--catalog-id") == "" ? "f37d2b60-ff48-49d7-a7de-a171e3943724" : Arg("--catalog-id"),warnings = new string[0]}));
        }
    }
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--sleep") {File.WriteAllText(args[1],Process.GetCurrentProcess().Id.ToString());Thread.Sleep(30000);return 0;}
        try {Run().GetAwaiter().GetResult(); Console.WriteLine("PASS: " + checks + " blend builder checks."); return 0;}
        catch (Exception ex) {Console.Error.WriteLine(ex); return 1;}
    }
    static async Task Run()
    {
        string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"cases",Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        foreach (var value in new[] {"",@"C:\a path\",@"x\""quoted", "a&b | c", "modèle"})
            Check(Parse(Builder.Quote(value)).Single() == value,"Windows argument escaping failed: " + value);
        using (var form = new BuilderForm(new BuildOptions()))
        {form.CreateControl();Check(form.Text.Contains("Blender"),"Builder UI failed to initialize.");}
        SynchronizationContext.SetSynchronizationContext(null);
        string package = Path.Combine(root,"package"); Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package,"manifest.json"),"{\"schema\":\"ragequit.zone-package\",\"version\":3,\"name\":\"building_2\"}");
        string failed = Path.Combine(root,"failed.partial"); Directory.CreateDirectory(failed); File.WriteAllText(Path.Combine(failed,"FAILED.txt"),"failed");
        string output = Path.Combine(root,"blends");
        Check(Builder.Discover(root,root).Count(i=>i.Status == "pending") == 1,"Packages inside a shared library root were skipped.");
        var options = new BuildOptions {Input = root,Output = output,Blender = Assembly.GetExecutingAssembly().Location};
        var fake = new FakeRunner {PreviewFail = true};
        var report = await Builder.RunAsync(options,null,CancellationToken.None,fake);
        string blend = Path.Combine(output,"building_2.blend");
        Check(File.ReadAllText(blend) == "valid imported asset","Preview timeout damaged the published asset.");
        Check(report.Built == 1 && report.Skipped == 1 && report.Failed == 0,"Wrong timeout/failed-export summary.");
        Check(report.Items.Single(i=>i.Name == "building_2").Status == "built_with_warnings","Preview timeout was not reported.");
        Check(File.ReadAllText(Path.Combine(output,"blender_assets.cats.txt")).Contains("CodeWalker/building_2"),"Asset catalog missing.");
        string catalog = Path.Combine(output,"blender_assets.cats.txt");
        var artistEntries = "# Artists\r\nVERSION 1\r\n\r\na27f90c5-3991-440a-88c7-af336ab9ae4e:Production/Props:Props\r\n";
        File.WriteAllText(catalog,artistEntries);
        fake = new FakeRunner();
        report = await Builder.RunAsync(options,null,CancellationToken.None,fake);
        Check(fake.Calls == 0 && report.Skipped == 2,"Existing blends were rebuilt without permission.");
        options.SkipExisting = false; fake = new FakeRunner {ImportFail = true};
        report = await Builder.RunAsync(options,null,CancellationToken.None,fake);
        Check(report.Failed == 1 && File.ReadAllText(blend) == "valid imported asset","Failed import replaced an existing blend.");
        Check(report.Items.Single(i=>i.Name == "building_2").Warning.Contains("Actionable worker error"),"Worker diagnostics did not reach the build report.");
        fake = new FakeRunner();
        report = await Builder.RunAsync(options,null,CancellationToken.None,fake);
        Check(report.Built == 1 && File.ReadAllText(blend) == "valid asset with previews","Completed preview file was not published.");
        Check(File.ReadAllLines(Path.Combine(output,"blender_assets.cats.txt")).Count(l=>l.Contains("CodeWalker/building_2")) == 1,"Catalog entry duplicated.");
        Check(File.ReadAllText(catalog).StartsWith(artistEntries),"Existing artist entries changed.");
        string customCatalog = artistEntries + "a27f90c5-3991-440a-88c7-af336ab9ae4f:CodeWalker/building_2:Artist label";
        File.WriteAllText(catalog,customCatalog);
        fake = new FakeRunner {LockReport = Path.Combine(output,"build-report.json")};
        try
        {
            report = await Builder.RunAsync(options,null,CancellationToken.None,fake);
            Check(report.Built == 1 && Json.DeserializeObject(File.ReadAllText(fake.LockReport)) != null,"A report reader blocked an otherwise successful build.");
            Check(File.ReadAllText(catalog) == customCatalog && report.Items[0].Status == "built","Existing catalog UUID was not reused by the worker.");
        }
        finally {fake.Lease?.Dispose();}
        using (var cancel = new CancellationTokenSource())
        {
            fake = new FakeRunner {Cancel = cancel,CancelPreview = true};
            report = await Builder.RunAsync(options,null,cancel.Token,fake);
            Check(report.Cancelled && report.Built == 1 && File.ReadAllText(blend) == "valid imported asset","Cancellation lost an imported asset.");
        }
        // Actual child-process termination, independent of the Blender renderer.
        foreach (bool cancelProcess in new[] {false,true})
        {
            string pidFile = Path.Combine(root,cancelProcess ? "cancel.pid" : "timeout.pid");
            using (var cancel = new CancellationTokenSource())
            {
                var watch = Stopwatch.StartNew();
                if (cancelProcess) cancel.CancelAfter(1500);
                bool stopped = false;
                try {await new BlenderPhaseRunner().RunAsync(new PhaseRequest {Executable = Assembly.GetExecutingAssembly().Location,
                    Arguments = "--sleep " + Builder.Quote(pidFile),Log = pidFile + ".log",TimeoutSeconds = cancelProcess ? 30 : 1},null,cancel.Token);}
                catch (TimeoutException) {stopped = !cancelProcess;}
                catch (OperationCanceledException) {stopped = cancelProcess;}
                Check(stopped && watch.Elapsed.TotalSeconds < 7,"Blender process timeout/cancellation was not bounded.");
                bool alive = false;
                if (File.Exists(pidFile)) {try {using (var child = Process.GetProcessById(int.Parse(File.ReadAllText(pidFile)))) alive = !child.HasExited;} catch (ArgumentException) {}}
                Check(!alive,"Timed out Blender process was left running.");
            }
        }
        using (var lease = new FileStream(Path.Combine(output,"logs","builder.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        using (var cancel = new CancellationTokenSource(150))
        {
            fake = new FakeRunner(); bool stopped = false;
            try {await Builder.RunAsync(options,null,cancel.Token,fake);} catch (OperationCanceledException) {stopped = true;}
            Check(stopped && fake.Calls == 0,"A second build did not wait for the output-directory lock.");
        }
    }
}
