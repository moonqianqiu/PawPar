using PawPar.Services;

namespace PawPar.Tests;

[Collection("Localization")]
public class LocalizationTests
{
    [Fact]
    public void Apply_LoadsStringsWithoutApplicationAndIsThreadSafe()
    {
        var previous = Loc.Language;
        try
        {
            Loc.Apply("en");
            var values = new string[32];
            Parallel.For(0, values.Length, i => values[i] = Loc.T("L.NavCreate"));

            Assert.All(values, value => Assert.Equal("Create recovery set", value));
            Assert.Equal("Queue", Loc.T("L.NavQueue"));
            Assert.Equal("Queue (3)", Loc.T("L.NavQueueCount", 3));

            Loc.Apply("zh");
            Assert.Equal("创建恢复卷", Loc.T("L.NavCreate"));
            Assert.Equal("L.DoesNotExist", Loc.T("L.DoesNotExist"));
        }
        finally
        {
            Loc.Apply(previous);
        }
    }
}