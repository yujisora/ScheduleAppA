using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Mvc;
using Newtonsoft.Json;
using ScheduleApp.Data;
using ScheduleApp.Models;

namespace ScheduleApp.Controllers
{
    /// <summary>
    /// Imports parsed schedule JSON into SQL Server using EF6.
    /// </summary>
    public class ImportController : Controller
    {
        // GET: Import
        public ActionResult Index()
        {
            return View();
        }

        // POST: Import/Schedule
        [HttpPost]
        public ActionResult Schedule(ScheduleImportDto dto)
        {
            if (dto == null || dto.Sessions == null || dto.Sessions.Count == 0)
            {
                Response.StatusCode = 400;
                return Json(new { error = "Payload has no sessions to import." });
            }

            string periodId = ResolvePeriodId(dto.PeriodId, dto.PeriodName);
            string periodName = string.IsNullOrWhiteSpace(dto.PeriodName)
                ? periodId
                : CollapseSpaces(dto.PeriodName);

            var roomCodes = dto.Sessions
                .Select(s => NormalizeRoomCode(s.Room))
                .Where(r => r.Length >= 2 && r.Any(char.IsLetterOrDigit))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            int importedCount = 0;
            int skippedCount = 0;

            try
            {
                using (var db = new ScheduleDbContext())
                using (var tx = db.Database.BeginTransaction())
                {
                    // 1. Upsert period
                    var period = db.Periods.Find(periodId);
                    if (period == null)
                    {
                        period = new Period { Id = periodId, Name = Truncate(periodName, 60) };
                        db.Periods.Add(period);
                    }
                    else
                    {
                        period.Name = Truncate(periodName, 60);
                    }

                    // 2. Upsert teachers
                    var existingTeachers = db.Teachers.ToDictionary(t => t.Id);
                    foreach (var t in dto.Teachers ?? new List<TeacherImportDto>())
                    {
                        if (t.Id <= 0) continue;
                        string name = Truncate(CollapseSpaces(t.Name), 80);
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        if (existingTeachers.TryGetValue(t.Id, out var teacher))
                        {
                            teacher.Name = name;
                        }
                        else
                        {
                            var created = new Teacher { Id = t.Id, Name = name };
                            db.Teachers.Add(created);
                            existingTeachers[t.Id] = created;
                        }
                    }

                    // 3. Upsert subjects
                    var existingSubjects = db.Subjects.ToDictionary(s => s.Code, StringComparer.OrdinalIgnoreCase);
                    foreach (var sub in dto.Subjects ?? new List<SubjectImportDto>())
                    {
                        string code = Truncate(CollapseSpaces(sub.Code).ToUpperInvariant(), 10);
                        if (string.IsNullOrWhiteSpace(code)) continue;
                        string name = Truncate(CollapseSpaces(sub.Name), 80);
                        if (string.IsNullOrWhiteSpace(name)) name = code;

                        if (existingSubjects.TryGetValue(code, out var subject))
                        {
                            subject.Name = name;
                        }
                        else
                        {
                            var created = new Subject { Code = code, Name = name };
                            db.Subjects.Add(created);
                            existingSubjects[code] = created;
                        }
                    }

                    // 4. Upsert rooms
                    var existingRooms = new HashSet<string>(
                        db.Rooms.Select(r => r.Code).ToList(),
                        StringComparer.OrdinalIgnoreCase);

                    foreach (string code in roomCodes)
                    {
                        if (!existingRooms.Contains(code))
                        {
                            db.Rooms.Add(new Room { Code = code });
                            existingRooms.Add(code);
                        }
                    }

                    // 5. Upsert groups and replace their sessions per group
                    var groupsInPayload = dto.Groups ?? new List<GroupImportDto>();
                    var groupMap = groupsInPayload.ToDictionary(
                        g => Truncate(CollapseSpaces(g.Id).ToUpperInvariant(), 10),
                        g => Truncate(CollapseSpaces(g.TutorName), 80),
                        StringComparer.OrdinalIgnoreCase);

                    foreach (string groupId in dto.Sessions
                        .Select(s => Truncate(CollapseSpaces(s.GroupId).ToUpperInvariant(), 10))
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var group = db.ClassGroups.Find(periodId, groupId);
                        groupMap.TryGetValue(groupId, out string tutorName);

                        if (group == null)
                        {
                            group = new ClassGroup
                            {
                                PeriodId = periodId,
                                Id = groupId,
                                TutorName = string.IsNullOrWhiteSpace(tutorName) ? null : tutorName
                            };
                            db.ClassGroups.Add(group);
                        }
                        else if (!string.IsNullOrWhiteSpace(tutorName))
                        {
                            group.TutorName = tutorName;
                        }

                        var oldSessions = db.ClassSessions
                            .Where(s => s.PeriodId == periodId && s.GroupId == groupId)
                            .ToList();
                        db.ClassSessions.RemoveRange(oldSessions);
                    }

                    db.SaveChanges();

                    // 6. Insert deduplicated sessions
                    var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var s in dto.Sessions)
                    {
                        string groupId = Truncate(CollapseSpaces(s.GroupId).ToUpperInvariant(), 10);
                        string subjectCode = Truncate(CollapseSpaces(s.SubjectCode).ToUpperInvariant(), 10);
                        string roomCode = NormalizeRoomCode(s.Room);

                        if (string.IsNullOrWhiteSpace(groupId) ||
                            string.IsNullOrWhiteSpace(subjectCode) ||
                            string.IsNullOrWhiteSpace(roomCode) ||
                            s.DayOfWeek < 1 || s.DayOfWeek > 5 ||
                            !existingTeachers.ContainsKey(s.TeacherId) ||
                            !TimeSpan.TryParse(s.StartTime, out TimeSpan startTime) ||
                            !TimeSpan.TryParse(s.EndTime, out TimeSpan endTime) ||
                            endTime <= startTime)
                        {
                            skippedCount++;
                            continue;
                        }

                        string key = $"{periodId}|{groupId}|{s.DayOfWeek}|{startTime}";
                        if (!seenKeys.Add(key))
                        {
                            skippedCount++;
                            continue;
                        }

                        db.ClassSessions.Add(new ClassSession
                        {
                            PeriodId = periodId,
                            GroupId = groupId,
                            DayOfWeek = s.DayOfWeek,
                            StartTime = startTime,
                            EndTime = endTime,
                            SubjectCode = subjectCode,
                            TeacherId = s.TeacherId,
                            RoomCode = roomCode
                        });
                        importedCount++;
                    }

                    db.SaveChanges();
                    tx.Commit();
                }

                return Json(new
                {
                    periodId,
                    sessionsImported = importedCount,
                    skippedCount
                });
            }
            catch (Exception ex)
            {
                Response.StatusCode = 500;
                return Json(new { error = ex.Message });
            }
        }

