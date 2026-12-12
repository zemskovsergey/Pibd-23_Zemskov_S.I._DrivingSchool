using System;
using System.Globalization;
using System.IO;
using System.Linq;
using DrivingSchool.Entities.Enums;
using DrivingSchool.Repositories;
using Serilog;

namespace DrivingSchool.Reports
{
    [Flags]
    public enum ReportDictionaries
    {
        Categories = 1, Instructors = 2, Groups = 4, Students = 8
    }

    public sealed class SchoolReports
    {
        private readonly ICategoryRepository _categories;
        private readonly IInstructorRepository _instructors;
        private readonly IGroupRepository _groups;
        private readonly IStudentRepository _students;
        private readonly ILessonRepository _lessons;
        private readonly IPaymentRepository _payments;
        private readonly IExamResultRepository _exams;
        private readonly IAttendanceRepository _attendance;
        private readonly ILogger _logger;

        public SchoolReports(ICategoryRepository categories, IInstructorRepository instructors, IGroupRepository groups,
            IStudentRepository students, ILessonRepository lessons, IPaymentRepository payments,
            IExamResultRepository exams, IAttendanceRepository attendance, ILogger logger)
        {
            _categories = categories;
            _instructors = instructors;
            _groups = groups;
            _students = students;
            _lessons = lessons;
            _payments = payments;
            _exams = exams;
            _attendance = attendance;
            _logger = logger;
        }

        public void ExportDictionaries(string path, ReportDictionaries selected) =>
            Export("Word", selected.ToString(), path, temporary =>
            {
                if (selected == 0)
                    throw new ArgumentException("Выберите хотя бы один справочник.");

                using var word = new WordBuilder(temporary);
                word.AddHeading("Справочники автошколы");
                word.AddText($"Дата формирования: {DateTime.Today:dd.MM.yyyy}");
                var showGroups = selected.HasFlag(ReportDictionaries.Groups);
                var showStudents = selected.HasFlag(ReportDictionaries.Students);
                var showCategories = selected.HasFlag(ReportDictionaries.Categories);
                var showInstructors = selected.HasFlag(ReportDictionaries.Instructors);
                var categories = showCategories || showGroups ? _categories.ReadCategories().ToDictionary(x => x.CategoryId) : null;
                var instructors = showInstructors || showGroups ? _instructors.ReadInstructors().ToDictionary(x => x.InstructorId) : null;
                var groups = showGroups || showStudents ? _groups.ReadGroups().ToDictionary(x => x.GroupId) : null;

                if (showCategories)
                {
                    word.AddHeading("Категории прав");
                    word.AddTable(new[] { "№", "Название" }, categories.Values.OrderBy(x => x.CategoryId)
                        .Select(x => new[] { x.CategoryId.ToString(), x.Name }), new[] { 1000, 8000 });
                }
                if (showInstructors)
                {
                    word.AddHeading("Инструкторы");
                    word.AddTable(new[] { "№", "ФИО", "Телефон" }, instructors.Values.OrderBy(x => x.FullName)
                        .Select(x => new[] { x.InstructorId.ToString(), x.FullName, x.Phone }), new[] { 800, 5400, 2800 });
                }
                if (showGroups)
                {
                    word.AddHeading("Учебные группы");
                    word.AddTable(new[] { "№", "Группа", "Категория", "Инструктор", "Начало", "Окончание", "Дни занятий" },
                        groups.Values.OrderBy(x => x.GroupName).Select(x => new[] { x.GroupId.ToString(), x.GroupName,
                            categories[x.CategoryId].Name, instructors[x.InstructorId].FullName,
                            x.StartDate.ToString("dd.MM.yyyy"), x.EndDate.ToString("dd.MM.yyyy"), TrainingDays(x.TrainingDays) }),
                        new[] { 600, 1300, 1050, 2050, 1150, 1150, 1700 });
                }
                if (showStudents)
                {
                    word.AddHeading("Студенты");
                    word.AddTable(new[] { "№", "ФИО", "Телефон", "Группа", "Стоимость, руб." }, _students.ReadStudents()
                        .OrderBy(x => x.FullName).Select(x => new[] { x.StudentId.ToString(), x.FullName, x.Phone,
                            groups[x.GroupId].GroupName, x.TuitionFee.ToString("N2", CultureInfo.GetCultureInfo("ru-RU")) }),
                        new[] { 700, 3300, 1800, 1500, 1700 });
                }
            });

        internal (int Id, string Caption)[] GetStudentChoices() => _students.ReadStudents()
            .OrderBy(x => x.FullName).ThenBy(x => x.StudentId)
            .Select(x => (x.StudentId, $"{x.FullName} (№{x.StudentId})")).ToArray();

        public void ExportOperations(string path, DateTime from, DateTime to) =>
            ExportOperations(path, from, to, null);

