using System.Data.Entity;
using ScheduleApp.Models;

namespace ScheduleApp.Data
{
    /// <summary>
    /// EF6 database context for university periods, groups, teachers, subjects, rooms, and sessions.
    /// </summary>
    public class ScheduleDbContext : DbContext
    {
        /// <summary>
        /// Initializes the context using the <c>DefaultConnection</c> string in <c>Web.config</c>.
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
        /// Configures foreign keys with cascade delete disabled so reference rows cannot be wiped silently.
        /// </summary>
        protected override void OnModelCreating(DbModelBuilder modelBuilder)
        {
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
                .HasRequired(s => s.Subject)
                .WithMany()
                .HasForeignKey(s => s.SubjectCode)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<ClassSession>()
                .HasRequired(s => s.Teacher)
                .WithMany()
                .HasForeignKey(s => s.TeacherId)
                .WillCascadeOnDelete(false);

            modelBuilder.Entity<ClassSession>()
                .HasRequired(s => s.Room)
                .WithMany()
                .HasForeignKey(s => s.RoomCode)
                .WillCascadeOnDelete(false);
        }
    }
}