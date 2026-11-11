using Sak.Core.Correlation;
using Sak.Core.Processes;

namespace Sak.Tests.Core;

public class ProcessKeyTests
{
    private static readonly DateTime T0 = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Same_pid_and_creation_time_are_the_same_instance()
    {
        Assert.Equal(new ProcessKey(1234, T0), new ProcessKey(1234, T0));
    }

    [Fact]
    public void Reused_pid_with_different_creation_time_is_a_different_instance()
    {
        // PRC-03: Windows повторно выдаёт PID, ключ обязан различать экземпляры.
        var first = new ProcessKey(1234, T0);
        var reused = new ProcessKey(1234, T0.AddSeconds(5));

        Assert.NotEqual(first, reused);
    }

    [Fact]
    public void Creation_time_difference_of_one_tick_is_a_different_instance()
    {
        Assert.NotEqual(new ProcessKey(1234, T0), new ProcessKey(1234, T0.AddTicks(1)));
    }

    [Fact]
    public void Reused_pid_keys_can_coexist_in_a_dictionary()
    {
        var instances = new Dictionary<ProcessKey, string>
        {
            [new ProcessKey(1234, T0)] = "first",
            [new ProcessKey(1234, T0.AddMinutes(1))] = "second",
        };

        Assert.Equal(2, instances.Count);
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void Non_utc_creation_time_is_rejected(DateTimeKind kind)
    {
        var time = DateTime.SpecifyKind(T0, kind);

        Assert.Throws<ArgumentException>(() => new ProcessKey(1234, time));
    }

    [Fact]
    public void Negative_pid_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProcessKey(-1, T0));
    }

    [Fact]
    public void ToString_is_culture_independent()
    {
        Assert.Equal("1234@2026-11-11T12:00:00.0000000Z", new ProcessKey(1234, T0).ToString());
    }

    [Fact]
    public void Confidence_levels_are_ordered_by_strength()
    {
        Assert.True(Confidence.Confirmed > Confidence.Observed);
        Assert.True(Confidence.Observed > Confidence.Assumed);
    }
}
