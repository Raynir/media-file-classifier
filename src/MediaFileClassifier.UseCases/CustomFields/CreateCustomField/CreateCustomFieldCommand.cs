using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields.CreateCustomField;

/// <summary>
/// Adds a custom field after the others.
/// </summary>
/// <param name="Name">The name.</param>
/// <param name="Type">The type.</param>
/// <param name="Unit">The unit of a number.</param>
/// <param name="Choices">The choices of a choice field, which can be empty.</param>
public sealed record CreateCustomFieldCommand(string Name, CustomFieldType Type, string? Unit = null, IReadOnlyList<string>? Choices = null) : IRequest<CustomFieldResult>;

/// <summary>
/// Handles <see cref="CreateCustomFieldCommand"/>.
/// </summary>
/// <param name="changes">Runs the change.</param>
/// <param name="clock">The clock.</param>
public sealed class CreateCustomFieldCommandHandler(CustomFieldChanges changes, TimeProvider clock) : IRequestHandler<CreateCustomFieldCommand, CustomFieldResult>
{
    /// <inheritdoc />
    public Task<CustomFieldResult> Handle(CreateCustomFieldCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return changes.RunAsync(
            null,
            async (library, token) =>
            {
                var existing = await library.CustomFields.GetAllAsync(cancellationToken: token).ConfigureAwait(false);
                var name = request.Name.Trim();
                var unit = request.Type == CustomFieldType.Number && !string.IsNullOrWhiteSpace(request.Unit) ? request.Unit.Trim() : null;
                List<string> choices = request.Type == CustomFieldType.Choice ? [.. (request.Choices ?? []).Select(choice => choice.Trim())] : [];
                var error = existing.Count >= CustomFieldLimits.Fields
                    ? new CustomFieldResult(CustomFieldErrorCode.TooManyFields) { Limit = CustomFieldLimits.Fields }
                    : CustomFieldValidator.CheckField(name, unit, null, existing) ?? CustomFieldValidator.CheckChoices(choices, 0);
                if (error is not null)
                {
                    return (error, null);
                }

                var field = new CustomField { Id = Id<CustomField>.New(), Name = name, Type = request.Type, Unit = unit, CreatedAt = clock.GetUtcNow() };
                await library.CustomFields.AddAsync(field, choices, token).ConfigureAwait(false);
                return (null, new CustomFieldChangeResult(CustomFieldChangeStatus.Done, [], field.Id));
            },
            cancellationToken);
    }
}
