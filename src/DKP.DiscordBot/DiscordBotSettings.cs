namespace DKP.DiscordBot;

public sealed record DiscordBotSettings(
    string BotToken,
    ulong ApplicationId,
    ulong GuildId,
    Uri ApiBaseUrl,
    string ApiSecret,
    ulong? NotificationChannelId,
    ulong? MemberNotificationChannelId,
    string MemberNotificationMode,
    ulong? MemberForumChannelId,
    ulong? BulletinThreadId,
    ulong? AchievementsThreadId,
    ulong? DkpSourcesThreadId,
    ulong? ShopThreadId)
{
    public Uri CharacterImportUrl { get; private init; } = new("https://wowforever.blasterinos.dk/characters/import");

    public static DiscordBotSettings FromConfiguration(IConfiguration configuration)
    {
        var token = Required(configuration, "DISCORD_BOT_TOKEN");
        var applicationId = ParseSnowflake(configuration, "DISCORD_APPLICATION_ID");
        var guildId = ParseSnowflake(configuration, "DISCORD_GUILD_ID");
        var apiUrl = Required(configuration, "DKP_BOT_API_URL");
        var apiSecret = Required(configuration, "DKP_BOT_API_SECRET");
        if (!Uri.TryCreate(apiUrl, UriKind.Absolute, out var baseUrl)) throw new InvalidOperationException("DKP_BOT_API_URL must be a valid absolute URL.");
        var publicUrl = configuration["DKP_PUBLIC_URL"];
        if (string.IsNullOrWhiteSpace(publicUrl)) publicUrl = "https://wowforever.blasterinos.dk";
        if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var website) || website.Scheme != Uri.UriSchemeHttps ||
            website.UserInfo.Length != 0 || website.PathAndQuery != "/" || website.Fragment.Length != 0)
            throw new InvalidOperationException("DKP_PUBLIC_URL must be an HTTPS website origin.");
        var notificationChannel = configuration["DISCORD_OFFICER_CHANNEL_ID"];
        ulong? channelId = string.IsNullOrWhiteSpace(notificationChannel) ? null : ParseSnowflakeValue(notificationChannel, "DISCORD_OFFICER_CHANNEL_ID");
        var memberNotificationChannel = configuration["DISCORD_MEDLEM_CHANNEL_ID"];
        ulong? memberChannelId = string.IsNullOrWhiteSpace(memberNotificationChannel) ? null : ParseSnowflakeValue(memberNotificationChannel, "DISCORD_MEDLEM_CHANNEL_ID");
        var memberNotificationMode = configuration["DISCORD_MEMBER_NOTIFICATION_MODE"]?.Trim().ToLowerInvariant() ?? "text";
        if (memberNotificationMode is not ("text" or "forum"))
            throw new InvalidOperationException("DISCORD_MEMBER_NOTIFICATION_MODE must be 'text' or 'forum'.");
        var memberForumChannelId = ParseOptionalSnowflake(configuration, "DISCORD_MEMBER_FORUM_CHANNEL_ID");

        var bulletinThreadId = ParseOptionalSnowflake(configuration, "DISCORD_BULLETIN_THREAD_ID");
        var achievementsThreadId = ParseOptionalSnowflake(configuration, "DISCORD_ACHIEVEMENTS_THREAD_ID");
        var dkpSourcesThreadId = ParseOptionalSnowflake(configuration, "DISCORD_DKP_SOURCES_THREAD_ID");
        var shopThreadId = ParseOptionalSnowflake(configuration, "DISCORD_SHOP_THREAD_ID");
        if (memberNotificationMode == "forum" && memberForumChannelId is null &&
            (bulletinThreadId is null || achievementsThreadId is null || dkpSourcesThreadId is null || shopThreadId is null))
            throw new InvalidOperationException("Forum member notifications require DISCORD_MEMBER_FORUM_CHANNEL_ID (or the legacy section thread IDs).");

        return new(token, applicationId, guildId, baseUrl, apiSecret, channelId, memberChannelId, memberNotificationMode, memberForumChannelId,
            bulletinThreadId, achievementsThreadId, dkpSourcesThreadId, shopThreadId)
        {
            CharacterImportUrl = new Uri(website, "/characters/import")
        };
    }

    private static string Required(IConfiguration configuration, string key) => !string.IsNullOrWhiteSpace(configuration[key]) ? configuration[key]! : throw new InvalidOperationException($"Missing required Discord bot configuration: {key}.");
    private static ulong ParseSnowflake(IConfiguration configuration, string key) => ulong.TryParse(Required(configuration, key), out var value) && value > 0 ? value : throw new InvalidOperationException($"{key} must be a valid Discord ID.");
    private static ulong ParseSnowflakeValue(string value, string key) => ulong.TryParse(value, out var result) && result > 0 ? result : throw new InvalidOperationException($"{key} must be a valid Discord ID.");
    private static ulong? ParseOptionalSnowflake(IConfiguration configuration, string key)
        => string.IsNullOrWhiteSpace(configuration[key]) ? null : ParseSnowflakeValue(configuration[key]!, key);
}
