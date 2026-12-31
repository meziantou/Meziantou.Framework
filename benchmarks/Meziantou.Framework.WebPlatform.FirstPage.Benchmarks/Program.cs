using System.Diagnostics;
using System.Globalization;
using Meziantou.Framework.WebPlatform.FirstPage.Benchmarks;

// Measures the first page that a process renders. BenchmarkDotNet measures the code once it is warm: here, each
// measurement is the first operation of a new process, so it includes the JIT compilation and the static initialization.
//
// Usage (the environment variables, such as DOTNET_TieredPGO, are given to the processes):
//   dotnet run -c Release                          runs every scenario in 10 processes, and shows the medians
//   dotnet run -c Release -- <processes>           runs every scenario in this number of processes
//   dotnet run -c Release -- <processes> <output> <page>   runs one scenario (pdf or png; see FirstPage.PageNames)
//   dotnet run -c Release -- render <output> <page>        renders the page in this process
return args switch
{
    ["render", var output, var page] => FirstPage.Render(output, page),
    [] => RunAll(processes: 10),
    [var processes] => RunAll(ParseProcesses(processes)),
    [var processes, var output, var page] => RunScenarios(ParseProcesses(processes), [(output, page)]),
    _ => throw new ArgumentException("Unknown arguments: see the comments of Program.cs", nameof(args)),
};

static int ParseProcesses(string value) => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);

static int RunAll(int processes)
    => RunScenarios(processes, [.. FirstPage.Outputs.SelectMany(output => FirstPage.PageNames.Select(page => (output, page)))]);

static int RunScenarios(int processes, (string Output, string Page)[] scenarios)
{
    var results = scenarios.ToDictionary(scenario => scenario, _ => new List<FirstPageResult>());

    // The scenarios are interleaved, so that a change of the load of the machine does not affect only one of them. The
    // first process of each scenario is ignored: it reads the assemblies from the disk.
    for (var i = 0; i <= processes; i++)
    {
        foreach (var scenario in scenarios)
        {
            var result = StartProcess(scenario.Output, scenario.Page);
            if (i > 0)
            {
                results[scenario].Add(result);
            }
        }
    }

    Console.WriteLine("| Output | Page | First page (ms) | JIT (ms) | Methods | Allocated (KB) | Second page (ms) | Whole process (ms) |");
    Console.WriteLine("|---|---|---:|---:|---:|---:|---:|---:|");
    foreach (var ((output, page), values) in results)
    {
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {output} | {page} | {Median(values, value => value.FirstPage):F1} | {Median(values, value => value.JitTime):F1} | {Median(values, value => value.CompiledMethods):F0} | {Median(values, value => value.AllocatedBytes) / 1024:F0} | {Median(values, value => value.SecondPage):F1} | {Median(values, value => value.WholeProcess):F1} |"));
    }

    return 0;
}

static double Median(List<FirstPageResult> results, Func<FirstPageResult, double> selector)
{
    var values = results.Select(selector).Order().ToArray();
    var middle = values.Length / 2;
    return values.Length % 2 == 0 ? (values[middle - 1] + values[middle]) / 2 : values[middle];
}

static FirstPageResult StartProcess(string output, string page)
{
    var startInfo = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, UseShellExecute = false };

    // The process is the dotnet host when the application is started with "dotnet <assembly>"
    if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
    {
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, typeof(FirstPage).Assembly.GetName().Name + ".dll"));
    }

    startInfo.ArgumentList.Add("render");
    startInfo.ArgumentList.Add(output);
    startInfo.ArgumentList.Add(page);

    var start = Stopwatch.GetTimestamp();
    using var process = Process.Start(startInfo)!;
    var text = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    var elapsed = Stopwatch.GetElapsedTime(start);
    if (process.ExitCode is not 0)
        throw new InvalidOperationException($"The process that renders the page exited with the code {process.ExitCode}");

    return FirstPageResult.Parse(text) with { WholeProcess = elapsed.TotalMilliseconds };
}
