namespace MediaFileClassifier.Infrastructure.Abstractions.Search;

/// <summary>
/// A condition on an item's indexed text (E09-S10): its words must appear in some of the fields, or must not appear in
/// any of them. Unlike the keyword search's terms, it holds for every result, the semantic ones too.
/// </summary>
/// <param name="Text">A word, or several words that must appear in that order (an exact phrase).</param>
/// <param name="Fields">The fields to look in; <see cref="SearchFields.None"/> means every text field.</param>
/// <param name="Prefix">Whether the last word may be the start of a longer word, as plain search words are.</param>
/// <param name="Exclude">Whether the item must not match.</param>
public sealed record TextMatch(string Text, SearchFields Fields = SearchFields.None, bool Prefix = false, bool Exclude = false);
