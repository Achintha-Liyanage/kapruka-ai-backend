using KaprukaAgent.Application.DTOs;

namespace KaprukaAgent.Application.Interfaces;

public interface IGeminiChatService
{
    Task<ChatResponseDto> ChatAsync(string message, IReadOnlyList<ChatHistoryMessageDto>? history = null, CancellationToken cancellationToken = default);
}
