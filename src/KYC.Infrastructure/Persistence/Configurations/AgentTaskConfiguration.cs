using KYC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KYC.Infrastructure.Persistence.Configurations;

public class AgentTaskConfiguration : IEntityTypeConfiguration<AgentTask>
{
    public void Configure(EntityTypeBuilder<AgentTask> builder)
    {
        builder.ToTable("agent_tasks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.AgentRunId).IsRequired();
        builder.Property(x => x.KycCaseId).IsRequired();
        builder.HasIndex(x => new { x.AgentRunId, x.AgentType });
        builder.HasIndex(x => x.KycCaseId);
        builder.Property(x => x.InputHash).HasMaxLength(128);
        builder.Property(x => x.OutputReference).HasMaxLength(512);
        builder.Property(x => x.Error).HasMaxLength(4000);
        builder.Property(x => x.FallbackReason).HasMaxLength(1000);
        // DependsOn (List<Guid>) mapeia para uuid[] no PostgreSQL.
        builder.Property(x => x.DependsOn);
    }
}