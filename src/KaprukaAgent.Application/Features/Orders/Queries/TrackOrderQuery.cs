using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Domain.Constants;
using MediatR;

namespace KaprukaAgent.Application.Features.Orders.Queries;

public record TrackOrderQuery(
    string OrderNumber,
    string? ResponseFormat = null
) : IRequest<string>;

public class TrackOrderQueryHandler : IRequestHandler<TrackOrderQuery, string>
{
    private readonly IKaprukaMcpClient _mcpClient;

    public TrackOrderQueryHandler(IKaprukaMcpClient mcpClient)
    {
        _mcpClient = mcpClient;
    }

    public async Task<string> Handle(TrackOrderQuery request, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>();
        arguments["order_number"] = request.OrderNumber;

        if (request.ResponseFormat != null) arguments["response_format"] = request.ResponseFormat;

        return await _mcpClient.CallToolAsync(KaprukaTools.TrackOrder, arguments, cancellationToken);
    }
}
