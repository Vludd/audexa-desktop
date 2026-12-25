using Audexa.Backend.Models;
using Audexa.Backend.Security;
using Microsoft.EntityFrameworkCore;

namespace Audexa.Backend.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<AudioFile> AudioFiles => Set<AudioFile>();

    public DbSet<VideoFile> VideoFiles => Set<VideoFile>();

    public DbSet<AudioConfiguration> AudioConfigurations => Set<AudioConfiguration>();

    public DbSet<OutputMapping> OutputMappings => Set<OutputMapping>();

    public DbSet<Room> Rooms => Set<Room>();

    public DbSet<Scenario> Scenarios => Set<Scenario>();

    public DbSet<ScenarioStep> ScenarioSteps => Set<ScenarioStep>();

    public DbSet<ScenarioStepAudioTrack> ScenarioStepAudioTracks => Set<ScenarioStepAudioTrack>();

    public DbSet<TranslationRoute> TranslationRoutes => Set<TranslationRoute>();

    public DbSet<Schedule> Schedules => Set<Schedule>();

    public DbSet<MediaHost> MediaHosts => Set<MediaHost>();

    public DbSet<DisplayDevice> DisplayDevices => Set<DisplayDevice>();
    public DbSet<MediaHostPairing> MediaHostPairings => Set<MediaHostPairing>();
    public DbSet<MediaHostCredential> MediaHostCredentials => Set<MediaHostCredential>();

    public DbSet<ApiIntegration> ApiIntegrations => Set<ApiIntegration>();

    public DbSet<ApiOperation> ApiOperations => Set<ApiOperation>();

    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<AppUserSession> AppUserSessions => Set<AppUserSession>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Username).IsRequired().HasMaxLength(64);
            entity.Property(x => x.DisplayName).IsRequired().HasMaxLength(120);
            entity.Property(x => x.PasswordHash).IsRequired().HasMaxLength(128);
            entity.Property(x => x.PasswordSalt).IsRequired().HasMaxLength(64);
            entity.Property(x => x.Role).IsRequired().HasMaxLength(32);
            entity.HasIndex(x => x.Username).IsUnique();
        });
        modelBuilder.Entity<AppUserSession>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TokenHash).IsRequired().HasMaxLength(64);
            entity.Property(x => x.ClientId).IsRequired().HasMaxLength(100);
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => x.ExpiresAtUtc);
            entity.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaHost>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(200);
            entity.Property(x => x.MachineName).IsRequired().HasMaxLength(200);
            entity.Property(x => x.AgentVersion).IsRequired().HasMaxLength(64);
            entity.Property(x => x.Status).IsRequired().HasMaxLength(16);
            entity.HasMany(x => x.Displays).WithOne(x => x.MediaHost)
                .HasForeignKey(x => x.MediaHostId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(x => x.Credentials).WithOne(x => x.MediaHost)
                .HasForeignKey(x => x.MediaHostId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaHostPairing>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.CodeHash).IsRequired().HasMaxLength(64);
            entity.Property(x => x.HostName).IsRequired().HasMaxLength(200);
            entity.Property(x => x.Description).HasMaxLength(1000);
            entity.HasIndex(x => x.CodeHash).IsUnique();
        });

        modelBuilder.Entity<MediaHostCredential>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SecretHash).IsRequired().HasMaxLength(64);
            entity.HasIndex(x => x.SecretHash).IsUnique();
            entity.HasIndex(x => new { x.MediaHostId, x.RevokedAtUtc });
        });

        modelBuilder.Entity<DisplayDevice>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DisplayKey).IsRequired().HasMaxLength(256);
            entity.Property(x => x.DeviceName).IsRequired().HasMaxLength(256);
            entity.Property(x => x.FriendlyName).IsRequired().HasMaxLength(256);
            entity.HasIndex(x => new { x.MediaHostId, x.DisplayKey }).IsUnique();
        });

        modelBuilder.Entity<AudioConfiguration>()
            .HasKey(x => x.Id);

        modelBuilder.Entity<AudioConfiguration>()
            .HasMany(x => x.TranslationRoutes)
            .WithOne(x => x.AudioConfiguration)
            .HasForeignKey(x => x.AudioConfigurationId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<TranslationRoute>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.LanguageCode).IsRequired().HasMaxLength(8);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(100);
            entity.Property(x => x.TransmitterName).IsRequired().HasMaxLength(100);
            entity.Property(x => x.RfChannel).HasMaxLength(32);
            entity.Property(x => x.OutputId).IsRequired().HasMaxLength(128);
            entity.HasIndex(x => new { x.AudioConfigurationId, x.LanguageCode }).IsUnique();
            entity.HasIndex(x => new { x.AudioConfigurationId, x.OutputId }).IsUnique();
        });

        modelBuilder.Entity<AudioConfiguration>()
            .HasMany(x => x.Mappings)
            .WithOne(x => x.AudioConfiguration)
            .HasForeignKey(x => x.AudioConfigurationId)
            .OnDelete(DeleteBehavior.Cascade);

        // A room can own multiple output channels; a physical output can still
        // belong to only one room (enforced by the unique output index below).
        modelBuilder.Entity<OutputMapping>()
            .HasIndex(x => new { x.AudioConfigurationId, x.RoomId });

        modelBuilder.Entity<OutputMapping>()
            .HasIndex(x => new { x.AudioConfigurationId, x.OutputId })
            .IsUnique();

        modelBuilder.Entity<VideoFile>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(255);
            entity.Property(x => x.FileName).IsRequired().HasMaxLength(255);
            entity.Property(x => x.StorageFileName).IsRequired().HasMaxLength(80);
            entity.Property(x => x.Format).IsRequired().HasMaxLength(16);
            entity.Property(x => x.Sha256).IsRequired().HasMaxLength(64);
            entity.Property(x => x.GainDb).IsRequired().HasDefaultValue(0);
            entity.HasIndex(x => x.CreatedAt);
        });

        modelBuilder.Entity<AudioFile>()
            .Property(x => x.Volume)
            .IsRequired()
            .HasDefaultValue(100);

        modelBuilder.Entity<AudioFile>()
            .Property(x => x.VolumeDb)
            .IsRequired()
            .HasDefaultValue(0);

        modelBuilder.Entity<Room>()
            .HasKey(x => x.Id);

        modelBuilder.Entity<Room>()
            .Property(x => x.Name)
            .IsRequired()
            .HasMaxLength(200);

        modelBuilder.Entity<Room>()
            .Property(x => x.Volume)
            .IsRequired()
            .HasDefaultValue(100);


        modelBuilder.Entity<Room>()
            .HasMany(x => x.OutputMappings)
            .WithOne()
            .HasForeignKey(x => x.RoomId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Scenario>()
            .HasKey(x => x.Id);

        modelBuilder.Entity<Scenario>()
            .Property(x => x.Name)
            .IsRequired()
            .HasMaxLength(200);

        modelBuilder.Entity<Scenario>()
            .Property(x => x.Description)
            .IsRequired()
            .HasMaxLength(2000);

        modelBuilder.Entity<Scenario>()
            .Property(x => x.Status)
            .IsRequired()
            .HasMaxLength(32);

        modelBuilder.Entity<Scenario>()
            .Property(x => x.PlayMode)
            .IsRequired()
            .HasMaxLength(32);

        modelBuilder.Entity<Scenario>()
            .Property(x => x.Repeat)
            .IsRequired()
            .HasMaxLength(32);

        modelBuilder.Entity<Scenario>()
            .HasMany(x => x.Steps)
            .WithOne(x => x.Scenario)
            .HasForeignKey(x => x.ScenarioId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ApiIntegration>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(200);
            entity.Property(x => x.BaseUrl).IsRequired().HasMaxLength(2048);
            entity.Property(x => x.Description).HasMaxLength(1000);
            entity.HasMany(x => x.Operations).WithOne(x => x.Integration)
                .HasForeignKey(x => x.IntegrationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApiOperation>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).IsRequired().HasMaxLength(200);
            entity.Property(x => x.Description).HasMaxLength(1000);
            entity.Property(x => x.Method).IsRequired().HasMaxLength(10);
            entity.Property(x => x.PathTemplate).IsRequired().HasMaxLength(2048);
            entity.Property(x => x.HeadersJson).IsRequired();
            entity.HasIndex(x => x.IntegrationId);
        });

        modelBuilder.Entity<ScenarioStep>()
            .HasKey(x => x.Id);

        modelBuilder.Entity<ScenarioStep>()
            .Property(x => x.Order)
            .IsRequired();

        modelBuilder.Entity<ScenarioStep>()
            .Property(x => x.Kind)
            .IsRequired()
            .HasMaxLength(16)
            .HasDefaultValue("audio");

        modelBuilder.Entity<ScenarioStep>()
            .HasOne(x => x.Room).WithMany()
            .HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ScenarioStep>()
            .HasOne(x => x.AudioFile).WithMany()
            .HasForeignKey(x => x.AudioFileId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ScenarioStep>()
            .HasOne(x => x.VideoFile).WithMany()
            .HasForeignKey(x => x.VideoFileId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ScenarioStep>()
            .HasOne(x => x.MediaHost).WithMany()
            .HasForeignKey(x => x.MediaHostId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ScenarioStep>()
            .Property(x => x.DisplayKey).HasMaxLength(256);

        modelBuilder.Entity<ScenarioStep>()
            .Property(x => x.VideoAudioMode).HasMaxLength(32);


        modelBuilder.Entity<ScenarioStep>()
            .Property(x => x.PrimaryLanguage).HasMaxLength(8);

        modelBuilder.Entity<ScenarioStep>()
            .HasMany(x => x.AudioTracks)
            .WithOne(x => x.ScenarioStep)
            .HasForeignKey(x => x.ScenarioStepId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ScenarioStepAudioTrack>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.LanguageCode).IsRequired().HasMaxLength(8);
            entity.HasIndex(x => new { x.ScenarioStepId, x.LanguageCode }).IsUnique();
            entity.HasOne(x => x.AudioFile).WithMany()
                .HasForeignKey(x => x.AudioFileId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ScenarioStep>()
            .HasOne(x => x.ApiOperation).WithMany()
            .HasForeignKey(x => x.ApiOperationId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ScenarioStep>()
            .Property(x => x.ApiParametersJson);

        modelBuilder.Entity<ScenarioStep>()
            .Property(x => x.DelayMs)
            .IsRequired()
            .HasDefaultValue(0);

        modelBuilder.Entity<ScenarioStep>()
            .HasIndex(x => new { x.ScenarioId, x.Order })
            .IsUnique();

        modelBuilder.Entity<Schedule>()
            .HasKey(x => x.Id);

        modelBuilder.Entity<Schedule>()
            .Property(x => x.Time)
            .IsRequired();

        modelBuilder.Entity<Schedule>()
            .Property(x => x.Days)
            .IsRequired()
            .HasMaxLength(64);

        modelBuilder.Entity<Schedule>()
            .Property(x => x.Repeat)
            .IsRequired()
            .HasMaxLength(16);

        modelBuilder.Entity<Schedule>()
            .Property(x => x.LastExecutionStatus)
            .HasMaxLength(32);

        modelBuilder.Entity<Schedule>()
            .HasOne(x => x.Scenario)
            .WithMany()
            .HasForeignKey(x => x.ScenarioId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Schedule>()
            .HasIndex(x => x.ScenarioId);

        modelBuilder.Entity<ScenarioStep>()
            .HasOne(x => x.Room)
            .WithMany()
            .HasForeignKey(x => x.RoomId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ScenarioStep>()
            .HasOne(x => x.AudioFile)
            .WithMany()
            .HasForeignKey(x => x.AudioFileId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ScenarioStep>()
            .HasOne(x => x.TranslationAudioFile)
            .WithMany()
            .HasForeignKey(x => x.TranslationAudioFileId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}