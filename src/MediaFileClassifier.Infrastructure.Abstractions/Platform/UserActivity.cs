namespace MediaFileClassifier.Infrastructure.Abstractions.Platform;

/// <summary>
/// How recently the user used the computer.
/// </summary>
/// <param name="SinceLastInput">Time since the last keyboard, mouse, touch or pen input in any app, or since the
/// computer woke from sleep when that's later.</param>
/// <param name="IsLocked">Whether the user's session is locked.</param>
public readonly record struct UserActivity(TimeSpan SinceLastInput, bool IsLocked);
