using System.Security.Cryptography;
using System.Text;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.UseCases.LibraryPackages;

/// <summary>
/// One fingerprint per custom field: its name, type, unit, place and choices, compared as those of collections are.
/// </summary>
internal static class CustomFieldFingerprints
{
    public static async Task<IReadOnlyDictionary<string, string>> ReadAsync(ICustomFieldRepository customFields, CancellationToken cancellationToken)
    {
        var fingerprints = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var definition in await customFields.GetAllAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            var field = definition.Field;
            var text = new StringBuilder()
                .Append(field.Name).Append('\n')
                .Append(field.Type).Append('\n')
                .Append(field.Unit).Append('\n')
                .Append(field.Position).Append('\n');
            foreach (var choice in definition.Choices)
            {
                text.Append(choice.Id.Value).Append(' ').Append(choice.Name).Append('\n');
            }

            fingerprints[field.Id.Value.ToString()] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        }

        return fingerprints;
    }
}
