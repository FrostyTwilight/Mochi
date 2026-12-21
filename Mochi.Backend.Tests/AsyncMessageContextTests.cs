using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Mochi.Backend.Models.Databases;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Tests;

public sealed class AsyncMessageContextTests
{
    [Fact]
    public async Task RebuildsContextAfterConfiguredOperationCount()
    {
        var created = 0;
        var initialized = 0;
        var disposed = 0;
        await using (var context = new AsyncMessageContext<TrackingContext>(
            () =>
            {
                Interlocked.Increment(ref created);
                return new TrackingContext(() => Interlocked.Increment(ref disposed));
            },
            _ => Interlocked.Increment(ref initialized),
            rebuildAfterOperations: 3))
        {
            var firstThree = new List<TrackingContext>();
            for (var i = 0; i < 3; i++)
            {
                firstThree.Add(await context.InvokeAsync(c => c));
            }
            Assert.All(firstThree, c => Assert.Same(firstThree[0], c));
            Assert.Equal(0, disposed);

            var fourth = await context.InvokeAsync(c => c);
            Assert.NotSame(firstThree[0], fourth);
            Assert.Equal(1, disposed);
            Assert.Equal(2, created);
            Assert.Equal(1, initialized);
        }

        Assert.Equal(2, disposed);
    }

    [Fact]
    public void InitializationFailureIsReportedByConstructor()
    {
        var contexts = new List<TrackingContext>();
        var disposed = 0;
        var error = Assert.Throws<InvalidOperationException>(() =>
            new AsyncMessageContext<TrackingContext>(
                () =>
                {
                    var trackingContext = new TrackingContext(
                        () => Interlocked.Increment(ref disposed));
                    contexts.Add(trackingContext);
                    return trackingContext;
                },
                _ =>
                {
                    throw new InvalidOperationException("Initialization failed.");
                },
                rebuildAfterOperations: 1));

        Assert.Equal("Initialization failed.", error.Message);
        Assert.Single(contexts);
        Assert.Equal(1, disposed);
    }

    [Fact]
    public async Task SavesPendingChangesBeforeRebuildingContext()
    {
        using var workspace = new TestWorkspace();
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(workspace.Root, "messages.db"),
            Pooling = true
        }.ToString();
        var options = new DbContextOptionsBuilder<MessageContext>()
            .UseSqlite(connectionString)
            .Options;
        await using var context = new AsyncMessageContext<MessageContext>(
            () => new MessageContext(options),
            database => database.Database.EnsureCreated(),
            rebuildAfterOperations: 2);

        await context.InvokeAsync(database =>
        {
            database.Messages.Add(new Message
            {
                Kind = Message.MessageKind.User,
                Content = "saved"
            });
            database.SaveChanges();
        });
        await context.InvokeAsync(database =>
        {
            database.Messages.Add(new Message
            {
                Kind = Message.MessageKind.User,
                Content = "pending"
            });
        });

        var found = await context.InvokeAsync(database =>
            database.Messages.SingleOrDefault(x => x.Content == "pending"));

        Assert.NotNull(found);
    }

    private sealed class TrackingContext(Action onDispose) : DbContext
    {
        public override int SaveChanges()
        {
            return 0;
        }

        public override void Dispose()
        {
            onDispose();
            base.Dispose();
        }
    }
}
