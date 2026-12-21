using Microsoft.EntityFrameworkCore;
using Mochi.Protocol.Sessions;

namespace Mochi.Backend.Models.Databases
{
    internal class SessionCatalogContext(DbContextOptions<SessionCatalogContext> options) : DbContext(options)
    {
        public DbSet<SessionMetadata> Sessions => Set<SessionMetadata>();

        public static bool ContainsIgnoreCase(string value, string search)
        {
            return value.Contains(search, StringComparison.OrdinalIgnoreCase);
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDbFunction(typeof(SessionCatalogContext)
                    .GetMethod(nameof(ContainsIgnoreCase))!)
                .HasName("mochi_contains_ignore_case");

            modelBuilder.Entity<SessionMetadata>(entity =>
            {
                entity.ToTable("Sessions");
                entity.HasKey(x => x.SessionId);
                entity.Property(x => x.SessionId).HasMaxLength(32).IsRequired();
                entity.Property(x => x.Parent).HasMaxLength(32).IsRequired();
                entity.Property(x => x.SummaryName).IsRequired();
                entity.Property(x => x.CreatedAt).IsRequired();
                entity.HasIndex(x => new { x.CreatedAt, x.SessionId })
                    .IsDescending(true, false);
            });
        }
    }
}
