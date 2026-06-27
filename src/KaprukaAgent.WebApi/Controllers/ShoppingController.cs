using KaprukaAgent.Application.DTOs;
using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Application.Features.Categories.Queries;
using KaprukaAgent.Application.Features.Delivery.Queries;
using KaprukaAgent.Application.Features.Orders.Commands;
using KaprukaAgent.Application.Features.Orders.Queries;
using KaprukaAgent.Application.Features.Products.Queries;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using System.Net;

namespace KaprukaAgent.WebApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ShoppingController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IGeminiChatService _geminiChatService;

    public ShoppingController(IMediator mediator, IGeminiChatService geminiChatService)
    {
        _mediator = mediator;
        _geminiChatService = geminiChatService;
    }

    [HttpPost("chat")]
    public async Task<IActionResult> Chat([FromBody] ChatRequestDto request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest("Message cannot be empty.");
        }
        try
        {
            var result = await _geminiChatService.ChatAsync(request.Message, request.History, cancellationToken);
            return Ok(result);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                code = "ai_quota_exceeded",
                message = "AI request limit eka danata exceed wela. Tikak passe ayeth try karanna.",
                retryAfterSeconds = 20
            });
        }
        catch (HttpRequestException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = "ai_service_unavailable",
                message = "AI service eka danata reach karanna ba. Tikak passe ayeth try karanna."
            });
        }
    }

    public record ChatRequestDto(string Message, IReadOnlyList<ChatHistoryMessageDto>? History = null);

    [HttpGet("search")]
    public async Task<IActionResult> Search(
        [FromQuery] string q,
        [FromQuery] string? category = null,
        [FromQuery] int? limit = null,
        [FromQuery] string? cursor = null,
        [FromQuery] string? currency = null,
        [FromQuery] double? minPrice = null,
        [FromQuery] double? maxPrice = null,
        [FromQuery] bool? inStockOnly = null,
        [FromQuery] string? sort = null,
        [FromQuery] bool? includeStubs = null,
        [FromQuery] string? responseFormat = "markdown")
    {
        var query = new SearchProductsQuery(
            q, category, limit, cursor, currency, minPrice, maxPrice, inStockOnly, sort, includeStubs, responseFormat);
        var result = await _mediator.Send(query);
        return FormatResponse(result, responseFormat);
    }

    [HttpGet("product/{id}")]
    public async Task<IActionResult> GetProduct(
        string id,
        [FromQuery] string? currency = null,
        [FromQuery] string? type = null,
        [FromQuery] string? responseFormat = "markdown")
    {
        var query = new GetProductByIdQuery(id, currency, type, responseFormat);
        var result = await _mediator.Send(query);
        return FormatResponse(result, responseFormat);
    }

    [HttpGet("categories")]
    public async Task<IActionResult> ListCategories(
        [FromQuery] int? depth = null,
        [FromQuery] string? responseFormat = "markdown")
    {
        var query = new ListCategoriesQuery(depth, responseFormat);
        var result = await _mediator.Send(query);
        return FormatResponse(result, responseFormat);
    }

    [HttpGet("cities")]
    public async Task<IActionResult> ListCities(
        [FromQuery] string? query = null,
        [FromQuery] int? limit = null,
        [FromQuery] string? responseFormat = "markdown")
    {
        var listCitiesQuery = new ListDeliveryCitiesQuery(query, limit, responseFormat);
        var result = await _mediator.Send(listCitiesQuery);
        return FormatResponse(result, responseFormat);
    }

    [HttpGet("delivery-check")]
    public async Task<IActionResult> CheckDelivery(
        [FromQuery] string city,
        [FromQuery] string? date = null,
        [FromQuery] string? productId = null,
        [FromQuery] string? responseFormat = "markdown")
    {
        var query = new CheckDeliveryQuery(city, date, productId, responseFormat);
        var result = await _mediator.Send(query);
        return FormatResponse(result, responseFormat);
    }

    [HttpPost("order")]
    public async Task<IActionResult> CreateOrder(
        [FromBody] CreateOrderCommand command)
    {
        var result = await _mediator.Send(command);
        return FormatResponse(result, command.ResponseFormat);
    }

    [HttpGet("order-track/{orderNumber}")]
    public async Task<IActionResult> TrackOrder(
        string orderNumber,
        [FromQuery] string? responseFormat = "markdown")
    {
        var query = new TrackOrderQuery(orderNumber, responseFormat);
        var result = await _mediator.Send(query);
        return FormatResponse(result, responseFormat);
    }

    private IActionResult FormatResponse(string response, string? format)
    {
        if (format?.ToLower() == "json")
        {
            return Content(response, "application/json");
        }
        return Content(response, "text/plain");
    }
}
