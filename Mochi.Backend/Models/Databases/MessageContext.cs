using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Models.Databases
{
    internal class MessageContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Message> Messages => Set<Message>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Message>(entity =>
            {
                entity.Property(x => x.Usage).HasConversion(
                    new ValueConverter<MessageUsage?, string?>(
                        usage => usage == null
                            ? null
                            : JsonSerializer.Serialize(usage,
                                JsonSerializerOptions.Default),
                        json => json == null
                            ? null
                            : JsonSerializer.Deserialize<MessageUsage>(
                                json, JsonSerializerOptions.Default)));
                entity.HasIndex(x => new { x.ToolCallId, x.Kind });
                entity.HasIndex(x => new { x.Kind, x.Id });
            });
        }
    }
}