        private static string NormalizeRoomCode(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string collapsed = Regex.Replace(raw.Trim().ToUpperInvariant(), @"\s+", string.Empty);
            return Truncate(collapsed, 10);
        }

        private static string ResolvePeriodId(string explicitId, string periodName)
        {
            if (!string.IsNullOrWhiteSpace(explicitId))
                return Truncate(Regex.Replace(explicitId.Trim().ToUpperInvariant(), @"\s+", string.Empty), 10);

            string clean = CollapseSpaces(periodName);
            var yearMatch = Regex.Match(clean, @"\b(20\d{2})\b");
            string year = yearMatch.Success ? yearMatch.Groups[1].Value : DateTime.UtcNow.Year.ToString();

            string term = clean.IndexOf("ENERO", StringComparison.OrdinalIgnoreCase) >= 0 ? "1"
                : clean.IndexOf("MAYO", StringComparison.OrdinalIgnoreCase) >= 0 ? "2"
                : clean.IndexOf("SEPTIEMBRE", StringComparison.OrdinalIgnoreCase) >= 0 ? "3"
                : "0";

            return Truncate(year + "-" + term, 10);
        }

        private static string CollapseSpaces(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return Regex.Replace(value.Trim(), @"\s+", " ");
        }

        private static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength) return value;
            return value.Substring(0, maxLength);
        }
    }

    public class ScheduleImportDto
    {
        [JsonProperty("periodId")]
        public string PeriodId { get; set; }

        [JsonProperty("period")]
        public string PeriodName { get; set; }

        [JsonProperty("groups")]
        public List<GroupImportDto> Groups { get; set; }

        [JsonProperty("teachers")]
        public List<TeacherImportDto> Teachers { get; set; }

        [JsonProperty("subjects")]
        public List<SubjectImportDto> Subjects { get; set; }

        [JsonProperty("sessions")]
        public List<SessionImportDto> Sessions { get; set; }
    }

    public class GroupImportDto
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("tutorName")]
        public string TutorName { get; set; }
    }

    public class TeacherImportDto
    {
        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }
    }

    public class SubjectImportDto
    {
        [JsonProperty("code")]
        public string Code { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }
    }

    public class SessionImportDto
    {
        [JsonProperty("groupId")]
        public string GroupId { get; set; }

        [JsonProperty("dayOfWeek")]
        public short DayOfWeek { get; set; }

        [JsonProperty("startTime")]
        public string StartTime { get; set; }

        [JsonProperty("endTime")]
        public string EndTime { get; set; }

        [JsonProperty("subjectCode")]
        public string SubjectCode { get; set; }

        [JsonProperty("teacherId")]
        public int TeacherId { get; set; }

        [JsonProperty("room")]
        public string Room { get; set; }
    }
}