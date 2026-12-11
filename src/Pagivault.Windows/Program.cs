using System;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Pagivault.Windows
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--document-worker") return DocumentWorker.RunChild();
            if (args.Length == 1 && args[0] == "--probe-worker")
            {
                try { DocumentWorker.Probe().GetAwaiter().GetResult(); return 0; }
                catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            }
            if (args.Length == 2 && args[0] == "--production-checks")
            {
                try { ProductionChecks.Run(args[1]).GetAwaiter().GetResult(); return 0; }
                catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            }
            if (args.Length == 1 && args[0] == "--version")
            {
                var metadata = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
                Console.WriteLine("Pagivault " + ((System.Reflection.AssemblyInformationalVersionAttribute)metadata[0]).InformationalVersion);
                return 0;
            }
            if (args.Length > 0 && Cli.Handles(args[0]))
                return Cli.Run(args).GetAwaiter().GetResult();
            if (args.Length == 3 && args[0] == "--render")
            {
                try
                {
                    using (var bitmap = SandboxDocument.RenderFile(ClassicPdf.ReadFile(args[1]), System.Threading.CancellationToken.None).GetAwaiter().GetResult())
                    {
                        using (var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write))
                            bitmap.Save(output, ImageFormat.Png);
                        Console.WriteLine("First raster {0} x {1}", bitmap.Width, bitmap.Height);
                    }
                    return 0;
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    return 1;
                }
            }
            if (args.Length == 2 && (args[0] == "--gate" || args[0] == "--self-test" || args[0] == "--ocr-self-test"))
            {
                try
                {
                    if (args[0] == "--gate")
                    {
                        Feasibility.Run(args[1]).GetAwaiter().GetResult();
                        Console.WriteLine(File.ReadAllText(Path.Combine(args[1], "result.txt")));
                    }
                    else if (args[0] == "--ocr-self-test") OcrRegression.Run(args[1]).GetAwaiter().GetResult();
                    else RegressionSuite.Run(args[1]).GetAwaiter().GetResult();
                    return 0;
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    return 1;
                }
            }
            if (args.Length == 3 && args[0] == "--ui-smoke")
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                int result = 0;
                using (var window = new Workbench(null, true))
                {
                    window.Shown += async delegate
                    {
                        try { await window.Smoke(args[1], args[2]); }
                        catch (Exception error) { Console.Error.WriteLine(error); result = 1; }
                        finally { window.Close(); }
                    };
                    Application.Run(window);
                }
                return result;
            }
#if PAGIVAULT_CLI
            if (args.Length == 0) { Cli.Help(); return 0; }
#endif
            if (args.Length > 1 || (args.Length == 1 && args[0].StartsWith("--", StringComparison.Ordinal)))
            {
                Console.WriteLine("Usage: Pagivault.exe [file.pdf] | --gate output-directory | --render input.pdf page.png");
                return 2;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Workbench(args.Length == 0 ? null : args[0]));
            return 0;
        }
    }
}
