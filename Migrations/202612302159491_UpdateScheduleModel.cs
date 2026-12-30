namespace ScheduleApp.Migrations
{
    using System;
    using System.Data.Entity.Migrations;

    public partial class UpdateScheduleModel : DbMigration
    {
        public override void Up()
        {
            Sql("IF OBJECT_ID('[dbo].[CK_session_day]', 'C') IS NOT NULL ALTER TABLE [dbo].[class_session] DROP CONSTRAINT [CK_session_day];");
            Sql("IF OBJECT_ID('[dbo].[CK_session_time]', 'C') IS NOT NULL ALTER TABLE [dbo].[class_session] DROP CONSTRAINT [CK_session_time];");

            RenameColumn(table: "dbo.class_session", name: "period_id", newName: "PeriodId");
            RenameColumn(table: "dbo.class_session", name: "group_id", newName: "GroupId");
            RenameColumn(table: "dbo.class_session", name: "day_of_week", newName: "DayOfWeek");
            RenameColumn(table: "dbo.class_session", name: "start_time", newName: "StartTime");
            RenameColumn(table: "dbo.class_session", name: "end_time", newName: "EndTime");
            RenameColumn(table: "dbo.class_session", name: "subject_code", newName: "SubjectCode");
            RenameColumn(table: "dbo.class_session", name: "teacher_id", newName: "TeacherId");
            RenameColumn(table: "dbo.class_session", name: "room_code", newName: "RoomCode");

            RenameIndex(table: "dbo.class_session", name: "IX_period_id_group_id", newName: "IX_PeriodId_GroupId");
            RenameIndex(table: "dbo.class_session", name: "IX_subject_code", newName: "IX_SubjectCode");
            RenameIndex(table: "dbo.class_session", name: "IX_teacher_id", newName: "IX_TeacherId");
            RenameIndex(table: "dbo.class_session", name: "IX_room_code", newName: "IX_RoomCode");

            DropPrimaryKey("dbo.class_session");

            Sql(@"
                IF COL_LENGTH('dbo.class_session', 'Status') IS NULL
                    ALTER TABLE [dbo].[class_session] ADD [Status] [nvarchar](max) NULL;
                IF COL_LENGTH('dbo.class_session', 'RawCellText') IS NULL
                    ALTER TABLE [dbo].[class_session] ADD [RawCellText] [nvarchar](max) NULL;
            ");

            Sql(@"
                IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'ix_session_teacher' AND object_id = OBJECT_ID('dbo.class_session'))
                    DROP INDEX [ix_session_teacher] ON [dbo].[class_session];
             ");

            AlterColumn("dbo.class_session", "DayOfWeek", c => c.Byte(nullable: false));
            AddPrimaryKey("dbo.class_session", new[] { "PeriodId", "GroupId", "DayOfWeek", "StartTime" });

            Sql(@"
                CREATE NONCLUSTERED INDEX [ix_session_teacher]
                ON [dbo].[class_session] ([PeriodId] ASC, [TeacherId] ASC, [DayOfWeek] ASC, [StartTime] ASC);
            ");

            Sql("ALTER TABLE [dbo].[class_session] ADD CONSTRAINT [CK_session_day] CHECK ([DayOfWeek] >= (1) AND [DayOfWeek] <= (5));");
            Sql("ALTER TABLE [dbo].[class_session] ADD CONSTRAINT [CK_session_time] CHECK ([EndTime] > [StartTime]);");
        }

        public override void Down()
        {
            Sql("IF OBJECT_ID('[dbo].[CK_session_day]', 'C') IS NOT NULL ALTER TABLE [dbo].[class_session] DROP CONSTRAINT [CK_session_day];");
            Sql("IF OBJECT_ID('[dbo].[CK_session_time]', 'C') IS NOT NULL ALTER TABLE [dbo].[class_session] DROP CONSTRAINT [CK_session_time];");

            Sql(@"
                IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'ix_session_teacher' AND object_id = OBJECT_ID('dbo.class_session'))
                    DROP INDEX [ix_session_teacher] ON [dbo].[class_session];
            ");

            DropPrimaryKey("dbo.class_session");
            AlterColumn("dbo.class_session", "DayOfWeek", c => c.Short(nullable: false));

            Sql(@"
                IF COL_LENGTH('dbo.class_session', 'RawCellText') IS NULL
                    ALTER TABLE [dbo].[class_session] DROP COLUMN [RawCellText];
                IF COL_LENGTH('dbo.class_session', 'Status') IS NOT NULL
                    ALTER TABLE [dbo].[class_session] DROP COLUMN [Status];
            ");

            AddPrimaryKey("dbo.class_session", new[] { "period_id", "group_id", "day_of_week", "start_time" });

            Sql(@"
            CREATE NONCLUSTERED INDEX [ix_session_teacher]
            ON [dbo].[class_session] ([period_id] ASC, [teacher_id] ASC, [day_of_week] ASC, [start_time] ASC);
            ");

            RenameIndex(table: "dbo.class_session", name: "IX_RoomCode", newName: "IX_room_code");
            RenameIndex(table: "dbo.class_session", name: "IX_TeacherId", newName: "IX_teacher_id");
            RenameIndex(table: "dbo.class_session", name: "IX_SubjectCode", newName: "IX_subject_code");
            RenameIndex(table: "dbo.class_session", name: "IX_PeriodId_GroupId", newName: "IX_period_id_group_id");
            RenameColumn(table: "dbo.class_session", name: "RoomCode", newName: "room_code");
            RenameColumn(table: "dbo.class_session", name: "TeacherId", newName: "teacher_id");
            RenameColumn(table: "dbo.class_session", name: "SubjectCode", newName: "subject_code");
            RenameColumn(table: "dbo.class_session", name: "EndTime", newName: "end_time");
            RenameColumn(table: "dbo.class_session", name: "StartTime", newName: "start_time");
            RenameColumn(table: "dbo.class_session", name: "DayOfWeek", newName: "day_of_week");
            RenameColumn(table: "dbo.class_session", name: "GroupId", newName: "group_id");
            RenameColumn(table: "dbo.class_session", name: "PeriodId", newName: "period_id");

            Sql("ALTER TABLE [dbo].[class_session] ADD CONSTRAINT [CK_session_day] CHECK ([day_of_week] >= (1) AND [day_of_week] <= (5));");
            Sql("ALTER TABLE [dbo].[class_session] ADD CONSTRAINT [CK_session_time] CHECK ([end_time] > [start_time]);");
        }
    }
}