namespace ScheduleApp.Migrations
{
    using System;
    using System.Data.Entity.Migrations;
    
    public partial class InitialSchema : DbMigration
    {
        public override void Up()
        {
            CreateTable(
                "dbo.class_group",
                c => new
                    {
                        period_id = c.String(nullable: false, maxLength: 10),
                        id = c.String(nullable: false, maxLength: 10),
                        tutor_name = c.String(maxLength: 80),
                    })
                .PrimaryKey(t => new { t.period_id, t.id })
                .ForeignKey("dbo.period", t => t.period_id)
                .Index(t => t.period_id);
            
            CreateTable(
                "dbo.period",
                c => new
                    {
                        id = c.String(nullable: false, maxLength: 10),
                        name = c.String(nullable: false, maxLength: 60),
                    })
                .PrimaryKey(t => t.id);
            
            CreateTable(
                "dbo.class_session",
                c => new
                    {
                        period_id = c.String(nullable: false, maxLength: 10),
                        group_id = c.String(nullable: false, maxLength: 10),
                        day_of_week = c.Short(nullable: false),
                        start_time = c.Time(nullable: false, precision: 7),
                        end_time = c.Time(nullable: false, precision: 7),
                        subject_code = c.String(nullable: false, maxLength: 10),
                        teacher_id = c.Int(nullable: false),
                        room_code = c.String(nullable: false, maxLength: 10),
                    })
                .PrimaryKey(t => new { t.period_id, t.group_id, t.day_of_week, t.start_time })
                .ForeignKey("dbo.class_group", t => new { t.period_id, t.group_id })
                .ForeignKey("dbo.room", t => t.room_code)
                .ForeignKey("dbo.subject", t => t.subject_code)
                .ForeignKey("dbo.teacher", t => t.teacher_id)
                .Index(t => new { t.period_id, t.group_id })
                .Index(t => t.subject_code)
                .Index(t => t.teacher_id)
                .Index(t => t.room_code);
            
            CreateTable(
                "dbo.room",
                c => new
                    {
                        code = c.String(nullable: false, maxLength: 10),
                    })
                .PrimaryKey(t => t.code);
            
            CreateTable(
                "dbo.subject",
                c => new
                    {
                        code = c.String(nullable: false, maxLength: 10),
                        name = c.String(nullable: false, maxLength: 80),
                    })
                .PrimaryKey(t => t.code);
            
            CreateTable(
                "dbo.teacher",
                c => new
                    {
                        id = c.Int(nullable: false),
                        name = c.String(nullable: false, maxLength: 80),
                    })
                .PrimaryKey(t => t.id);

            Sql("ALTER TABLE dbo.class_session ADD CONSTRAINT CK_session_day CHECK (day_of_week BETWEEN 1 AND 5);");
            Sql("ALTER TABLE dbo.class_session ADD CONSTRAINT CK_session_time CHECK (end_time > start_time);");
            Sql("CREATE INDEX ix_session_teacher ON dbo.class_session (period_id, teacher_id, day_of_week, start_time);");
            Sql("CREATE INDEX ix_session_course ON dbo.class_session (period_id, subject_code, teacher_id);");

        }
        
        public override void Down()
        {
            Sql("DROP INDEX ix_session_course ON dbo.class_session;");
            Sql("DROP INDEX ix_session_teacher ON dbo.class_session;");
            Sql("ALTER TABLE dbo.class_session DROP CONSTRAINT CK_session_time;");
            Sql("ALTER TABLE dbo.class_session DROP CONSTRAINT CK_session_day;");

            DropForeignKey("dbo.class_session", "teacher_id", "dbo.teacher");
            DropForeignKey("dbo.class_session", "subject_code", "dbo.subject");
            DropForeignKey("dbo.class_session", "room_code", "dbo.room");
            DropForeignKey("dbo.class_session", new[] { "period_id", "group_id" }, "dbo.class_group");
            DropForeignKey("dbo.class_group", "period_id", "dbo.period");
            DropIndex("dbo.class_session", new[] { "room_code" });
            DropIndex("dbo.class_session", new[] { "teacher_id" });
            DropIndex("dbo.class_session", new[] { "subject_code" });
            DropIndex("dbo.class_session", new[] { "period_id", "group_id" });
            DropIndex("dbo.class_group", new[] { "period_id" });
            DropTable("dbo.teacher");
            DropTable("dbo.subject");
            DropTable("dbo.room");
            DropTable("dbo.class_session");
            DropTable("dbo.period");
            DropTable("dbo.class_group");
        }
    }
}
