using System.Threading.Tasks;
using Xunit;

namespace MediaFileClassifier.Domain.Tests;

public sealed class DeliberateSlowTest
{
    [Fact]
    public async Task Takes_SixSeconds() => await Task.Delay(6000);
}
