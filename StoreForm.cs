using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MySql.Data.MySqlClient;

namespace concept_FabricaStore
{
    internal enum Listing { Fabrics, Categories, Suppliers, Sales, Users, SaleItems }

    internal sealed class StoreForm : Form
    {
        private readonly ToolTip privacyHint = new ToolTip();

        public StoreForm(Session session)
        {
            Text = "Магазин тканей — " + session.Role;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1250, 760);
            MinimumSize = new Size(950, 600);
            Font = new Font("Segoe UI", 10);
            BackColor = Color.WhiteSmoke;
            Panel header = new Panel { Dock = DockStyle.Top, Height = 65, BackColor = Color.Lavender };
            Label user = new Label { Text = session.FullName + " | " + session.Role, AutoSize = true, Location = new Point(18, 20), Font = new Font(Font, FontStyle.Bold) };
            Button logout = new Button { Text = "Выйти из аккаунта", Width = 185, Height = 31, BackColor = Color.PeachPuff };
            logout.Click += (s, e) => Close();
            CheckBox privacy = new CheckBox
            {
                Text = "Скрыть персональные данные",
                AutoSize = true,
                Checked = session.HidePersonalData,
                Margin = new Padding(0, 8, 20, 0)
            };
            privacyHint.SetToolTip(privacy,
                "Маскирует ФИО, телефоны, email и имена покупателей в таблицах.\n" +
                "Поиск, фильтры и сортировка продолжают работать с исходными данными.\n" +
                "Данные в базе не изменяются.");
            TabControl tabs = new TabControl { Dock = DockStyle.Fill };
            privacy.CheckedChanged += (s, e) =>
            {
                session.HidePersonalData = privacy.Checked;
                RefreshPrivacy(tabs);
            };
            FlowLayoutPanel headerActions = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 17, 12, 0)
            };
            headerActions.Controls.Add(logout);
            headerActions.Controls.Add(privacy);
            header.Controls.Add(user);
            header.Controls.Add(headerActions);
            AddTab(tabs, "Ткани", Listing.Fabrics, session);
            AddTab(tabs, "Категории", Listing.Categories, session);
            if (!session.IsGuest)
            {
                AddTab(tabs, "Поставщики", Listing.Suppliers, session);
                AddTab(tabs, "Заказы / продажи", Listing.Sales, session);
            }
            if (session.IsAdmin)
            {
                AddTab(tabs, "Пользователи", Listing.Users, session);
            }
            if (privacy.Checked) RefreshPrivacy(tabs);
            Controls.Add(tabs);
            Controls.Add(header);
        }

        /// <summary>Применяет режим сокрытия ко всем таблицам главного окна.</summary>
        private static void RefreshPrivacy(Control root)
        {
            foreach (Control control in root.Controls)
            {
                PagedListing listing = control as PagedListing;
                if (listing != null) listing.RefreshPrivacy();
                else if (control.HasChildren) RefreshPrivacy(control);
            }
        }

        internal void RefreshStock()
        {
            foreach (TabControl tabs in Controls.OfType<TabControl>())
                foreach (TabPage page in tabs.TabPages)
                    foreach (PagedListing listing in page.Controls.OfType<PagedListing>())
                        listing.ReloadStock();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) privacyHint.Dispose();
            base.Dispose(disposing);
        }

        private static void AddTab(TabControl tabs, string title, Listing listing, Session session)
        {
            TabPage page = new TabPage(title);
            page.Controls.Add(new PagedListing(listing, session) { Dock = DockStyle.Fill });
            tabs.TabPages.Add(page);
        }
    }

    internal sealed class PagedListing : UserControl
    {
        /// <summary>Элемент списка фильтра: подпись и значение для SQL-параметра.</summary>
        private sealed class FilterItem
        {
            public string Text { get; set; }
            public string Display { get; set; }
            public object Value { get; set; }
            public bool Personal { get; set; }
            public void UpdateDisplay(bool hidePersonalData)
            {
                Display = hidePersonalData && Personal ? Privacy.MaskName(Text) : Text;
            }
            public override string ToString() { return Display ?? Text; }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string lParam);
        private const int EM_SETCUEBANNER = 0x1501;

        private readonly Listing listing;
        private readonly Session session;
        private readonly long saleId;
        private readonly DataGridView grid = new DataGridView();
        private readonly TextBox search = new TextBox { Width = 240 };
        private readonly ComboBox filter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
        private readonly ComboBox extraFilter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
        private readonly CheckBox stockOnly = new CheckBox { Text = "Только в наличии", AutoSize = true, Margin = new Padding(8, 6, 3, 0) };
        private readonly DateTimePicker dateFrom = new DateTimePicker { Width = 140, Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy", ShowCheckBox = true, Checked = false };
        private readonly DateTimePicker dateTo = new DateTimePicker { Width = 140, Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy", ShowCheckBox = true, Checked = false };
        private readonly ComboBox sort = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 215 };
        private readonly ComboBox pageSize = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 60 };
        private readonly Label summary = new Label { AutoSize = true, Margin = new Padding(12, 8, 12, 0) };
        private readonly Label status = new Label { AutoSize = true, Margin = new Padding(24, 8, 0, 0) };
        private readonly Label orderTotals = new Label { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(12, 6, 0, 0), BackColor = Color.Lavender };
        private readonly Button printReceipt = new Button { Text = "Печать чека…", AutoSize = true, Enabled = false };
        private readonly Button previous = new Button { Text = "◀ Назад", AutoSize = true };
        private readonly Button next = new Button { Text = "Вперёд ▶", AutoSize = true };
        private readonly Button addButton = new Button { Text = "Добавить", AutoSize = true, BackColor = Color.Honeydew };
        private readonly Button editButton = new Button { Text = "Изменить", AutoSize = true, BackColor = Color.Lavender };
        private readonly Button deleteButton = new Button { Text = "Удалить", AutoSize = true, BackColor = Color.MistyRose };
        private readonly List<KeyValuePair<string, string>> sortOrders = new List<KeyValuePair<string, string>>();
        private readonly List<Button> rowButtons = new List<Button>();
        private readonly List<Image> images = new List<Image>();
        private DataTable currentTable;
        private int page;
        private int pages = 1;
        private long total;
        private bool ready;
        private bool loaded;
        private bool resetting;
        private bool lastLoadFailed;

        public PagedListing(Listing listing, Session session, long saleId = 0)
        {
            this.listing = listing;
            this.session = session;
            this.saleId = saleId;
            if (listing == Listing.Users && !session.IsAdmin)
                throw new UnauthorizedAccessException("Доступ только для администратора.");
            if (session.IsGuest && listing != Listing.Fabrics && listing != Listing.Categories)
                throw new UnauthorizedAccessException("Необходимо войти в аккаунт.");
            BackColor = Color.WhiteSmoke;

            // Первая строка: поиск, фильтры и сортировка — применяются сразу при изменении.
            FlowLayoutPanel filters = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 8, 8, 0), WrapContents = true };
            AddLabeled(filters, "Поиск:", search);
            switch (listing)
            {
                case Listing.Fabrics:
                    filter.Items.Add("Все категории");
                    AddLabeled(filters, "Категория:", filter);
                    extraFilter.Items.Add(new FilterItem { Text = "Все цвета" });
                    AddLabeled(filters, "Цвет:", extraFilter);
                    filters.Controls.Add(stockOnly);
                    break;
                case Listing.Categories:
                    filters.Controls.Add(stockOnly);
                    break;
                case Listing.Suppliers:
                    filter.Items.AddRange(new object[] { "Все поставщики", "С тканями", "Без тканей" });
                    AddLabeled(filters, "Показать:", filter);
                    break;
                case Listing.Sales:
                    filter.Items.AddRange(new object[] { "Все", "Новый", "Завершён", "Отменён" });
                    AddLabeled(filters, "Статус:", filter);
                    if (session.Role != "Продавец")
                    {
                        extraFilter.Items.Add(new FilterItem { Text = "Все сотрудники" });
                        AddLabeled(filters, "Сотрудник:", extraFilter);
                    }
                    // Галочка включает границу периода, дата выбирается в выпадающем календаре.
                    dateFrom.MaxDate = dateTo.MaxDate = DateTime.Today;
                    dateFrom.Checked = dateTo.Checked = false;
                    AddLabeled(filters, "Период с:", dateFrom);
                    AddLabeled(filters, "по:", dateTo);
                    break;
                case Listing.Users:
                    filter.Items.AddRange(new object[] { "Все", "Активные", "Заблокированные" });
                    AddLabeled(filters, "Статус:", filter);
                    extraFilter.Items.Add(new FilterItem { Text = "Все роли" });
                    AddLabeled(filters, "Роль:", extraFilter);
                    break;
            }
            if (filter.Items.Count > 0) filter.SelectedIndex = 0;
            if (extraFilter.Items.Count > 0) extraFilter.SelectedIndex = 0;
            AddSortOrders();
            foreach (KeyValuePair<string, string> order in sortOrders) sort.Items.Add(order.Key);
            sort.SelectedIndex = 0;
            AddLabeled(filters, "Сортировка:", sort);
            Button reset = new Button { Text = "Сбросить", AutoSize = true };
            reset.Click += (s, e) => ResetFilters();
            filters.Controls.Add(reset);

            // Вторая строка: действия с записями.
            FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 4, 8, 4), WrapContents = true };
            if (AccessRules.CanWrite(listing, session))
            {
                addButton.Click += (s, e) => AddRecord();
                editButton.Click += (s, e) => EditRecord();
                deleteButton.Click += (s, e) => DeleteRecord();
                actions.Controls.Add(addButton);
                actions.Controls.Add(editButton);
                actions.Controls.Add(deleteButton);
                rowButtons.Add(editButton);
                rowButtons.Add(deleteButton);
                grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0 && listing != Listing.Sales) EditRecord(); };
            }
            Button refresh = new Button { Text = "Обновить", AutoSize = true };
            refresh.Click += (s, e) => Reload(true);
            actions.Controls.Add(refresh);
            if (listing == Listing.Sales)
            {
                Button details = new Button { Text = "Состав заказа", AutoSize = true };
                details.Click += (s, e) => ShowItems();
                actions.Controls.Add(details);
                rowButtons.Add(details);
                grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) ShowItems(); };
            }
            if (listing == Listing.SaleItems)
            {
                printReceipt.Click += (s, e) => PrintOrder();
                actions.Controls.Add(printReceipt);
            }
            if (listing == Listing.Suppliers && AccessRules.CanWrite(listing, session))
            {
                Button receipts = new Button { Text = "Приходные накладные", AutoSize = true };
                receipts.Click += (s, e) => ShowStockReceipts();
                actions.Controls.Add(receipts);
            }
            if (listing == Listing.Fabrics && (session.IsAdmin || session.Role == "Товаровед"))
            {
                Button photo = new Button { Text = "Загрузить изображение", AutoSize = true };
                photo.Click += (s, e) => ChangeImage();
                actions.Controls.Add(photo);
                rowButtons.Add(photo);
            }
            if (listing == Listing.Users && session.IsAdmin)
            {
                Button active = new Button { Text = "Блокировать / разблокировать", AutoSize = true };
                active.Click += (s, e) => ToggleUser();
                actions.Controls.Add(active);
                rowButtons.Add(active);
            }

            FlowLayoutPanel pager = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(8) };
            pager.Controls.Add(previous);
            pager.Controls.Add(summary);
            pager.Controls.Add(next);
            pager.Controls.Add(new Label { Text = "На странице:", AutoSize = true, Margin = new Padding(20, 8, 0, 0) });
            pageSize.Items.AddRange(new object[] { 5, 10, 20 });
            pageSize.SelectedIndex = 0;
            pager.Controls.Add(pageSize);
            pager.Controls.Add(status);
            Label legend = new Label { Dock = DockStyle.Bottom, Height = 32, Padding = new Padding(12, 5, 0, 0), Text = Legend() };
            grid.Dock = DockStyle.Fill;
            grid.ReadOnly = true;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.RowHeadersVisible = false;
            grid.BackgroundColor = Color.White;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.Lavender;
            grid.ColumnHeadersDefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
            grid.DefaultCellStyle.SelectionBackColor = Color.SlateBlue;
            grid.DefaultCellStyle.SelectionForeColor = Color.White;
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.CellFormatting += (s, e) => FormatCell(e);
            grid.DataBindingComplete += (s, e) => FormatRows();
            grid.SelectionChanged += (s, e) => UpdateRowButtons();
            Controls.Add(grid);
            Controls.Add(listing == Listing.SaleItems ? orderTotals : legend);
            Controls.Add(pager);
            Controls.Add(actions);
            Controls.Add(filters);
            UpdateRowButtons();

            search.TextChanged += (s, e) => ResetPage();
            filter.SelectedIndexChanged += (s, e) => ResetPage();
            extraFilter.SelectedIndexChanged += (s, e) => ResetPage();
            stockOnly.CheckedChanged += (s, e) => ResetPage();
            dateFrom.ValueChanged += (s, e) => { LimitPeriod(); ResetPage(); };
            dateTo.ValueChanged += (s, e) => ResetPage();
            sort.SelectedIndexChanged += (s, e) => ResetPage();
            pageSize.SelectedIndexChanged += (s, e) => ResetPage();
            previous.Click += (s, e) => { if (page > 0) { page--; Reload(); } };
            next.Click += (s, e) => { if (page + 1 < pages) { page++; Reload(); } };
            search.HandleCreated += (s, e) => SendMessage(search.Handle, EM_SETCUEBANNER, (IntPtr)1, SearchHint());
            Load += (s, e) =>
            {
                if (loaded) return;
                loaded = true;
                LoadFilterLists();
                ready = true;
                Reload();
            };
        }

        /// <summary>Подпись и поле в одной группе, чтобы при переносе строки они не разрывались.</summary>
        private static void AddLabeled(FlowLayoutPanel panel, string caption, Control control)
        {
            FlowLayoutPanel group = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            group.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(8, 7, 3, 0) });
            control.Margin = new Padding(0, 3, 6, 3);
            group.Controls.Add(control);
            panel.Controls.Add(group);
        }

        /// <summary>Маскирует персональные значения при отрисовке, не изменяя данные таблицы.</summary>
        private void FormatCell(DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.Value is Image) return;
            string text = Convert.ToString(e.Value);
            if (session.HidePersonalData)
            {
                string masked = Privacy.Mask(grid.Columns[e.ColumnIndex].Name, text);
                if (masked != text)
                {
                    e.Value = masked;
                    e.FormattingApplied = true;
                    text = masked;
                }
            }
            grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText = text;
        }

        /// <summary>Перерисовывает таблицу и подписи фильтров после переключения режима сокрытия.</summary>
        internal void RefreshPrivacy()
        {
            foreach (object item in extraFilter.Items)
            {
                FilterItem filterItem = item as FilterItem;
                if (filterItem != null) filterItem.UpdateDisplay(session.HidePersonalData);
            }
            if (extraFilter.Items.Count > 0) extraFilter.Refresh();
            grid.Refresh();
        }

        private string SearchHint()
        {
            switch (listing)
            {
                case Listing.Fabrics: return "название, цвет или поставщик";
                case Listing.Categories: return "название категории";
                case Listing.Suppliers: return "компания, телефон или email";
                case Listing.Sales: return "покупатель или номер заказа";
                case Listing.Users: return "ФИО, логин или цифры телефона";
                default: return "название или цвет ткани";
            }
        }

        private void AddSortOrders()
        {
            switch (listing)
            {
                case Listing.Fabrics:
                    AddSort("По номеру", "f.Id ASC");
                    AddSort("Цена: по возрастанию", "f.PricePerMeter ASC, f.Id ASC");
                    AddSort("Цена: по убыванию", "f.PricePerMeter DESC, f.Id ASC");
                    AddSort("Название: А–Я", "f.Name ASC, f.Id ASC");
                    AddSort("Остаток: по убыванию", "f.Quantity DESC, f.Id ASC");
                    break;
                case Listing.Categories:
                    AddSort("Название: А–Я", "Name ASC");
                    AddSort("Название: Я–А", "Name DESC");
                    AddSort("Количество тканей: по убыванию", "FabricCount DESC, Name ASC");
                    AddSort("Остаток: по убыванию", "Stock DESC, Name ASC");
                    break;
                case Listing.Suppliers:
                    AddSort("По номеру", "idSuppliers ASC");
                    AddSort("Компания: А–Я", "NameCompani ASC, idSuppliers ASC");
                    AddSort("Компания: Я–А", "NameCompani DESC, idSuppliers ASC");
                    AddSort("Количество тканей: по убыванию", "FabricCount DESC, idSuppliers ASC");
                    break;
                case Listing.Sales:
                    AddSort("По номеру", "s.Id ASC");
                    AddSort("Сначала новые", "s.SaleDate DESC, s.Id DESC");
                    AddSort("Сумма: по убыванию", "s.TotalAmount DESC, s.Id ASC");
                    AddSort("Сначала старые", "s.SaleDate ASC, s.Id ASC");
                    AddSort("Сумма: по возрастанию", "s.TotalAmount ASC, s.Id ASC");
                    break;
                case Listing.Users:
                    AddSort("По номеру", "u.Id ASC");
                    AddSort("ФИО: А–Я", "u.FullName ASC, u.Id ASC");
                    AddSort("Логин: А–Я", "u.Login ASC");
                    AddSort("Роль", "r.Name ASC, u.FullName ASC");
                    break;
                default:
                    AddSort("По номеру", "i.Id ASC");
                    AddSort("Сумма: по убыванию", "i.Sum DESC, i.Id ASC");
                    AddSort("Метры: по убыванию", "i.Meters DESC, i.Id ASC");
                    AddSort("Ткань: А–Я", "f.Name ASC, i.Id ASC");
                    break;
            }
        }

        private void AddSort(string caption, string order) { sortOrders.Add(new KeyValuePair<string, string>(caption, order)); }

        /// <summary>Заполняет списки фильтров значениями из таблиц БД.</summary>
        private void LoadFilterLists()
        {
            try
            {
                using (Database db = new Database())
                {
                    if (listing == Listing.Fabrics)
                    {
                        using (DataTable table = db.Query("SELECT DISTINCT Name FROM categories ORDER BY Name"))
                            foreach (DataRow row in table.Rows) filter.Items.Add(Convert.ToString(row[0]));
                        using (DataTable table = db.Query("SELECT DISTINCT Color FROM fabrics ORDER BY Color"))
                            foreach (DataRow row in table.Rows) extraFilter.Items.Add(new FilterItem { Text = Convert.ToString(row[0]), Value = row[0] });
                    }
                    if (listing == Listing.Sales && session.Role != "Продавец")
                        using (DataTable table = db.Query("SELECT Id, FullName FROM users ORDER BY FullName"))
                            foreach (DataRow row in table.Rows)
                            {
                                string fullName = Convert.ToString(row[1]);
                                extraFilter.Items.Add(new FilterItem
                                {
                                    Text = fullName,
                                    Display = session.HidePersonalData ? Privacy.MaskName(fullName) : fullName,
                                    Value = row[0],
                                    Personal = true
                                });
                            }
                    if (listing == Listing.Users)
                        using (DataTable table = db.Query("SELECT Id, Name FROM roles ORDER BY Name"))
                            foreach (DataRow row in table.Rows) extraFilter.Items.Add(new FilterItem { Text = Convert.ToString(row[1]), Value = row[0] });
                }
            }
            catch (Exception error)
            {
                ErrorLog.Write(error);
                SetStatus("Не удалось прочитать списки фильтров из БД: " + DataErrors.Describe(error), false);
            }
        }

        private string Legend()
        {
            switch (listing)
            {
                case Listing.Fabrics: return "Красный — нет в наличии; жёлтый — остаток до 10 м; зелёный — в наличии. Цены в рублях, размеры в метрах.";
                case Listing.Sales: return "Жёлтый — новый заказ; зелёный — завершён; серый — отменён. Двойной щелчок открывает состав.";
                case Listing.Users: return "Зелёный — активная учётная запись; красный — заблокированная. Поиск по телефону — по первым цифрам номера.";
                case Listing.Categories: return "Красный — категория без доступного остатка; жёлтый — суммарный остаток до 10 м; зелёный — в наличии.";
                case Listing.Suppliers: return "Жёлтый — не заполнен телефон или email поставщика.";
                default: return "Поиск, фильтры и сортировка применяются сразу при изменении.";
            }
        }

        private void ResetPage() { if (ready && !resetting) { page = 0; Reload(); } }

        /// <summary>Дата «по» не может быть раньше даты «с».</summary>
        private void LimitPeriod()
        {
            dateTo.MinDate = dateFrom.Checked ? dateFrom.Value.Date : DateTimePicker.MinimumDateTime;
        }

        private void ResetFilters()
        {
            resetting = true;
            try
            {
                search.Text = "";
                if (filter.Items.Count > 0) filter.SelectedIndex = 0;
                if (extraFilter.Items.Count > 0) extraFilter.SelectedIndex = 0;
                stockOnly.Checked = false;
                dateFrom.Checked = dateTo.Checked = false;
                LimitPeriod();
                sort.SelectedIndex = 0;
            }
            finally { resetting = false; }
            ResetPage();
        }

        private object ExtraValue()
        {
            FilterItem item = extraFilter.SelectedItem as FilterItem;
            return extraFilter.SelectedIndex > 0 && item != null ? item.Value : null;
        }

        private void BuildQuery(out string select, out string from, out string where, out string order, out object[] values)
        {
            List<object> args = new List<object>();
            string text = search.Text.Trim();
            string term = "%" + text.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";
            order = sortOrders[Math.Max(0, sort.SelectedIndex)].Value;
            where = "1 = 1";
            switch (listing)
            {
                case Listing.Fabrics:
                    select = "f.Id, f.Image, f.Name AS Название, COALESCE(c.Categories, 'Без категории') AS Категория, f.Width AS Ширина, f.Length AS Длина, f.PricePerMeter AS `Цена за метр`, f.Quantity AS Остаток, f.Color AS Цвет, s.NameCompani AS Поставщик";
                    from = "fabrics f JOIN Suppliers s ON s.idSuppliers = f.Suppliers_idSuppliers " +
                        "LEFT JOIN (SELECT fabrics_Id, GROUP_CONCAT(Name ORDER BY Name SEPARATOR ', ') AS Categories FROM categories GROUP BY fabrics_Id) c ON c.fabrics_Id = f.Id";
                    where = "(f.Name LIKE ? ESCAPE '!' OR f.Color LIKE ? ESCAPE '!' OR s.NameCompani LIKE ? ESCAPE '!')";
                    args.AddRange(new object[] { term, term, term });
                    if (filter.SelectedIndex > 0)
                    {
                        where += " AND EXISTS (SELECT 1 FROM categories cf WHERE cf.fabrics_Id = f.Id AND cf.Name = ?)";
                        args.Add(filter.SelectedItem);
                    }
                    if (ExtraValue() != null) { where += " AND f.Color = ?"; args.Add(ExtraValue()); }
                    if (stockOnly.Checked) where += " AND f.Quantity > 0";
                    break;
                case Listing.Categories:
                    select = "Name AS Категория, FabricCount AS `Количество тканей`, Stock AS `Остаток, м`";
                    from = "(SELECT c.Name, COUNT(*) AS FabricCount, ROUND(SUM(f.Quantity), 2) AS Stock FROM categories c JOIN fabrics f ON f.Id = c.fabrics_Id GROUP BY c.Name) AS category_summary";
                    where = "Name LIKE ? ESCAPE '!'"; args.Add(term);
                    if (stockOnly.Checked) where += " AND Stock > 0";
                    break;
                case Listing.Suppliers:
                    select = "idSuppliers AS Id, NameCompani AS Компания, Phone AS Телефон, Email, FabricCount AS Тканей";
                    from = "(SELECT p.*, (SELECT COUNT(*) FROM fabrics f WHERE f.Suppliers_idSuppliers = p.idSuppliers) AS FabricCount FROM Suppliers p) AS supplier_summary";
                    where = "(NameCompani LIKE ? ESCAPE '!' OR Phone LIKE ? ESCAPE '!' OR Email LIKE ? ESCAPE '!')";
                    args.AddRange(new object[] { term, term, term });
                    string phoneDigits = InputRules.Digits(text);
                    if (phoneDigits.Length > 0 && phoneDigits.Length == text.Count(c => !" +()-".Contains(c)))
                    {
                        where = "(" + where + " OR REGEXP_REPLACE(Phone, '[^0-9]', '') LIKE ?)";
                        args.Add("%" + phoneDigits + "%");
                    }
                    if (filter.SelectedIndex == 1) where += " AND FabricCount > 0";
                    if (filter.SelectedIndex == 2) where += " AND FabricCount = 0";
                    break;
                case Listing.Sales:
                    select = "s.Id, s.SaleDate AS Дата, s.CustomerName AS Покупатель, s.TotalAmount AS `Сумма, руб.`, s.Status AS Статус, u.FullName AS Сотрудник";
                    from = "sales s JOIN users u ON u.Id = s.UserId";
                    where = "(s.CustomerName LIKE ? ESCAPE '!' OR CAST(s.Id AS CHAR) LIKE ? ESCAPE '!')";
                    args.Add(term); args.Add(term);
                    if (session.Role == "Продавец") { where += " AND s.UserId = ?"; args.Add(session.Id); }
                    if (filter.SelectedIndex > 0) { where += " AND s.Status = ?"; args.Add(filter.SelectedItem); }
                    if (ExtraValue() != null) { where += " AND s.UserId = ?"; args.Add(ExtraValue()); }
                    if (dateFrom.Checked) { where += " AND s.SaleDate >= ?"; args.Add(dateFrom.Value.Date); }
                    if (dateTo.Checked) { where += " AND s.SaleDate < ?"; args.Add(dateTo.Value.Date.AddDays(1)); }
                    break;
                case Listing.Users:
                    select = "u.Id, u.Login AS Логин, u.FullName AS ФИО, u.Phone AS Телефон, r.Name AS Роль, CASE u.IsActive WHEN 1 THEN 'Активен' ELSE 'Заблокирован' END AS Статус";
                    from = "users u JOIN roles r ON r.Id = u.RoleId";
                    where = "(u.Login LIKE ? ESCAPE '!' OR u.FullName LIKE ? ESCAPE '!')";
                    args.Add(term); args.Add(term);
                    // По ТЗ: поиск по первым цифрам телефона (с кодом страны +7 или без него).
                    string digits = InputRules.Digits(text);
                    if (digits.Length > 0 && digits.Length == text.Count(c => !" +()-".Contains(c)))
                    {
                        where = "(" + where + " OR REGEXP_REPLACE(u.Phone, '[^0-9]', '') LIKE ? OR SUBSTRING(REGEXP_REPLACE(u.Phone, '[^0-9]', ''), 2) LIKE ?)";
                        args.Add(digits + "%"); args.Add(digits + "%");
                    }
                    if (filter.SelectedIndex > 0) { where += " AND u.IsActive = ?"; args.Add(filter.SelectedIndex == 1 ? 1 : 0); }
                    if (ExtraValue() != null) { where += " AND u.RoleId = ?"; args.Add(ExtraValue()); }
                    break;
                default:
                    select = "i.Id, f.Image, f.Name AS Ткань, f.Color AS Цвет, i.Meters AS Метры, i.PricePerMeter AS `Цена за метр`, i.Sum AS `Сумма, руб.`";
                    from = "saleitems i JOIN fabrics f ON f.Id = i.FabricId JOIN sales s ON s.Id = i.SaleId";
                    where = "i.SaleId = ? AND (f.Name LIKE ? ESCAPE '!' OR f.Color LIKE ? ESCAPE '!')";
                    args.Add(saleId); args.Add(term); args.Add(term);
                    if (session.Role == "Продавец") { where += " AND s.UserId = ?"; args.Add(session.Id); }
                    break;
            }
            values = args.ToArray();
        }

        private void Reload() { Reload(false); }

        internal void ReloadStock()
        {
            if (listing == Listing.Fabrics || listing == Listing.Categories) Reload();
        }

        /// <summary>Читает текущую страницу из БД. manual = true — явное обновление, с сообщением об успехе.</summary>
        private void Reload(bool manual)
        {
            if (!ready) return;
            UseWaitCursor = true;
            try
            {
                string select, from, where, order;
                object[] args;
                BuildQuery(out select, out from, out where, out order, out args);
                using (Database db = new Database())
                {
                    if (listing == Listing.SaleItems)
                    {
                        db.BeginTransaction();
                        using (DataTable orderData = SaleTotals.ReadOrder(db, saleId, session))
                        {
                            DataRow header = orderData.Rows[0];
                            SaleTotals totals = SaleTotals.FromOrder(header);
                            orderTotals.Text = $"Весь заказ: {totals.Meters:N2} м    |    Сумма до скидки: {totals.Subtotal:N2} руб.\n" +
                                $"Скидка {totals.DiscountPercent}%: {totals.DiscountAmount:N2} руб.    |    Итого к оплате: {totals.AmountDue:N2} руб.";
                            printReceipt.Enabled = Convert.ToInt64(header["ItemCount"]) > 0;
                        }
                    }
                    long count = db.Scalar("SELECT COUNT(*) FROM " + from + " WHERE " + where, args);
                    int size = Convert.ToInt32(pageSize.SelectedItem);
                    pages = (int)Math.Max(1, (count + size - 1) / size);
                    page = Math.Min(page, pages - 1);
                    var parameters = args.Concat(new object[] { size, page * size }).ToArray();
                    DataTable table = db.Query("SELECT " + select + " FROM " + from + " WHERE " + where + " ORDER BY " + order + " LIMIT ? OFFSET ?", parameters);
                    if (listing == Listing.SaleItems) db.Commit();
                    ClearData();
                    if (table.Columns.Contains("Image"))
                    {
                        table.Columns.Add("Изображение", typeof(Image));
                        foreach (DataRow row in table.Rows)
                        {
                            Image image;
                            if (row["Image"] is byte[])
                            {
                                try
                                {
                                    using (MemoryStream stream = new MemoryStream((byte[])row["Image"]))
                                    using (Image source = Image.FromStream(stream)) image = new Bitmap(source);
                                }
                                catch (ArgumentException) { image = Placeholder(); }
                            }
                            else image = Placeholder();
                            images.Add(image);
                            row["Изображение"] = image;
                        }
                        table.Columns.Remove("Image");
                        table.Columns["Изображение"].SetOrdinal(0);
                    }
                    currentTable = table;
                    grid.DataSource = table;
                    foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
                    if (grid.Columns.Contains("Изображение"))
                    {
                        DataGridViewImageColumn column = (DataGridViewImageColumn)grid.Columns["Изображение"];
                        column.ImageLayout = DataGridViewImageCellLayout.Zoom;
                        column.FillWeight = 65;
                    }
                    if (grid.Columns.Contains("Id")) grid.Columns["Id"].FillWeight = 35;
                    if (grid.Columns.Contains("Дата")) grid.Columns["Дата"].DefaultCellStyle.Format = "dd.MM.yyyy HH:mm";
                    grid.RowTemplate.Height = images.Count > 0 ? 85 : 38;
                    foreach (DataGridViewRow row in grid.Rows) row.Height = grid.RowTemplate.Height;
                    total = count;
                    summary.Text = string.Format("Страница {0} из {1} | Записей: {2}", page + 1, pages, count);
                    previous.Enabled = page > 0;
                    next.Enabled = page + 1 < pages;
                    FormatRows();
                    UpdateRowButtons();
                    SetStatus(count == 0
                        ? "Данные прочитаны из БД: по заданным условиям ничего не найдено."
                        : "Данные прочитаны из БД в " + DateTime.Now.ToString("HH:mm:ss") + ".", true);
                    lastLoadFailed = false;
                }
                if (manual)
                    Messages.Success(FindForm(), "Данные успешно прочитаны из базы данных.\nНайдено записей: " + total + ".", "Обновление данных");
            }
            catch (Exception error)
            {
                ErrorLog.Write(error);
                ClearData();
                if (listing == Listing.SaleItems)
                {
                    orderTotals.Text = "";
                    printReceipt.Enabled = false;
                }
                previous.Enabled = next.Enabled = false;
                summary.Text = "Ошибка загрузки";
                UpdateRowButtons();
                SetStatus("Ошибка чтения из БД: " + DataErrors.Describe(error), false);
                // Сообщение не повторяется при каждом нажатии клавиши в поле поиска.
                if (manual || !lastLoadFailed)
                    Messages.Error(FindForm(), "Не удалось прочитать данные из базы данных.\n\n" + DataErrors.Describe(error), "Ошибка чтения данных");
                lastLoadFailed = true;
            }
            finally { UseWaitCursor = false; }
        }

        private void SetStatus(string text, bool success)
        {
            status.Text = (success ? "✔ " : "✖ ") + text;
            status.ForeColor = success ? Color.SeaGreen : Color.Firebrick;
        }

        private void UpdateRowButtons()
        {
            bool selected = grid.CurrentRow != null;
            foreach (Button button in rowButtons) button.Enabled = selected;
        }

        private static Image Placeholder()
        {
            Bitmap image = new Bitmap(160, 100);
            using (Graphics graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.Gainsboro);
                graphics.DrawString("Нет изображения", SystemFonts.DefaultFont, Brushes.DimGray, 18, 42);
            }
            return image;
        }

        private void FormatRows()
        {
            foreach (DataGridViewRow row in grid.Rows)
            {
                Color color = Color.White;
                if (listing == Listing.Fabrics || listing == Listing.Categories)
                {
                    string name = listing == Listing.Fabrics ? "Остаток" : "Остаток, м";
                    decimal stock = Convert.ToDecimal(row.Cells[name].Value);
                    color = stock == 0 ? Color.MistyRose : stock <= 10 ? Color.LemonChiffon : Color.Honeydew;
                }
                else if (listing == Listing.Sales || listing == Listing.Users)
                {
                    string state = Convert.ToString(row.Cells["Статус"].Value);
                    color = state == "Новый" ? Color.LemonChiffon : state == "Отменён" ? Color.Gainsboro : state == "Заблокирован" ? Color.MistyRose : Color.Honeydew;
                }
                else if (listing == Listing.Suppliers &&
                    (string.IsNullOrWhiteSpace(Convert.ToString(row.Cells["Телефон"].Value)) || string.IsNullOrWhiteSpace(Convert.ToString(row.Cells["Email"].Value)))) color = Color.LemonChiffon;
                row.DefaultCellStyle.BackColor = color;
            }
            foreach (DataGridViewColumn column in grid.Columns)
                if (column.Name.Contains("Цена") || column.Name.Contains("Сумма") || column.Name == "Ширина" || column.Name == "Длина" || column.Name.Contains("Остаток") || column.Name == "Метры")
                    column.DefaultCellStyle.Format = "N2";
        }

        private long SelectedId()
        {
            if (grid.CurrentRow == null) { Messages.Warning(FindForm(), "Выберите запись в таблице.", "Нет выбранной записи"); return 0; }
            return Convert.ToInt64(grid.CurrentRow.Cells["Id"].Value);
        }

        private void ShowItems()
        {
            long id = SelectedId();
            if (id != 0) ShowItems(id);
        }

        private void ShowItems(long id)
        {
            using (Form form = new Form { Text = "Состав заказа №" + id, Size = new Size(1050, 620), MinimumSize = new Size(850, 500), StartPosition = FormStartPosition.CenterParent, Font = Font })
            {
                form.Controls.Add(new PagedListing(Listing.SaleItems, session, id) { Dock = DockStyle.Fill });
                form.ShowDialog(FindForm());
            }
            if (listing == Listing.Sales) Reload();
        }

        private void PrintOrder()
        {
            try { PrintDocuments.SaleReceipt(saleId, session).ShowPreview(FindForm()); }
            catch (Exception error) { Messages.Failure(FindForm(), "Не удалось открыть чек для печати.", error, "Товарный чек"); }
        }

        private void ShowStockReceipts()
        {
            long supplier = grid.CurrentRow == null ? 0 : SelectedId();
            try
            {
                using (StockReceiptsForm form = new StockReceiptsForm(session, supplier))
                {
                    form.ShowDialog(FindForm());
                    StoreForm store = FindForm() as StoreForm;
                    if (form.StockChanged && store != null) store.RefreshStock();
                }
            }
            catch (Exception error)
            {
                Messages.Failure(FindForm(), "Не удалось открыть приходные накладные.", error, "Приходные накладные");
            }
        }

        private void AddRecord()
        {
            if (!AccessRules.CanWrite(listing, session)) return;
            long created;
            try
            {
                using (RecordForm form = new RecordForm(listing, session, null, saleId))
                {
                    if (form.ShowDialog(FindForm()) != DialogResult.OK) return;
                    created = form.SavedId;
                }
            }
            catch (Exception error)
            {
                Messages.Failure(FindForm(), "Не удалось открыть форму добавления: ошибка чтения данных из БД.", error, "Ошибка добавления");
                return;
            }
            page = int.MaxValue;
            Reload();
            if (listing == Listing.Sales && created > 0)
            {
                DialogResult answer = MessageBox.Show(FindForm(),
                    "Заказ №" + created + " успешно добавлен в базу данных.\nПерейти к составу заказа?",
                    "Заказ добавлен", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (answer == DialogResult.Yes) ShowItems(created);
            }
            else Messages.Success(FindForm(), RecordTitle() + " успешно добавлен(а) в базу данных.", "Добавление");
        }

        private void EditRecord()
        {
            if (!AccessRules.CanWrite(listing, session)) return;
            DataRow row = CurrentRow();
            if (row == null)
            {
                Messages.Warning(FindForm(), "Выберите запись в таблице.", "Редактирование");
                return;
            }
            try
            {
                using (RecordForm form = new RecordForm(listing, session, row, saleId))
                    if (form.ShowDialog(FindForm()) != DialogResult.OK) return;
            }
            catch (Exception error)
            {
                Messages.Failure(FindForm(), "Не удалось открыть форму редактирования: ошибка чтения данных из БД.", error, "Ошибка редактирования");
                return;
            }
            Reload();
            Messages.Success(FindForm(), "Изменения успешно сохранены в базе данных.", "Редактирование");
        }

        private string RecordTitle()
        {
            switch (listing)
            {
                case Listing.Fabrics: return "Ткань";
                case Listing.Categories: return "Категория";
                case Listing.Suppliers: return "Поставщик";
                case Listing.Sales: return "Заказ";
                case Listing.Users: return "Пользователь";
                default: return "Позиция заказа";
            }
        }

        private void DeleteRecord()
        {
            if (!AccessRules.CanWrite(listing, session)) return;
            if (listing == Listing.Categories) { DeleteCategory(); return; }
            long id = SelectedId();
            if (id == 0) return;
            if (listing == Listing.Users && id == session.Id)
            {
                Messages.Warning(FindForm(), "Нельзя удалить учётную запись, под которой выполнен вход.", "Удаление");
                return;
            }
            if (!Messages.Confirm(FindForm(), DeleteDescription(id) + "\n\nДействие нельзя отменить.", "Подтверждение удаления")) return;
            try { DeleteConfirmed(id); }
            catch (Exception error)
            {
                ShowDeleteError(error);
                return;
            }
            Messages.Success(FindForm(), "Запись успешно удалена из базы данных.", "Удаление");
        }

        internal void DeleteConfirmed(long id)
        {
            if (!AccessRules.CanWrite(listing, session))
                throw new UnauthorizedAccessException("Недостаточно прав для удаления данных.");
            using (Database db = new Database())
            {
                db.BeginTransaction();
                try
                {
                    DeleteRecord(db, id);
                    db.Commit();
                }
                catch
                {
                    db.Rollback();
                    throw;
                }
            }
            Reload();
        }

        private void DeleteCategory()
        {
            if (grid.CurrentRow == null)
            {
                Messages.Warning(FindForm(), "Выберите запись в таблице.", "Удаление");
                return;
            }
            string name = Convert.ToString(grid.CurrentRow.Cells["Категория"].Value);
            if (string.IsNullOrEmpty(name)) return;
            if (!Messages.Confirm(FindForm(),
                "Удалить категорию «" + name + "»?\nУ тканей останутся другие категории, если они назначены.\n\nДействие нельзя отменить.",
                "Подтверждение удаления")) return;
            try { DeleteCategoryConfirmed(name); }
            catch (Exception error)
            {
                Messages.Failure(FindForm(), "Не удалось удалить категорию.", error, "Ошибка удаления");
                return;
            }
            Messages.Success(FindForm(), "Категория «" + name + "» успешно удалена.", "Удаление");
        }

        internal void DeleteCategoryConfirmed(string name)
        {
            if (!AccessRules.CanWrite(Listing.Categories, session))
                throw new UnauthorizedAccessException("Недостаточно прав для удаления данных.");
            using (Database db = new Database()) db.Execute("DELETE FROM categories WHERE Name = ?", name);
            Reload();
        }

        private void DeleteRecord(Database db, long id)
        {
            switch (listing)
            {
                case Listing.Fabrics:
                    db.Execute("DELETE FROM fabrics WHERE Id = ?", id);
                    break;
                case Listing.Suppliers:
                    db.Execute("DELETE FROM Suppliers WHERE idSuppliers = ?", id);
                    break;
                case Listing.Sales:
                    if (session.Role == "Продавец" &&
                        db.Scalar("SELECT COUNT(*) FROM sales WHERE Id = ? AND UserId = ?", id, session.Id) == 0)
                        throw new InvalidOperationException("Можно удалять только свои заказы.");
                    db.Execute("DELETE FROM sales WHERE Id = ?", id);
                    break;
                case Listing.Users:
                    if (id == session.Id) throw new InvalidOperationException("Нельзя удалить текущую учётную запись.");
                    db.Execute("DELETE FROM users WHERE Id = ?", id);
                    break;
                case Listing.SaleItems:
                    SaleTotals.RequireAccess(db, saleId, session, true);
                    db.Execute("DELETE FROM saleitems WHERE Id = ? AND SaleId = ?", id, saleId);
                    SaleTotals.Save(db, saleId);
                    break;
            }
        }

        private string DeleteDescription(long id)
        {
            switch (listing)
            {
                case Listing.Fabrics:
                    return "Удалить ткань «" + CurrentText("Название") + "»?\nСвязь ткани с категорией также будет удалена.";
                case Listing.Suppliers:
                    return "Удалить поставщика «" + CurrentText("Компания") + "»?";
                case Listing.Sales:
                    string buyer = CurrentText("Покупатель");
                    if (session.HidePersonalData) buyer = Privacy.MaskName(buyer);
                    return "Удалить заказ №" + id + " покупателя «" + buyer + "»?\nСостав заказа также будет удалён.";
                case Listing.Users:
                    return "Удалить пользователя «" + CurrentText("Логин") + "»?";
                default:
                    return "Удалить позицию «" + CurrentText("Ткань") + "» из заказа?";
            }
        }

        /// <summary>Нарушение связей — предупреждение о некорректном действии, остальное — ошибка удаления.</summary>
        private void ShowDeleteError(Exception error)
        {
            MySqlException mysql = error as MySqlException;
            if (mysql != null && mysql.Number == 1451)
            {
                string reason;
                switch (listing)
                {
                    case Listing.Fabrics: reason = "Нельзя удалить ткань: она входит в состав заказов."; break;
                    case Listing.Suppliers: reason = "Нельзя удалить поставщика: за ним закреплены ткани."; break;
                    case Listing.Users: reason = "Нельзя удалить пользователя: за ним закреплены заказы."; break;
                    default: reason = DataErrors.Describe(error); break;
                }
                Messages.Warning(FindForm(), reason, "Удаление запрещено");
                return;
            }
            if (error is InvalidOperationException || error is UnauthorizedAccessException)
            {
                Messages.Warning(FindForm(), error.Message, "Удаление запрещено");
                return;
            }
            Messages.Failure(FindForm(), "Не удалось удалить запись из базы данных.", error, "Ошибка удаления");
        }

        private DataRow CurrentRow()
        {
            if (grid.CurrentRow == null) return null;
            DataRowView view = grid.CurrentRow.DataBoundItem as DataRowView;
            return view == null ? null : view.Row;
        }

        private string CurrentText(string column)
        {
            if (grid.CurrentRow == null || !grid.Columns.Contains(column)) return "";
            return Convert.ToString(grid.CurrentRow.Cells[column].Value);
        }

        private void ChangeImage()
        {
            if (!(session.IsAdmin || session.Role == "Товаровед")) return;
            long id = SelectedId();
            if (id == 0) return;
            using (OpenFileDialog dialog = new OpenFileDialog { Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp", Title = "Изображение ткани" })
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                try
                {
                    using (Image source = Image.FromFile(dialog.FileName))
                    using (Bitmap thumbnail = new Bitmap(source, new Size(320, Math.Max(1, (int)(source.Height * 320.0 / source.Width)))))
                    using (MemoryStream stream = new MemoryStream())
                    using (Database db = new Database())
                    {
                        thumbnail.Save(stream, ImageFormat.Png);
                        db.Execute("UPDATE fabrics SET Image = ? WHERE Id = ?", stream.ToArray(), id);
                    }
                }
                catch (Exception error)
                {
                    Messages.Failure(FindForm(), "Не удалось сохранить изображение. Выберите файл PNG, JPG или BMP.", error, "Изображение");
                    return;
                }
                Reload();
                Messages.Success(FindForm(), "Изображение ткани успешно сохранено в базе данных.", "Изображение");
            }
        }

        private void ToggleUser()
        {
            if (!session.IsAdmin) return;
            long id = SelectedId();
            if (id == 0) return;
            if (id == session.Id)
            {
                Messages.Warning(FindForm(), "Нельзя заблокировать текущую учётную запись.", "Блокировка");
                return;
            }
            bool blocking = CurrentText("Статус") == "Активен";
            try
            {
                using (Database db = new Database()) db.Execute("UPDATE users SET IsActive = 1 - IsActive WHERE Id = ?", id);
            }
            catch (Exception error)
            {
                Messages.Failure(FindForm(), "Не удалось изменить статус пользователя.", error, "Блокировка");
                return;
            }
            Reload();
            Messages.Success(FindForm(), blocking ? "Пользователь заблокирован." : "Пользователь разблокирован.", "Блокировка");
        }

        private void ClearData()
        {
            grid.DataSource = null;
            foreach (Image image in images) image.Dispose();
            images.Clear();
            if (currentTable != null) { currentTable.Dispose(); currentTable = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ClearData();
            base.Dispose(disposing);
        }
    }
}
