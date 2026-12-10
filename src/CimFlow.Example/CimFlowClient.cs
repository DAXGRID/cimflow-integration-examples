using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;

namespace CimFlow.Example;

/// <summary>
/// A single entry returned when listing a folder with <c>?json</c>, e.g.
/// <c>{ "name": "equipment_26112026_1795767832_output.zip", "lastWriteTimeUtc": "2026-11-27T08:27:06Z", "fileSizeBytes": 50450374, "fileSize": "48.1 MB", "isDirectory": false }</c>.
/// </summary>
public sealed record CimFlowFileEntry(string Name, DateTimeOffset LastWriteTimeUtc, long FileSizeBytes, string FileSize, bool IsDirectory);

public sealed class CimFlowException(string message) : Exception(message);

public enum ProcessingStatus
{
    /// <summary>Both result files are present in /output.</summary>
    Succeeded,

    /// <summary>The uploaded file ended up in /error_archive, e.g. missing files or unexpected encoding.</summary>
    Failed,

    /// <summary>Nothing showed up in /output or /error_archive within the timeout.</summary>
    TimedOut,
}

/// <summary>
/// Minimal client for the CimFlow file server. Each environment (test, production) has its own
/// base URL and Basic auth credentials; no other headers are required.
///
/// Error handling follows the CimFlow guidance:
/// <list type="bullet">
///   <item>401 Unauthorized: wrong credentials, fail immediately.</item>
///   <item>403 Forbidden: IP not whitelisted, fail immediately.</item>
///   <item>500 Internal Server Error: retry a few times, contact CimFlow if it keeps failing.</item>
///   <item>503 Service Unavailable: retry with an increasing delay (maintenance).</item>
///   <item>Network errors: retry a few times.</item>
/// </list>
/// </summary>
public sealed class CimFlowClient(Uri baseUrl, string username, string password) : IDisposable
{
    public const string InputFolder = "/input";
    public const string OutputFolder = "/output";
    public const string ErrorArchiveFolder = "/error_archive";

    /// <summary>Attempts per request when CimFlow answers 500/503 or the network fails. CimFlow recommends 3-5.</summary>
    public const int MaxAttempts = 5;

    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http = new()
    {
        BaseAddress = baseUrl,
        // Uploads can be up to ~10 GB, so don't let HttpClient cut them off.
        // Use the CancellationToken to control how long you're willing to wait.
        Timeout = Timeout.InfiniteTimeSpan,
        DefaultRequestHeaders =
        {
            Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"))),
        },
    };

    /// <summary>
    /// Names of the result files CimFlow writes to /output for an uploaded file:
    /// <c>{name}_output.zip</c> (the data) and <c>{name}_quality_assesment.zip</c> (metrics, validation errors).
    /// The spelling "assesment" matches what CimFlow produces.
    /// </summary>
    public static string[] ResultFileNames(string uploadedFileName)
    {
        var name = Path.GetFileNameWithoutExtension(uploadedFileName);
        return [$"{name}_output.zip", $"{name}_quality_assesment.zip"];
    }

    /// <summary>
    /// Uploads a local file to /input as multipart/form-data (field <c>data</c>) under the given name.
    /// Uploading with an existing name overwrites the old file. Files are processed in upload order.
    /// </summary>
    public async Task UploadAsync(string localFilePath, string remoteFileName, CancellationToken cancellationToken = default)
    {
        using var response = await SendWithRetryAsync(() =>
        {
            // A new stream per attempt, so retries start from the beginning of the file.
            var file = new StreamContent(File.OpenRead(localFilePath));
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            return new HttpRequestMessage(HttpMethod.Post, InputFolder)
            {
                Content = new MultipartFormDataContent { { file, "data", remoteFileName } },
                // Send the headers first, so CimFlow can answer 401/403 before the whole file is sent.
                // Otherwise the server closes the connection mid-upload and the real status is lost.
                Headers = { ExpectContinue = true },
            };
        }, cancellationToken);
    }

