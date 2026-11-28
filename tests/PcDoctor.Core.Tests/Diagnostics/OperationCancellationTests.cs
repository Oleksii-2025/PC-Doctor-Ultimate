using PcDoctor.Application.Diagnostics;

namespace PcDoctor.Core.Tests.Diagnostics;

/// <summary>
/// Источник отмены операции: освобождение никогда не пересекается с отменой, выполняется ровно один раз и только после
/// завершения операции и всех вызовов отмены. Гонки воспроизводятся детерминированно — обработчиками отмены,
/// которые выполняются внутри Cancel().
/// </summary>
public sealed class OperationCancellationTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(15);

    /// <summary>Источник освобождён: обращение к WaitHandle токена освобождённого источника бросает ObjectDisposedException.</summary>
    private static bool SourceIsDisposed(CancellationToken token)
    {
        try
        {
            _ = token.WaitHandle;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    [Fact]
    public void CompletionWithoutCancel_DisposesOnce()
    {
        var cancellation = new OperationCancellation(CancellationToken.None);

        cancellation.Dispose();
        cancellation.Dispose(); // повторно — без последствий

        Assert.True(cancellation.IsDisposed);
        Assert.True(SourceIsDisposed(cancellation.Token));
        Assert.False(cancellation.CancellationRequested);
    }

    [Fact]
    public void CompletionInsideCancel_DisposalWaitsUntilCancelReturns()
    {
        // Обработчик отмены синхронно «завершает операцию» — как продолжение задачи, выполняемое внутри Cancel().
        var cancellation = new OperationCancellation(CancellationToken.None);
        bool? disposedInsideCancel = null;
        bool? sourceUsableInsideCancel = null;
        cancellation.Token.Register(() =>
        {
            cancellation.Dispose();
            disposedInsideCancel = cancellation.IsDisposed;
            sourceUsableInsideCancel = !SourceIsDisposed(cancellation.Token);
        });

        var errors = cancellation.RequestCancel();

        Assert.Null(errors);
        Assert.False(disposedInsideCancel); // во время Cancel() источник не освобождён
        Assert.True(sourceUsableInsideCancel);
        Assert.True(cancellation.IsDisposed); // освобождён сразу после выхода из Cancel()
        Assert.True(SourceIsDisposed(cancellation.Token));
    }

    [Fact]
    public async Task ConcurrentCancels_AndCompletion_DisposeOnlyAfterTheLastCancelReturns()
    {
        // Первый вызов отмены (например, тайм-аут) застревает в обработчике; второй (отмена пользователем)
        // выполняется одновременно; операция завершается, пока первый ещё внутри Cancel().
        var cancellation = new OperationCancellation(CancellationToken.None);
        using var insideHandler = new ManualResetEventSlim(false);
        using var releaseHandler = new ManualResetEventSlim(false);
        cancellation.Token.Register(() =>
        {
            insideHandler.Set();
            releaseHandler.Wait(Guard);
        });

        var first = Task.Run(cancellation.RequestCancel);
        Assert.True(insideHandler.Wait(Guard), "The first cancel must be running its handler.");

        var second = await Task.Run(cancellation.RequestCancel).WaitAsync(Guard);
        Assert.Null(second);

        cancellation.Dispose(); // операция завершилась
        Assert.False(cancellation.IsDisposed); // первый Cancel() ещё выполняется — освобождать нельзя
        Assert.False(SourceIsDisposed(cancellation.Token));

        releaseHandler.Set();
        Assert.Null(await first.WaitAsync(Guard));

        Assert.True(cancellation.IsDisposed);
        Assert.True(SourceIsDisposed(cancellation.Token));
        Assert.True(cancellation.CancellationRequested);
    }

    [Fact]
    public void CancelAfterCompletion_DoesNothing_AndDoesNotThrow()
    {
        var cancellation = new OperationCancellation(CancellationToken.None);
        var calls = 0;
        cancellation.Token.Register(() => calls++);
        cancellation.Dispose();

        Assert.Null(cancellation.RequestCancel());
        Assert.Null(cancellation.RequestCancel());

        Assert.Equal(0, calls);
        Assert.True(cancellation.CancellationRequested);
        Assert.True(cancellation.IsDisposed);
    }

    [Fact]
    public void CancelThenCompletion_DisposesOnCompletion()
    {
        var cancellation = new OperationCancellation(CancellationToken.None);

        Assert.Null(cancellation.RequestCancel());
        Assert.True(cancellation.Token.IsCancellationRequested);
        Assert.False(cancellation.IsDisposed); // операция ещё выполняется — источник жив

        cancellation.Dispose();
        Assert.True(cancellation.IsDisposed);
    }

    [Fact]
    public void FailingCancellationHandler_IsReturned_NotThrown_AndDisposalStillHappens()
    {
        var cancellation = new OperationCancellation(CancellationToken.None);
        cancellation.Token.Register(() => throw new InvalidOperationException("handler failed"));

        var errors = cancellation.RequestCancel();
        cancellation.Dispose();

        Assert.NotNull(errors);
        Assert.Contains(errors.InnerExceptions, e => e.Message == "handler failed");
        Assert.True(cancellation.IsDisposed);
    }

    [Fact]
    public void LinkedExternalToken_CancelsTheOperation()
    {
        using var user = new CancellationTokenSource();
        var cancellation = new OperationCancellation(user.Token);

        user.Cancel();

        Assert.True(cancellation.Token.IsCancellationRequested);
        cancellation.Dispose();
        Assert.True(cancellation.IsDisposed);
    }

    [Fact]
    public void ExternalCancel_HandlerCompletesOperationInside_DisposalWaitsUntilCancelReturns()
    {
        // Пользователь отменяет внешний токен; обработчик отмены операции синхронно «завершает операцию» (Dispose) —
        // всё в одном потоке, внутри user.Cancel(). Источник не должен освобождаться, пока его Cancel() выполняется.
        using var user = new CancellationTokenSource();
        var cancellation = new OperationCancellation(user.Token);
        bool? disposedInsideCancel = null;
        bool? sourceUsableInsideCancel = null;
        cancellation.Token.Register(() =>
        {
            cancellation.Dispose();
            disposedInsideCancel = cancellation.IsDisposed;
            sourceUsableInsideCancel = !SourceIsDisposed(cancellation.Token);
        });

        user.Cancel();

        Assert.True(cancellation.Token.IsCancellationRequested);
        Assert.True(cancellation.CancellationRequested);
        Assert.False(disposedInsideCancel);
        Assert.True(sourceUsableInsideCancel);
        Assert.True(cancellation.IsDisposed); // освобождён сразу после выхода из Cancel()
        Assert.True(SourceIsDisposed(cancellation.Token));
    }

    [Fact]
    public async Task ExternalCancel_ConcurrentWithRequestCancelAndCompletion_DisposesAfterTheLastCancel()
    {
        // Внешняя отмена застревает в обработчике; одновременно — RequestCancel (тайм-аут) и завершение операции.
        using var user = new CancellationTokenSource();
        var cancellation = new OperationCancellation(user.Token);
        using var insideHandler = new ManualResetEventSlim(false);
        using var releaseHandler = new ManualResetEventSlim(false);
        cancellation.Token.Register(() =>
        {
            insideHandler.Set();
            releaseHandler.Wait(Guard);
        });

        var external = Task.Run(user.Cancel);
        Assert.True(insideHandler.Wait(Guard), "The external cancel must be running the handler.");

        Assert.Null(await Task.Run(cancellation.RequestCancel).WaitAsync(Guard));
        cancellation.Dispose();
        Assert.False(cancellation.IsDisposed); // внешняя отмена ещё внутри Cancel()
        Assert.False(SourceIsDisposed(cancellation.Token));

        releaseHandler.Set();
        await external.WaitAsync(Guard);

        Assert.True(cancellation.IsDisposed);
        Assert.True(SourceIsDisposed(cancellation.Token));
    }

    [Fact]
    public void ExternalTokenAlreadyCancelled_CancelsTheOperationImmediately()
    {
        using var user = new CancellationTokenSource();
        user.Cancel();

        var cancellation = new OperationCancellation(user.Token);

        Assert.True(cancellation.Token.IsCancellationRequested);
        Assert.False(cancellation.IsDisposed);
        cancellation.Dispose();
        Assert.True(cancellation.IsDisposed);
    }

    [Fact]
    public void ExternalCancel_AfterCompletion_DoesNotTouchTheReleasedSource()
    {
        using var user = new CancellationTokenSource();
        var cancellation = new OperationCancellation(user.Token);
        var calls = 0;
        cancellation.Token.Register(() => calls++);
        cancellation.Dispose();

        user.Cancel(); // регистрация уже снята — ни обработчиков, ни исключений

        Assert.Equal(0, calls);
        Assert.True(cancellation.IsDisposed);
    }

    [Fact]
    public void ExternalCancel_FailingHandler_IsNotThrownToTheCanceller()
    {
        using var user = new CancellationTokenSource();
        var cancellation = new OperationCancellation(user.Token);
        cancellation.Token.Register(() => throw new InvalidOperationException("handler failed"));

        var error = Record.Exception(user.Cancel);

        Assert.Null(error);
        Assert.True(cancellation.Token.IsCancellationRequested);
        cancellation.Dispose();
        Assert.True(cancellation.IsDisposed);
    }

    [Fact]
    public async Task ManyParallelCancels_WithCompletion_NeverThrow_AndDisposeExactlyOnce()
    {
        for (var round = 0; round < 200; round++)
        {
            // Четыре отмены, внешняя отмена пользователем и завершение операции — одновременно.
            using var user = new CancellationTokenSource();
            var cancellation = new OperationCancellation(user.Token);
            using var start = new ManualResetEventSlim(false);
            var cancels = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                start.Wait(Guard);
                return cancellation.RequestCancel();
            })).ToList();
            var external = Task.Run(() =>
            {
                start.Wait(Guard);
                user.Cancel();
            });
            var completion = Task.Run(() =>
            {
                start.Wait(Guard);
                cancellation.Dispose();
            });

            start.Set();
            await Task.WhenAll(cancels).WaitAsync(Guard);
            await external.WaitAsync(Guard);
            await completion.WaitAsync(Guard);

            Assert.All(cancels, c => Assert.Null(c.Result));
            Assert.True(cancellation.IsDisposed);
        }
    }
}
