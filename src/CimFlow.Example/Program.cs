namespace CimFlow.Example;

/// <summary>
/// Uploads a file to CimFlow, waits for it to be processed and downloads the result files to a local folder.
///
/// This is for demonstration purposes only, and is not a CLI tool that is supported by DAX.
///
/// Usage:
///   dotnet run -- --url &lt;base-url&gt; --username &lt;username&gt; --password &lt;password&gt; --output-dir &lt;dir&gt; [--timeout-minutes &lt;minutes&gt;] [--no-unique-name] &lt;file&gt;
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (!CommandLineArguments.TryParse(args, out var arguments, out var error))
        {
            return Fail(error);
        }

        var (baseUrl, username, password, outputDirectory, filePath, timeout, uniqueName) = arguments;

        // By default every upload gets a unique name like equipment_10122026_1796897950.zip, since uploading with an
        // existing name overwrites the old file. That way the local file can always be named the same.
        // Pass --no-unique-name to upload the file under its own name instead.
        var now = DateTimeOffset.UtcNow;
        var remoteFileName = uniqueName
            ? $"{Path.GetFileNameWithoutExtension(filePath)}_{now:ddMMyyyy}_{now.ToUnixTimeSeconds()}{Path.GetExtension(filePath)}"
            : Path.GetFileName(filePath);

        using var client = new CimFlowClient(baseUrl, username, password);

        try
        {
            Console.WriteLine($"Uploading {filePath} as {remoteFileName}...");
            await client.UploadAsync(filePath, remoteFileName);

            Console.WriteLine("Waiting for CimFlow to process the file...");

            switch (await client.WaitForResultAsync(remoteFileName, timeout))
            {
                case ProcessingStatus.Succeeded:
                    Directory.CreateDirectory(outputDirectory);

                    foreach (var name in CimFlowClient.ResultFileNames(remoteFileName))
                    {
                        var localPath = Path.Combine(outputDirectory, name);
                        Console.WriteLine($"Downloading {name} to {localPath}...");
                        await client.DownloadAsync(CimFlowClient.OutputFolder, name, localPath);
                    }

                    Console.WriteLine("Done.");
                    return 0;
                case ProcessingStatus.Failed:
                    return Fail($"CimFlow could not process {remoteFileName}; it was moved to {CimFlowClient.ErrorArchiveFolder}. " +
                                "Check the file for e.g. missing files or unexpected encoding.");
                default:
                    return Fail($"No result for {remoteFileName} within {timeout.TotalMinutes:0} minutes. " +
                                $"It may still be processing; check {CimFlowClient.OutputFolder} and {CimFlowClient.ErrorArchiveFolder} later.");
            }
        }
        catch (CimFlowException ex)
        {
            return Fail(ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return Fail($"Request failed after {CimFlowClient.MaxAttempts} attempts: {ex.Message}");
        }
        catch (IOException ex)
        {
            return Fail($"Download failed after {CimFlowClient.MaxAttempts} attempts: {ex.Message}");
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
