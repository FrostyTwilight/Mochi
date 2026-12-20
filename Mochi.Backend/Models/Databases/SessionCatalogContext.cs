using Microsoft.EntityFrameworkCore;
using Mochi.Protocol.Sessions;

namespace Mochi.Backend.Models.Databases
{
    internal class SessionCatalogContext(DbContextOptions<SessionCatalogContext> options) : DbContext(options)
    {
        public DbSet<SessionMetadata> Sessions => Set<SessionMetadata>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SessionMetadata>(entity =>
            {
                entity.ToTable("Sessions");
                entity.HasKey(x => x.SessionId);
                entity.Property(x => x.SessionId).HasMaxLength(32).IsRequired();
                entity.Property(x => x.SummaryName).IsRequired();
                entity.Property(x => x.CreatedAt).IsRequired();
            });
        }
    }
}
