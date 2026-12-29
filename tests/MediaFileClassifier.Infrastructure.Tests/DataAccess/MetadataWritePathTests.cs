using System.Reflection;
using System.Text.RegularExpressions;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Guards that a new metadata write path can't forget the edit history (MFC-527): only the two methods that log may
/// write the metadata tables, and every repository method that changes metadata takes the operation.
/// </summary>
public sealed partial class MetadataWritePathTests
{
    // CustomValueStore.ReplaceAsync is a part of ItemMetadataRepository.ReplaceAsync, which logs.
    private static readonly string[] LoggingMethods =
    [
        "Repositories/ItemMetadataRepository.cs: ReplaceAsync",
        "Repositories/ItemMetadataRepository.cs: RemoveAiResultsAsync",
        "CustomFields/CustomValueStore.cs: ReplaceAsync",
        "CustomFields/CustomFieldRewriter.cs: WriteAsync",
    ];

    [Fact]
    public void MetadataTables_AreWrittenByTheLoggingMethodsOnly()
    {
        var source = Path.Combine(FindRepository(), "src");
        List<string> writers = [];
        foreach (var file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/Migrations/", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            foreach (var write in TableWrite().EnumerateMatches(text))
            {
                writers.Add($"{relative}: {MethodAt(text, write.Index)}");
            }
        }

        Assert.Equal(
            LoggingMethods.Select(method => $"MediaFileClassifier.Infrastructure.DataAccess/{method}").Order(StringComparer.Ordinal),
            writers.Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(typeof(IItemMetadataRepository))]
    [InlineData(typeof(IMediaItemRepository))]
    [InlineData(typeof(IAnalyzerStateRepository))]
    [InlineData(typeof(ILibraryPackageMerger))]
    public void RepositoryMethodsThatChangeMetadata_TakeTheOperation(Type repository)
    {
        var writers = repository.GetMethods().Where(method => method.GetParameters().Any(parameter =>
            repository == typeof(ILibraryPackageMerger) || parameter.Name == "change" || parameter.ParameterType == typeof(TagName) || parameter.ParameterType == typeof(IReadOnlyCollection<AiFieldValue>))).ToList();

        Assert.NotEmpty(writers);
        Assert.All(writers.Where(method => method.Name != nameof(IAnalyzerStateRepository.StageRunAsync)), method => Assert.Contains(method.GetParameters(), TakesOperation));
    }

    // A staged run isn't shown until it's reviewed, so it needs no operation.
    private static bool TakesOperation(ParameterInfo parameter) =>
        parameter.ParameterType == typeof(MetadataOperation) || parameter.ParameterType == typeof(Id<ProcessingJob>?);

    private static string MethodAt(string text, int index) => MethodStart().Matches(text[..index]).LastOrDefault()?.Groups[1].Value ?? "?";

    private static string FindRepository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "MediaFileClassifier.slnx")))
        {
            directory = directory.Parent;
        }

        return directory.FullName;
    }

    // Through the context's sets, as a new entity, or in SQL. Only a library's own tables count: a package's
    // go through T and tables, and have plural names in SQL.
    [GeneratedRegex("""
        (?<!\b(T|tables))\.\s*(TechnicalFieldValues|UserFieldValues|AiFieldValues|TagAssignments|TagRejections|AnalysisRuns|CustomValueRows|Set<(TechnicalFieldValue|UserFieldValue|AiFieldValue|TagAssignment|TagRejection|AnalysisRun|CustomValue)>\(\))[^;{]*?\.\s*(Add|AddRange|AddAsync|AddRangeAsync|Update|UpdateRange|Remove|RemoveRange|ExecuteDelete|ExecuteDeleteAsync|ExecuteUpdate|ExecuteUpdateAsync)\(
        |\b(INSERT\s+(OR\s+\w+\s+)?INTO|REPLACE\s+INTO|UPDATE|DELETE\s+FROM)\s+["\\]*(technical_field_value|user_field_value|ai_field_value|tag_assignment|tag_rejection|analysis_run|custom_value)\b
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase)]
    private static partial Regex TableWrite();

    [GeneratedRegex("""^    (?:public|private|internal|protected)[^=;\n]*?\s(\w+)(?:<\w+>)?\(""", RegexOptions.Multiline)]
    private static partial Regex MethodStart();
}
