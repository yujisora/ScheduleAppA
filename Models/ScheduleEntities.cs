using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ScheduleApp.Models
{
    /// <summary>
    /// Represents a university term (for example, 2026-3).
    /// </summary>
    [Table("period")]
    public class Period
    {
        [Key]
        [Column("id")]
        [StringLength(10)]
        public string Id { get; set; }

        [Required]
        [Column("name")]
        [StringLength(60)]
        public string Name { get; set; }

        public virtual ICollection<ClassGroup> Groups { get; set; } = new HashSet<ClassGroup>();
    }

    /// <summary>
    /// Represents a teacher using the numeric ID printed in the PDF legend.
    /// </summary>
    [Table("teacher")]
    public class Teacher
    {
        /// <summary>
        /// Gets or sets the PDF teacher ID without database auto-increment.
        /// </summary>
        [Key]
        [Column("id")]
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        public int Id { get; set; }

        [Required]
        [Column("name")]
        [StringLength(80)]
        public string Name { get; set; }
    }

    /// <summary>
    /// Represents a catalog subject identified by its short code.
    /// </summary>
    [Table("subject")]
    public class Subject
    {
        [Key]
        [Column("code")]
        [StringLength(10)]
        public string Code { get; set; }

        [Required]
        [Column("name")]
        [StringLength(80)]
        public string Name { get; set; }
    }

    /// <summary>
    /// Represents a classroom, lab, or building code.
    /// </summary>
    [Table("room")]
    public class Room
    {
        [Key]
        [Column("code")]
        [StringLength(10)]
        public string Code { get; set; }
    }

    /// <summary>
    /// Represents a student group within a specific period.
    /// Uses a composite key of (period_id, id).
    /// </summary>
    [Table("class_group")]
    public class ClassGroup
    {
        [Key]
        [Column("period_id", Order = 0)]
        [StringLength(10)]
        public string PeriodId { get; set; }

        [Key]
        [Column("id", Order = 1)]
        [StringLength(10)]
        public string Id { get; set; }

        [Column("tutor_name")]
        [StringLength(80)]
        public string TutorName { get; set; }

        [ForeignKey(nameof(PeriodId))]
        public virtual Period Period { get; set; }

        public virtual ICollection<ClassSession> Sessions { get; set; } = new HashSet<ClassSession>();
    }

    /// <summary>
    /// Represents one scheduled class slot in the 5-day grid.
    /// Uses a composite key of (period_id, group_id, day_of_week, start_time).
    /// </summary>
    [Table("class_session")]
    public class ClassSession
    {
        [Key]
        [Column("period_id", Order = 0)]
        [StringLength(10)]
        public string PeriodId { get; set; }

        [Key]
        [Column("group_id", Order = 1)]
        [StringLength(10)]
        public string GroupId { get; set; }

        /// <summary>
        /// Gets or sets the day of week (1 = Monday through 5 = Friday).
        /// </summary>
        [Key]
        [Column("day_of_week", Order = 2)]
        public short DayOfWeek { get; set; }

        [Key]
        [Column("start_time", Order = 3)]
        public TimeSpan StartTime { get; set; }

        [Column("end_time")]
        public TimeSpan EndTime { get; set; }

        [Required]
        [Column("subject_code")]
        [StringLength(10)]
        public string SubjectCode { get; set; }

        [Column("teacher_id")]
        public int TeacherId { get; set; }

        [Required]
        [Column("room_code")]
        [StringLength(10)]
        public string RoomCode { get; set; }

        [ForeignKey("PeriodId, GroupId")]
        public virtual ClassGroup ClassGroup { get; set; }

        [ForeignKey(nameof(SubjectCode))]
        public virtual Subject Subject { get; set; }

        [ForeignKey(nameof(TeacherId))]
        public virtual Teacher Teacher { get; set; }

        [ForeignKey(nameof(RoomCode))]
        public virtual Room Room { get; set; }
    }
}
