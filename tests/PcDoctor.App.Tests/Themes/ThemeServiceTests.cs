using PcDoctor.App.Services;

namespace PcDoctor.App.Tests.Themes;

public class ThemeServiceTests
{
    [Theory]
    [InlineData("Dark", AppTheme.Dark)]
    [InlineData("light", AppTheme.Light)]
    [InlineData("garbage", AppTheme.System)]
    [InlineData("42", AppTheme.System)]
    [InlineData(null, AppTheme.System)]
    public void Parse_IsTolerantToBrokenSettings(string? value, AppTheme expected)
    {
        Assert.Equal(expected, ThemeService.Parse(value));
    }

    [Fact]
    public void Apply_WithoutWpfApplication_DoesNotThrow()
    {
        if (System.Windows.Application.Current is not null)
        {
            return; // сценарий проверяется только без экземпляра Application
        }

        var service = new ThemeService();

        service.Apply(AppTheme.Dark);

        Assert.Equal(AppTheme.Dark, service.Current);
    }
}
