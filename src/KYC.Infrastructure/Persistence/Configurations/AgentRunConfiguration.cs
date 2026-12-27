using KYC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KYC.Infrastructure.Persistence.Configurations;

public class AgentRunConfiguration : IEntityTypeConfiguration<AgentRun>
{
    public void Configure(EntityTypeBuilder<AgentRun> builder)
    {
        builder.ToTable("agent_runs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.KycCaseId).IsRequired();
        // AM-07: índice único filtrado — no máximo um run ativo (Pending=0/Running=1/WaitingHuman=2)
        // por caso+trigger. Duas criações concorrentes para o mesmo caso+trigger colidem aqui em vez
        // de duplicar o run; o repositório/mestre recuperam o run ativo existente.
        builder.HasIndex(x => new { x.KycCaseId, x.Trigger })
            .HasFilter("\"Status\" IN (0, 1, 2)")
            .IsUnique();
        builder.Property(x => x.PolicyVersion).HasMaxLength(32);
        builder.Property(x => x.ScoringConfigVersion).HasMaxLength(32);
        builder.Property(x => x.ModelName).HasMaxLength(128);
        builder.Property(x => x.PromptHash).HasMaxLength(128);
        builder.HasMany(x => x.Tasks)
            .WithOne()
            .HasForeignKey(x => x.AgentRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}