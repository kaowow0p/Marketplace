using System.Text.Json;
using Marketplace.BuildingBlocks.Inbox;
using Marketplace.BuildingBlocks.Messaging;
using Marketplace.BuildingBlocks.Outbox;
using Marketplace.Contracts.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;

namespace Marketplace.BuildingBlocks.Tests;

public sealed class TestDbContext(DbContextOptions<TestDbContext> options)
    : DbContext(options), IOutboxDbContext, IInboxDbContext
{
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();
    public DbSet<Note> Notes => Set<Note>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyOutbox().ApplyInbox();
        modelBuilder.Entity<Note>().ToTable("notes");
    }
}

public sealed class Note
{
    public Guid Id { get; set; }
    public string Text { get; set; } = "";
}

public sealed class FakeProducer : IKafkaProducer
{
    public List<(string Topic, string Key, string Value)> Sent { get; } = [];
    public bool Fail { get; set; }

    public Task ProduceAsync(string topic, string key, string value, CancellationToken cancellationToken)
    {
        if (Fail)
        {
            throw new InvalidOperationException("Kafka is down");
        }

        lock (Sent)
        {
            Sent.Add((topic, key, value));
        }

        return Task.CompletedTask;
    }
}

[Trait("Category", "Integration")]
public sealed class OutboxInboxTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _services = new ServiceCollection()
            .AddDbContext<TestDbContext>(o => o.UseNpgsql(_postgres.GetConnectionString()))
            .BuildServiceProvider();
        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private OutboxPublisher<TestDbContext> CreatePublisher(IKafkaProducer producer) => new(
        _services.GetRequiredService<IServiceScopeFactory>(), producer, new OutboxOptions(), TimeProvider.System,
        NullLogger<OutboxPublisher<TestDbContext>>.Instance);

    private async Task<Guid> SaveNoteWithEventAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        db.Notes.Add(new Note { Id = Guid.NewGuid(), Text = "hello" });
        var message = db.AddOutboxMessage("test.topic", "key-1", new UserRegistered(Guid.NewGuid(), "a@b.c"), DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        return message.Id;
    }

    [Fact]
    public async Task Event_saved_with_business_change_is_published_and_marked()
    {
        var id = await SaveNoteWithEventAsync();
        var producer = new FakeProducer();

        var count = await CreatePublisher(producer).PublishBatchAsync(CancellationToken.None);

        Assert.Equal(1, count);
        var sent = Assert.Single(producer.Sent);
        Assert.Equal("test.topic", sent.Topic);
        var envelope = JsonSerializer.Deserialize<EventEnvelope>(sent.Value, EventJson.Options)!;
        Assert.Equal(id, envelope.MessageId);
        Assert.Equal(nameof(UserRegistered), envelope.Type);
        Assert.Equal("a@b.c", envelope.GetPayload<UserRegistered>().Email);

        await using var scope = _services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<TestDbContext>().OutboxMessages.SingleAsync();
        Assert.NotNull(row.ProcessedAt);
    }

    [Fact]
    public async Task Failed_produce_keeps_message_for_retry()
    {
        await SaveNoteWithEventAsync();
        var producer = new FakeProducer { Fail = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreatePublisher(producer).PublishBatchAsync(CancellationToken.None));

        await using (var scope = _services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<TestDbContext>().OutboxMessages.SingleAsync();
            Assert.Null(row.ProcessedAt);
            Assert.Equal(1, row.Attempts);
        }

        producer.Fail = false;
        Assert.Equal(1, await CreatePublisher(producer).PublishBatchAsync(CancellationToken.None));
        Assert.Single(producer.Sent);
    }

    [Fact]
    public async Task Parallel_publishers_do_not_send_the_same_row_twice()
    {
        for (var i = 0; i < 50; i++)
        {
            await SaveNoteWithEventAsync();
        }

        var producer = new FakeProducer();
        var publishers = Enumerable.Range(0, 4).Select(_ => CreatePublisher(producer)).ToList();

        await Task.WhenAll(publishers.Select(p => p.PublishBatchAsync(CancellationToken.None)));
        // Anything skipped because it was locked by another publisher is picked up now.
        await publishers[0].PublishBatchAsync(CancellationToken.None);

        Assert.Equal(50, producer.Sent.Count);
        Assert.Equal(50, producer.Sent.Select(s => s.Value).Distinct().Count());
    }

    [Fact]
    public async Task Inbox_processes_a_message_only_once()
    {
        var envelope = new EventEnvelope(Guid.NewGuid(), "Test", DateTimeOffset.UtcNow, null, null, JsonDocument.Parse("{}").RootElement);
        var handled = 0;

        async Task<bool> ProcessAsync()
        {
            await using var scope = _services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            return await db.ProcessOnceAsync(envelope, "test-consumer", _ =>
            {
                Interlocked.Increment(ref handled);
                db.Notes.Add(new Note { Id = Guid.NewGuid(), Text = "side effect" });
                return Task.CompletedTask;
            }, CancellationToken.None);
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ProcessAsync()));

        Assert.Equal(1, results.Count(r => r));
        await using var check = _services.CreateAsyncScope();
        Assert.Equal(1, await check.ServiceProvider.GetRequiredService<TestDbContext>().Notes.CountAsync());
    }
}
