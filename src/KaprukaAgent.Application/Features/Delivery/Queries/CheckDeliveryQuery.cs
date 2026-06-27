using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Domain.Constants;
using MediatR;

namespace KaprukaAgent.Application.Features.Delivery.Queries;

public record CheckDeliveryQuery(
    string City,
    string? DeliveryDate = null,
    string? ProductId = null,
    string? ResponseFormat = null
) : IRequest<string>;

public class CheckDeliveryQueryHandler : IRequestHandler<CheckDeliveryQuery, string>
{
    private readonly IKaprukaMcpClient _mcpClient;

    public CheckDeliveryQueryHandler(IKaprukaMcpClient mcpClient)
    {
        _mcpClient = mcpClient;
    }

    public async Task<string> Handle(CheckDeliveryQuery request, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>();
        arguments["city"] = request.City;

        if (request.DeliveryDate != null) arguments["delivery_date"] = request.DeliveryDate;
        if (request.ProductId != null) arguments["product_id"] = request.ProductId;
        if (request.ResponseFormat != null) arguments["response_format"] = request.ResponseFormat;

        return await _mcpClient.CallToolAsync(KaprukaTools.CheckDelivery, arguments, cancellationToken);
    }
}