        public void ExportOperations(string path, DateTime from, DateTime to, int? studentId) =>
            Export("Excel", $"{from:yyyy-MM-dd} – {to:yyyy-MM-dd}; студент: {studentId?.ToString() ?? "все"}", path, temporary =>
            {
                from = from.Date;
                to = to.Date;
                if (from > to)
                    throw new ArgumentException("Начало периода не может быть позже окончания.");

                bool InPeriod(DateTime date) => date.Date >= from && date.Date <= to;
                var students = _students.ReadStudents().ToDictionary(x => x.StudentId);
                if (studentId.HasValue && !students.ContainsKey(studentId.Value))
                    throw new ArgumentException("Выбранный студент больше не существует. Откройте форму отчёта заново.");
                bool MatchesStudent(int id) => !studentId.HasValue || id == studentId.Value;
                var groups = _groups.ReadGroups().ToDictionary(x => x.GroupId);
                var lessons = _lessons.ReadLessons().Where(x => InPeriod(x.LessonDate)).ToDictionary(x => x.LessonId);
                var payments = _payments.ReadPayments().Where(x => InPeriod(x.PaymentDate) && MatchesStudent(x.StudentId)).Select(x =>
                    new Operation(x.StudentId, x.PaymentDate, "Оплата", x.Amount, null, null, null, null));
                var exams = _exams.ReadExamResults().Where(x => InPeriod(x.ExamDate) && MatchesStudent(x.StudentId)).Select(x =>
                    new Operation(x.StudentId, x.ExamDate, "Экзамен", null, x.TheoryScore, x.DrivingScore, null, null));
                var marks = _attendance.ReadAttendances(from, to, studentId).Where(x => lessons.ContainsKey(x.LessonId)).Select(x =>
                    new Operation(x.StudentId, lessons[x.LessonId].LessonDate, "Посещаемость", null, null, null,
                        lessons[x.LessonId].LessonType, x.IsPresent));
                var rows = payments.Concat(exams).Concat(marks).GroupBy(x => x.StudentId)
                    .OrderBy(g => students[g.Key].FullName).ThenBy(g => g.Key)
                    .SelectMany(g => g.OrderBy(x => x.Date).ThenBy(x => x.Kind)).ToList();

                using var excel = new ExcelBuilder(temporary);
                excel.AddHeading("Операции по студентам автошколы");
                excel.AddText($"Период: {from:dd.MM.yyyy} – {to:dd.MM.yyyy} включительно");
                if (studentId is int selectedId)
                    excel.AddText($"Студент: {students[selectedId].FullName} (№{selectedId})");
                if (rows.Count == 0)
                    excel.AddText("За выбранный период операций нет.");
                excel.AddTable(new[] { "Студент", "Группа", "Дата", "Операция", "Оплата, руб.", "Теория", "Вождение", "Занятие", "Посещаемость" },
                    rows.Select(x => new object[] { students[x.StudentId].FullName, groups[students[x.StudentId].GroupId].GroupName,
                        x.Date.Date, x.Kind, x.Amount, x.Theory, x.Driving, x.Lesson,
                        x.Present.HasValue ? (x.Present.Value ? "Присутствовал" : "Отсутствовал") : null }),
                    new object[] { "Итого", null, null, rows.Count, rows.Sum(x => x.Amount ?? 0m),
                        $"Экзаменов: {rows.Count(x => x.Kind == "Экзамен")}", null,
                        $"Отметок: {rows.Count(x => x.Present.HasValue)}",
                        $"Прис.: {rows.Count(x => x.Present == true)}; отс.: {rows.Count(x => x.Present == false)}" },
                    new double[] { 32, 19, 14, 18, 17, 18, 17, 23, 27 });
            });

        public void ExportAttendance(string path, DateTime date) =>
            Export("PDF", date.ToString("yyyy-MM-dd"), path, temporary =>
            {
                var counts = _attendance.ReadAttendances(date.Date, date.Date).GroupBy(x => x.IsPresent)
                    .ToDictionary(g => g.Key, g => g.Count());
                counts.TryGetValue(true, out var present);
                counts.TryGetValue(false, out var absent);
                using var pdf = new PdfBuilder(temporary);
                pdf.AddHeading("Посещаемость занятий автошколы");
                pdf.AddText($"Дата занятий: {date:dd.MM.yyyy}. Всего отметок: {present + absent}.");
                pdf.AddPieChart(new[] { ("Присутствовали", present), ("Отсутствовали", absent) });
            });

        private void Export(string format, string parameters, string path, Action<string> save)
        {
            string temporary = null;
            try
            {
                _logger.Information("Формирование отчёта {ReportFormat}. Параметры: {ReportParameters}", format, parameters);
                var target = Path.GetFullPath(path);
                temporary = Path.Combine(Path.GetDirectoryName(target), $".report-{Guid.NewGuid():N}.tmp");
                save(temporary);
                File.Move(temporary, target, overwrite: true);
                _logger.Information("Отчёт {ReportFormat} успешно сформирован. Параметры: {ReportParameters}", format, parameters);
            }
            catch (Exception ex)
            {
                _logger.Error("Не удалось сформировать отчёт {ReportFormat}. Параметры: {ReportParameters}. Тип ошибки: {ErrorType}",
                    format, parameters, ex.GetType().Name);
                throw;
            }
            finally
            {
                if (temporary != null && File.Exists(temporary))
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { _logger.Warning("Не удалось удалить временный файл отчёта {ReportFormat}", format); }
                    catch (UnauthorizedAccessException) { _logger.Warning("Нет доступа для удаления временного файла отчёта {ReportFormat}", format); }
                }
            }
        }

        private static string TrainingDays(TrainingDaysEnum days) => string.Join(", ",
            DrivingSchool.Forms.FormHelpers.TrainingDays.Where(day => days.HasFlag(day.Flag)).Select(day => day.Caption));

        private sealed record Operation(int StudentId, DateTime Date, string Kind, decimal? Amount,
            string Theory, string Driving, string Lesson, bool? Present);
    }
}
