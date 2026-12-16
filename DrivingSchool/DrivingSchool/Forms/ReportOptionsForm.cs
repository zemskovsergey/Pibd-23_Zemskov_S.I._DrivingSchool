using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using DrivingSchool.Reports;

namespace DrivingSchool.Forms
{
    internal sealed class ReportOptionsForm : Form
    {
        private readonly TableLayoutPanel _layout;
        private readonly string _extension;

        private ReportOptionsForm(string title, string extension)
        {
            _extension = extension;
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _layout = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, Padding = new Padding(14), MinimumSize = new Size(365, 0)
            };
            Controls.Add(_layout);
        }

        internal static ReportOptionsForm Dictionaries(SchoolReports reports)
        {
            var form = new ReportOptionsForm("Справочники в Word", "docx");
            var options = new[] { ("Категории прав", ReportDictionaries.Categories),
                ("Инструкторы", ReportDictionaries.Instructors), ("Учебные группы", ReportDictionaries.Groups),
                ("Студенты", ReportDictionaries.Students) };
            var checks = new CheckBox[options.Length];
            for (var i = 0; i < options.Length; i++)
            {
                checks[i] = new CheckBox { Text = options[i].Item1, AutoSize = true, Checked = true };
                form._layout.Controls.Add(checks[i]);
            }
            form.AddActions("Справочники", () =>
            {
                ReportDictionaries selected = 0;
                for (var i = 0; i < checks.Length; i++)
                    if (checks[i].Checked) selected |= options[i].Item2;
                if (selected == 0)
                    throw new ArgumentException("Отметьте хотя бы один справочник.");
                return path => reports.ExportDictionaries(path, selected);
            });
            return form;
        }

        internal static ReportOptionsForm Operations(SchoolReports reports)
        {
            var choices = reports.GetStudentChoices();
            var form = new ReportOptionsForm("Операции по студентам в Excel", "xlsx");
            var student = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 335 };
            student.Items.Add("Все студенты");
            foreach (var (_, caption) in choices)
                student.Items.Add(caption);
            student.SelectedIndex = 0;
            form._layout.Controls.Add(new Label { Text = "По кому сформировать отчёт", AutoSize = true });
            form._layout.Controls.Add(student);
            var today = DateTime.Today;
            var from = form.AddDate("Начало периода", new DateTime(today.Year, today.Month, 1));
            var to = form.AddDate("Конец периода (включительно)", today);
            form.AddActions("Операции", () =>
            {
                var first = from.Value.Date;
                var last = to.Value.Date;
                if (first > last)
                    throw new ArgumentException("Дата начала должна быть не позже даты окончания.");
                int? studentId = student.SelectedIndex > 0 ? choices[student.SelectedIndex - 1].Id : null;
                return path => reports.ExportOperations(path, first, last, studentId);
            });
            return form;
        }

        internal static ReportOptionsForm Attendance(SchoolReports reports)
        {
            var form = new ReportOptionsForm("Диаграмма посещаемости в PDF", "pdf");
            var date = form.AddDate("Дата занятий", DateTime.Today);
            form.AddActions("Посещаемость", () =>
            {
                var day = date.Value.Date;
                return path => reports.ExportAttendance(path, day);
            });
            return form;
        }

        private DateTimePicker AddDate(string caption, DateTime value)
        {
            _layout.Controls.Add(new Label { Text = caption, AutoSize = true });
            var picker = FormHelpers.DatePicker(value);
            picker.Width = 180;
            _layout.Controls.Add(picker);
            return picker;
        }

        private void AddActions(string fileName, Func<Action<string>> prepare)
        {
            var actions = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
            var save = new Button { Text = "Сформировать…", AutoSize = true };
            var cancel = new Button { Text = "Закрыть", AutoSize = true, DialogResult = DialogResult.Cancel };
            save.Click += (_, _) => FormHelpers.Run(this, () =>
            {
                var export = prepare();
                using var dialog = new SaveFileDialog
                {
                    Filter = $"Документ (*.{_extension})|*.{_extension}", DefaultExt = _extension,
                    AddExtension = true, OverwritePrompt = true, CheckPathExists = true,
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    FileName = $"{fileName}-{DateTime.Today:yyyy-MM-dd}.{_extension}"
                };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!string.Equals(Path.GetExtension(dialog.FileName), "." + _extension, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"Укажите имя файла с расширением .{_extension}.");
                export(dialog.FileName);
                MessageBox.Show(this, "Отчёт сохранён.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                DialogResult = DialogResult.OK;
            });
            actions.Controls.Add(save);
            actions.Controls.Add(cancel);
            _layout.Controls.Add(actions);
            AcceptButton = save;
            CancelButton = cancel;
        }
    }
}
