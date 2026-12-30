using System.Data.Entity;
using ScheduleApp.Models;

namespace ScheduleApp.Data
{
    /// <summary>
    /// EF6 database context for periods, groups, teachers, subjects, rooms, and sessions.
    /// </summary>
    public class ScheduleDbContext : DbContext
    {
        /// <summary>
        /// Creates the context using the DefaultConnection entry in Web.config.
        /// </summary>
        public ScheduleDbContext() : base("name=DefaultConnection")
        {
        }

        public DbSet<Period> Periods { get; set; }
        public DbSet<Teacher> Teachers { get; set; }
        public DbSet<Subject> Subjects { get; set; }
        public DbSet<Room> Rooms { get; set; }
        public DbSet<ClassGroup> ClassGroups { get; set; }
        public DbSet<ClassSession> ClassSessions { get; set; }

        /// <summary>
        /// Configures foreign keys and disables cascade deletes.
        /// </summary>
        protected override void OnModelCreating(DbModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ClassGroup>().HasKey(g => new { g.PeriodId, g.Id });
            modelBuilder.Entity<ClassSession>().HasKey(s => new { s.PeriodId, s.GroupId, s.DayOfWeek, s.StartTime });

            modelBuilder.Entity<ClassGroup>()
                .HasRequired(g => g.Period)
                .WithMany(p => p.Groups)
                .HasForeignKey(g => g.PeriodId)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<ClassSession>()
                .HasRequired(s => s.ClassGroup)
                .WithMany(g => g.Sessions)
                .HasForeignKey(s => new { s.PeriodId, s.GroupId })
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<ClassSession>()
                .HasOptional(s => s.Subject)
                .WithMany()
                .HasForeignKey(s => s.SubjectCode)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<ClassSession>()
                .HasOptional(s => s.Teacher)
                .WithMany()
                .HasForeignKey(s => s.TeacherId)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<ClassSession>()
                .HasOptional(s => s.Room)
                .WithMany()
                .HasForeignKey(s => s.RoomCode)
                .WillCascadeOnDelete(false);
        }
    }
}