namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// A stage the processing levels never slow down, e.g. a metadata export (E05-S06): its work may start up to the
/// user's own limit of the pool while other work is limited. Pauses still apply.
/// </summary>
public interface ILimitExemptStage : IStageHandler;
