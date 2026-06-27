using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Domain.Constants;
using MediatR;

namespace KaprukaAgent.Application.Features.Products.Queries;

public record GetProductByIdQuery(
    string ProductId,
    string? Currency = null,
    string? Type = null,
    string? ResponseFormat = null
) : IRequest<string>;

public class GetProductByIdQueryHandler : IRequestHandler<GetProductByIdQuery, string>
{
    private readonly IKaprukaMcpClient _mcpClient;

    public GetProductByIdQueryHandler(IKaprukaMcpClient mcpClient)
    {
        _mcpClient = mcpClient;
    }

    public async Task<string> Handle(GetProductByIdQuery request, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>();
        arguments["product_id"] = request.ProductId;

        if (request.Currency != null) arguments["currency"] = request.Currency;
        if (request.Type != null) arguments["type"] = request.Type;
        if (request.ResponseFormat != null) arguments["response_format"] = request.ResponseFormat;

        return await _mcpClient.CallToolAsync(KaprukaTools.GetProduct, arguments, cancellationToken);
    }
}
