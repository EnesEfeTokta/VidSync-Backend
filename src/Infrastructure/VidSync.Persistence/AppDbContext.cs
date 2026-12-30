using Microsoft.EntityFrameworkCore;
using VidSync.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using VidSync.Domain.Interfaces;
using VidSync.Persistence.Converters;

namespace VidSync.Persistence;

public class AppDbContext : IdentityDbContext<User, IdentityRole<Guid>, Guid>
{
    private readonly ICryptoService _cryptoService;

    public AppDbContext(DbContextOptions<AppDbContext> options, ICryptoService cryptoService)
        : base(options)
    {
        _cryptoService = cryptoService;
    }

    public new DbSet<User> Users { get; set; } = null!;
    public DbSet<Room> Rooms { get; set; } = null!;
    public DbSet<Message> Messages { get; set; } = null!;
    public DbSet<TranscriptSegment> TranscriptSegments { get; set; } = null!;
    public DbSet<RoomSession> RoomSessions { get; set; } = null!;
    public DbSet<ParticipantActivity> ParticipantActivities { get; set; } = null!;
    public DbSet<SystemSetting> SystemSettings { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var encryptedConverter = new EncryptedStringConverter(_cryptoService);

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.FirstName).IsRequired(true).HasMaxLength(50);
            entity.Property(e => e.MiddleName).IsRequired(false).HasMaxLength(50);
            entity.Property(e => e.LastName).IsRequired(true).HasMaxLength(50);
            entity.Property(e => e.ProfilePictureUrl).IsRequired(false).HasMaxLength(256).HasDefaultValue("https://img.freepik.com/free-vector/blue-circle-with-white-user_78370-4707.jpg?semt=ais_hybrid&w=740");
            entity.Property(e => e.CreatedAt).IsRequired(true).HasColumnType("timestamp with time zone").HasDefaultValueSql("NOW()");

            entity.HasIndex(e => e.Email).IsUnique();
            entity.HasIndex(e => e.UserName).IsUnique();
        });

        modelBuilder.Entity<Room>(entity =>
        {
            entity.ToTable("Rooms");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired(true).HasMaxLength(100);
            entity.Property(e => e.CreatedAt).IsRequired(true).HasColumnType("timestamp with time zone").HasDefaultValueSql("NOW()");
            entity.Property(e => e.ExpiresAt).IsRequired(false).HasColumnType("timestamp with time zone");
            entity.Property(e => e.IsActive).IsRequired(true).HasDefaultValue(true);
            entity.Property(e => e.Summary).IsRequired(false).HasColumnType("text");

            entity.HasIndex(e => e.Name).IsUnique();
        });

        modelBuilder.Entity<Message>(entity =>
        {
            entity.ToTable("Messages");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Content).IsRequired(true).HasColumnType("text").HasConversion(encryptedConverter);
            entity.Property(e => e.SentAt).IsRequired(true).HasColumnType("timestamp with time zone").HasDefaultValueSql("NOW()");

            entity.HasOne(e => e.Sender)
                  .WithMany()
                  .HasForeignKey(e => e.SenderId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Room)
                  .WithMany()
                  .HasForeignKey(e => e.RoomId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.SentAt);
        });

        modelBuilder.Entity<RoomSession>(entity =>
        {
            entity.ToTable("RoomSessions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.StartTime).IsRequired(true).HasColumnType("timestamp with time zone").HasDefaultValueSql("NOW()");
            entity.Property(e => e.EndTime).IsRequired(false).HasColumnType("timestamp with time zone");

            entity.HasOne<Room>()
                  .WithMany()
                  .HasForeignKey(e => e.RoomId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.StartTime);
        });

        modelBuilder.Entity<ParticipantActivity>(entity =>
        {
            entity.ToTable("ParticipantActivities");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.IpAddress).IsRequired(true).HasMaxLength(45);
            entity.Property(e => e.JoinTime).IsRequired(true).HasColumnType("timestamp with time zone").HasDefaultValueSql("NOW()");
            entity.Property(e => e.LeaveTime).IsRequired(false).HasColumnType("timestamp with time zone");

            entity.HasOne(e => e.RoomSession)
                  .WithMany()
                  .HasForeignKey(e => e.RoomSessionId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.JoinTime);
        });

        modelBuilder.Entity<TranscriptSegment>(entity =>
        {
            entity.ToTable("TranscriptSegments");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Text).IsRequired(true).HasColumnType("text").HasConversion(encryptedConverter);
            entity.Property(e => e.Language).IsRequired(true).HasMaxLength(16).HasDefaultValue("tr-TR");
            entity.Property(e => e.SpokenAt).IsRequired(true).HasColumnType("timestamp with time zone").HasDefaultValueSql("NOW()");

            entity.HasOne(e => e.Speaker)
                  .WithMany()
                  .HasForeignKey(e => e.SpeakerId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Room)
                  .WithMany()
                  .HasForeignKey(e => e.RoomId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.RoomId, e.SpokenAt });
        });

        modelBuilder.Entity<SystemSetting>(entity =>
        {
            entity.ToTable("SystemSettings");
            entity.HasKey(e => e.Key);
            entity.Property(e => e.Key).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Value).IsRequired().HasMaxLength(500);
            entity.Property(e => e.UpdatedAt).IsRequired().HasColumnType("timestamp with time zone").HasDefaultValueSql("NOW()");
        });
    }
}
