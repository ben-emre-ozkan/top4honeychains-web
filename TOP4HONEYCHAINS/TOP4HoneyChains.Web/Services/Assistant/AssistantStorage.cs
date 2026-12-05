using Microsoft.EntityFrameworkCore;

namespace TOP4HoneyChains.Web.Services.Assistant
{
    // The assistant's own tables (db/migrations/038_assistant.sql). A separate DbContext without the AuditInterceptor:
    // conversations are not business records and never reach the hash-chained audit log (brief rule 8).
    public class AssistantDbContext : DbContext
    {
        public AssistantDbContext(DbContextOptions<AssistantDbContext> options) : base(options) { }

        public DbSet<AssistantConversation> Conversations => Set<AssistantConversation>();
        public DbSet<AssistantMessage> Messages => Set<AssistantMessage>();
        public DbSet<AssistantToolCall> ToolCalls => Set<AssistantToolCall>();
        public DbSet<AssistantPendingAction> PendingActions => Set<AssistantPendingAction>();
        public DbSet<AssistantAlias> Aliases => Set<AssistantAlias>();
        public DbSet<AssistantUsageRow> Usage => Set<AssistantUsageRow>();
        public DbSet<AssistantIncident> Incidents => Set<AssistantIncident>();

        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<AssistantConversation>(e =>
            {
                e.ToTable("AssistantConversations");
                e.HasKey(x => x.ConversationId);
                e.Property(x => x.UserId).HasMaxLength(450);
                e.Property(x => x.Language).HasMaxLength(10).IsUnicode(false);
            });
            b.Entity<AssistantMessage>(e =>
            {
                e.ToTable("AssistantMessages");
                e.HasKey(x => x.MessageId);
                e.Property(x => x.Role).HasMaxLength(16).IsUnicode(false);
                e.Property(x => x.Kind).HasMaxLength(16).IsUnicode(false);
                e.Property(x => x.Provider).HasMaxLength(40).IsUnicode(false);
                e.HasIndex(x => new { x.ConversationId, x.Seq }).IsUnique();
                e.HasOne<AssistantConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            });
            b.Entity<AssistantToolCall>(e =>
            {
                e.ToTable("AssistantToolCalls");
                e.HasKey(x => x.ToolCallId);
                e.Property(x => x.Name).HasMaxLength(64).IsUnicode(false);
                e.Property(x => x.Arguments).HasMaxLength(4000);
                e.Property(x => x.Outcome).HasMaxLength(20).IsUnicode(false);
                e.HasOne<AssistantConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            });
            b.Entity<AssistantPendingAction>(e =>
            {
                e.ToTable("AssistantPendingActions");
                e.HasKey(x => x.ActionId);
                e.Property(x => x.ActionId).HasMaxLength(64).IsUnicode(false);
                e.Property(x => x.UserId).HasMaxLength(450);
                e.Property(x => x.Kind).HasMaxLength(40).IsUnicode(false);
                e.Property(x => x.PayloadHash).HasMaxLength(64).IsUnicode(false).IsFixedLength();
                e.Property(x => x.State).HasMaxLength(16).IsUnicode(false);
                e.Property(x => x.Result).HasMaxLength(2000);
                e.HasOne<AssistantConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            });
            b.Entity<AssistantAlias>(e =>
            {
                e.ToTable("AssistantAliases");
                e.HasKey(x => new { x.ConversationId, x.Alias });
                e.Property(x => x.Alias).HasMaxLength(16);
                e.Property(x => x.Kind).HasMaxLength(1).IsUnicode(false).IsFixedLength();
                e.Property(x => x.EntityType).HasMaxLength(40).IsUnicode(false);
                e.Property(x => x.EntityKey).HasMaxLength(450);
                e.Property(x => x.Field).HasMaxLength(40).IsUnicode(false);
                e.HasOne<AssistantConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            });
            b.Entity<AssistantUsageRow>(e =>
            {
                e.ToTable("AssistantUsage");
                e.HasKey(x => x.UsageId);
                e.Property(x => x.UserId).HasMaxLength(450);
                e.Property(x => x.Provider).HasMaxLength(40).IsUnicode(false);
                e.Property(x => x.Model).HasMaxLength(100).IsUnicode(false);
                e.Property(x => x.Outcome).HasMaxLength(30).IsUnicode(false);
                e.Property(x => x.Tools).HasMaxLength(2000);
            });
            b.Entity<AssistantIncident>(e =>
            {
                e.ToTable("AssistantIncidents");
                e.HasKey(x => x.IncidentId);
                e.Property(x => x.UserId).HasMaxLength(450);
                e.Property(x => x.Kind).HasMaxLength(30).IsUnicode(false);
                e.Property(x => x.Detail).HasMaxLength(400);
            });
        }
    }

    public class AssistantConversation
    {
        public Guid ConversationId { get; set; }
        public string UserId { get; set; } = null!;
        public int MembershipId { get; set; }
        public int OrgId { get; set; }
        public string Language { get; set; } = "tr";
        public DateTime CreatedAt { get; set; }
        public DateTime LastMessageAt { get; set; }
    }

    public static class MessageKinds
    {
        public const string Text = "text";
        public const string Tools = "tools";
        public const string Results = "results";
    }

    public class AssistantMessage
    {
        public long MessageId { get; set; }
        public Guid ConversationId { get; set; }
        public int Seq { get; set; }
        public string Role { get; set; } = null!;
        public string Kind { get; set; } = MessageKinds.Text;
        // JSON of the message's blocks (StoredMessage), aliases only
        public string Content { get; set; } = null!;
        public string? Provider { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class AssistantToolCall
    {
        public long ToolCallId { get; set; }
        public Guid ConversationId { get; set; }
        public string Name { get; set; } = null!;
        public string? Arguments { get; set; }
        public string Outcome { get; set; } = null!;
        public int DurationMs { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public static class PendingActionStates
    {
        public const string Pending = "Pending";
        public const string Executing = "Executing";
        public const string Confirmed = "Confirmed";
        public const string Cancelled = "Cancelled";
        public const string Expired = "Expired";
        public const string Failed = "Failed";
    }

    public class AssistantPendingAction
    {
        public string ActionId { get; set; } = null!;
        public Guid ConversationId { get; set; }
        public string UserId { get; set; } = null!;
        public int MembershipId { get; set; }
        public int OrgId { get; set; }
        public string Kind { get; set; } = null!;
        public string Payload { get; set; } = null!;
        public string PayloadHash { get; set; } = null!;
        public string State { get; set; } = PendingActionStates.Pending;
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? Result { get; set; }
    }

    public class AssistantAlias
    {
        public Guid ConversationId { get; set; }
        public string Alias { get; set; } = null!;
        public string Kind { get; set; } = null!;
        public string EntityType { get; set; } = null!;
        public string EntityKey { get; set; } = null!;
        public string Field { get; set; } = null!;
        public DateTime CreatedAt { get; set; }
    }

    public class AssistantUsageRow
    {
        public long UsageId { get; set; }
        public DateTime At { get; set; }
        public string UserId { get; set; } = null!;
        public int OrgId { get; set; }
        public Guid? ConversationId { get; set; }
        public string Provider { get; set; } = null!;
        public string? Model { get; set; }
        public int InputTokens { get; set; }
        public int OutputTokens { get; set; }
        public int DurationMs { get; set; }
        public int Rounds { get; set; }
        public string Outcome { get; set; } = null!;
        public string? Tools { get; set; }
    }

    public class AssistantIncident
    {
        public long IncidentId { get; set; }
        public DateTime At { get; set; }
        public string UserId { get; set; } = null!;
        public int OrgId { get; set; }
        public Guid? ConversationId { get; set; }
        public string Kind { get; set; } = null!;
        public string? Detail { get; set; }
    }
}
