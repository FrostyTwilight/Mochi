using Microsoft.EntityFrameworkCore;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Models.Databases
{
    internal class MessageContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Message> Messages => Set<Message>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Message>(entity =>
            {
                entity.HasIndex(x => new { x.ToolCallId, x.Kind });
                entity.HasIndex(x => new { x.Kind, x.Id });
            });
        }
    }
}
