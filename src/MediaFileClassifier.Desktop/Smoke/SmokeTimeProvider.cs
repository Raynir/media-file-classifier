namespace MediaFileClassifier.Desktop.Smoke;

// The app's clock in a smoke run, so that a step can write data as it was written some days ago.
internal sealed class SmokeTimeProvider : TimeProvider
{
    // How far the clock is behind; zero except while a step seeds.
    public TimeSpan Behind { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() - Behind;
}
