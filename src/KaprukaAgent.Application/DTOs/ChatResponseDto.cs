namespace KaprukaAgent.Application.DTOs;

public class ChatResponseDto
{
    public required string Text { get; set; }
    public string? ToolCalled { get; set; }
    public object? ToolResult { get; set; } // Will hold parsed search results, product details, categories, etc.
}

public class ChatHistoryMessageDto
{
    public required string Role { get; set; }
    public required string Text { get; set; }
}
