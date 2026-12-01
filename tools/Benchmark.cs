using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

internal static class Benchmark
{
    static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\')
            {
                slashes++;
                continue;
            }

            text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            text.Append(c);
            slashes = 0;
        }

        return text.Append('\\', slashes * 2).Append('"').ToString();
    }

    static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Benchmark.exe PROGRAM SOURCE DEST [analysis options]");
            return 2;
        }

        var si = new ProcessStartInfo(Path.GetFullPath(args[0]), string.Join(" ", args.Skip(1).Select(Quote)))
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        si.EnvironmentVariables["PATH"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32");
        var clock = Stopwatch.StartNew();
        long peak = 0;
        using (var p = Process.Start(si))
        {
            do
            {
                try
                {
                    p.Refresh();
                    peak = Math.Max(peak, p.PeakWorkingSet64);
                }
                catch (InvalidOperationException)
                {
                    break;
                }
            }
            while (!p.WaitForExit(25));
            p.WaitForExit();
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "elapsed_s={0:F3}  peak_working_set_MiB={1:F2}  exit={2}", clock.Elapsed.TotalSeconds, peak / 1048576.0, p.ExitCode));
            return p.ExitCode;
        }
    }
}
