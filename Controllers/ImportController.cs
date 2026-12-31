using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
        private static readonly HashSet<string> IgnoredSubjectCodes =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly string[] TimeFormats =
        {
            @"h\:mm",
            @"hh\:mm",
            @"h\:mm\:ss",
            @"hh\:mm\:ss"
        };

        /// <summary>
        /// Displays the schedule import page.
        /// </summary>
        /// <returns>The Import view.</returns>
        public ActionResult Index()
        {
            return View();
        }

        /// <summary>
        /// Imports a parsed schedule JSON payload using non-destructive composite-key upserts
        /// and saves an import diagnostic log under App_Data/import-logs.
        /// </summary>
        /// <returns>A JSON summary of imported rows, skipped rows, warnings, and log path.</returns>
        [HttpPost]
        public ActionResult Schedule()
        {
            if (Request.ContentLength <= 0 || Request.ContentLength > 25 * 1024 * 1024)
            {
                Response.StatusCode = 400;
                return Json(new { error = "Invalid or oversized JSON payload." });
            }

            if (Request.ContentType == null ||
                Request.ContentType.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) < 0)
            {
                Response.StatusCode = 415;
                return Json(new { error = "Content-Type must be application/json." });
            }

            ScheduleImportDto dto;
            try
            {
                Request.InputStream.Position = 0;
                using (var reader = new StreamReader(Request.InputStream, System.Text.Encoding.UTF8))
                {
                    string rawJson = reader.ReadToEnd();
                    dto = JsonConvert.DeserializeObject<ScheduleImportDto>(rawJson);
                }
            }
            catch (Exception ex)
            {
                Response.StatusCode = 400;
                return Json(new { error = "Invalid JSON: " + ex.Message });
            }

            if (dto == null || dto.Sessions == null || dto.Sessions.Count == 0)
            {
                Response.StatusCode = 400;
                return Json(new { error = "Payload has no sessions to import." });
            }

            string periodId = ResolvePeriodId(dto.PeriodId, dto.PeriodName);
            string periodName = FormatPeriodNameWithTimestamp(
                string.IsNullOrWhiteSpace(dto.PeriodName) ? periodId : dto.PeriodName);

            var roomCodes = dto.Sessions
                .Select(s => NormalizeRoomCode(s.Room))
                .Where(r => r.Length >= 2 && r.Any(char.IsLetterOrDigit))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            int importedCount = 0;
            int skippedCount = 0;

            var skipReasons = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["missingGroup"] = 0,
                ["invalidDay"] = 0,
                ["invalidTime"] = 0,
                ["duplicateSlot"] = 0
            };

            var reviewWarnings = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["missingSubjectFk"] = 0,
                ["missingTeacherFk"] = 0
            };

            var statusCounts = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["ASSIGNED"] = 0,
                ["NEEDS_REVIEW"] = 0,
                ["EMPTY"] = 0,
                ["RECESS"] = 0
            };

            var importEvents = new List<ImportLogEntry>();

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
                            if (name.Length > (teacher.Name ?? string.Empty).Length)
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
                        if (string.IsNullOrWhiteSpace(code) || IgnoredSubjectCodes.Contains(code)) continue;

                        string name = Truncate(CollapseSpaces(sub.Name), 80);
                        if (string.IsNullOrWhiteSpace(name)) name = code;

                        if (existingSubjects.TryGetValue(code, out var subject))
                        {
                            if (name.Length > (subject.Name ?? string.Empty).Length)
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

                    const string fallbackRoom = "NONE";
                    if (!existingRooms.Contains(fallbackRoom))
                    {
                        db.Rooms.Add(new Room { Code = fallbackRoom });
                        existingRooms.Add(fallbackRoom);
                    }

                    // 5. Upsert groups safely (no history deletion)
                    var groupMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var g in dto.Groups ?? new List<GroupImportDto>())
                    {
                        string gid = Truncate(CollapseSpaces(g.Id).ToUpperInvariant(), 10);
                        if (string.IsNullOrWhiteSpace(gid)) continue;
                        string tutor = Truncate(CollapseSpaces(g.TutorName), 80);

                        if (!groupMap.TryGetValue(gid, out string prevTutor) ||
                            (tutor?.Length ?? 0) > (prevTutor?.Length ?? 0))
                        {
                            groupMap[gid] = tutor;
                        }

                        if (string.IsNullOrWhiteSpace(tutor))
                        {
                            importEvents.Add(new ImportLogEntry
                            {
                                GroupId = gid,
                                Field = "tutorName",
                                Reason = "tutor_not_defined"
                            });
                        }
                    }

                    var targetGroups = dto.Sessions
                        .Select(s => Truncate(CollapseSpaces(s.GroupId).ToUpperInvariant(), 10))
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    foreach (string groupId in targetGroups)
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
                        else if (!string.IsNullOrWhiteSpace(tutorName) &&
                                 tutorName.Length > (group.TutorName ?? string.Empty).Length)
                        {
                            group.TutorName = tutorName;
                        }
                    }

                    db.SaveChanges();

                    // 6. Composite-key upsert for full-grid sessions (ASSIGNED, NEEDS_REVIEW, EMPTY, RECESS)
                    var existingSessions = db.ClassSessions
                        .Where(x => x.PeriodId == periodId && targetGroups.Contains(x.GroupId))
                        .ToList()
                        .ToDictionary(
                            x => (x.GroupId, x.DayOfWeek, x.StartTime),
                            x => x);

                    var seenKeys = new HashSet<(string GroupId, byte DayOfWeek, TimeSpan StartTime)>();

                    foreach (var s in dto.Sessions)
                    {
                        string groupId = Truncate(CollapseSpaces(s.GroupId).ToUpperInvariant(), 10);
                        if (string.IsNullOrWhiteSpace(groupId))
                        {
                            skippedCount++;
                            skipReasons["missingGroup"]++;
                            importEvents.Add(new ImportLogEntry
                            {
                                DayOfWeek = s.DayOfWeek,
                                StartTime = s.StartTime,
                                Field = "groupId",
                                Reason = "missing_group"
                            });
                            continue;
                        }

                        if (s.DayOfWeek < 1 || s.DayOfWeek > 5)
                        {
                            skippedCount++;
                            skipReasons["invalidDay"]++;
                            importEvents.Add(new ImportLogEntry
                            {
                                GroupId = groupId,
                                DayOfWeek = s.DayOfWeek,
                                StartTime = s.StartTime,
                                Field = "dayOfWeek",
                                Reason = "invalid_day"
                            });
                            continue;
                        }

                        if (!TryParseSlotTime(s.StartTime, out TimeSpan startTime) ||
                            !TryParseSlotTime(s.EndTime, out TimeSpan endTime) ||
                            endTime <= startTime)
                        {
                            skippedCount++;
                            skipReasons["invalidTime"]++;
                            importEvents.Add(new ImportLogEntry
                            {
                                GroupId = groupId,
                                DayOfWeek = s.DayOfWeek,
                                StartTime = s.StartTime,
                                Field = "startTime,endTime",
                                Reason = "invalid_time",
                                Detail = $"{s.StartTime}-{s.EndTime}"
                            });
                            continue;
                        }

                        var key = (groupId, (byte)s.DayOfWeek, startTime);
                        if (!seenKeys.Add(key))
                        {
                            skippedCount++;
                            skipReasons["duplicateSlot"]++;
                            importEvents.Add(new ImportLogEntry
                            {
                                GroupId = groupId,
                                DayOfWeek = (byte)s.DayOfWeek,
                                StartTime = startTime.ToString(@"hh\:mm\:ss"),
                                Field = "compositeKey",
                                Reason = "duplicate_slot"
                            });
                            continue;
                        }

                        string roomCode = NormalizeRoomCode(s.Room);
                        if (string.IsNullOrWhiteSpace(roomCode))
                        {
                            roomCode = fallbackRoom;
                        }

                        bool isRecess =
                            string.Equals(s.Status, "RECESS", StringComparison.OrdinalIgnoreCase) ||
                            (startTime == new TimeSpan(10, 0, 0) && endTime == new TimeSpan(10, 30, 0));

                        bool isEmpty = !isRecess &&
                            (string.Equals(s.Status, "EMPTY", StringComparison.OrdinalIgnoreCase) ||
                             s.SubjectCode == string.Empty);

                        string validSubjectCode = null;
                        int? validTeacherId = null;
                        string status;
                        string rawCellText;

                        if (isRecess)
                        {
                            status = "RECESS";
                            rawCellText = null;
                            importEvents.Add(new ImportLogEntry
                            {
                                GroupId = groupId,
                                DayOfWeek = (byte)s.DayOfWeek,
                                StartTime = startTime.ToString(@"hh\:mm\:ss"),
                                Field = "subjectCode,teacherId",
                                Reason = "recess_window"
                            });
                        }
                        else if (isEmpty)
                        {
                            status = "EMPTY";
                            rawCellText = null;
                            importEvents.Add(new ImportLogEntry
                            {
                                GroupId = groupId,
                                DayOfWeek = (byte)s.DayOfWeek,
                                StartTime = startTime.ToString(@"hh\:mm\:ss"),
                                Field = "subjectCode,teacherId",
                                Reason = "empty_timeslot"
                            });
                        }
                        else
                        {
                            string rawCode = string.IsNullOrWhiteSpace(s.SubjectCode)
                                ? null
                                : Truncate(CollapseSpaces(s.SubjectCode).ToUpperInvariant(), 10);

                            bool isIgnored = rawCode != null && IgnoredSubjectCodes.Contains(rawCode);
                            validSubjectCode = (!isIgnored && rawCode != null && existingSubjects.ContainsKey(rawCode))
                                ? rawCode
                                : null;

                            if (validSubjectCode == null)
                            {
                                reviewWarnings["missingSubjectFk"]++;
                                importEvents.Add(new ImportLogEntry
                                {
                                    GroupId = groupId,
                                    DayOfWeek = (byte)s.DayOfWeek,
                                    StartTime = startTime.ToString(@"hh\:mm\:ss"),
                                    Field = "SubjectCode",
                                    Reason = isIgnored ? "ignored_subject_code" : "missing_subject_fk",
                                    Detail = rawCode ?? s.RawCellText
                                });
                            }

                            validTeacherId = (s.TeacherId.HasValue && existingTeachers.ContainsKey(s.TeacherId.Value))
                                ? s.TeacherId.Value
                                : (int?)null;

                            if (s.TeacherId.HasValue && validTeacherId == null)
                            {
                                reviewWarnings["missingTeacherFk"]++;
                                importEvents.Add(new ImportLogEntry
                                {
                                    GroupId = groupId,
                                    DayOfWeek = (byte)s.DayOfWeek,
                                    StartTime = startTime.ToString(@"hh\:mm\:ss"),
                                    Field = "TeacherId",
                                    Reason = "missing_teacher_fk",
                                    Detail = s.TeacherId.Value.ToString(CultureInfo.InvariantCulture)
                                });
                            }
                            else if (!s.TeacherId.HasValue)
                            {
                                importEvents.Add(new ImportLogEntry
                                {
                                    GroupId = groupId,
                                    DayOfWeek = (byte)s.DayOfWeek,
                                    StartTime = startTime.ToString(@"hh\:mm\:ss"),
                                    Field = "TeacherId",
                                    Reason = "teacher_not_in_cell",
                                    Detail = s.RawCellText
                                });
                            }

                            status = (validSubjectCode != null && validTeacherId != null)
                                ? "ASSIGNED"
                                : "NEEDS_REVIEW";

                            rawCellText = Truncate(CollapseSpaces(s.RawCellText), 255);
                        }

                        statusCounts[status] = statusCounts.ContainsKey(status)
                            ? statusCounts[status] + 1
                            : 1;

                        if (existingSessions.TryGetValue(key, out var entity))
                        {
                            entity.EndTime = endTime;
                            entity.SubjectCode = validSubjectCode;
                            entity.TeacherId = validTeacherId;
                            entity.RoomCode = roomCode;
                            entity.Status = status;
                            entity.RawCellText = rawCellText;
                        }
                        else
                        {
                            var created = new ClassSession
                            {
                                PeriodId = periodId,
                                GroupId = groupId,
                                DayOfWeek = (byte)s.DayOfWeek,
                                StartTime = startTime,
                                EndTime = endTime,
                                SubjectCode = validSubjectCode,
                                TeacherId = validTeacherId,
                                RoomCode = roomCode,
                                Status = status,
                                RawCellText = rawCellText
                            };
                            db.ClassSessions.Add(created);
                            existingSessions[key] = created;
                        }

                        importedCount++;
                    }

                    db.SaveChanges();
                    tx.Commit();
                }

                string logFile = SaveImportLog(
                    periodId,
                    periodName,
                    importedCount,
                    skippedCount,
                    statusCounts,
                    skipReasons,
                    reviewWarnings,
                    dto.NullReasons,
                    importEvents);

                return Json(new
                {
                    periodId,
                    periodName,
                    sessionsImported = importedCount,
                    skippedCount,
                    statusCounts,
                    skipReasons,
                    reviewWarnings,
                    logFile
                });
            }
            catch (Exception ex)
            {
                Response.StatusCode = 500;

                var messages = new List<string>();
                for (var cur = ex; cur != null; cur = cur.InnerException)
                {
                    messages.Add(cur.Message);
                }

                var dbValidation = ex as System.Data.Entity.Validation.DbEntityValidationException;
                var validationErrors = dbValidation?.EntityValidationErrors
                    .SelectMany(e => e.ValidationErrors.Select(v => $"{e.Entry.Entity.GetType().Name}.{v.PropertyName}: {v.ErrorMessage}"))
                    .ToList();

                return Json(new
                {
                    error = ex.Message,
                    details = string.Join(" --> ", messages),
                    validationErrors
                });
            }
        }

        private string SaveImportLog(
            string periodId,
            string periodName,
            int sessionsImported,
            int skippedCount,
            Dictionary<string, int> statusCounts,
            Dictionary<string, int> skipReasons,
            Dictionary<string, int> reviewWarnings,
            List<NullReasonDto> parserNullReasons,
            List<ImportLogEntry> serverEvents)
        {
            string logDir = Server.MapPath("~/App_Data/import-logs");
            Directory.CreateDirectory(logDir);

            string safePeriod = Regex.Replace(periodId ?? "UNKNOWN", @"[^A-Za-z0-9\-_]", "_");
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string fileName = $"import-{safePeriod}-{stamp}.json";
            string fullPath = Path.Combine(logDir, fileName);

            var payload = new
            {
                timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                periodId,
                periodName,
                sessionsImported,
                skippedCount,
                statusCounts,
                skipReasons,
                reviewWarnings,
                parserNullReasonCount = parserNullReasons?.Count ?? 0,
                parserNullReasons = parserNullReasons ?? new List<NullReasonDto>(),
                serverEventCount = serverEvents.Count,
                serverEvents
            };

            System.IO.File.WriteAllText(
                fullPath,
                JsonConvert.SerializeObject(payload, Formatting.Indented),
                System.Text.Encoding.UTF8);
            return fileName;
        }

        private static string FormatPeriodNameWithTimestamp(string rawPeriodName)
        {
            string cleaned = CollapseSpaces(rawPeriodName);
            cleaned = Regex.Replace(cleaned, @"^HORARIOS?\s+GRUPALES?\s*[:\-–—]?\s*", string.Empty, RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(cleaned, @"\s*[-–—]\s*", "-", RegexOptions.None);
            cleaned = CollapseSpaces(cleaned);

            if (string.IsNullOrWhiteSpace(cleaned))
            {
                cleaned = "PERIODO";
            }

            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            string suffix = $" ({stamp})";
            string basePart = Truncate(cleaned, Math.Max(1, 60 - suffix.Length));
            return basePart + suffix;
        }

        private static bool TryParseSlotTime(string raw, out TimeSpan value)
        {
            return TimeSpan.TryParseExact(
                (raw ?? string.Empty).Trim(),
                TimeFormats,
                CultureInfo.InvariantCulture,
                out value);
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

    /// <summary>
    /// Root JSON DTO for schedule PDF imports.
    /// </summary>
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

        [JsonProperty("nullReasons")]
        public List<NullReasonDto> NullReasons { get; set; }
    }

    /// <summary>
    /// Group metadata DTO.
    /// </summary>
    public class GroupImportDto
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("tutorName")]
        public string TutorName { get; set; }
    }

    /// <summary>
    /// Teacher legend entry DTO.
    /// </summary>
    public class TeacherImportDto
    {
        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }
    }

    /// <summary>
    /// Subject legend entry DTO.
    /// </summary>
    public class SubjectImportDto
    {
        [JsonProperty("code")]
        public string Code { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }
    }

    /// <summary>
    /// Single grid slot DTO.
    /// </summary>
    public class SessionImportDto
    {
        [JsonProperty("groupId")]
        public string GroupId { get; set; }

        [JsonProperty("dayOfWeek")]
        public byte DayOfWeek { get; set; }

        [JsonProperty("startTime")]
        public string StartTime { get; set; }

        [JsonProperty("endTime")]
        public string EndTime { get; set; }

        [JsonProperty("subjectCode")]
        public string SubjectCode { get; set; }

        [JsonProperty("teacherId")]
        public int? TeacherId { get; set; }

        [JsonProperty("room")]
        public string Room { get; set; }

        [JsonProperty("status")]
        public string Status { get; set; }

        [JsonProperty("rawCellText")]
        public string RawCellText { get; set; }
    }

    /// <summary>
    /// Parser-side diagnostic entry explaining a null or missing field.
    /// </summary>
    public class NullReasonDto
    {
        [JsonProperty("scope")]
        public string Scope { get; set; }

        [JsonProperty("page")]
        public int? Page { get; set; }

        [JsonProperty("groupId")]
        public string GroupId { get; set; }

        [JsonProperty("dayOfWeek")]
        public byte? DayOfWeek { get; set; }

        [JsonProperty("startTime")]
        public string StartTime { get; set; }

        [JsonProperty("field")]
        public string Field { get; set; }

        [JsonProperty("reason")]
        public string Reason { get; set; }

        [JsonProperty("detail")]
        public string Detail { get; set; }
    }

    /// <summary>
    /// Server-side import log entry recorded during DB upserts.
    /// </summary>
    public class ImportLogEntry
    {
        public string GroupId { get; set; }
        public byte? DayOfWeek { get; set; }
        public string StartTime { get; set; }
        public string Field { get; set; }
        public string Reason { get; set; }
        public string Detail { get; set; }
    }
}