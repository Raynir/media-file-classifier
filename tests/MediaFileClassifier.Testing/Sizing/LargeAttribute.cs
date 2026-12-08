using Xunit.v3;

namespace MediaFileClassifier.Testing.Sizing;

/// <summary>
/// Marks a test that needs a big fixture (thousands of items or more, one library per schema version, a VACUUM of a large
/// database, a benchmark) and so takes tens of seconds (MFC-1123, D739). It adds the trait <c>Size=Large</c>. A plain
/// <c>dotnet test</c> and the pull-request CI leave Large tests out; <c>MFC_LARGE_TESTS=1</c> or the nightly run includes
/// them (docs/testing.md, "Large tests").
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class LargeAttribute : Attribute, ITraitAttribute
{
    /// <summary>
    /// The trait name that test filters use.
    /// </summary>
    public const string TraitName = "Size";

    /// <summary>
    /// The trait value of a Large test.
    /// </summary>
    public const string TraitValue = "Large";

    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        [new KeyValuePair<string, string>(TraitName, TraitValue)];
}
