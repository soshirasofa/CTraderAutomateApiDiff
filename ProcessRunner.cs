using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

internal static class ProcessRunner
{
    public static async Task RunDotNetAsync(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process =
            Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start dotnet process.");

        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var error = await errorTask;

        if (process.ExitCode != 0)
        {
            var message = string.Join(
                Environment.NewLine,
                new[] { output.Trim(), error.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s))
            );
            throw new InvalidOperationException(
                $"dotnet {arguments.FirstOrDefault()} failed with exit code {process.ExitCode}.{Environment.NewLine}{message}"
            );
        }
    }
}
