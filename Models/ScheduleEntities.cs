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
        /// <summary>
        /// Represents the period ID (for example, "2026-3") without database auto-increment.
        /// </summary>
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
    /// Uses a composite key of (PeriodId, GroupId, DayOfWeek, StartTime).
    /// </summary>
    [Table("class_session")]
    public class ClassSession
    {
        [Key, Column(Order = 0)]
        public string PeriodId { get; set; }

        [Key, Column(Order = 1)]
        public string GroupId { get; set; }

        /// <summary>
        /// Gets or sets the day of week (1 = Monday through 5 = Friday).
        /// </summary>
        [Key, Column(Order = 2)]
        public byte DayOfWeek { get; set; }

        [Key, Column(Order = 3)]
        public TimeSpan StartTime { get; set; }

        public TimeSpan EndTime { get; set; }

        public string SubjectCode { get; set; } // nullable; NULL for EMPTY and NEEDS_REVIEW
        public int? TeacherId { get; set; }     // nullable; NULL for EMPTY and NEEDS_REVIEW
        public string RoomCode { get; set; }

        [Column("status")]
        public string Status { get; set; }        // "ASSIGNED" | "NEEDS_REVIEW" | "EMPTY"

        [Column("raw_cell_text")]
        public string RawCellText { get; set; }   // optional diagnostic text for review UI

        public virtual ClassGroup ClassGroup { get; set; }
        public virtual Subject Subject { get; set; }
        public virtual Teacher Teacher { get; set; }
        public virtual Room Room { get; set; }
    }
}