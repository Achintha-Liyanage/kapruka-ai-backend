using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using KaprukaAgent.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace KaprukaAgent.Infrastructure.Services;

public class KaprukaMcpClient : IKaprukaMcpClient, IAsyncDisposable
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<KaprukaMcpClient> _logger;
    private readonly string _mcpBaseUrl;
    
    private readonly SemaphoreSlim _connectionSemaphore = new(1, 1);
    private readonly Dictionary<string, TaskCompletionSource<JsonElement>> _pendingRequests = new();
    
    private string? _postUrl;
    private string? _sessionId;
    private CancellationTokenSource? _connectionCts;
    private Task? _readTask;
    private bool _isInitialized;

    public KaprukaMcpClient(HttpClient httpClient, IConfiguration configuration, ILogger<KaprukaMcpClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
        
        // Default to public Kapruka MCP server
        var url = configuration["KaprukaMcp:BaseUrl"] ?? "https://mcp.kapruka.com/mcp";
        _mcpBaseUrl = url.TrimEnd('/');
        
        // Configure HttpClient headers
        _httpClient.DefaultRequestHeaders.Accept.Clear();
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "kapruka-agent-dotnet/1.0");
        _httpClient.Timeout = TimeSpan.FromSeconds(60); // Generous timeout for LLM server connections
    }

    public async Task<string> CallToolAsync(string toolName, Dictionary<string, object?> arguments, CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken);

        var requestId = Guid.NewGuid().ToString();
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_pendingRequests)
        {
            _pendingRequests[requestId] = tcs;
        }

        try
        {
            // Build MCP JSON-RPC 2.0 Request
            var requestPayload = new
            {
                jsonrpc = "2.0",
                id = requestId,
                method = "tools/call",
                @params = new
                {
                    name = toolName,
                    arguments = new Dictionary<string, object?>
                    {
                        { "params", arguments }
                    }
                }
            };

            _logger.LogInformation("Sending tool call: {ToolName} (Id: {RequestId})", toolName, requestId);
            
            using var request = new HttpRequestMessage(HttpMethod.Post, _postUrl)
            {
                Content = JsonContent.Create(requestPayload)
            };

            if (!string.IsNullOrEmpty(_sessionId))
            {
                request.Headers.Add("mcp-session-id", _sessionId);
            }
            
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("POST tool call failed: {StatusCode} - {ErrorBody}", response.StatusCode, errorBody);
                throw new HttpRequestException($"Failed to call tool: {response.StatusCode}. Details: {errorBody}");
            }

            // Check if response contains direct JSON-RPC body
            var responseMediaType = response.Content.Headers.ContentType?.MediaType;
            if (responseMediaType == "application/json" || responseMediaType == "text/event-stream")
            {
                var responseString = await response.Content.ReadAsStringAsync(cancellationToken);
                string jsonBody;

                if (responseMediaType == "text/event-stream" || responseString.Trim().StartsWith("event:"))
                {
                    // Parse SSE format
                    string? dataLine = null;
                    using (var reader = new StringReader(responseString))
                    {
                        string? line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.StartsWith("data:"))
                            {
                                dataLine = line.Substring(5).Trim();
                                break;
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(dataLine))
                    {
                        throw new InvalidOperationException($"Failed to find data event in POST response event-stream. Raw response: {responseString}");
                    }
                    jsonBody = dataLine;
                }
                else
                {
                    jsonBody = responseString;
                }

                var responseBody = JsonDocument.Parse(jsonBody).RootElement;
                _logger.LogDebug("Received direct tool call response: {Result}", responseBody.GetRawText());

                if (responseBody.TryGetProperty("error", out var errorProp) && errorProp.ValueKind != JsonValueKind.Null)
                {
                    var errorCode = errorProp.TryGetProperty("code", out var code) ? code.GetInt32() : 0;
                    var errorMsg = errorProp.TryGetProperty("message", out var msg) ? msg.GetString() : "Unknown error";
                    throw new Exception($"MCP Server Error ({errorCode}): {errorMsg}");
                }

                if (responseBody.TryGetProperty("result", out var resultProp))
                {
                    return ExtractTextFromResult(resultProp);
                }

                return ExtractTextFromResult(responseBody);
            }

            // Fallback: Wait for response to be pushed down the SSE stream
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(45)); // 45 seconds tool execution timeout
            
            var resultElement = await tcs.Task.WaitAsync(cts.Token);
            return ExtractTextFromResult(resultElement);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError("Tool call timed out: {ToolName} (Id: {RequestId})", toolName, requestId);
            throw new TimeoutException($"The tool call '{toolName}' timed out waiting for the MCP server response.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred during tool call: {ToolName}", toolName);
            throw;
        }
        finally
        {
            lock (_pendingRequests)
            {
                _pendingRequests.Remove(requestId);
            }
        }
    }

    private string ExtractTextFromResult(JsonElement resultElement)
    {
        if (resultElement.ValueKind == JsonValueKind.Object &&
            resultElement.TryGetProperty("content", out var contentProp) && 
            contentProp.ValueKind == JsonValueKind.Array)
        {
            var textParts = new List<string>();
            foreach (var element in contentProp.EnumerateArray())
            {
                if (element.TryGetProperty("type", out var typeProp) && typeProp.GetString() == "text" &&
                    element.TryGetProperty("text", out var textProp))
                {
                    textParts.Add(textProp.GetString() ?? "");
                }
            }
            return string.Join("\n", textParts);
        }
        
        return resultElement.GetRawText();
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_isInitialized && _readTask is { IsCompleted: false })
        {
            return;
        }

        await _connectionSemaphore.WaitAsync(cancellationToken);
        try
        {
            // Re-check state inside lock
            if (_isInitialized && _readTask is { IsCompleted: false })
            {
                return;
            }

            _logger.LogInformation("Establishing connection to Kapruka MCP at {Url}...", _mcpBaseUrl);
            
            // Clean up previous connection if any
            await CleanUpConnectionAsync();

            _connectionCts = new CancellationTokenSource();
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _connectionCts.Token);

            // In streamable-http:
            // 1. Post 'initialize' request first to get the Session ID
            _postUrl = _mcpBaseUrl;
            var initId = Guid.NewGuid().ToString();
            var initRequest = new
            {
                jsonrpc = "2.0",
                id = initId,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { },
                    clientInfo = new
                    {
                        name = "kapruka-shopping-agent",
                        version = "1.0.0"
                    }
                }
            };

            _logger.LogInformation("Sending MCP initialize request (Id: {InitId})", initId);
            
            using var initRequestMsg = new HttpRequestMessage(HttpMethod.Post, _postUrl)
            {
                Content = JsonContent.Create(initRequest)
            };
            
            using var initResponse = await _httpClient.SendAsync(initRequestMsg, linkedCts.Token);
            initResponse.EnsureSuccessStatusCode();

            // Extract the session ID from response headers
            string? sessionId = null;
            if (initResponse.Headers.TryGetValues("mcp-session-id", out var values))
            {
                sessionId = values.FirstOrDefault();
            }
            else if (initResponse.Headers.TryGetValues("Acp-Connection-Id", out var acpValues))
            {
                sessionId = acpValues.FirstOrDefault();
            }
            
            if (string.IsNullOrEmpty(sessionId))
            {
                _logger.LogWarning("No mcp-session-id or Acp-Connection-Id found in headers.");
            }
            else
            {
                _sessionId = sessionId;
                _logger.LogInformation("MCP session established with ID: {SessionId}", _sessionId);
            }

            // Parse response body
            string initJson;
            var initResponseMediaType = initResponse.Content.Headers.ContentType?.MediaType;
            var initResponseString = await initResponse.Content.ReadAsStringAsync(linkedCts.Token);
            
            if (initResponseMediaType == "text/event-stream" || initResponseString.Trim().StartsWith("event:"))
            {
                // Parse SSE format
                string? dataLine = null;
                using (var reader = new StringReader(initResponseString))
                {
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.StartsWith("data:"))
                        {
                            dataLine = line.Substring(5).Trim();
                            break;
                        }
                    }
                }
                
                if (string.IsNullOrEmpty(dataLine))
                {
                    throw new InvalidOperationException($"Failed to find data event in initialize response event-stream. Raw response: {initResponseString}");
                }
                initJson = dataLine;
            }
            else
            {
                initJson = initResponseString;
            }

            var initResponseBody = JsonDocument.Parse(initJson).RootElement;
            _logger.LogDebug("Received initialize response body: {Result}", initResponseBody.GetRawText());

            // 2. Establish the SSE GET stream, passing the session ID
            var sseRequest = new HttpRequestMessage(HttpMethod.Get, _mcpBaseUrl);
            sseRequest.Headers.Accept.Clear();
            sseRequest.Headers.Accept.ParseAdd("application/json, text/event-stream");
            if (!string.IsNullOrEmpty(_sessionId))
            {
                sseRequest.Headers.Add("mcp-session-id", _sessionId);
            }

            var sseResponse = await _httpClient.SendAsync(sseRequest, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token);
            sseResponse.EnsureSuccessStatusCode();

            var sseStream = await sseResponse.Content.ReadAsStreamAsync(linkedCts.Token);
            var streamReader = new StreamReader(sseStream);

            _logger.LogInformation("SSE Connection established for session {SessionId}", _sessionId);

            // Start background reader task to process messages from the SSE stream
            _readTask = Task.Run(() => ReadSseStreamAsync(streamReader, _connectionCts.Token));

            // 3. Send initialized notification (doesn't expect a response)
            var initializedNotification = new
            {
                jsonrpc = "2.0",
                method = "notifications/initialized"
            };

            _logger.LogInformation("Sending MCP initialized notification");
            using var notifRequest = new HttpRequestMessage(HttpMethod.Post, _postUrl)
            {
                Content = JsonContent.Create(initializedNotification)
            };
            if (!string.IsNullOrEmpty(_sessionId))
            {
                notifRequest.Headers.Add("mcp-session-id", _sessionId);
            }
            
            using var notifResponse = await _httpClient.SendAsync(notifRequest, linkedCts.Token);
            notifResponse.EnsureSuccessStatusCode();

            _isInitialized = true;
            _logger.LogInformation("MCP Client successfully handshake-initialized.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect and initialize Kapruka MCP Client.");
            await CleanUpConnectionAsync();
            throw;
        }
        finally
        {
            _connectionSemaphore.Release();
        }
    }

    private async Task ReadSseStreamAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        string? currentEvent = null;
        var dataBuffer = new List<string>();

        try
        {
            while (!cancellationToken.IsCancellationRequested && !reader.EndOfStream)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                
                if (string.IsNullOrEmpty(line))
                {
                    // Empty line signals end of event, process the buffered data
                    if (currentEvent == "message" && dataBuffer.Count > 0)
                    {
                        var dataString = string.Join("\n", dataBuffer);
                        ProcessMessage(dataString);
                    }
                    
                    currentEvent = null;
                    dataBuffer.Clear();
                    continue;
                }

                if (line.StartsWith("event:"))
                {
                    currentEvent = line.Substring(6).Trim();
                }
                else if (line.StartsWith("data:"))
                {
                    dataBuffer.Add(line.Substring(5).Trim());
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("SSE reader task cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading from SSE stream.");
            HandleStreamDisconnection();
        }
    }

    private void ProcessMessage(string jsonPayload)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonPayload);
            var root = doc.RootElement;

            if (root.TryGetProperty("id", out var idProp))
            {
                var id = idProp.ValueKind == JsonValueKind.Number 
                    ? idProp.GetInt64().ToString() 
                    : idProp.GetString();

                if (!string.IsNullOrEmpty(id))
                {
                    TaskCompletionSource<JsonElement>? tcs;
                    lock (_pendingRequests)
                    {
                        _pendingRequests.TryGetValue(id, out tcs);
                    }

                    if (tcs != null)
                    {
                        if (root.TryGetProperty("error", out var errorProp) && errorProp.ValueKind != JsonValueKind.Null)
                        {
                            var errorCode = errorProp.TryGetProperty("code", out var code) ? code.GetInt32() : 0;
                            var errorMsg = errorProp.TryGetProperty("message", out var msg) ? msg.GetString() : "Unknown error";
                            tcs.SetException(new Exception($"MCP Server Error ({errorCode}): {errorMsg}"));
                        }
                        else if (root.TryGetProperty("result", out var resultProp))
                        {
                            tcs.SetResult(resultProp.Clone());
                        }
                        else
                        {
                            tcs.SetResult(root.Clone());
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse incoming SSE message: {Payload}", jsonPayload);
        }
    }

    private void HandleStreamDisconnection()
    {
        _logger.LogWarning("MCP Connection lost. Resetting connection state.");
        _isInitialized = false;
        
        lock (_pendingRequests)
        {
            foreach (var pending in _pendingRequests.Values)
            {
                pending.TrySetException(new HttpRequestException("MCP Server connection was closed unexpectedly."));
            }
            _pendingRequests.Clear();
        }
    }

    private async Task CleanUpConnectionAsync()
    {
        _isInitialized = false;
        _postUrl = null;
        _sessionId = null;

        if (_connectionCts != null)
        {
            _connectionCts.Cancel();
            _connectionCts.Dispose();
            _connectionCts = null;
        }

        if (_readTask != null)
        {
            try
            {
                await _readTask;
            }
            catch
            {
                // Suppress background thread exceptions during disposal
            }
            _readTask = null;
        }

        lock (_pendingRequests)
        {
            _pendingRequests.Clear();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CleanUpConnectionAsync();
        _connectionSemaphore.Dispose();
        GC.SuppressFinalize(this);
    }
}
