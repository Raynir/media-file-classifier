using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.AI.Onnx;
using MediaFileClassifier.Testing.Hardware;

namespace MediaFileClassifier.Infrastructure.Tests.AI.Onnx;

/// <summary>
/// Tests for the intra-op threads of CPU sessions (MFC-1163): the sessions of the files analysed in parallel share the
/// logical processors but one, so the UI thread keeps a processor.
/// </summary>
public sealed class CpuSessionThreadsTests
{
    [Theory]
    [InlineData(8, 4, 1)]
    [InlineData(28, 8, 3)]
    [InlineData(16, 2, 7)]
    [InlineData(2, 1, 1)]
    [InlineData(1, 1, 1)]
    [InlineData(4, 0, 3)]
    public void CpuThreadsPerSession_SharesAllButOneProcessor(int logicalProcessors, int parallelism, int expected)
        => Assert.Equal(expected, OnnxSessionFactory.CpuThreadsPerSession(logicalProcessors, parallelism));

    [Fact]
    public void CpuOptions_UseTheSharedThreadCount()
    {
        var factory = new OnnxSessionFactory(hardware: new FakeHardwareInfo(defaultParallelism: 4, cpuCores: 8));

        using var options = factory.CreateOptions(ExecutionProvider.Cpu, threads: 0);

        Assert.Equal(1, options.IntraOpNumThreads);
    }

    [Fact]
    public void CpuOptions_KeepAnExplicitThreadCount()
    {
        var factory = new OnnxSessionFactory(hardware: new FakeHardwareInfo(defaultParallelism: 4, cpuCores: 8));

        using var options = factory.CreateOptions(ExecutionProvider.Cpu, threads: 2);

        Assert.Equal(2, options.IntraOpNumThreads);
    }
}
