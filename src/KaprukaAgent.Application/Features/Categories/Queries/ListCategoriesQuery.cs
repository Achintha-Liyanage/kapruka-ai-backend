using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Domain.Constants;
using MediatR;

namespace KaprukaAgent.Application.Features.Categories.Queries;

public record ListCategoriesQuery(
    int? Depth = null,
    string? ResponseFormat = null
) : IRequest<string>;

public class ListCategoriesQueryHandler : IRequestHandler<ListCategoriesQuery, string>
{
    private readonly IKaprukaMcpClient _mcpClient;

    public ListCategoriesQueryHandler(IKaprukaMcpClient mcpClient)
    {
        _mcpClient = mcpClient;
    }

    public async Task<string> Handle(ListCategoriesQuery request, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>();
        
        if (request.Depth != null) arguments["depth"] = request.Depth;
        if (request.ResponseFormat != null) arguments["response_format"] = request.ResponseFormat;

        return await _mcpClient.CallToolAsync(KaprukaTools.ListCategories, arguments, cancellationToken);
    }
}
