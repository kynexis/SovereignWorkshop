namespace SovereignWorkshop.Server.Models;

public sealed record TaskDto(
    Guid Id,
    string? ProjectName,
    string Title,
    string? Description,
    string Status,
    string Priority,
    string[]? Labels,
    string? Assignee,
    int Order,
    DateTime CreatedUtc,
    DateTime? UpdatedUtc
);

public sealed record TaskCreateDto(
    string? ProjectName,
    string Title,
    string? Description,
    string Status,
    string Priority,
    string[]? Labels,
    string? Assignee
);

public sealed record TaskUpdateDto(
    string? Title,
    string? Description,
    string? Status,
    string? Priority,
    string[]? Labels,
    string? Assignee,
    string? ProjectName,
    int? Order
);
