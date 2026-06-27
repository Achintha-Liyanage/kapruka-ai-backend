using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Domain.Constants;
using MediatR;

namespace KaprukaAgent.Application.Features.Delivery.Queries;

public record ListDeliveryCitiesQuery(
    string? Query = null,
    int? Limit = null,
    string? ResponseFormat = null
) : IRequest<string>;

public class ListDeliveryCitiesQueryHandler : IRequestHandler<ListDeliveryCitiesQuery, string>
{
    private readonly IKaprukaMcpClient _mcpClient;

    public ListDeliveryCitiesQueryHandler(IKaprukaMcpClient mcpClient)
    {
        _mcpClient = mcpClient;
    }

    public async Task<string> Handle(ListDeliveryCitiesQuery request, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>();

        if (request.Query != null) arguments["query"] = request.Query;
        if (request.Limit != null) arguments["limit"] = request.Limit;
        if (request.ResponseFormat != null) arguments["response_format"] = request.ResponseFormat;

        return await _mcpClient.CallToolAsync(KaprukaTools.ListDeliveryCities, arguments, cancellationToken);
    }
}
