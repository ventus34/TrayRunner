using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

internal static class Fixture
{
    private static int Main(string[] args)
    {
        switch (args[0])
        {
            case "partial":
                Console.Write("before timeout");
                Console.Out.Flush();
                Thread.Sleep(15000);
                return 0;
            case "large":
                Console.Write("FAILTOKEN" + new string('x', 150000));
                return 0;
            case "output":
                Console.Out.Write("alpha");
                Console.Error.Write("beta");
                return 0;
            case "unicode":
                Console.OutputEncoding = new UTF8Encoding(false);
                Console.Out.Write("Zażółć");
                return 0;
            case "sleep":
                if (args.Length > 2)
                    File.WriteAllText(args[2], "started");
                Thread.Sleep(Int32.Parse(args[1]));
                return 0;
            case "spawn":
                using (var child = Process.Start(new ProcessStartInfo
                {
                    FileName = Process.GetCurrentProcess().MainModule.FileName,
                    Arguments = "sleep 6000",
                    UseShellExecute = false,
                    CreateNoWindow = true
                }))
                    File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spawned.pid"), child.Id.ToString());
                Console.Write("parent exited");
                return 0;
            case "write":
                File.WriteAllText(args[1], "ok");
                return 0;
            default:
                return 3;
        }
    }
}
