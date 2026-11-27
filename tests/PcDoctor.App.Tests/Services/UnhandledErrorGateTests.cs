using Microsoft.Extensions.Time.Testing;
using PcDoctor.App.Services;

namespace PcDoctor.App.Tests.Services;

/// <summary>
/// Регрессия Stage 1.1: ошибка отрисовки повторялась на каждом кадре, каждое повторение открывало новое окно ошибки
/// во вложенном цикле сообщений — до переполнения стека. Теперь окно одно, повторы не показываются и не засоряют журнал.
/// </summary>
public class UnhandledErrorGateTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));

    private static InvalidOperationException RenderError()
    {
        try
        {
            throw new InvalidOperationException("Cannot freeze this Freezable.");
        }
        catch (InvalidOperationException ex)
        {
            return ex;
        }
    }

    [Fact]
    public void FirstError_IsLoggedAndShown()
    {
        var gate = new UnhandledErrorGate(_time);

        var decision = gate.OnError(RenderError());

        Assert.True(decision.LogDetails);
        Assert.True(decision.ShowDialog);
        Assert.Equal(0, decision.SuppressedSinceLastLog);
    }

    [Fact]
    public void ErrorsWhileDialogIsOpen_NeverOpenAnotherDialog()
    {
        var gate = new UnhandledErrorGate(_time);
        Assert.True(gate.OnError(RenderError()).ShowDialog);

        // Окно открыто: отрисовка падает на каждом кадре во вложенном цикле сообщений.
        for (var i = 0; i < 10_000; i++)
        {
            var decision = gate.OnError(RenderError());
            Assert.False(decision.ShowDialog);
            Assert.False(decision.LogDetails);
        }

        // Другая ошибка в это время тоже не открывает второе окно, но записывается.
        var other = gate.OnError(new IOException("disk"));
        Assert.True(other.LogDetails);
        Assert.False(other.ShowDialog);
    }

    [Fact]
    public void SameErrorAfterDialogClosed_IsNotShownAgainWithinAMinute()
    {
        var gate = new UnhandledErrorGate(_time);
        gate.OnError(RenderError());
        gate.DialogClosed();

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(gate.OnError(RenderError()).ShowDialog);

        // Новая, другая ошибка после закрытия окна показывается.
        Assert.True(gate.OnError(new IOException("disk")).ShowDialog);
    }

    [Fact]
    public void RepeatedError_IsLoggedAgainAfterAMinute_WithNumberOfSuppressedRepeats()
    {
        var gate = new UnhandledErrorGate(_time);
        gate.OnError(RenderError());
        gate.DialogClosed();
        for (var i = 0; i < 500; i++)
        {
            gate.OnError(RenderError());
        }

        _time.Advance(UnhandledErrorGate.RepeatWindow);
        var decision = gate.OnError(RenderError());

        Assert.True(decision.LogDetails);
        Assert.Equal(500, decision.SuppressedSinceLastLog);
        Assert.True(decision.ShowDialog); // окно закрыто и прошла минута — можно напомнить
    }
}
