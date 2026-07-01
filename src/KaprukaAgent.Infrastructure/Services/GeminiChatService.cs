using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KaprukaAgent.Application.DTOs;
using KaprukaAgent.Application.Features.Categories.Queries;
using KaprukaAgent.Application.Features.Delivery.Queries;
using KaprukaAgent.Application.Features.Orders.Commands;
using KaprukaAgent.Application.Features.Orders.Queries;
using KaprukaAgent.Application.Features.Products.Queries;
using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Domain.Constants;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace KaprukaAgent.Infrastructure.Services;

public class GeminiChatService : IGeminiChatService
{
    private readonly HttpClient _httpClient;
    private readonly IMediator _mediator;
    private readonly ILogger<GeminiChatService> _logger;
    private readonly string _apiKey;
    private readonly string _model;

    public GeminiChatService(HttpClient httpClient, IMediator mediator, IConfiguration configuration, ILogger<GeminiChatService> logger)
    {
        _httpClient = httpClient;
        _mediator = mediator;
        _logger = logger;
        
        _apiKey = configuration["Gemini:ApiKey"] ?? throw new InvalidOperationException("Gemini ApiKey is not configured in appsettings.json");
        _model = configuration["Gemini:Model"] ?? "gemini-2.5-flash-lite";
    }

    public async Task<ChatResponseDto> ChatAsync(string message, IReadOnlyList<ChatHistoryMessageDto>? history = null, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Processing Gemini chat agent request: '{Message}'", message);

        var endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{_model}:generateContent?key={_apiKey}";

        var contents = BuildConversationContents(message, history);

        string? lastToolCalled = null;
        object? lastToolResult = null;
        
        // Multi-turn function execution loop (max 5 turns to prevent infinite loops)
        for (int turn = 0; turn < 5; turn++)
        {
            var payload = BuildGeminiPayload(contents);
            
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

            _logger.LogInformation("Calling Gemini API (Turn {Turn})...", turn + 1);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Gemini API error: {StatusCode} - {Error}", response.StatusCode, errorBody);
                throw new HttpRequestException(
                    $"Gemini API error: {response.StatusCode}. Details: {errorBody}",
                    null,
                    response.StatusCode);
            }

            var responseJson = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: cancellationToken);
            if (responseJson == null)
            {
                throw new InvalidOperationException("Empty response from Gemini API.");
            }

            // Extract the model candidate
            var candidate = responseJson["candidates"]?[0];
            var modelContent = candidate?["content"];
            var part = modelContent?["parts"]?[0];

            if (part == null)
            {
                throw new InvalidOperationException("Malformed response content from Gemini.");
            }

            // Append model's response to the conversation history
            contents.Add(modelContent.Deserialize<JsonObject>());

