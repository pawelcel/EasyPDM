using System.Diagnostics;
using System.Text.Json;

// The drawing stamp works on a PDF somebody uploaded, in a process of its own: this program,
// started once more with `--stamp-pdf`. The PDF reader goes down one level of the stack for every
// level of nesting in the file, and running out of stack is not an exception: it ends the process,
// which was the server, for everybody. The same file can also keep the reader busy or take its
// memory. Here the worst it can do is to stay without its stamp.
static class StampProcess
{
    private const string Argument = "--stamp-pdf";
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);
    private const string MemoryLimit = "0x80000000"; // 2 GB, in hexadecimal as .NET reads it

    private sealed record Request(string Path, string Target, double Width, double Height, List<DrawingStamp.Field> Fields);
    private sealed record Answer(int Stamped, int Pages);

    // In Program.cs, before anything of the server is set up.
    public static bool IsAsked(string[] args) => args is [Argument];

    public static int Run()
    {
        var request = JsonSerializer.Deserialize<Request>(Console.In.ReadToEnd())!;
        var stamped = DrawingStamp.Stamp(request.Path, request.Target, request.Width, request.Height, request.Fields, out var pages);
        Console.Out.Write(JsonSerializer.Serialize(new Answer(stamped, pages)));
        return 0;
    }

    public static async Task<(int Stamped, int Pages)> StampAsync(string path, string target, double width, double height, List<DrawingStamp.Field> fields)
    {
        var start = new ProcessStartInfo
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        // Installed, the program is one executable; in Docker and under the tests it is a DLL.
        var self = Environment.ProcessPath;
        if (self is not null && System.IO.Path.GetFileNameWithoutExtension(self) != "dotnet" && System.IO.Path.GetFileName(self).StartsWith("EasyPDM.Api", StringComparison.OrdinalIgnoreCase))
            start.FileName = self;
        else
        {
            start.FileName = self is not null && System.IO.Path.GetFileNameWithoutExtension(self) == "dotnet" ? self : "dotnet";
            start.ArgumentList.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "EasyPDM.Api.dll"));
        }
        start.ArgumentList.Add(Argument);
        start.Environment["DOTNET_GCHeapHardLimit"] = MemoryLimit;
        start.Environment["DOTNET_DbgEnableMiniDump"] = "0";

        using var process = Process.Start(start) ?? throw new InvalidOperationException("The stamping process did not start.");
        using var limit = new CancellationTokenSource(Limit);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = FirstLinesAsync(process.StandardError, limit.Token);
            try
            {
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new Request(path, target, width, height, fields)).AsMemory(), limit.Token);
                process.StandardInput.Close();
            }
            catch (IOException) { } // it ended already; why is in its errors
            await process.WaitForExitAsync(limit.Token);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"The PDF could not be read (the stamping process ended with {process.ExitCode}): {await errors}");
            var answer = JsonSerializer.Deserialize<Answer>(await output)!;
            return (answer.Stamped, answer.Pages);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"The PDF was not stamped within {Limit.TotalSeconds:0} seconds.");
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    // A stack overflow is reported with the whole stack: read to the end, kept only at the start.
    private static async Task<string> FirstLinesAsync(StreamReader reader, CancellationToken stop)
    {
        var kept = "";
        while (await reader.ReadLineAsync(stop) is { } line)
            if (kept.Length < 1000)
                kept += line + "\n";
        return kept.Trim();
    }
}
