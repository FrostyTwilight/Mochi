using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;

namespace Mochi.Backend.Models.Databases
{
    /// <summary>
    /// Wraps a <typeparamref name="TContext"/> in a single-threaded dispatcher (similar to a
    /// single-threaded <see cref="SynchronizationContext"/>). Every operation is posted to the
    /// same dedicated thread and exposed as an awaitable task, so the underlying DbContext is
    /// never accessed from more than one thread. The context is periodically recreated to
    /// discard tracked entities accumulated by long-lived sessions.
    /// </summary>
    internal sealed class AsyncMessageContext<TContext> : IDisposable, IAsyncDisposable
        where TContext : DbContext
    {
        private const int DefaultRebuildAfterOperations = 1024;

        private readonly BlockingCollection<Action<ContextHolder>> _queue = [];
        private readonly Thread _thread;
        private readonly TaskCompletionSource _initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _disposed;

        /// <summary>
        /// Creates the first context on the dedicated thread and runs the optional initialization
        /// once. The constructor waits until initialization has completed.
        /// </summary>
        public AsyncMessageContext(
            Func<TContext> contextFactory,
            Action<TContext>? initialize = null,
            int rebuildAfterOperations = DefaultRebuildAfterOperations)
        {
            ArgumentNullException.ThrowIfNull(contextFactory);
            if (rebuildAfterOperations < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(rebuildAfterOperations));
            }

            _thread = new Thread(() =>
                Run(contextFactory, initialize, rebuildAfterOperations))
            {
                IsBackground = true,
                Name = $"AsyncMessageContext<{typeof(TContext).Name}>"
            };
            _thread.Start();
            _initialized.Task.GetAwaiter().GetResult();
        }

        private void Run(
            Func<TContext> contextFactory,
            Action<TContext>? initialize,
            int rebuildAfterOperations)
        {
            ContextHolder holder;
            try
            {
                holder = new ContextHolder(contextFactory, initialize, rebuildAfterOperations);
            }
            catch (Exception ex)
            {
                _initialized.SetException(ex);
                return;
            }

            _initialized.SetResult();

            try
            {
                foreach (var operation in _queue.GetConsumingEnumerable())
                {
                    operation(holder);
                }
            }
            finally
            {
                holder.Dispose();
            }
        }

        /// <summary>
        /// Posts an operation to the context thread and returns a task that completes when it
        /// has finished running there.
        /// </summary>
        public Task InvokeAsync(Action<TContext> operation)
        {
            ArgumentNullException.ThrowIfNull(operation);
            return InvokeAsync<object?>(context =>
            {
                operation(context);
                return null;
            });
        }

        /// <summary>
        /// Posts an operation to the context thread and returns a task with its result.
        /// </summary>
        public Task<T> InvokeAsync<T>(Func<TContext, T> operation)
        {
            ArgumentNullException.ThrowIfNull(operation);

            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                _queue.Add(holder =>
                {
                    try
                    {
                        tcs.SetResult(operation(holder.GetContext()));
                    }
                    catch (Exception ex)
                    {
                        tcs.SetException(ex);
                    }
                });
            }
            catch (InvalidOperationException)
            {
                // CompleteAdding ran concurrently with this call.
                throw new ObjectDisposedException(nameof(AsyncMessageContext<TContext>));
            }

            return tcs.Task;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            // Let operations that were already queued finish, then stop the worker thread.
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add(_ => tcs.SetResult());
            await tcs.Task.ConfigureAwait(false);
            _queue.CompleteAdding();

            await Task.Run(_thread.Join).ConfigureAwait(false);
            // Pooled connections outlive their disposed DbContext, so release them
            // after the worker has disposed the context it owned.
            SqliteConnection.ClearAllPools();
        }

        public void Dispose()
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        private sealed class ContextHolder
        {
            private readonly Func<TContext> _contextFactory;
            private readonly Action<TContext>? _initialize;
            private readonly int _rebuildAfterOperations;
            private TContext? _context;
            private int _operationsSinceRebuild;
            private bool _initialized;

            public ContextHolder(
                Func<TContext> contextFactory,
                Action<TContext>? initialize,
                int rebuildAfterOperations)
            {
                _contextFactory = contextFactory;
                _initialize = initialize;
                _rebuildAfterOperations = rebuildAfterOperations;
                _context = CreateContext();
            }

            public TContext GetContext()
            {
                if (_operationsSinceRebuild == _rebuildAfterOperations)
                {
                    _context?.SaveChanges();
                    _context?.Dispose();
                    _context = null;
                    _context = CreateContext();
                    _operationsSinceRebuild = 0;
                }
                _operationsSinceRebuild++;
                return _context!;
            }

            public void Dispose()
            {
                _context?.Dispose();
                _context = null;
            }

            private TContext CreateContext()
            {
                var context = _contextFactory();
                if (_initialized)
                {
                    return context;
                }
                try
                {
                    _initialize?.Invoke(context);
                    _initialized = true;
                    return context;
                }
                catch
                {
                    context.Dispose();
                    throw;
                }
            }
        }
    }
}
