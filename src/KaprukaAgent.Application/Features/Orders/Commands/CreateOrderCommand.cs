using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Domain.Constants;
using MediatR;

namespace KaprukaAgent.Application.Features.Orders.Commands;

public record CreateOrderCommand(
    List<CartItemDto> Cart,
    RecipientDto Recipient,
    DeliveryDto Delivery,
    SenderDto Sender,
    string? GiftMessage = null,
    string? Currency = null,
    string? ResponseFormat = null
) : IRequest<string>;

public record CartItemDto(
    string ProductId,
    int Quantity = 1,
    string? IcingText = null
);

public record RecipientDto(
    string Name,
    string Phone
);

public record DeliveryDto(
    string Address,
    string City,
    string LocationType, // house, apartment, office, other
    string Date, // YYYY-MM-DD
    string? Instructions = null
);

public record SenderDto(
    string Name,
    bool Anonymous = false
);

public class CreateOrderCommandHandler : IRequestHandler<CreateOrderCommand, string>
{
    private readonly IKaprukaMcpClient _mcpClient;

    public CreateOrderCommandHandler(IKaprukaMcpClient mcpClient)
    {
        _mcpClient = mcpClient;
    }

    public async Task<string> Handle(CreateOrderCommand request, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>();

        // Map cart
        var cartList = new List<Dictionary<string, object?>>();
        foreach (var item in request.Cart)
        {
            var itemMap = new Dictionary<string, object?>();
            itemMap["product_id"] = item.ProductId;
            itemMap["quantity"] = item.Quantity;
            if (item.IcingText != null)
            {
                itemMap["icing_text"] = item.IcingText;
            }
            cartList.Add(itemMap);
        }
        arguments["cart"] = cartList;

        // Map recipient
        var recipientMap = new Dictionary<string, object?>();
        recipientMap["name"] = request.Recipient.Name;
        recipientMap["phone"] = request.Recipient.Phone;
        arguments["recipient"] = recipientMap;

        // Map delivery
        var deliveryMap = new Dictionary<string, object?>();
        deliveryMap["address"] = request.Delivery.Address;
        deliveryMap["city"] = request.Delivery.City;
        deliveryMap["location_type"] = request.Delivery.LocationType;
        deliveryMap["date"] = request.Delivery.Date;
        if (request.Delivery.Instructions != null)
        {
            deliveryMap["instructions"] = request.Delivery.Instructions;
        }
        arguments["delivery"] = deliveryMap;

        // Map sender
        var senderMap = new Dictionary<string, object?>();
        senderMap["name"] = request.Sender.Name;
        senderMap["anonymous"] = request.Sender.Anonymous;
        arguments["sender"] = senderMap;

        // Optional parameters
        if (request.GiftMessage != null) arguments["gift_message"] = request.GiftMessage;
        if (request.Currency != null) arguments["currency"] = request.Currency;
        if (request.ResponseFormat != null) arguments["response_format"] = request.ResponseFormat;

        return await _mcpClient.CallToolAsync(KaprukaTools.CreateOrder, arguments, cancellationToken);
    }
}