    public async Task<List<CimFlowFileEntry>> ListAsync(string folder, CancellationToken cancellationToken = default)
    {
        using var response = await SendWithRetryAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{folder}?json"), cancellationToken);

        return await response.Content.ReadFromJsonAsync<List<CimFlowFileEntry>>(cancellationToken) ?? [];
    }

    /// <summary>
    /// Downloads a file. If the connection drops while the body is being read, the download starts over
    /// from the beginning, up to <see cref="MaxAttempts"/> times.
    /// </summary>
    public async Task DownloadAsync(string folder, string remoteFileName, string localFilePath, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Failures before the body starts (status codes, connection errors) are retried by SendWithRetryAsync.
            using var response = await SendWithRetryAsync(
                () => new HttpRequestMessage(HttpMethod.Get, $"{folder}/{Uri.EscapeDataString(remoteFileName)}"),
                cancellationToken,
                HttpCompletionOption.ResponseHeadersRead);

            try
            {
                // File.Create truncates, so a partial file from a failed attempt is overwritten.
                await using var destination = File.Create(localFilePath);
                await response.Content.CopyToAsync(destination, cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException && attempt < MaxAttempts)
            {
                var delay = InitialRetryDelay * attempt;

                Console.WriteLine($"Download attempt {attempt}/{MaxAttempts} of {remoteFileName} failed ({ex.GetBaseException().Message}). " +
                                  $"Retrying in {delay.TotalSeconds:0}s.");
                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    /// <summary>Polls /error_archive and /output until the uploaded file has been processed.</summary>
    public async Task<ProcessingStatus> WaitForResultAsync(string uploadedFileName, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var resultFileNames = ResultFileNames(uploadedFileName);
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            var errors = await ListAsync(ErrorArchiveFolder, cancellationToken);
            if (errors.Any(e => e.Name == uploadedFileName))
            {
                return ProcessingStatus.Failed;
            }

            var outputs = await ListAsync(OutputFolder, cancellationToken);
            if (resultFileNames.All(name => outputs.Any(e => e.Name == name)))
            {
                return ProcessingStatus.Succeeded;
            }

            await Task.Delay(PollInterval, cancellationToken);
        }

        return ProcessingStatus.TimedOut;
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        Func<HttpRequestMessage> createRequest,
        CancellationToken cancellationToken,
        HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = createRequest();

            // Prefer HTTP/2. Over HTTP/1.1, if CimFlow rejects an upload part-way (e.g. 401/403/413),
            // the connection is closed and we only see "broken pipe" instead of the status code.
            request.Version = HttpVersion.Version20;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;

            string reason;
            try
            {
                var response = await _http.SendAsync(request, completionOption, cancellationToken);
                var status = response.StatusCode;

                if (status == HttpStatusCode.OK)
                {
                    return response;
                }

                response.Dispose();
                reason = $"{(int)status} {status}";

                if (status is not (HttpStatusCode.InternalServerError or HttpStatusCode.ServiceUnavailable) || attempt == MaxAttempts)
                {
                    throw new CimFlowException(status switch
                    {
                        HttpStatusCode.Unauthorized => "CimFlow rejected the credentials (401 Unauthorized).",
                        HttpStatusCode.Forbidden => "CimFlow blocked the request (403 Forbidden). Is your outgoing IP whitelisted?",
                        _ => $"CimFlow returned {reason} for {request.Method} {request.RequestUri} after {attempt} attempt(s). " +
                             "Contact CimFlow if this keeps happening.",
                    });
                }
            }
            catch (HttpRequestException ex) when (attempt < MaxAttempts)
            {
                reason = $"network error: {ex.GetBaseException().Message}";
            }

            // Linear backoff: 1x, 2x, 3x ... the initial delay.
            var delay = InitialRetryDelay * attempt;

            Console.WriteLine($"Attempt {attempt}/{MaxAttempts} failed ({reason}). Retrying in {delay.TotalSeconds:0}s.");
            await Task.Delay(delay, cancellationToken);
        }
    }

    public void Dispose() => _http.Dispose();
}
