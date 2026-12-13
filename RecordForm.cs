using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace concept_FabricaStore
{
    internal static class AccessRules
    {
        public static bool CanWrite(Listing listing, Session session)
        {
            if (session == null || session.IsGuest) return false;
            if (listing == Listing.Users) return session.IsAdmin;
            if (session.IsAdmin) return true;
            if (session.Role == "Товаровед")
                return listing == Listing.Fabrics || listing == Listing.Categories || listing == Listing.Suppliers;
            if (session.Role == "Продавец")
                return listing == Listing.Sales || listing == Listing.SaleItems;
            return false;
        }
    }

    internal sealed class RecordForm : Form
    {
        private sealed class Choice
        {
            public long Id { get; set; }
            public string Name { get; set; }
            public override string ToString() { return Name; }
        }

        private readonly Listing listing;
        private readonly Session session;
        private readonly DataRow displayRow;
        private readonly long parentId;
        private readonly long recordId;
        private readonly string recordName;
        private readonly Dictionary<string, Control> editors = new Dictionary<string, Control>();
        private readonly TableLayoutPanel fields = new TableLayoutPanel();
        // Проверки полей: выполняются при вводе (значок ошибки рядом с полем) и перед сохранением.
        private readonly List<KeyValuePair<Control, Func<string>>> rules = new List<KeyValuePair<Control, Func<string>>>();
        private readonly ErrorProvider errorProvider = new ErrorProvider { BlinkStyle = ErrorBlinkStyle.NeverBlink };
        private readonly ToolTip hints = new ToolTip { AutoPopDelay = 10000 };
        private DataTable detailsTable;
        private CheckedListBox categoryChecks;
        private TextBox categoryNew;
        private PictureBox imagePreview;
        private Image previewImage;
        private byte[] imageBytes;
        private bool imageChanged;
        private bool dirty;
        private Label sumPreview;
        private Label stockInfo;
        private readonly Dictionary<long, decimal> fabricStock = new Dictionary<long, decimal>();
        private long originalFabric;
        private decimal originalMeters;

        public long SavedId { get; private set; }
        public bool IsNew { get { return displayRow == null; } }

        public RecordForm(Listing listing, Session session, DataRow displayRow = null, long parentId = 0)
        {
            this.listing = listing;
            this.session = session;
            this.displayRow = displayRow;
            this.parentId = parentId;
            if (!AccessRules.CanWrite(listing, session))
                throw new UnauthorizedAccessException("Недостаточно прав для изменения данных.");
            if (listing == Listing.SaleItems && parentId == 0)
                throw new InvalidOperationException("Не указан заказ для позиции.");
            if (displayRow != null)
            {
                if (displayRow.Table.Columns.Contains("Id")) recordId = Convert.ToInt64(displayRow["Id"]);
                if (listing == Listing.Categories) recordName = Convert.ToString(displayRow["Категория"]);
            }
            Build();
        }

        private void Build()
        {
            Text = (displayRow == null ? "Добавление " : "Редактирование ") + Title();
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.WhiteSmoke;
            Font = new Font("Segoe UI", 10);
            ClientSize = new Size(700, 300);

            fields.AutoSize = true;
            fields.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            fields.Dock = DockStyle.Top;
            fields.ColumnCount = 2;
            fields.Padding = new Padding(16, 12, 16, 0);
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 370));
            Controls.Add(fields);

            using (Database db = new Database())
            {
                DataRow details = LoadDetails(db);
                if (displayRow != null && details == null && listing != Listing.Categories)
                    throw new InvalidOperationException("Запись не найдена в базе данных. Обновите список.");
                if (listing == Listing.Sales && details != null && session.Role == "Продавец" &&
                    Convert.ToInt64(details["UserId"]) != session.Id)
                    throw new UnauthorizedAccessException("Можно изменять только свои заказы.");
                switch (listing)
                {
                    case Listing.Fabrics: BuildFabric(db, details); break;
                    case Listing.Categories: BuildCategory(db, details); break;
                    case Listing.Suppliers: BuildSupplier(db, details); break;
                    case Listing.Sales: BuildSale(db, details); break;
                    case Listing.Users: BuildUser(db, details); break;
                    default: BuildSaleItem(db, details); break;
                }
            }
            AddInfo("Поля, отмеченные *, обязательны. Ошибки ввода отмечаются значком «!» рядом с полем.");

            FlowLayoutPanel buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Bottom,
                Height = 58,
                Padding = new Padding(12, 10, 12, 10),
                BackColor = Color.WhiteSmoke
            };
            Button save = new Button
            {
                Text = displayRow == null ? "Добавить" : "Сохранить",
                Width = 135,
                Height = 34,
                BackColor = Color.Lavender
            };
            Button cancel = new Button { Text = "Отмена", Width = 110, Height = 34, DialogResult = DialogResult.Cancel };
            save.Click += (s, e) => SaveRecord();
            buttons.Controls.Add(save);
            buttons.Controls.Add(cancel);
            AcceptButton = save;
            CancelButton = cancel;

            Controls.Add(buttons);
            PerformLayout();
            ClientSize = new Size(700, fields.PreferredSize.Height + buttons.Height + 8);
            TrackChanges();
            Shown += (s, e) => dirty = false;
            FormClosing += (s, e) =>
            {
                if (e.CloseReason != CloseReason.UserClosing || DialogResult == DialogResult.OK || !dirty) return;
                if (!Messages.Confirm(this, "Введённые данные не сохранены. Закрыть форму без сохранения?", Text)) e.Cancel = true;
            };
        }

        private string Title()
        {
            switch (listing)
            {
                case Listing.Fabrics: return "ткани";
                case Listing.Categories: return "категории";
                case Listing.Suppliers: return "поставщика";
                case Listing.Sales: return "заказа";
                case Listing.Users: return "пользователя";
                default: return "позиции заказа";
            }
        }

        private void AddRow(string caption, Control editor, string hint = null)
        {
            int row = fields.RowCount++;
            fields.Controls.Add(new Label
            {
                Text = caption,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = Color.FromArgb(60, 60, 60),
                Margin = new Padding(0, 10, 14, 6)
            }, 0, row);
            editor.Margin = new Padding(0, 6, 0, 6);
            fields.Controls.Add(editor, 1, row);
            if (hint != null) hints.SetToolTip(editor, hint);
        }

        private void AddInfo(string text)
        {
            int row = fields.RowCount++;
            Label label = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(650, 0),
                ForeColor = Color.DimGray,
                Margin = new Padding(0, 8, 0, 4)
            };
            fields.Controls.Add(label, 0, row);
            fields.SetColumnSpan(label, 2);
        }

        private TextBox AddText(string key, string caption, string value, bool password = false)
        {
            TextBox box = new TextBox
            {
                Text = password ? "" : value ?? "",
                Width = 330,
                UseSystemPasswordChar = password
            };
            AddRow(caption, box);
            editors[key] = box;
            return box;
        }

        private MaskedTextBox AddPhone(string key, string caption, string value)
        {
            MaskedTextBox box = InputRules.PhoneBox(value);
            box.Width = 200;
            AddRow(caption, box, "Маска ввода: " + InputRules.PhoneMask + ". Вводятся только цифры.");
            editors[key] = box;
            AddRule(box, () => InputRules.PhoneError(box, false));
            return box;
        }

        private NumericUpDown AddNumber(string key, string caption, decimal value, decimal minimum, decimal maximum, int decimals = 2, decimal increment = 1m)
        {
            NumericUpDown box = new NumericUpDown
            {
                Width = 170,
                DecimalPlaces = decimals,
                Maximum = maximum,
                Minimum = minimum,
                Increment = increment,
                ThousandsSeparator = true
            };
            box.Value = value < minimum ? minimum : value > maximum ? maximum : value;
            AddRow(caption, box, "Допустимо от " + minimum.ToString("N2") + " до " + maximum.ToString("N2") + ". Буквы ввести нельзя.");
            editors[key] = box;
            return box;
        }

        private ComboBox AddChoice(string key, string caption, IEnumerable<string> items, string selected, bool editable)
        {
            ComboBox combo = new ComboBox
            {
                Width = 330,
                DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList
            };
            foreach (string item in items) combo.Items.Add(item);
            if (editable)
            {
                // Список из БД с автодополнением: значение можно выбрать или начать вводить.
                combo.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
                combo.AutoCompleteSource = AutoCompleteSource.ListItems;
                combo.Text = selected ?? "";
            }
            else
            {
                combo.SelectedItem = selected;
                if (combo.SelectedIndex < 0 && combo.Items.Count > 0) combo.SelectedIndex = 0;
            }
            AddRow(caption, combo, editable ? "Выберите значение из списка или введите новое." : null);
            editors[key] = combo;
            return combo;
        }

        private ComboBox AddLookup(string key, string caption, IEnumerable<Choice> items, long selected, bool enabled = true, bool autoSelect = true)
        {
            ComboBox combo = new ComboBox
            {
                Width = 330,
                DropDownStyle = ComboBoxStyle.DropDownList,
                DisplayMember = "Name",
                ValueMember = "Id",
                Enabled = enabled,
                // Без BindingContext список заполняется только при показе формы и выбранное значение теряется.
                BindingContext = BindingContext
            };
            combo.DataSource = new List<Choice>(items);
            AddRow(caption, combo, "Список заполняется из базы данных.");
            if (selected != 0) combo.SelectedValue = selected;
            if (selected == 0 && combo.SelectedIndex < 0 && combo.Items.Count > 0 && autoSelect) combo.SelectedIndex = 0;
            if (selected == 0 && !autoSelect) combo.SelectedIndex = -1;
            editors[key] = combo;
            string what = caption.TrimEnd(' ', '*');
            AddRule(combo, () => combo.SelectedIndex < 0 ? "Выберите значение в поле «" + what + "»." : null);
            return combo;
        }

        private CheckBox AddCheck(string key, string caption, bool value)
        {
            CheckBox box = new CheckBox { Text = caption, Checked = value, AutoSize = true };
            AddRow("", box);
            editors[key] = box;
            return box;
        }

        private void AddDate(string key, string caption, DateTime value)
        {
            DateTimePicker picker = new DateTimePicker
            {
                Width = 200,
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "dd.MM.yyyy HH:mm",
                // Календарь раскрывается кнопкой справа; будущие даты недоступны.
                ShowUpDown = false,
                MinDate = new DateTime(2000, 1, 1),
                MaxDate = DateTime.Today.AddDays(1).AddSeconds(-1)
            };
            picker.Value = value < picker.MinDate ? picker.MinDate : value > picker.MaxDate ? picker.MaxDate : value;
            AddRow(caption, picker, "Выберите дату в календаре. Время меняется стрелками клавиатуры.");
            editors[key] = picker;
        }

        private void AddRule(Control control, Func<string> check)
        {
            bool first = !rules.Exists(rule => rule.Key == control);
            rules.Add(new KeyValuePair<Control, Func<string>>(control, check));
            if (!first) return;
            EventHandler live = (s, e) => ShowError(control);
            control.TextChanged += live;
            control.Leave += live;
            ComboBox combo = control as ComboBox;
            if (combo != null) combo.SelectedIndexChanged += live;
            NumericUpDown number = control as NumericUpDown;
            if (number != null) number.ValueChanged += live;
            errorProvider.SetIconPadding(control, 4);
        }

        /// <summary>Первая нарушенная проверка поля или null.</summary>
        private string ErrorOf(Control control)
        {
            foreach (KeyValuePair<Control, Func<string>> rule in rules)
            {
                if (rule.Key != control) continue;
                string problem = rule.Value();
                if (problem != null) return problem;
            }
            return null;
        }

        private string ShowError(Control control)
        {
            string problem = ErrorOf(control);
            errorProvider.SetError(control, problem ?? "");
            return problem;
        }

        /// <summary>Текстовое поле: ограничение символов при вводе и проверка содержимого.</summary>
        private void TextRule(Control box, string what, bool required, int maxLength, Func<char, bool> allowed, string allowedText, int minLength = 1)
        {
            if (allowed != null) InputRules.Restrict(box, allowed);
            TextBox text = box as TextBox;
            if (text != null) text.MaxLength = maxLength;
            ComboBox combo = box as ComboBox;
            if (combo != null) combo.MaxLength = maxLength;
            if (allowedText != null) hints.SetToolTip(box, "Допустимо: " + allowedText + ". Не более " + maxLength + " символов.");
            AddRule(box, () =>
            {
                string value = box.Text.Trim();
                if (value.Length == 0) return required ? "Заполните поле «" + what + "»." : null;
                if (value.Length < minLength) return "Поле «" + what + "»: не менее " + minLength + " символов.";
                if (value.Length > maxLength) return "Поле «" + what + "»: не более " + maxLength + " символов.";
                if (allowed != null && !InputRules.All(value, allowed)) return "Поле «" + what + "»: допустимы только " + allowedText + ".";
                return null;
            });
        }

        /// <summary>Проверяет все поля; при ошибках отмечает их и выбрасывает InputException со списком.</summary>
        internal void CheckFields()
        {
            List<string> problems = new List<string>();
            List<Control> checkedControls = new List<Control>();
            Control first = null;
            foreach (KeyValuePair<Control, Func<string>> rule in rules)
            {
                if (checkedControls.Contains(rule.Key)) continue;
                checkedControls.Add(rule.Key);
                string problem = ShowError(rule.Key);
                if (problem == null) continue;
                problems.Add("• " + problem);
                if (first == null) first = rule.Key;
            }
            if (problems.Count == 0) return;
            if (first != null && first.CanFocus) first.Focus();
            throw new InputException(string.Join("\n", problems));
        }

        private void TrackChanges()
        {
            EventHandler changed = (s, e) => dirty = true;
            foreach (Control control in editors.Values)
            {
                control.TextChanged += changed;
                if (control is NumericUpDown) ((NumericUpDown)control).ValueChanged += changed;
                if (control is CheckBox) ((CheckBox)control).CheckedChanged += changed;
                if (control is DateTimePicker) ((DateTimePicker)control).ValueChanged += changed;
            }
        }

        private void AddImage(DataRow details)
        {
            if (details != null && details["Image"] != DBNull.Value) imageBytes = (byte[])details["Image"];
            imagePreview = new PictureBox
            {
                Width = 160,
                Height = 100,
                SizeMode = PictureBoxSizeMode.Zoom,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.Gainsboro
            };
            SetPreview(imageBytes);
            Button pick = new Button { Text = "Выбрать...", AutoSize = true, Margin = new Padding(10, 36, 0, 0) };
            pick.Click += (s, e) => ChooseImage();
            FlowLayoutPanel panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 4) };
            panel.Controls.Add(imagePreview);
            panel.Controls.Add(pick);
            AddRow("Изображение", panel, "PNG, JPG или BMP; изображение уменьшается до ширины 320 точек.");
        }

        private void ChooseImage()
        {
            using (OpenFileDialog dialog = new OpenFileDialog
            {
                Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp",
                Title = "Изображение ткани"
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    using (Image source = Image.FromFile(dialog.FileName))
                    using (Bitmap thumbnail = new Bitmap(source, new Size(320, Math.Max(1, (int)(source.Height * 320.0 / source.Width)))))
                    using (MemoryStream stream = new MemoryStream())
                    {
                        thumbnail.Save(stream, ImageFormat.Png);
                        imageBytes = stream.ToArray();
                        imageChanged = true;
                        dirty = true;
                        SetPreview(imageBytes);
                    }
                }
                catch (Exception error)
                {
                    Messages.Warning(this, "Не удалось загрузить изображение. Выберите файл PNG, JPG или BMP.\n\n" + error.Message, "Изображение");
                }
            }
        }

        private void SetPreview(byte[] bytes)
        {
            if (imagePreview == null) return;
            Image old = previewImage;
            imagePreview.Image = null;
            if (old != null) old.Dispose();
            previewImage = null;
            if (bytes == null || bytes.Length == 0) return;
            try
            {
                using (MemoryStream stream = new MemoryStream(bytes))
                using (Image source = Image.FromStream(stream))
                    previewImage = new Bitmap(source);
                imagePreview.Image = previewImage;
            }
            catch (ArgumentException) { previewImage = null; }
        }

        private DataRow LoadDetails(Database db)
        {
            if (displayRow == null) return null;
            DataTable table;
            switch (listing)
            {
                case Listing.Fabrics: table = db.Query("SELECT * FROM fabrics WHERE Id = ?", recordId); break;
                case Listing.Categories: table = db.Query("SELECT Name, fabrics_Id FROM categories WHERE Name = ? ORDER BY Id LIMIT 1", recordName); break;
                case Listing.Suppliers: table = db.Query("SELECT * FROM Suppliers WHERE idSuppliers = ?", recordId); break;
                case Listing.Sales: table = db.Query("SELECT * FROM sales WHERE Id = ?", recordId); break;
                case Listing.Users: table = db.Query("SELECT * FROM users WHERE Id = ?", recordId); break;
                default: table = db.Query("SELECT * FROM saleitems WHERE Id = ? AND SaleId = ?", recordId, parentId); break;
            }
            if (table.Rows.Count == 0) { table.Dispose(); return null; }
            detailsTable = table;
            return table.Rows[0];
        }

        private static List<Choice> Choices(Database db, string sql, params object[] values)
        {
            List<Choice> list = new List<Choice>();
            using (DataTable table = db.Query(sql, values))
                foreach (DataRow row in table.Rows)
                    list.Add(new Choice { Id = Convert.ToInt64(row[0]), Name = Convert.ToString(row[1]) });
            return list;
        }

        private static List<string> Strings(Database db, string sql)
        {
            List<string> list = new List<string>();
            using (DataTable table = db.Query(sql))
                foreach (DataRow row in table.Rows) list.Add(Convert.ToString(row[0]));
            return list;
        }

        private static object Detail(DataRow row, string column)
        {
            if (row == null || !row.Table.Columns.Contains(column) || row[column] == DBNull.Value) return null;
            return row[column];
        }

        private static string DetailText(DataRow row, string column, string fallback)
        {
            object value = Detail(row, column);
            return value == null ? fallback : Convert.ToString(value);
        }

        private static decimal DetailDecimal(DataRow row, string column, decimal fallback)
        {
            object value = Detail(row, column);
            return value == null ? fallback : Convert.ToDecimal(value);
        }

        private static long DetailLong(DataRow row, string column, long fallback)
        {
            object value = Detail(row, column);
            return value == null ? fallback : Convert.ToInt64(value);
        }

        private static bool DetailBool(DataRow row, string column, bool fallback)
        {
            object value = Detail(row, column);
            return value == null ? fallback : Convert.ToInt64(value) != 0;
        }

        private static DateTime DetailDate(DataRow row, string column, DateTime fallback)
        {
            object value = Detail(row, column);
            return value == null ? fallback : Convert.ToDateTime(value);
        }

        private void BuildFabric(Database db, DataRow details)
        {
            TextRule(AddText("Name", "Название *", DetailText(details, "Name", "")), "Название", true, 150, null, null, 2);
            AddCategories(db);
            AddNumber("Width", "Ширина, м *", DetailDecimal(details, "Width", 1.4m), 0.01m, 100m, 2, 0.05m);
            AddNumber("Length", "Длина рулона, м *", DetailDecimal(details, "Length", 50m), 0.01m, 100000m);
            AddNumber("PricePerMeter", "Цена за метр, руб. *", DetailDecimal(details, "PricePerMeter", 100m), 0.01m, 10000000m, 2, 10m);
            AddNumber("Quantity", "Остаток, м *", DetailDecimal(details, "Quantity", 0m), 0m, 1000000m);
            TextRule(AddChoice("Color", "Цвет *", Strings(db, "SELECT DISTINCT Color FROM fabrics ORDER BY Color"), DetailText(details, "Color", ""), true),
                "Цвет", true, 50, InputRules.ColorChar, "буквы, пробел и дефис");
            AddLookup("Supplier", "Поставщик *",
                Choices(db, "SELECT idSuppliers, NameCompani FROM Suppliers ORDER BY NameCompani"),
                DetailLong(details, "Suppliers_idSuppliers", 0));
            if (session.IsAdmin || session.Role == "Товаровед") AddImage(details);
            AddInfo("Категорий у ткани может быть несколько: отметьте нужные в списке или добавьте новую. Цвет выбирается из списка значений базы данных или вводится вручную. Отрицательные значения ввести нельзя.");
        }

        /// <summary>Список категорий с флажками: старые категории сохраняются, новые добавляются.</summary>
        private void AddCategories(Database db)
        {
            List<string> names = Strings(db, "SELECT DISTINCT Name FROM categories ORDER BY Name");
            List<string> selected = new List<string>();
            if (displayRow != null)
                using (DataTable table = db.Query("SELECT Name FROM categories WHERE fabrics_Id = ? ORDER BY Name", recordId))
                    foreach (DataRow row in table.Rows) selected.Add(Convert.ToString(row[0]));
            foreach (string name in selected)
                if (!names.Contains(name)) names.Add(name);
            names.Sort(StringComparer.CurrentCulture);

            categoryChecks = new CheckedListBox
            {
                Width = 330,
                Height = 84,
                CheckOnClick = true,
                IntegralHeight = false
            };
            foreach (string name in names) categoryChecks.Items.Add(name, selected.Contains(name));
            editors["Category"] = categoryChecks;

            categoryNew = new TextBox { Width = 240 };
            InputRules.Restrict(categoryNew, InputRules.TitleChar);
            InputRules.AutoCapitalize(categoryNew);
            Button add = new Button { Text = "Добавить", AutoSize = true };
            add.Click += (s, e) => AddCategoryFromInput();
            categoryNew.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                AddCategoryFromInput();
                e.SuppressKeyPress = true;
            };
            FlowLayoutPanel input = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
            input.Controls.Add(categoryNew);
            input.Controls.Add(add);
            FlowLayoutPanel panel = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = new Padding(0)
            };
            panel.Controls.Add(categoryChecks);
            panel.Controls.Add(input);
            AddRow("Категории", panel, "Отметьте существующие категории или введите новую и нажмите «Добавить».");
            categoryChecks.ItemCheck += (s, e) => dirty = true;
            categoryNew.TextChanged += (s, e) => dirty = true;
        }

        private void AddCategoryFromInput()
        {
            try { CommitPendingCategory(); }
            catch (InputException error)
            {
                Messages.Warning(this, error.Message, "Категория");
                categoryNew.Focus();
            }
        }

        /// <summary>Переносит введённое название категории в список с флажками.</summary>
        private void CommitPendingCategory()
        {
            if (categoryNew == null) return;
            string name = categoryNew.Text.Trim();
            if (name.Length == 0) return;
            if (name.Length < 2 || name.Length > 100 || !InputRules.All(name, InputRules.TitleChar))
                throw new InputException("Название категории должно содержать от 2 до 100 символов: буквы, цифры, пробел, дефис и точка.");
            int index = categoryChecks.Items.IndexOf(name);
            if (index < 0) index = categoryChecks.Items.Add(name);
            categoryChecks.SetItemChecked(index, true);
            categoryNew.Clear();
        }

        private List<string> SelectedCategories()
        {
            List<string> result = new List<string>();
            if (categoryChecks == null) return result;
            foreach (object name in categoryChecks.CheckedItems) result.Add(Convert.ToString(name));
            return result;
        }

        private void BuildCategory(Database db, DataRow details)
        {
            List<string> names = Strings(db, "SELECT DISTINCT Name FROM categories ORDER BY Name");
            if (displayRow == null)
            {
                ComboBox categoryName = AddChoice("Name", "Название категории *", names, "", true);
                TextRule(categoryName, "Название категории", true, 100, InputRules.TitleChar, "буквы, цифры, пробел, дефис и точка", 2);
                InputRules.AutoCapitalize(categoryName);
                AddLookup("Fabric", "Ткань *",
                    Choices(db, "SELECT Id, CONCAT(Name, ' — ', Color) FROM fabrics ORDER BY Name"), 0, true, false);
                AddInfo("Категория добавляется к выбранной ткани; уже назначенные категории сохраняются.");
            }
            else
            {
                if (details == null)
                    throw new InvalidOperationException("Категория не найдена. Обновите список.");
                ComboBox categoryName = AddChoice("Name", "Название категории *", names, recordName, true);
                TextRule(categoryName, "Название категории", true, 100, InputRules.TitleChar, "буквы, цифры, пробел, дефис и точка", 2);
                InputRules.AutoCapitalize(categoryName);
                long count = db.Scalar("SELECT COUNT(DISTINCT fabrics_Id) FROM categories WHERE Name = ?", recordName);
                AddInfo("Переименование применится к " + count + " тканям этой категории.");
            }
        }

        private void BuildSupplier(Database db, DataRow details)
        {
            TextRule(AddText("NameCompani", "Компания *", DetailText(details, "NameCompani", "")), "Компания", true, 150, null, null, 2);
            AddPhone("Phone", "Телефон", DetailText(details, "Phone", ""));
            TextBox email = AddText("Email", "Email", DetailText(details, "Email", ""));
            email.MaxLength = 45;
            InputRules.Restrict(email, c => InputRules.IsLatinLetter(c) || char.IsDigit(c) || "@._%+-".IndexOf(c) >= 0);
            hints.SetToolTip(email, "Например: supplier@example.ru. Только латинские буквы, цифры и символы @ . _ - +");
            AddRule(email, () =>
            {
                string value = email.Text.Trim();
                return value.Length == 0 || InputRules.IsEmail(value) ? null : "Email введён в неверном формате (пример: name@example.ru).";
            });
        }

        private void BuildSale(Database db, DataRow details)
        {
            long userId = DetailLong(details, "UserId", session.Id);
            bool seller = session.Role == "Продавец";
            if (displayRow == null) AddInfo("Номер заказа присваивается автоматически, дата подставляется из системной даты.");
            AddDate("SaleDate", "Дата и время *", DetailDate(details, "SaleDate", DateTime.Now));
            ComboBox customer = AddChoice("CustomerName", "Покупатель *", Strings(db, "SELECT DISTINCT CustomerName FROM sales ORDER BY CustomerName"),
                DetailText(details, "CustomerName", ""), true);
            TextRule(customer, "Покупатель", true, 150, InputRules.TitleChar, "буквы, цифры, пробел, дефис и точка", 2);
            InputRules.AutoCapitalize(customer);
            AddChoice("Status", "Статус *", new[] { "Новый", "Завершён", "Отменён" },
                DetailText(details, "Status", "Новый"), false);

            List<Choice> employees;
            if (seller) employees = new List<Choice> { new Choice { Id = session.Id, Name = session.FullName } };
            else employees = Choices(db,
                "SELECT Id, CONCAT(FullName, ' (', Login, ')') FROM users WHERE IsActive = 1 OR Id = ? ORDER BY FullName", userId);
            AddLookup("User", "Сотрудник *", employees, userId, !seller);
            AddInfo("Покупатель выбирается из списка ранее оформленных заказов (поиск по первым буквам) или вводится новый. " +
                "Сумма заказа рассчитывается по составу автоматически.");
        }

        private void BuildUser(Database db, DataRow details)
        {
            TextBox login = AddText("Login", "Логин *", DetailText(details, "Login", ""));
            TextRule(login, "Логин", true, 50, InputRules.LoginChar, "латинские буквы, цифры, «_», «.» и «-»", 3);
            AddRule(login, () => login.Text.Trim().Length > 0 && !InputRules.IsLatinLetter(login.Text.Trim()[0])
                ? "Логин должен начинаться с латинской буквы." : null);
            TextBox fullName = AddText("FullName", "ФИО *", DetailText(details, "FullName", ""));
            TextRule(fullName, "ФИО", true, 150, InputRules.PersonChar, "русские буквы, пробел, дефис и точка", 3);
            InputRules.AutoCapitalize(fullName);
            AddPhone("Phone", "Телефон", DetailText(details, "Phone", ""));
            AddLookup("Role", "Роль *", Choices(db, "SELECT Id, Name FROM roles ORDER BY Id"),
                DetailLong(details, "RoleId", 0), true, false);
            AddCheck("IsActive", "Учётная запись активна", DetailBool(details, "IsActive", true));
            TextBox password = AddText("Password", displayRow == null ? "Пароль *" : "Новый пароль (пусто — не менять)", "", true);
            password.MaxLength = 64;
            InputRules.Restrict(password, c => !char.IsWhiteSpace(c));
            hints.SetToolTip(password, "Не менее 6 символов, без пробелов.");
            AddRule(password, () =>
            {
                if (password.Text.Length == 0) return displayRow == null ? "Введите пароль." : null;
                return password.Text.Length < 6 ? "Пароль должен содержать не менее 6 символов." : null;
            });
            CheckBox show = AddCheck("ShowPassword", "Показать пароль", false);
            show.CheckedChanged += (s, e) => password.UseSystemPasswordChar = !show.Checked;
        }

        private void BuildSaleItem(Database db, DataRow details)
        {
            SaleTotals.RequireAccess(db, parentId, session);
            List<Choice> fabrics = new List<Choice>();
            Dictionary<long, decimal> prices = new Dictionary<long, decimal>();
            using (DataTable table = db.Query("SELECT Id, Name, Color, PricePerMeter, Quantity FROM fabrics ORDER BY Name"))
                foreach (DataRow row in table.Rows)
                {
                    long id = Convert.ToInt64(row["Id"]);
                    decimal stock = Convert.ToDecimal(row["Quantity"]);
                    fabrics.Add(new Choice
                    {
                        Id = id,
                        Name = Convert.ToString(row["Name"]) + " — " + Convert.ToString(row["Color"]) + " (остаток " + stock.ToString("N2") + " м)"
                    });
                    prices[id] = Convert.ToDecimal(row["PricePerMeter"]);
                    fabricStock[id] = stock;
                }

            originalFabric = DetailLong(details, "FabricId", 0);
            originalMeters = DetailDecimal(details, "Meters", 0m);
            ComboBox fabric = AddLookup("Fabric", "Ткань *", fabrics, originalFabric);
            stockInfo = new Label { AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
            AddRow("В наличии", stockInfo);
            long selectedFabric = ComboId("Fabric");
            decimal price = DetailDecimal(details, "PricePerMeter",
                selectedFabric != 0 && prices.ContainsKey(selectedFabric) ? prices[selectedFabric] : 0.01m);
            NumericUpDown meters = AddNumber("Meters", "Количество, м *", DetailDecimal(details, "Meters", 1m), 0.01m, 100000m, 2, 0.5m);
            NumericUpDown unitPrice = AddNumber("Price", "Цена за метр, руб. *", price, 0.01m, 10000000m, 2, 10m);
            AddRule(meters, StockError);
            fabric.SelectedIndexChanged += (s, e) => ShowError(meters);
            sumPreview = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 10, 0, 6) };
            AddRow("Сумма, руб.", sumPreview);

            fabric.SelectedIndexChanged += (s, e) =>
            {
                if (details == null)
                {
                    long id = ComboId("Fabric");
                    decimal value;
                    if (id != 0 && prices.TryGetValue(id, out value) && value >= unitPrice.Minimum) unitPrice.Value = value;
                }
                UpdateSum();
            };
            meters.ValueChanged += (s, e) => UpdateSum();
            unitPrice.ValueChanged += (s, e) => UpdateSum();
            UpdateSum();
            AddInfo("Цена подставляется из карточки ткани. Сумма позиции = количество × цена за метр. Нельзя продать больше, чем есть в наличии.");
        }

        /// <summary>Запрет продажи при недостаточном остатке ткани.</summary>
        private string StockError()
        {
            long fabric = ComboId("Fabric");
            decimal stock;
            if (fabric == 0 || !fabricStock.TryGetValue(fabric, out stock)) return null;
            decimal meters = NumberValue("Meters");
            // Уже оформленную позицию можно править, не увеличивая количество.
            if (displayRow != null && fabric == originalFabric && meters <= originalMeters) return null;
            return meters > stock ? "Недостаточно ткани: в наличии " + stock.ToString("N2") + " м, запрошено " + meters.ToString("N2") + " м." : null;
        }

        private void UpdateSum()
        {
            if (sumPreview == null) return;
            decimal sum = Math.Round(NumberValue("Meters") * NumberValue("Price"), 2);
            sumPreview.Text = sum.ToString("N2") + " руб.";
            decimal stock;
            long fabric = ComboId("Fabric");
            if (stockInfo == null) return;
            if (fabric != 0 && fabricStock.TryGetValue(fabric, out stock))
            {
                stockInfo.Text = stock.ToString("N2") + " м";
                stockInfo.ForeColor = stock == 0 ? Color.Firebrick : stock <= 10 ? Color.DarkGoldenrod : Color.SeaGreen;
            }
            else stockInfo.Text = "—";
        }

        private string TextValue(string key) { return editors[key].Text; }
        private decimal NumberValue(string key) { return ((NumericUpDown)editors[key]).Value; }
        private bool CheckValue(string key) { return ((CheckBox)editors[key]).Checked; }
        private string PhoneValue(string key) { return InputRules.PhoneValue((MaskedTextBox)editors[key]); }

        private long ComboId(string key)
        {
            ComboBox combo = (ComboBox)editors[key];
            return combo.SelectedValue == null ? 0 : Convert.ToInt64(combo.SelectedValue);
        }

        private void SaveRecord()
        {
            try
            {
                Save();
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception error)
            {
                Messages.Failure(this,
                    displayRow == null ? "Не удалось добавить запись в базу данных." : "Не удалось сохранить изменения в базе данных.",
                    error, displayRow == null ? "Ошибка добавления" : "Ошибка сохранения");
            }
        }

        internal void Save()
        {
            CheckFields();
            using (Database db = new Database())
            {
                db.BeginTransaction();
                try
                {
                    switch (listing)
                    {
                        case Listing.Fabrics: SaveFabric(db); break;
                        case Listing.Categories: SaveCategory(db); break;
                        case Listing.Suppliers: SaveSupplier(db); break;
                        case Listing.Sales: SaveSale(db); break;
                        case Listing.Users: SaveUser(db); break;
                        default: SaveSaleItem(db); break;
                    }
                    db.Commit();
                }
                catch
                {
                    db.Rollback();
                    throw;
                }
            }
        }

        private void SaveFabric(Database db)
        {
            string name = TextValue("Name").Trim();
            long supplier = ComboId("Supplier");
            object width = NumberValue("Width");
            object length = NumberValue("Length");
            object price = NumberValue("PricePerMeter");
            object quantity = NumberValue("Quantity");
            string color = TextValue("Color").Trim();

            long id = recordId;
            if (displayRow == null)
            {
                db.Execute("INSERT INTO fabrics(Name, Width, Length, PricePerMeter, Quantity, Color, Suppliers_idSuppliers, Image) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                    name, width, length, price, quantity, color, supplier, imageBytes);
                id = db.Scalar("SELECT LAST_INSERT_ID()");
            }
            else
            {
                db.Execute("UPDATE fabrics SET Name = ?, Width = ?, Length = ?, PricePerMeter = ?, Quantity = ?, Color = ?, Suppliers_idSuppliers = ? WHERE Id = ?",
                    name, width, length, price, quantity, color, supplier, id);
                if (imageChanged) db.Execute("UPDATE fabrics SET Image = ? WHERE Id = ?", imageBytes, id);
            }

            CommitPendingCategory();
            db.Execute("DELETE FROM categories WHERE fabrics_Id = ?", id);
            foreach (string category in SelectedCategories())
                db.Execute("INSERT INTO categories(Name, fabrics_Id) VALUES (?, ?)", category, id);
            SavedId = id;
        }

        private void SaveCategory(Database db)
        {
            string name = TextValue("Name").Trim();
            if (displayRow == null)
            {
                long fabric = ComboId("Fabric");
                if (db.Scalar("SELECT COUNT(*) FROM categories WHERE Name = ? AND fabrics_Id = ?", name, fabric) == 0)
                    db.Execute("INSERT INTO categories(Name, fabrics_Id) VALUES (?, ?)", name, fabric);
            }
            else if (name != recordName)
            {
                // Если у ткани уже есть категория с новым названием, старую запись не дублируем.
                db.Execute("DELETE c FROM categories c JOIN categories d " +
                    "ON d.fabrics_Id = c.fabrics_Id AND d.Name = ? WHERE c.Name = ?", name, recordName);
                db.Execute("UPDATE categories SET Name = ? WHERE Name = ?", name, recordName);
            }
        }

        private void SaveSupplier(Database db)
        {
            string name = TextValue("NameCompani").Trim();
            string phone = PhoneValue("Phone");
            string email = TextValue("Email").Trim();
            if (db.Scalar("SELECT COUNT(*) FROM Suppliers WHERE NameCompani = ? AND idSuppliers <> ?", name, recordId) > 0)
                throw new InputException("Поставщик «" + name + "» уже есть в базе данных.");
            if (displayRow == null)
            {
                db.Execute("INSERT INTO Suppliers(NameCompani, Phone, Email) VALUES (?, ?, ?)", name, phone, email);
                SavedId = db.Scalar("SELECT LAST_INSERT_ID()");
            }
            else
            {
                db.Execute("UPDATE Suppliers SET NameCompani = ?, Phone = ?, Email = ? WHERE idSuppliers = ?",
                    name, phone, email, recordId);
                SavedId = recordId;
            }
        }

        private void SaveSale(Database db)
        {
            string customer = TextValue("CustomerName").Trim();
            long userId = session.Role == "Продавец" ? session.Id : ComboId("User");
            DateTime date = ((DateTimePicker)editors["SaleDate"]).Value;
            string status = Convert.ToString(((ComboBox)editors["Status"]).SelectedItem);

            if (displayRow == null)
            {
                db.Execute("INSERT INTO sales(SaleDate, CustomerName, TotalAmount, Status, UserId) VALUES (?, ?, 0, ?, ?)",
                    date, customer, status, userId);
                SavedId = db.Scalar("SELECT LAST_INSERT_ID()");
            }
            else
            {
                SaleTotals.RequireAccess(db, recordId, session, true);
                db.Execute("UPDATE sales SET SaleDate = ?, CustomerName = ?, Status = ?, UserId = ? WHERE Id = ?",
                    date, customer, status, userId, recordId);
                SavedId = recordId;
            }
        }

        private void SaveUser(Database db)
        {
            string login = TextValue("Login").Trim();
            string fullName = TextValue("FullName").Trim();
            string phone = PhoneValue("Phone");
            long role = ComboId("Role");
            bool active = CheckValue("IsActive");
            if (displayRow != null && recordId == session.Id && !active)
                throw new InputException("Нельзя заблокировать текущую учётную запись.");
            if (db.Scalar("SELECT COUNT(*) FROM users WHERE Login = ? AND Id <> ?", login, recordId) > 0)
                throw new InputException("Логин «" + login + "» уже занят другим пользователем.");
            string password = TextValue("Password");

            if (displayRow == null)
            {
                byte[] salt = Passwords.Salt();
                db.Execute("INSERT INTO users(Login, FullName, Phone, PasswordHash, PasswordSalt, RoleId, IsActive) VALUES (?, ?, ?, ?, ?, ?, ?)",
                    login, fullName, phone, Passwords.Hash(password, salt), salt, role, active ? 1 : 0);
                SavedId = db.Scalar("SELECT LAST_INSERT_ID()");
            }
            else
            {
                db.Execute("UPDATE users SET Login = ?, FullName = ?, Phone = ?, RoleId = ?, IsActive = ? WHERE Id = ?",
                    login, fullName, phone, role, active ? 1 : 0, recordId);
                if (password.Length > 0)
                {
                    byte[] salt = Passwords.Salt();
                    db.Execute("UPDATE users SET PasswordHash = ?, PasswordSalt = ? WHERE Id = ?",
                        Passwords.Hash(password, salt), salt, recordId);
                }
                SavedId = recordId;
            }
        }

        private void SaveSaleItem(Database db)
        {
            SaleTotals.RequireAccess(db, parentId, session, true);
            long fabric = ComboId("Fabric");
            decimal meters = NumberValue("Meters");
            decimal price = NumberValue("Price");
            decimal sum = Math.Round(meters * price, 2);
            // Остаток перечитывается в транзакции: за время заполнения формы его могли изменить.
            using (DataTable stock = db.Query("SELECT Quantity FROM fabrics WHERE Id = ?", fabric))
            {
                if (stock.Rows.Count == 0) throw new InputException("Выбранная ткань удалена из базы данных. Обновите список.");
                fabricStock[fabric] = Convert.ToDecimal(stock.Rows[0][0]);
            }
            string stockError = StockError();
            if (stockError != null) throw new InputException(stockError);

            if (displayRow == null)
            {
                db.Execute("INSERT INTO saleitems(SaleId, FabricId, Meters, PricePerMeter, Sum) VALUES (?, ?, ?, ?, ?)",
                    parentId, fabric, meters, price, sum);
                SavedId = db.Scalar("SELECT LAST_INSERT_ID()");
            }
            else
            {
                db.Execute("UPDATE saleitems SET FabricId = ?, Meters = ?, PricePerMeter = ?, Sum = ? WHERE Id = ? AND SaleId = ?",
                    fabric, meters, price, sum, recordId, parentId);
                SavedId = recordId;
            }
            SaleTotals.Save(db, parentId);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (imagePreview != null) imagePreview.Image = null;
                if (previewImage != null) { previewImage.Dispose(); previewImage = null; }
                if (detailsTable != null) { detailsTable.Dispose(); detailsTable = null; }
                errorProvider.Dispose();
                hints.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
