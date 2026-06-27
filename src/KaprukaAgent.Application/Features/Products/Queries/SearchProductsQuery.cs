using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Domain.Constants;
using MediatR;

namespace KaprukaAgent.Application.Features.Products.Queries;

public record SearchProductsQuery(
    string Q,
    string? Category = null,
    int? Limit = null,
    string? Cursor = null,
    string? Currency = null,
    double? MinPrice = null,
    double? MaxPrice = null,
    bool? InStockOnly = null,
    string? Sort = null,
    bool? IncludeStubs = null,
    string? ResponseFormat = null
) : IRequest<string>;

public class SearchProductsQueryHandler : IRequestHandler<SearchProductsQuery, string>
{
    private readonly IKaprukaMcpClient _mcpClient;

    public SearchProductsQueryHandler(IKaprukaMcpClient mcpClient)
    {
        _mcpClient = mcpClient;
    }

    public async Task<string> Handle(SearchProductsQuery request, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>();
        arguments["q"] = request.Q;
        
        if (request.Category != null) arguments["category"] = request.Category;
        if (request.Limit != null) arguments["limit"] = request.Limit;
        if (request.Cursor != null) arguments["cursor"] = request.Cursor;
        if (request.Currency != null) arguments["currency"] = request.Currency;
        if (request.MinPrice != null) arguments["min_price"] = request.MinPrice;
        if (request.MaxPrice != null) arguments["max_price"] = request.MaxPrice;
        if (request.InStockOnly != null) arguments["in_stock_only"] = request.InStockOnly;
        if (request.Sort != null) arguments["sort"] = request.Sort;
        if (request.IncludeStubs != null) arguments["include_stubs"] = request.IncludeStubs;
        if (request.ResponseFormat != null) arguments["response_format"] = request.ResponseFormat;

        return await _mcpClient.CallToolAsync(KaprukaTools.SearchProducts, arguments, cancellationToken);
    }
}