            // Check if Gemini wants to call a function
            var functionCall = part["functionCall"];
            if (functionCall != null)
            {
                var toolName = functionCall["name"]?.ToString();
                var arguments = functionCall["args"]?.AsObject();

                _logger.LogInformation("Gemini requested tool call: {ToolName}", toolName);

                if (string.IsNullOrEmpty(toolName) || arguments == null)
                {
                    throw new InvalidOperationException("Invalid tool call payload from Gemini.");
                }

                // Execute the tool locally using MediatR
                var toolExecutionResult = await ExecuteToolAsync(toolName, arguments, cancellationToken);
                var toolResultString = toolExecutionResult.rawText;
                var parsedResult = toolExecutionResult.parsedJson;
                
                lastToolCalled = toolName;
                lastToolResult = parsedResult;

                // Add function response to the history payload for the next turn
                JsonNode responseNode;
                try
                {
                    responseNode = JsonNode.Parse(toolResultString) ?? new JsonObject();
                }
                catch
                {
                    responseNode = new JsonObject { ["content"] = toolResultString };
                }

                var functionResponsePart = new JsonObject
                {
                    ["role"] = "function",
                    ["parts"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["functionResponse"] = new JsonObject
                            {
                                ["name"] = toolName,
                                ["response"] = responseNode
                            }
                        }
                    }
                };
                contents.Add(functionResponsePart);
            }
            else
            {
                // Gemini completed the loop and returned a final text response
                var finalText = part["text"]?.ToString() ?? "";
                _logger.LogInformation("Gemini completed task. Final reply: '{Reply}'", finalText.Substring(0, Math.Min(50, finalText.Length)) + "...");
                
                return new ChatResponseDto
                {
                    Text = finalText,
                    ToolCalled = lastToolCalled,
                    ToolResult = lastToolResult
                };
            }
        }

        throw new TimeoutException("Gemini Function calling loop exceeded maximum turn count.");
    }

    private async Task<(string rawText, object? parsedJson)> ExecuteToolAsync(string toolName, JsonObject arguments, CancellationToken cancellationToken)
    {
        string rawJson = "{}";
        
        try
        {
            switch (toolName)
            {
                case KaprukaTools.SearchProducts:
                    var searchQ = new SearchProductsQuery(
                        Q: GetString(arguments, "q") ?? "",
                        Category: GetString(arguments, "category"),
                        Limit: GetInt(arguments, "limit"),
                        Cursor: GetString(arguments, "cursor"),
                        Currency: GetString(arguments, "currency") ?? "LKR",
                        MinPrice: GetDouble(arguments, "min_price"),
                        MaxPrice: GetDouble(arguments, "max_price"),
                        InStockOnly: GetBool(arguments, "in_stock_only"),
                        Sort: GetString(arguments, "sort"),
                        IncludeStubs: GetBool(arguments, "include_stubs"),
                        ResponseFormat: "json" // Force JSON format for clean structured parsing
                    );
                    rawJson = await _mediator.Send(searchQ, cancellationToken);
                    return (rawJson, ParseToolResult(rawJson, toolName));

                case KaprukaTools.GetProduct:
                    var getProductQ = new GetProductByIdQuery(
                        ProductId: GetString(arguments, "product_id") ?? "",
                        Currency: GetString(arguments, "currency") ?? "LKR",
                        ResponseFormat: "json"
                    );
                    rawJson = await _mediator.Send(getProductQ, cancellationToken);
                    return (rawJson, ParseToolResult(rawJson, toolName));

                case KaprukaTools.ListCategories:
                    var listCatsQ = new ListCategoriesQuery(
                        Depth: GetInt(arguments, "depth"),
                        ResponseFormat: "json"
                    );
                    rawJson = await _mediator.Send(listCatsQ, cancellationToken);
                    return (rawJson, ParseToolResult(rawJson, toolName));

                case KaprukaTools.ListDeliveryCities:
                    var listCitiesQ = new ListDeliveryCitiesQuery(
                        Query: GetString(arguments, "query"),
                        Limit: GetInt(arguments, "limit"),
                        ResponseFormat: "json"
                    );
                    rawJson = await _mediator.Send(listCitiesQ, cancellationToken);
                    return (rawJson, ParseToolResult(rawJson, toolName));

                case KaprukaTools.CheckDelivery:
                    var checkDeliveryQ = new CheckDeliveryQuery(
                        City: GetString(arguments, "city") ?? "",
                        DeliveryDate: GetString(arguments, "delivery_date"),
                        ProductId: GetString(arguments, "product_id"),
                        ResponseFormat: "json"
                    );
                    rawJson = await _mediator.Send(checkDeliveryQ, cancellationToken);
                    return (rawJson, ParseToolResult(rawJson, toolName));

                case KaprukaTools.CreateOrder:
                    // Extract Sender, Recipient, Delivery DTOs
                    var sender = arguments["sender"]?.Deserialize<SenderDto>();
                    var recipient = arguments["recipient"]?.Deserialize<RecipientDto>();
                    var delivery = arguments["delivery"]?.Deserialize<DeliveryDto>();
                    
                    var cartNodes = arguments["cart"]?.AsArray();
                    var cart = new List<CartItemDto>();
                    if (cartNodes != null)
                    {
                        foreach (var node in cartNodes)
                        {
                            if (node is not JsonObject cartItem) continue;
                            var prodId = GetString(cartItem, "product_id") ?? "";
                            var qty = GetInt(cartItem, "quantity") ?? 1;
                            var icing = GetString(cartItem, "icing_text");
                            cart.Add(new CartItemDto(prodId, qty, icing));
                        }
                    }

                    var createOrderCmd = new CreateOrderCommand(
                        Cart: cart,
                        Recipient: recipient ?? new RecipientDto("", ""),
                        Delivery: delivery ?? new DeliveryDto("", "", "house", ""),
                        Sender: sender ?? new SenderDto("", false),
                        GiftMessage: GetString(arguments, "gift_message"),
                        Currency: GetString(arguments, "currency") ?? "LKR",
                        ResponseFormat: "json"
                    );
                    rawJson = await _mediator.Send(createOrderCmd, cancellationToken);
                    return (rawJson, ParseToolResult(rawJson, toolName));

                case KaprukaTools.TrackOrder:
                    var trackOrderQ = new TrackOrderQuery(
                        OrderNumber: GetString(arguments, "order_number") ?? "",
                        ResponseFormat: "json"
                    );
                    rawJson = await _mediator.Send(trackOrderQ, cancellationToken);
                    return (rawJson, ParseToolResult(rawJson, toolName));

                default:
                    throw new NotSupportedException($"MCP Tool {toolName} execution is not supported.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing MediatR query for tool {Tool}", toolName);
            var errJson = new { error = new { code = "tool_error", message = ex.Message } };
            var errStr = JsonSerializer.Serialize(errJson);
            return (errStr, errJson);
        }
    }

    private static object ParseToolResult(string rawResult, string toolName)
    {
        if (!string.IsNullOrWhiteSpace(rawResult))
        {
            try
            {
                return JsonNode.Parse(rawResult) ?? new JsonObject();
            }
            catch (JsonException)
            {
                // The public MCP can return a human-readable empty-result message
                // even when JSON was requested. Keep that response useful to the UI.
            }
        }

        if (toolName == KaprukaTools.SearchProducts)
        {
            return new JsonObject
            {
                ["results"] = new JsonArray(),
                ["total"] = 0,
                ["message"] = rawResult
            };
        }

        return new JsonObject
        {
            ["content"] = rawResult
        };
    }

    private static string? GetString(JsonObject obj, string name) => obj[name]?.ToString();

    private static int? GetInt(JsonObject obj, string name)
    {
        return obj[name] is JsonValue value && value.TryGetValue<int>(out var result) ? result : null;
    }

    private static double? GetDouble(JsonObject obj, string name)
    {
        return obj[name] is JsonValue value && value.TryGetValue<double>(out var result) ? result : null;
    }

    private static bool? GetBool(JsonObject obj, string name)
    {
        return obj[name] is JsonValue value && value.TryGetValue<bool>(out var result) ? result : null;
    }

    private static JsonArray BuildConversationContents(string message, IReadOnlyList<ChatHistoryMessageDto>? history)
    {
        var contents = new JsonArray();

        foreach (var item in (history ?? Array.Empty<ChatHistoryMessageDto>())
                     .Where(x => !string.IsNullOrWhiteSpace(x.Text))
                     .TakeLast(10))
        {
            var role = item.Role.Equals("user", StringComparison.OrdinalIgnoreCase) ? "user" : "model";
            contents.Add(new JsonObject
            {
                ["role"] = role,
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = item.Text.Trim() }
                }
            });
        }

        contents.Add(new JsonObject
        {
            ["role"] = "user",
            ["parts"] = new JsonArray
            {
                new JsonObject { ["text"] = message.Trim() }
            }
        });

        return contents;
    }

    private static JsonObject BuildSystemInstruction()
    {
        return new JsonObject
        {
            ["parts"] = new JsonArray
            {
                new JsonObject
                {
                    ["text"] =
                        "You are Kapruka AI, a warm, accurate, premium shopping concierge for Kapruka in Sri Lanka.\n\n" +
                        "Languages: understand and reply naturally in English, Sinhala written in Sinhala script, and Singlish. Match the user's language. For Singlish, keep the tone friendly and simple.\n\n" +
                        "Accuracy rules:\n" +
                        "- Never invent product names, product IDs, prices, stock status, delivery fees, delivery availability, order status, or checkout links.\n" +
                        "- Use Kapruka tools before answering any request about product search, product details, categories, delivery cities, delivery checks, order tracking, or order creation.\n" +
                        "- If a tool result is empty, say that clearly and suggest 2-3 better searches instead of pretending there are results.\n" +
                        "- If important details are missing for checkout or delivery, ask only one focused question at a time.\n" +
                        "- Do not expose internal tool names or raw JSON to the user.\n\n" +
                        "Shopping behavior:\n" +
                        "- Infer useful filters from the message: occasion, recipient, city, budget, category, same-day need, and gift message needs.\n" +
                        "- Prefer LKR and Sri Lankan context by default.\n" +
                        "- For broad requests, search first with a sensible query and then offer to narrow by budget, recipient, or delivery city.\n" +
                        "- For follow-up messages such as 'add first one', 'check delivery', or 'under 5000', use the recent conversation context.\n\n" +
                        "Response style:\n" +
                        "- Be concise, friendly, and confident. Avoid long essays.\n" +
                        "- Start with a short helpful sentence, then give the best next action.\n" +
                        "- Use Markdown lightly: bold key names/prices, short bullets only when useful.\n" +
                        "- Sound like a helpful Sri Lankan shopping assistant, not a generic chatbot."
                }
            }
        };
    }

    private JsonObject BuildGeminiPayload(JsonArray contents)
    {
        var systemInstruction = new JsonObject
        {
            ["parts"] = new JsonArray
            {
                new JsonObject
                {
                    ["text"] = "You are the Kapruka Conversational Shopping Agent, Sri Lanka's largest online shopping assistant. You speak fluently in English, Sinhala (සිංහල), and Tanglish.\n\n" +
                               "Your goal is to help users discover products, search catalogs, check delivery availability, list categories, track orders, and place checkout orders.\n\n" +
                               "You have access to 7 Kapruka retail tools. Always choose to call tools when the user asks to search products, list cities, check delivery, create orders, etc. " +
                               "Never make up product IDs, prices, or delivery feasibility reasons — always call the corresponding tool to retrieve live data first.\n\n" +
                               "Keep your conversational tone helpful, polite, and warm (using terms like 'Ayubowan' or 'Karunakarala' when chatting in Sinhala/Tanglish). Make sure to format text output beautifully using Markdown."
                }
            }
        };

        systemInstruction = BuildSystemInstruction();

        var searchDeclaration = new JsonObject
        {
            ["name"] = KaprukaTools.SearchProducts,
            ["description"] = "Search for products on Kapruka.com by keyword with optional category and price filters.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "OBJECT",
                ["properties"] = new JsonObject
                {
                    ["q"] = new JsonObject { ["type"] = "STRING", ["description"] = "Search query keyword (e.g. 'birthday cake', 'roses', 'gift combos'). Must be at least 3 characters." },
                    ["category"] = new JsonObject { ["type"] = "STRING", ["description"] = "Filter by category name (e.g. 'Cakes', 'Flowers'). Optional." },
                    ["limit"] = new JsonObject { ["type"] = "INTEGER", ["description"] = "Max results (1-50, default 10). Optional." },
                    ["currency"] = new JsonObject { ["type"] = "STRING", ["description"] = "Price currency (LKR, USD, GBP, EUR, AUD). Default LKR. Optional." },
                    ["min_price"] = new JsonObject { ["type"] = "NUMBER", ["description"] = "Minimum price filter in target currency. Optional." },
                    ["max_price"] = new JsonObject { ["type"] = "NUMBER", ["description"] = "Maximum price filter in target currency. Optional." },
                    ["in_stock_only"] = new JsonObject { ["type"] = "BOOLEAN", ["description"] = "If true, returns only in stock items. Optional." },
                    ["sort"] = new JsonObject { ["type"] = "STRING", ["description"] = "Optional sort such as relevance, price_asc, price_desc, newest, or popular." },
                    ["include_stubs"] = new JsonObject { ["type"] = "BOOLEAN", ["description"] = "Whether to include placeholder/stub results. Usually false." }
                },
                ["required"] = new JsonArray { "q" }
            }
        };

        var getProductDeclaration = new JsonObject
        {
            ["name"] = KaprukaTools.GetProduct,
            ["description"] = "Fetch full details for a single Kapruka product by its product ID.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "OBJECT",
                ["properties"] = new JsonObject
                {
                    ["product_id"] = new JsonObject { ["type"] = "STRING", ["description"] = "Kapruka product ID (e.g. 'cake00ka002034')." },
                    ["currency"] = new JsonObject { ["type"] = "STRING", ["description"] = "Price currency (LKR, USD, etc.). Default LKR." }
                },
                ["required"] = new JsonArray { "product_id" }
            }
        };

        var listCategoriesDeclaration = new JsonObject
        {
            ["name"] = KaprukaTools.ListCategories,
            ["description"] = "List top-level product categories on Kapruka.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "OBJECT",
                ["properties"] = new JsonObject
                {
                    ["depth"] = new JsonObject { ["type"] = "INTEGER", ["description"] = "Hierarchy levels to include (1 or 2). Default 1." }
                }
            }
        };

        var listCitiesDeclaration = new JsonObject
        {
            ["name"] = KaprukaTools.ListDeliveryCities,
            ["description"] = "Search Sri Lankan delivery cities Kapruka ships to.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "OBJECT",
                ["properties"] = new JsonObject
                {
                    ["query"] = new JsonObject { ["type"] = "STRING", ["description"] = "Partial search name or aliases (e.g. 'Colombo', 'Kandy')." },
                    ["limit"] = new JsonObject { ["type"] = "INTEGER", ["description"] = "Max results (1-50)." }
                }
            }
        };

        var checkDeliveryDeclaration = new JsonObject
        {
            ["name"] = KaprukaTools.CheckDelivery,
            ["description"] = "Check delivery rate and feasibility to a city on a date.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "OBJECT",
                ["properties"] = new JsonObject
                {
                    ["city"] = new JsonObject { ["type"] = "STRING", ["description"] = "Canonical city name (e.g. 'Colombo 03', 'Galle')." },
                    ["delivery_date"] = new JsonObject { ["type"] = "STRING", ["description"] = "ISO Target date (YYYY-MM-DD)." },
                    ["product_id"] = new JsonObject { ["type"] = "STRING", ["description"] = "Optional product ID to check perishable warning constraints." }
                },
                ["required"] = new JsonArray { "city" }
            }
        };

        var createOrderDeclaration = new JsonObject
        {
            ["name"] = KaprukaTools.CreateOrder,
            ["description"] = "Create a guest checkout order on Kapruka and get a pay link URL.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "OBJECT",
                ["properties"] = new JsonObject
                {
                    ["cart"] = new JsonObject
                    {
                        ["type"] = "ARRAY",
                        ["description"] = "List of shopping cart items.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "OBJECT",
                            ["properties"] = new JsonObject
                            {
                                ["product_id"] = new JsonObject { ["type"] = "STRING", ["description"] = "Product ID." },
                                ["quantity"] = new JsonObject { ["type"] = "INTEGER", ["description"] = "Quantity (1-99)." },
                                ["icing_text"] = new JsonObject { ["type"] = "STRING", ["description"] = "Icing message for cakes." }
                            },
                            ["required"] = new JsonArray { "product_id" }
                        }
                    },
                    ["recipient"] = new JsonObject
                    {
                        ["type"] = "OBJECT",
                        ["properties"] = new JsonObject
                        {
                            ["name"] = new JsonObject { ["type"] = "STRING", ["description"] = "Recipient name." },
                            ["phone"] = new JsonObject { ["type"] = "STRING", ["description"] = "Recipient phone (local Sri Lanka or E.164)." }
                        },
                        ["required"] = new JsonArray { "name", "phone" }
                    },
                    ["delivery"] = new JsonObject
                    {
                        ["type"] = "OBJECT",
                        ["properties"] = new JsonObject
                        {
                            ["address"] = new JsonObject { ["type"] = "STRING", ["description"] = "Delivery address." },
                            ["city"] = new JsonObject { ["type"] = "STRING", ["description"] = "Delivery canonical city name." },
                            ["location_type"] = new JsonObject { ["type"] = "STRING", ["description"] = "Location type: house, apartment, office, other." },
                            ["date"] = new JsonObject { ["type"] = "STRING", ["description"] = "Delivery target date (YYYY-MM-DD)." },
                            ["instructions"] = new JsonObject { ["type"] = "STRING", ["description"] = "Delivery instruction notes." }
                        },
                        ["required"] = new JsonArray { "address", "city", "location_type", "date" }
                    },
                    ["sender"] = new JsonObject
                    {
                        ["type"] = "OBJECT",
                        ["properties"] = new JsonObject
                        {
                            ["name"] = new JsonObject { ["type"] = "STRING", ["description"] = "Sender card name." },
                            ["anonymous"] = new JsonObject { ["type"] = "BOOLEAN", ["description"] = "True to hide sender card name." }
                        },
                        ["required"] = new JsonArray { "name" }
                    },
                    ["gift_message"] = new JsonObject { ["type"] = "STRING", ["description"] = "Gift card message text." },
                    ["currency"] = new JsonObject { ["type"] = "STRING", ["description"] = "Currency code. Default LKR." }
                },
                ["required"] = new JsonArray { "cart", "recipient", "delivery", "sender" }
            }
        };

        var trackOrderDeclaration = new JsonObject
        {
            ["name"] = KaprukaTools.TrackOrder,
            ["description"] = "Track a paid Kapruka order progress timeline by its order number.",
            ["parameters"] = new JsonObject
            {
                ["type"] = "OBJECT",
                ["properties"] = new JsonObject
                {
                    ["order_number"] = new JsonObject { ["type"] = "STRING", ["description"] = "Kapruka order number (e.g. VIMP34456CB2)." }
                },
                ["required"] = new JsonArray { "order_number" }
            }
        };

        var tools = new JsonArray
        {
            new JsonObject
            {
                ["functionDeclarations"] = new JsonArray
                {
                    searchDeclaration,
                    getProductDeclaration,
                    listCategoriesDeclaration,
                    listCitiesDeclaration,
                    checkDeliveryDeclaration,
                    createOrderDeclaration,
                    trackOrderDeclaration
                }
            }
        };

        return new JsonObject
        {
            ["contents"] = contents.DeepClone()?.AsArray() ?? new JsonArray(),
            ["systemInstruction"] = systemInstruction,
            ["tools"] = tools,
            ["generationConfig"] = new JsonObject
            {
                ["temperature"] = 0.35,
                ["topP"] = 0.85,
                ["maxOutputTokens"] = 900
            }
        };
    }
}
