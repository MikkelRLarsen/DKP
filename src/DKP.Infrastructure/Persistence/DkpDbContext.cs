using DKP.Domain;
using Microsoft.EntityFrameworkCore;
namespace DKP.Infrastructure.Persistence;

public sealed class DkpDbContext(DbContextOptions<DkpDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Character> Characters => Set<Character>();
    public DbSet<ShopItem> ShopItems => Set<ShopItem>();
    public DbSet<ShopPurchaseLimit> ShopPurchaseLimits => Set<ShopPurchaseLimit>();
    public DbSet<DkpAwardPreset> DkpAwardPresets => Set<DkpAwardPreset>();
    public DbSet<DkpAwardRequest> DkpAwardRequests => Set<DkpAwardRequest>();
    public DbSet<DkpEvent> DkpEvents => Set<DkpEvent>();
    public DbSet<AchievementDefinition> AchievementDefinitions => Set<AchievementDefinition>();
    public DbSet<UserAchievement> UserAchievements => Set<UserAchievement>();
    public DbSet<ShopItemAchievementRequirement> ShopItemAchievementRequirements => Set<ShopItemAchievementRequirement>();
    public DbSet<DiscordNotificationOutbox> DiscordNotificationOutbox => Set<DiscordNotificationOutbox>();
    public DbSet<BulletinItem> BulletinItems => Set<BulletinItem>();
    public DbSet<BulletinClaim> BulletinClaims => Set<BulletinClaim>();
    public DbSet<BulletinTemplate> BulletinTemplates => Set<BulletinTemplate>();
    public DbSet<DiscordForumSection> DiscordForumSections => Set<DiscordForumSection>();
    public DbSet<DiscordForumProvisionRequest> DiscordForumProvisionRequests => Set<DiscordForumProvisionRequest>();

    private void GuardEvents()
    {
        if (ChangeTracker.Entries<DkpEvent>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Ledger events are append-only.");
    }
    public override int SaveChanges(bool acceptAllChangesOnSuccess) { GuardEvents(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    { GuardEvents(); return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<User>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.DiscordId).IsUnique();
            e.Property(x => x.DiscordId).HasMaxLength(32);
            e.Property(x => x.DiscordName).HasMaxLength(128);
            e.Property(x => x.AvatarUrl).HasMaxLength(512);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.BlockReason).HasMaxLength(500);
            e.Property(x => x.ReviewNotificationsEnabled).HasDefaultValue(true);
            e.HasMany(x => x.Characters).WithOne(x => x.User).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<Character>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.FirstName).HasMaxLength(64);
            e.Property(x => x.LastName).HasMaxLength(64);
            e.HasIndex(x => new { x.UserId, x.FirstName, x.LastName }).IsUnique();
            e.HasIndex(x => new { x.UserId, x.IsMain }).IsUnique().HasFilter("\"IsMain\" = TRUE");
            e.Property(x => x.BattleNetRegion).HasMaxLength(2);
            e.HasIndex(x => x.BattleNetVerifiedAtUtc).HasFilter("\"BattleNetVerifiedAtUtc\" IS NOT NULL");
            e.HasQueryFilter(x => x.BattleNetVerifiedAtUtc == null ||
                x.BattleNetVerifiedAtUtc > DateTime.UtcNow.AddDays(-Character.BattleNetRetentionDays));
        });
        model.Entity<ShopItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.PurchaseLimitKey).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.Description).HasMaxLength(500);
            e.HasOne<ShopPurchaseLimit>().WithMany().HasForeignKey(x => x.PurchaseLimitId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ShopPurchaseLimit>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.SharedKey).IsUnique();
            e.Property(x => x.SharedKey).HasMaxLength(64);
        });
        model.Entity<ShopItemAchievementRequirement>(e =>
        {
            e.HasKey(x => new { x.ShopItemId, x.AchievementId });
            e.HasOne<ShopItem>().WithMany().HasForeignKey(x => x.ShopItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AchievementDefinition>().WithMany().HasForeignKey(x => x.AchievementId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<DkpAwardPreset>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.Reason).HasMaxLength(500);
        });
        model.Entity<DkpAwardRequest>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Comment).HasMaxLength(500);
            e.Property(x => x.ReviewComment).HasMaxLength(500);
            e.Property(x => x.DkpEventIdsJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.RequestGroupId, x.UserId }).IsUnique().HasFilter("\"RequestGroupId\" IS NOT NULL");
            e.HasIndex(x => new { x.UserId, x.PresetId, x.Status });
            e.HasIndex(x => new { x.UserId, x.AchievementId }).IsUnique().HasFilter("\"Status\" = 'Pending'");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DkpAwardPreset>().WithMany().HasForeignKey(x => x.PresetId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AchievementDefinition>().WithMany().HasForeignKey(x => x.AchievementId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DkpEvent>().WithMany().HasForeignKey(x => x.DkpEventId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<AchievementDefinition>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.Description).HasMaxLength(500);
        });
        model.Entity<UserAchievement>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.UserId, x.AchievementId, x.RevokedAtUtc });
            e.HasOne<AchievementDefinition>().WithMany().HasForeignKey(x => x.AchievementId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.GrantedByUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.RevokedByUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DkpEvent>().WithMany().HasForeignKey(x => x.GrantDkpEventId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DkpEvent>().WithMany().HasForeignKey(x => x.RevokeDkpEventId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<DiscordNotificationOutbox>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.RequestId);
            e.Property(x => x.RecipientDiscordUserId).HasMaxLength(32);
            e.Property(x => x.NotificationType).HasMaxLength(64);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.LastError).HasMaxLength(500);
            e.HasIndex(x => new { x.SentAtUtc, x.NextAttemptAtUtc });
        });
        model.Entity<BulletinItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(128);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.HasIndex(x => new { x.IsActive, x.DeadlineUtc });
            e.Property(x => x.IsHidden).HasDefaultValue(false);
            e.Property(x => x.IsAutoDeactivated).HasDefaultValue(false);
        });
        model.Entity<BulletinClaim>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Comment).HasMaxLength(500);
            e.Property(x => x.ReviewComment).HasMaxLength(500);
            e.Property(x => x.DkpEventIdsJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.BulletinItemId, x.Status });
            e.HasIndex(x => new { x.UserId, x.BulletinItemId, x.Status });
            e.HasOne<BulletinItem>().WithMany().HasForeignKey(x => x.BulletinItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<BulletinTemplate>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.Title).HasMaxLength(128);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.DefaultDeadlineOffset).HasConversion<long?>();
        });
        model.Entity<DiscordForumSection>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.GuildId, x.SectionKey }).IsUnique();
            e.Property(x => x.GuildId).HasMaxLength(32).IsRequired();
            e.Property(x => x.SectionKey).HasMaxLength(64).IsRequired();
            e.Property(x => x.InitialMessageContent).HasMaxLength(4000).IsRequired();
        });
        model.Entity<DiscordForumProvisionRequest>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.GuildId).HasMaxLength(32).IsRequired();
            e.Property(x => x.SectionKey).HasMaxLength(64).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.ErrorMessage).HasMaxLength(1000);
            e.HasIndex(x => new { x.GuildId, x.SectionKey })
                .IsUnique()
                .HasFilter("\"Status\" IN ('Pending', 'Processing')");
        });
        model.Entity<DkpEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.AggregateType).HasMaxLength(64);
            e.Property(x => x.EventType).HasMaxLength(128);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.HasIndex(x => new { x.AggregateType, x.AggregateId, x.Sequence }).IsUnique();
            e.HasIndex(x => x.CorrelationId);
            e.HasIndex(x => new { x.UserId, x.OccurredAtUtc });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        });
        var seedTime = new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc);
        model.Entity<ShopItem>().HasData(new { Id = Guid.Parse("00000000-0000-0000-0000-000000000008"), Key = "soft-reserve", Name = "Soft Reserve", Description = "Additional Soft Reserve", Price = 10, MaxPerUser = 2, IsActive = true, IsHidden = false, CreatedAtUtc = seedTime, UpdatedAtUtc = seedTime, RollBonusValue = (int?)null });
        foreach (var (bonus, price) in new[] { (10, 10), (20, 30), (30, 60), (40, 120) })
            model.Entity<ShopItem>().HasData(new { Id = Guid.Parse($"00000000-0000-0000-0000-{bonus:D12}"), Key = $"roll-bonus-{bonus}", Name = $"RollBonus {bonus}", Description = $"Roll bonus +{bonus}", Price = price, MaxPerUser = 1, IsActive = true, IsHidden = false, CreatedAtUtc = seedTime, UpdatedAtUtc = seedTime, RollBonusValue = (int?)bonus });
    }
}
