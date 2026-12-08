using System.Diagnostics.CodeAnalysis;

namespace CimFlow.Example;

/// <summary>
/// Parsed and validated command line arguments.
/// </summary>
public sealed record CommandLineArguments(
    Uri BaseUrl,
    string Username,
    string Password,
    string OutputDirectory,
    string FilePath,
    TimeSpan Timeout,
    bool UniqueName)
{
    public const string Usage = "Usage: CimFlow.Example --url <base-url> --username <username> --password <password> --output-dir <dir> [--timeout-minutes <minutes>] [--no-unique-name] <file>";

    public static bool TryParse(
        string[] args,
        [NotNullWhen(true)] out CommandLineArguments? result,
        [NotNullWhen(false)] out string? error)
    {
        result = null;

        var options = new Dictionary<string, string>();
        string? filePath = null;
        var uniqueName = true;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--no-unique-name")
            {
                uniqueName = false;
            }
            else if (args[i] is "--url" or "--username" or "--password" or "--output-dir" or "--timeout-minutes" && i + 1 < args.Length)
            {
                options[args[i]] = args[++i];
            }
            else if (!args[i].StartsWith("--") && filePath is null)
            {
                filePath = args[i];
            }
            else
            {
                return Fail($"Unknown or incomplete argument: {args[i]}\n{Usage}", out error);
            }
        }

        if (!options.TryGetValue("--url", out var url) || !options.TryGetValue("--username", out var username) ||
            !options.TryGetValue("--password", out var password) || !options.TryGetValue("--output-dir", out var outputDirectory) ||
            filePath is null)
        {
            return Fail(Usage, out error);
        }

        var timeoutMinutes = 10;
        if (options.TryGetValue("--timeout-minutes", out var timeoutArg) && (!int.TryParse(timeoutArg, out timeoutMinutes) || timeoutMinutes <= 0))
        {
            return Fail($"Invalid timeout: {timeoutArg}. Must be a positive whole number of minutes.", out error);
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var baseUrl))
        {
            return Fail($"Invalid URL: {url}", out error);
        }

        if (!File.Exists(filePath))
        {
            return Fail($"File not found: {filePath}", out error);
        }

        result = new CommandLineArguments(
            baseUrl, username, password, outputDirectory, filePath, TimeSpan.FromMinutes(timeoutMinutes), uniqueName);

        error = null;
        return true;
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
