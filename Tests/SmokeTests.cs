using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using MySql.Data.MySqlClient;

// Build separately: this integration harness is not part of the application.
internal static class SmokeTests
{
    private static readonly Assembly App = Assembly.Load("concept_FabricaStore");
    private static Type Type(string name) { return App.GetType("concept_FabricaStore." + name, true); }
    private static object Call(object target, string method, params object[] args)
    {
        Type type = target as Type ?? target.GetType();
        return type.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Invoke(target is Type ? null : target, args);
    }
    private static object Field(object target, string name)
    {
        return target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target);
    }
    private static void Assert(bool value, string message)
    {
        if (!value) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
    private static long Count(object db, string sql)
    {
        return Convert.ToInt64(Call(db, "Scalar", sql, new object[0]));
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--initialize")
        {
            try
            {
                Call(Type("Database"), "Initialize");
                using (IDisposable db = (IDisposable)Activator.CreateInstance(Type("Database")))
                {
                    Console.WriteLine("MySQL database initialized: " + Type("Database").GetProperty("ConnectionTarget").GetValue(null, null));
                    Console.WriteLine("Fabrics: " + Count(db, "SELECT COUNT(*) FROM fabrics"));
                    Console.WriteLine("Suppliers: " + Count(db, "SELECT COUNT(*) FROM Suppliers"));
                    Console.WriteLine("Sales: " + Count(db, "SELECT COUNT(*) FROM sales"));
                    Console.WriteLine("Users: " + Count(db, "SELECT COUNT(*) FROM users"));
                }
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        string testDatabase = "fabricastore_smoke_" + Guid.NewGuid().ToString("N");
        string originalConnection = Environment.GetEnvironmentVariable("FABRICASTORE_MYSQL_CONNECTION");
        MySqlConnectionStringBuilder settings = null;
        try
        {
            string configured = Environment.GetEnvironmentVariable("FABRICASTORE_MYSQL_TEST_CONNECTION");
            if (string.IsNullOrWhiteSpace(configured)) configured = ConfigurationManager.ConnectionStrings["FabricaStore"].ConnectionString;
            settings = new MySqlConnectionStringBuilder(configured);
            settings.Database = testDatabase;
            Environment.SetEnvironmentVariable("FABRICASTORE_MYSQL_CONNECTION", settings.ConnectionString);
            string testTarget = (string)Type("Database").GetProperty("ConnectionTarget").GetValue(null, null);
            if (!testTarget.EndsWith("/" + testDatabase, StringComparison.Ordinal))
                throw new InvalidOperationException("The application did not select the isolated test database.");
            Application.EnableVisualStyles();
            Call(Type("Database"), "Initialize");
            using (IDisposable db = (IDisposable)Activator.CreateInstance(Type("Database")))
            {
                Assert(Count(db, "SELECT COUNT(*) FROM fabrics") == 48, "48 seeded fabrics");
                Assert(Count(db, "SELECT COUNT(*) FROM Suppliers") == 12, "12 seeded suppliers");
                Assert(Count(db, "SELECT COUNT(*) FROM sales") == 24, "24 seeded sales");
                Assert(Count(db, "SELECT COUNT(*) FROM saleitems") == 48, "48 seeded sale items");
                Assert(Count(db, "SELECT COUNT(*) FROM users") == 12, "12 seeded users");
                Assert(Count(db, "SELECT COUNT(*) FROM fabrics WHERE Image IS NOT NULL") == 48, "images stored in database");
                Assert(Count(db, "SELECT COUNT(*) FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = DATABASE()") == 7, "seven MySQL foreign keys");
                Assert(Count(db, "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'categories' AND COLUMN_NAME = 'fabrics_Id' AND NON_UNIQUE = 0") == 0, "multiple categories per fabric allowed");
                Assert(Count(db, "SELECT COUNT(*) FROM fabrics f LEFT JOIN Suppliers s ON s.idSuppliers = f.Suppliers_idSuppliers WHERE s.idSuppliers IS NULL") == 0, "supplier foreign key integrity");
                Assert(Count(db, "SELECT COUNT(*) FROM saleitems i LEFT JOIN sales s ON s.Id = i.SaleId LEFT JOIN fabrics f ON f.Id = i.FabricId WHERE s.Id IS NULL OR f.Id IS NULL") == 0, "sale item foreign key integrity");
                try
                {
                    Call(db, "Execute", "INSERT INTO categories(Name, fabrics_Id) VALUES (?, ?)", new object[] { "Invalid", 2147483000 });
                    throw new Exception("Invalid foreign key accepted");
                }
                catch (TargetInvocationException error)
                {
                    MySqlException mysql = error.InnerException as MySqlException;
                    Assert(mysql != null && mysql.Number == 1452, "MySQL rejects invalid foreign key");
                }
                using (DataTable decimalData = (DataTable)Call(db, "Query", "SELECT PricePerMeter FROM fabrics LIMIT 1", new object[0]))
                    Assert(decimalData.Rows[0][0] is decimal, "MySQL DECIMAL mapped to decimal");
                using (DataTable quoted = (DataTable)Call(db, "Query", "SELECT '?' AS Marker, ? AS ParameterValue", new object[] { "значение?" }))
                    Assert(Convert.ToString(quoted.Rows[0][0]) == "?" && Convert.ToString(quoted.Rows[0][1]) == "значение?", "quoted question marks preserved");
                Assert(Count(db, "SELECT COUNT(*) FROM sales s JOIN (SELECT SaleId, SUM(Sum) AS Subtotal FROM saleitems GROUP BY SaleId) i ON i.SaleId = s.Id " +
                    "WHERE s.TotalAmount <> i.Subtotal - ROUND(i.Subtotal * s.DiscountPercent / 100, 2)") == 0, "sale totals match discounted line items");
                Assert(Count(db, "SELECT COUNT(*) FROM sales WHERE (Id = 3 AND DiscountPercent = 15) OR (Id = 6 AND DiscountPercent = 20)") == 2, "seed includes two discount thresholds");
                Call(Type("Database"), "Initialize");
                Assert(Count(db, "SELECT COUNT(*) FROM fabrics") == 48, "initialization is idempotent");
                Assert(Count(db, "SELECT COUNT(*) FROM users WHERE Phone = ''") == 0, "seeded users have phones");
                // База предыдущей версии: без столбца Phone и со старым демонстрационным ФИО.
                Call(db, "Execute", "ALTER TABLE users DROP COLUMN Phone", new object[0]);
                Call(db, "Execute", "UPDATE users SET FullName = 'Сотрудник магазина 4' WHERE Id = 4", new object[0]);
                Call(db, "Execute", "UPDATE sales SET CustomerName = 'пользователь 3' WHERE Id = 3", new object[0]);
                Call(db, "Execute", "ALTER TABLE sales DROP CHECK CK_sales_discount, DROP COLUMN DiscountPercent", new object[0]);
                Call(db, "Execute", "DELETE FROM AppMetadata WHERE `Key` = 'DiscountAndDemoNames'", new object[0]);
                Call(Type("Database"), "Initialize");
                Assert(Count(db, "SELECT COUNT(*) FROM users WHERE Phone = ''") == 0, "migration adds user phones");
                Assert(Count(db, "SELECT COUNT(*) FROM users WHERE FullName LIKE 'Сотрудник магазина%'") == 0, "migration fixes demo names");
                Assert(Count(db, "SELECT COUNT(*) FROM sales WHERE Id = 3 AND CustomerName = 'Лебедева Ирина Павловна' AND DiscountPercent = 15") == 1,
                    "migration replaces demo buyer and calculates discount for open orders");
                // В старой базе уникальный индекс был единственным подходящим индексом внешнего ключа.
                Call(db, "Execute", "ALTER TABLE categories ADD UNIQUE INDEX fabrics_Id (fabrics_Id)", new object[0]);
                Call(db, "Execute", "ALTER TABLE categories DROP INDEX IX_categories_fabric", new object[0]);
                Call(Type("Database"), "Initialize");
                Assert(Count(db, "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'categories' AND COLUMN_NAME = 'fabrics_Id' AND NON_UNIQUE = 0") == 0, "migration removes unique category index");
                Assert(Count(db, "SELECT COUNT(*) FROM information_schema.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'categories' " +
                    "AND COLUMN_NAME = 'fabrics_Id' AND REFERENCED_TABLE_NAME = 'fabrics'") == 1, "migration preserves category foreign key");
                Assert(Count(db, "SELECT COUNT(*) FROM categories") == 48, "migration preserves category rows");
                Call(Type("Database"), "Initialize");
                Assert(Count(db, "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'categories' " +
                    "AND COLUMN_NAME = 'fabrics_Id' AND SEQ_IN_INDEX = 1 AND NON_UNIQUE = 1") == 1, "retry reuses the replacement category index");
            }
            object admin = Call(Type("Session"), "Authenticate", "admin", "admin123");
            object expert = Call(Type("Session"), "Authenticate", "tovar", "tovar123");
            object seller = Call(Type("Session"), "Authenticate", "seller", "seller123");
            object guest = Call(Type("Session"), "Guest");
            Assert(admin != null && expert != null && seller != null, "authentication for all roles");
            CheckPrivacy();
            CheckCapitalization();
            Assert(Call(Type("Session"), "Authenticate", "admin", "wrong") == null, "wrong password rejected");
            Assert(Call(Type("Session"), "Authenticate", "admin' OR 1=1 --", "admin123") == null, "SQL injection rejected");
            Assert(Call(Type("Session"), "Authenticate", "employee12", "employee123") == null, "blocked user rejected");
            Assert(Call(Type("Session"), "Authenticate", "ADMIN", "admin123") != null, "case-insensitive login");
            using (Form auth = (Form)Activator.CreateInstance(Type("AuthorizationForm")))
            {
                Assert(((TextBox)Field(auth, "textBox2")).UseSystemPasswordChar, "password masked");
                Assert(!(bool)Field(auth, "captchaRequired") && Field(auth, "currentCaptcha") == null, "captcha hidden before first failed login");
                Assert(auth.AcceptButton != null, "login button wired");
                auth.StartPosition = FormStartPosition.Manual;
                auth.Location = new Point(-2000, -2000);
                auth.Show();
                Application.DoEvents();
                Button login = (Button)Field(auth, "button1");
                int loginTop = login.Top;
                Call(auth, "SetCaptchaVisible", true);
                Application.DoEvents();
                PictureBox captchaImage = (PictureBox)Field(auth, "captcha");
                Assert(captchaImage.Visible && captchaImage.Image != null && ((string)Field(auth, "currentCaptcha")).Length == 4, "captcha image shown after failed login");
                Assert(captchaImage.Right <= auth.ClientSize.Width && captchaImage.Bottom < login.Top, "captcha fits the form");
                Assert(login.Top > loginTop && login.Top - captchaImage.Bottom < 2 * ((TextBox)Field(auth, "textBox3")).Height, "buttons shifted below captcha without a gap");
                using (Bitmap bitmap = new Bitmap(auth.Width, auth.Height))
                {
                    auth.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smoke-authorization.png"));
                }
                auth.Close();
            }
            CheckTabs(admin, 5); CheckTabs(expert, 4); CheckTabs(seller, 4); CheckTabs(guest, 2);
            foreach (string listing in new[] { "Fabrics", "Categories", "Suppliers", "Sales", "Users", "SaleItems" })
                CheckListing(listing, admin, listing == "SaleItems" ? 1 : 0);
            CheckListing("Sales", seller, 0);
            CheckListing("Fabrics", guest, 0);
            CheckCrud(admin, expert, seller, guest);
            CheckFilters(admin);
            CheckDocuments(admin, expert, seller);
            try
            {
                Activator.CreateInstance(Type("PagedListing"), Enum.Parse(Type("Listing"), "Users"), seller, 0L);
                throw new Exception("Unauthorized access was accepted");
            }
            catch (TargetInvocationException error) { Assert(error.InnerException is UnauthorizedAccessException, "role access enforced"); }
            Console.WriteLine("ALL CHECKS PASSED");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally
        {
            Environment.SetEnvironmentVariable("FABRICASTORE_MYSQL_CONNECTION", originalConnection);
            if (settings != null)
            {
                settings.Database = "";
                using (MySqlConnection server = new MySqlConnection(settings.ConnectionString))
                {
                    server.Open();
                    using (MySqlCommand command = server.CreateCommand())
                    {
                        command.CommandText = "DROP DATABASE IF EXISTS `" + testDatabase + "`";
                        command.ExecuteNonQuery();
                    }
                }
                MySqlConnection.ClearAllPools();
            }
        }
    }

    private static void CheckTabs(object session, int expected)
    {
        using (Form form = (Form)Activator.CreateInstance(Type("StoreForm"), session))
        {
            foreach (Control control in form.Controls)
                if (control is TabControl) Assert(((TabControl)control).TabCount == expected, "role tabs: " + expected);
        }
    }

    private static string Mask(string method, string value)
    {
        return (string)Type("Privacy").GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Invoke(null, new object[] { value });
    }

    private static void CheckPrivacy()
    {
        Assert(Mask("MaskName", "Артемьев Степан") == "А*** С***", "full name masked");
        Assert(Mask("MaskPhone", "+7 (900) 200-00-01") == "+7 (***) ***-**-01", "phone masked");
        Assert(Mask("MaskEmail", "supplier1@example.ru") == "s***@example.ru", "email masked");
        Assert(Mask("MaskName", "") == "" && Mask("MaskPhone", "") == "" && Mask("MaskEmail", "") == "", "empty personal values stay empty");
    }

    private static void CheckCapitalization()
    {
        Assert((string)Call(Type("InputRules"), "CapitalizeWords", "иванов иван") == "Иванов Иван", "full name words capitalized");
        Assert((string)Call(Type("InputRules"), "CapitalizeWords", "иванова-петрова а.с.") == "Иванова-Петрова А.С.", "hyphen and initials capitalized");
        Assert((string)Call(Type("InputRules"), "CapitalizeWords", "АРТЕМЬЕВ СТЕПАН") == "АРТЕМЬЕВ СТЕПАН", "existing capitals preserved");
        Assert((string)Call(Type("InputRules"), "CapitalizeWords", "") == "", "empty full name stays empty");
        using (TextBox box = new TextBox())
        {
            Call(Type("InputRules"), "AutoCapitalize", box);
            box.Text = "тестовый пользователь";
            Assert(box.Text == "Тестовый Пользователь", "text box auto-capitalization");
        }
        using (ComboBox combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown })
        {
            Call(Type("InputRules"), "AutoCapitalize", combo);
            combo.Text = "тестовый покупатель";
            Assert(combo.Text == "Тестовый Покупатель", "combo auto-capitalization");
        }
    }

    private static void CheckDocuments(object admin, object expert, object seller)
    {
        decimal[] meters = { 0m, 9.99m, 10m, 14.99m, 15m, 20m, 94.99m, 95m, 100m };
        int[] percents = { 0, 0, 15, 15, 20, 25, 95, 100, 100 };
        for (int i = 0; i < meters.Length; i++)
        {
            object totals = Call(Type("SaleTotals"), "Calculate", meters[i], 100m);
            Assert((int)totals.GetType().GetProperty("DiscountPercent").GetValue(totals) == percents[i], "discount threshold " + meters[i]);
        }
        object rounding = Call(Type("SaleTotals"), "Calculate", 10m, 0.10m);
        Assert((decimal)rounding.GetType().GetProperty("AmountDue").GetValue(rounding) == 0.08m, "discount rounded to kopecks");

        using (Form host = new Form { Size = new Size(900, 500), StartPosition = FormStartPosition.Manual, Location = new Point(-2500, -2500) })
        using (UserControl listing = ListingControl("SaleItems", admin, 3))
        {
            listing.Dock = DockStyle.Fill;
            host.Controls.Add(listing);
            host.Show();
            Application.DoEvents();
            Label total = (Label)Field(listing, "orderTotals");
            Assert(total.Visible && total.Height >= total.PreferredHeight && total.Text.Contains("15%"), "order composition shows the discount and total");
            string allItemsTotal = total.Text;
            ((TextBox)Field(listing, "search")).Text = "Ткань вне каталога";
            Assert(((DataGridView)Field(listing, "grid")).Rows.Count == 0 && total.Text == allItemsTotal &&
                ((Button)Field(listing, "printReceipt")).Enabled, "order discount and printing stay available when the filter hides all rows");
        }

        object check = Call(Type("PrintDocuments"), "SaleReceipt", 3L, admin);
        Assert(((string[])Property(check, "Totals"))[2].Contains("15%"), "receipt includes discount");
        CheckPrintPage(check, "receipt");
        try
        {
            Call(Type("PrintDocuments"), "SaleReceipt", 1L, seller);
            throw new Exception("Seller printed another employee's receipt");
        }
        catch (TargetInvocationException error) { Assert(error.InnerException is InvalidOperationException, "seller cannot print another employee's receipt"); }

        Type entry = Type("StockReceiptEntry");
        Type line = entry.GetNestedType("Line", BindingFlags.NonPublic);
        Array items = Array.CreateInstance(line, 2);
        items.SetValue(Activator.CreateInstance(line, BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { 1L, 2.25m, 10m }, null), 0);
        items.SetValue(Activator.CreateInstance(line, BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { 2L, 1m, 20m }, null), 1);
        using (IDisposable db = (IDisposable)Activator.CreateInstance(Type("Database")))
        {
            try
            {
                Call(entry, "RecordReceipt", expert, 1L, items);
                throw new Exception("Receipt accepted a fabric from another supplier");
            }
            catch (TargetInvocationException error)
            {
                Assert(error.InnerException.GetType() == Type("InputException"), "invalid receipt rejected");
                Assert(Count(db, "SELECT COUNT(*) FROM stockreceipts") == 0 && Count(db, "SELECT COUNT(*) FROM fabrics WHERE Id = 1 AND Quantity = 21") == 1,
                    "failed receipt rolls back document and stock");
            }
            long receipt;
            using (Form form = (Form)Activator.CreateInstance(entry, BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { expert, 1L }, null))
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-2500, -2500);
                form.Show();
                Application.DoEvents();
                ComboBox fabrics = (ComboBox)Field(form, "fabric");
                Assert(Convert.ToInt32(((ComboBox)Field(form, "supplier")).SelectedValue) == 1, "incoming invoice opens with the selected supplier");
                fabrics.SelectedValue = 1;
                ((NumericUpDown)Field(form, "meters")).Value = 2.25m;
                ((NumericUpDown)Field(form, "cost")).Value = 10m;
                Call(form, "AddLine");
                fabrics.SelectedValue = 13;
                ((NumericUpDown)Field(form, "meters")).Value = 1m;
                ((NumericUpDown)Field(form, "cost")).Value = 20m;
                Call(form, "AddLine");
                Assert(((DataGridView)Field(form, "grid")).Rows.Count == 2, "incoming invoice entry adds two lines");
                Call(form, "Save");
                receipt = (long)Property(form, "ReceiptId");
            }
            Assert(Scalar(db, "SELECT COUNT(*) FROM stockreceiptitems WHERE ReceiptId = ?", receipt) == 2, "incoming invoice saves all items");
            Assert(Count(db, "SELECT COUNT(*) FROM fabrics WHERE (Id = 1 AND Quantity = 23.25) OR (Id = 13 AND Quantity = 34)") == 2,
                "receipt increases stock for each fabric");
            CheckPrintPage(Call(Type("PrintDocuments"), "StockReceipt", receipt, expert), "incoming invoice");
        }
    }

    private static object Property(object target, string name)
    {
        return target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target);
    }

    private static void CheckPrintPage(object document, string description)
    {
        using (Bitmap bitmap = new Bitmap(828, 1170))
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            object[] arguments = { graphics, new Rectangle(55, 55, 718, 1060), 1, 0 };
            Assert(!(bool)Call(document, "DrawPage", arguments) && (int)arguments[3] == ((string[][])Property(document, "Lines")).Length,
                description + " renders all positions");
        }
    }

    private static void CheckListing(string name, object session, long sale)
    {
        using (UserControl listing = (UserControl)Activator.CreateInstance(Type("PagedListing"), Enum.Parse(Type("Listing"), name), session, sale))
        using (Form host = new Form { ShowInTaskbar = false, Size = new Size(1200, 650), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
        {
            host.Controls.Add(listing);
            listing.Dock = DockStyle.Fill;
            host.Show();
            Application.DoEvents();
            DataGridView grid = (DataGridView)Field(listing, "grid");
            Assert(grid.Rows.Count > 0 && grid.Rows.Count <= 5, name + " SQL page loaded");
            if (name == "Fabrics")
            {
                Assert(grid.Columns["Изображение"] is DataGridViewImageColumn, "image column rendered");
                ((Button)Field(listing, "next")).PerformClick();
                Assert(Convert.ToInt64(grid.Rows[0].Cells["Id"].Value) == 6, "second page begins at ID 6");
                Assert(grid.Rows[4].DefaultCellStyle.BackColor == Color.LemonChiffon, "low-stock formatting");
                ((TextBox)Field(listing, "search")).Text = "несуществующий товар";
                Assert(grid.Rows.Count == 0 && !((Button)Field(listing, "next")).Enabled, "empty search and pager");
                ((TextBox)Field(listing, "search")).Text = "";
                ((TextBox)Field(listing, "search")).Text = "%";
                Assert(grid.Rows.Count == 0, "search wildcard treated literally");
                ((TextBox)Field(listing, "search")).Text = "";
                ((ComboBox)Field(listing, "filter")).SelectedIndex = 1;
                Assert(grid.Rows.Count > 0, "category filter");
                string category = Convert.ToString(grid.Rows[0].Cells["Категория"].Value);
                foreach (DataGridViewRow row in grid.Rows) Assert(Convert.ToString(row.Cells["Категория"].Value) == category, "consistent category filter");
                ((ComboBox)Field(listing, "filter")).SelectedIndex = 0;
                ((ComboBox)Field(listing, "sort")).SelectedIndex = 2;
                Assert(Convert.ToInt64(grid.Rows[0].Cells["Id"].Value) == 48, "SQL price sorting");
                ((ComboBox)Field(listing, "pageSize")).SelectedItem = 20;
                Assert(grid.Rows.Count == 20, "page size 20");
                using (Bitmap bitmap = new Bitmap(listing.Width, listing.Height))
                {
                    listing.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smoke-fabrics.png"));
                }
            }
            if (name == "Sales")
            {
                if (Convert.ToString(session.GetType().GetProperty("Role").GetValue(session, null)) == "Продавец")
                {
                    long userId = Convert.ToInt64(session.GetType().GetProperty("Id").GetValue(session, null));
                    using (IDisposable db = (IDisposable)Activator.CreateInstance(Type("Database")))
                        foreach (DataGridViewRow row in grid.Rows)
                            Assert(Count(db, "SELECT UserId FROM sales WHERE Id = " + Convert.ToInt64(row.Cells["Id"].Value)) == userId, "seller sees own orders only");
                }
                ((ComboBox)Field(listing, "filter")).SelectedIndex = 1;
                foreach (DataGridViewRow row in grid.Rows) Assert(Convert.ToString(row.Cells["Статус"].Value) == "Новый", "order status filter");
            }
            host.Close();
        }
    }

    private static object L(string name)
    {
        return Enum.Parse(Type("Listing"), name);
    }

    private static DataRow Row(long id)
    {
        DataTable table = new DataTable();
        table.Columns.Add("Id", typeof(long));
        DataRow row = table.NewRow();
        row["Id"] = id;
        table.Rows.Add(row);
        return row;
    }

    private static DataRow CategoryRow(string name)
    {
        DataTable table = new DataTable();
        table.Columns.Add("Категория", typeof(string));
        DataRow row = table.NewRow();
        row["Категория"] = name;
        table.Rows.Add(row);
        return row;
    }

    private static void SetText(Dictionary<string, Control> editors, string key, string value)
    {
        editors[key].Text = value;
    }

    private static void SetCategories(Dictionary<string, Control> editors, params string[] names)
    {
        CheckedListBox list = (CheckedListBox)editors["Category"];
        foreach (string name in names)
        {
            int index = list.Items.IndexOf(name);
            if (index < 0) index = list.Items.Add(name);
            list.SetItemChecked(index, true);
        }
    }

    private static void ExpectInputError(Action action, string message)
    {
        try
        {
            action();
            throw new Exception("invalid input accepted: " + message);
        }
        catch (TargetInvocationException error)
        {
            Exception inner = error.InnerException;
            Assert(inner != null && inner.GetType().Name == "InputException", message + " (" + (inner == null ? "" : inner.Message.Replace("\n", " ")) + ")");
        }
    }

    private static void CheckValidation(object admin, object fabrics, object suppliers, object users, object saleItems, long supplier, long fabric, long sale)
    {
        ExpectInputError(() => SaveRecord(fabrics, admin, null, 0, e =>
        {
            SetText(e, "Name", "");
            SetText(e, "Color", "Синий");
            SetLookup(e, "Supplier", supplier);
        }), "empty fabric name rejected");
        ExpectInputError(() => SaveRecord(fabrics, admin, null, 0, e =>
        {
            SetText(e, "Name", "Ткань");
            SetText(e, "Color", "Синий123");
            SetLookup(e, "Supplier", supplier);
        }), "digits in color rejected");
        ExpectInputError(() => SaveRecord(suppliers, admin, null, 0, e =>
        {
            SetText(e, "NameCompani", "Поставщик с неполным телефоном");
            SetText(e, "Phone", "900");
        }), "incomplete phone mask rejected");
        ExpectInputError(() => SaveRecord(suppliers, admin, null, 0, e =>
        {
            SetText(e, "NameCompani", "Поставщик с плохим email");
            SetText(e, "Email", "not-an-email");
        }), "invalid email rejected");
        ExpectInputError(() => SaveRecord(users, admin, null, 0, e =>
        {
            SetText(e, "Login", "valid_login");
            SetText(e, "FullName", "Ivanov Ivan");
            SetLookup(e, "Role", 1);
            SetText(e, "Password", "secret123");
        }), "latin letters in full name rejected");
        ExpectInputError(() => SaveRecord(users, admin, null, 0, e =>
        {
            SetText(e, "Login", "admin");
            SetText(e, "FullName", "Дубликат Логина");
            SetLookup(e, "Role", 1);
            SetText(e, "Password", "secret123");
        }), "duplicate login rejected");
        ExpectInputError(() => SaveRecord(users, admin, null, 0, e =>
        {
            SetText(e, "Login", "short_pass");
            SetText(e, "FullName", "Короткий Пароль");
            SetLookup(e, "Role", 1);
            SetText(e, "Password", "123");
        }), "short password rejected");
        ExpectInputError(() => SaveRecord(saleItems, admin, null, sale, e =>
        {
            SetLookup(e, "Fabric", fabric);
            SetNumber(e, "Meters", 99999m);
            SetNumber(e, "Price", 10m);
        }), "sale above stock rejected");
    }

    private static void CheckFilters(object admin)
    {
        using (UserControl listing = ListingControl("Users", admin, 0))
        using (Form host = new Form { ShowInTaskbar = false, Size = new Size(1200, 650), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
        {
            host.Controls.Add(listing);
            listing.Dock = DockStyle.Fill;
            host.Show();
            Application.DoEvents();
            DataGridView grid = (DataGridView)Field(listing, "grid");
            ((TextBox)Field(listing, "search")).Text = "7900";
            Assert(grid.Rows.Count > 0, "user search by first four phone digits");
            ((TextBox)Field(listing, "search")).Text = "9002000002";
            Assert(grid.Rows.Count == 1 && Convert.ToString(grid.Rows[0].Cells["Логин"].Value) == "tovar", "user search by phone without country code");
            ((TextBox)Field(listing, "search")).Text = "";
            ((ComboBox)Field(listing, "extraFilter")).SelectedIndex = 1;
            string role = Convert.ToString(grid.Rows[0].Cells["Роль"].Value);
            foreach (DataGridViewRow row in grid.Rows) Assert(Convert.ToString(row.Cells["Роль"].Value) == role, "user role filter");
            admin.GetType().GetProperty("HidePersonalData").SetValue(admin, true, null);
            Call(listing, "RefreshPrivacy");
            Application.DoEvents();
            DataGridViewCell nameCell = grid.Rows[0].Cells["ФИО"];
            Assert(Convert.ToString(nameCell.FormattedValue).Contains("***"), "masked full name displayed in users table");
            DataGridViewCell phoneCell = grid.Rows[0].Cells["Телефон"];
            Assert(Convert.ToString(phoneCell.FormattedValue).Contains("***"), "masked phone displayed in users table");
            admin.GetType().GetProperty("HidePersonalData").SetValue(admin, false, null);
            Call(listing, "RefreshPrivacy");
            Application.DoEvents();
            Assert(Convert.ToString(nameCell.FormattedValue) == Convert.ToString(nameCell.Value), "full name shown after disabling privacy");
            host.Close();
        }
        using (UserControl listing = ListingControl("Fabrics", admin, 0))
        using (Form host = new Form { ShowInTaskbar = false, Size = new Size(1200, 650), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
        {
            host.Controls.Add(listing);
            listing.Dock = DockStyle.Fill;
            host.Show();
            Application.DoEvents();
            DataGridView grid = (DataGridView)Field(listing, "grid");
            ((ComboBox)Field(listing, "pageSize")).SelectedItem = 20;
            ((ComboBox)Field(listing, "extraFilter")).SelectedIndex = 1;
            string color = Convert.ToString(grid.Rows[0].Cells["Цвет"].Value);
            foreach (DataGridViewRow row in grid.Rows) Assert(Convert.ToString(row.Cells["Цвет"].Value) == color, "fabric color filter");
            ((ComboBox)Field(listing, "extraFilter")).SelectedIndex = 0;
            ((CheckBox)Field(listing, "stockOnly")).Checked = true;
            foreach (DataGridViewRow row in grid.Rows) Assert(Convert.ToDecimal(row.Cells["Остаток"].Value) > 0, "in-stock checkbox filter");
            ((TextBox)Field(listing, "search")).Text = "компания №1";
            Assert(grid.Rows.Count > 0, "fabric search by supplier");
            Call(listing, "ResetFilters");
            Assert(!((CheckBox)Field(listing, "stockOnly")).Checked && ((TextBox)Field(listing, "search")).Text == "", "filters reset");
            host.Close();
        }
        using (UserControl listing = ListingControl("Sales", admin, 0))
        using (Form host = new Form { ShowInTaskbar = false, Size = new Size(1200, 650), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
        {
            host.Controls.Add(listing);
            listing.Dock = DockStyle.Fill;
            host.Show();
            Application.DoEvents();
            DataGridView grid = (DataGridView)Field(listing, "grid");
            DateTimePicker from = (DateTimePicker)Field(listing, "dateFrom");
            DateTimePicker to = (DateTimePicker)Field(listing, "dateTo");
            from.Value = DateTime.Today.AddDays(-3);
            from.Checked = true;
            to.Value = DateTime.Today.AddDays(-2);
            to.Checked = true;
            Assert(grid.Rows.Count == 2, "sales period filter (calendar)");
            Assert(to.MinDate == from.Value.Date, "period end cannot precede start");
            ((ComboBox)Field(listing, "sort")).SelectedIndex = 1;
            host.Close();
        }
        using (UserControl listing = ListingControl("Suppliers", admin, 0))
        using (Form host = new Form { ShowInTaskbar = false, Size = new Size(1200, 650), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
        {
            host.Controls.Add(listing);
            listing.Dock = DockStyle.Fill;
            host.Show();
            Application.DoEvents();
            DataGridView grid = (DataGridView)Field(listing, "grid");
            ((ComboBox)Field(listing, "filter")).SelectedIndex = 2;
            Assert(grid.Rows.Count == 0, "suppliers without fabrics filter");
            ((ComboBox)Field(listing, "filter")).SelectedIndex = 0;
            ((ComboBox)Field(listing, "sort")).SelectedIndex = 2;
            Assert(Convert.ToString(grid.Rows[0].Cells["Компания"].Value) == "Текстильная компания №9", "supplier sort Z-A");
            host.Close();
        }
        using (UserControl listing = ListingControl("Sales", admin, 0))
        using (Form host = new Form { ShowInTaskbar = false, Size = new Size(1200, 650), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
        {
            host.Controls.Add(listing);
            listing.Dock = DockStyle.Fill;
            host.Show();
            Application.DoEvents();
            using (Bitmap bitmap = new Bitmap(listing.Width, listing.Height))
            {
                listing.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smoke-sales.png"));
            }
            host.Close();
        }
    }

    private static void SetNumber(Dictionary<string, Control> editors, string key, decimal value)
    {
        ((NumericUpDown)editors[key]).Value = value;
    }

    private static void SetLookup(Dictionary<string, Control> editors, string key, long value)
    {
        ((ComboBox)editors[key]).SelectedValue = value;
    }

    private static void SetChoice(Dictionary<string, Control> editors, string key, string value)
    {
        ((ComboBox)editors[key]).SelectedItem = value;
    }

    private static void SetCheck(Dictionary<string, Control> editors, string key, bool value)
    {
        ((CheckBox)editors[key]).Checked = value;
    }

    private static long SaveRecord(object listing, object session, DataRow row, long parentId, Action<Dictionary<string, Control>> fill)
    {
        using (Form form = (Form)Activator.CreateInstance(Type("RecordForm"), listing, session, row, parentId))
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-3000, -3000);
            form.Show();
            Application.DoEvents();
            fill((Dictionary<string, Control>)Field(form, "editors"));
            Call(form, "Save");
            return Convert.ToInt64(form.GetType().GetProperty("SavedId").GetValue(form, null));
        }
    }

    private static UserControl ListingControl(string name, object session, long parentId)
    {
        return (UserControl)Activator.CreateInstance(Type("PagedListing"), L(name), session, parentId);
    }

    private static long Scalar(object db, string sql, params object[] values)
    {
        return Convert.ToInt64(Call(db, "Scalar", sql, values));
    }

    private static void CheckRecordPreview(object admin)
    {
        using (Form form = (Form)Activator.CreateInstance(Type("RecordForm"), L("Fabrics"), admin, Row(1), 0L))
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-3000, -3000);
            form.Show();
            Application.DoEvents();
            using (Bitmap bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smoke-record-form.png"));
            }
            form.Close();
        }
        using (Form form = (Form)Activator.CreateInstance(Type("RecordForm"), L("Fabrics"), admin, Row(5), 0L))
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-3000, -3000);
            form.Show();
            Application.DoEvents();
            Dictionary<string, Control> editors = (Dictionary<string, Control>)Field(form, "editors");
            ComboBox supplierBox = (ComboBox)editors["Supplier"];
            Assert(Convert.ToInt64(supplierBox.SelectedValue) == 5, "edit form preselects supplier from DB list (selected: " + supplierBox.SelectedValue + ", index " + supplierBox.SelectedIndex + ")");
            Assert(editors["Color"].Text == "Серый" && ((CheckedListBox)editors["Category"]).CheckedItems.Contains("Вискоза"), "edit form fills color and category lists");
            Assert(((ComboBox)editors["Color"]).Items.Count == 6, "color list filled from DB");
            form.Close();
        }
    }

    private static void CheckCrudButtons(string name, object session, bool expected)
    {
        using (UserControl listing = ListingControl(name, session, 0))
        {
            Button add = (Button)Field(listing, "addButton");
            Assert((add.Parent != null) == expected, name + " CRUD buttons for " + session.GetType().GetProperty("Role").GetValue(session, null));
        }
    }

    private static void CheckCrud(object admin, object expert, object seller, object guest)
    {
        object fabrics = L("Fabrics");
        object categories = L("Categories");
        object suppliers = L("Suppliers");
        object sales = L("Sales");
        object users = L("Users");
        object saleItems = L("SaleItems");
        string[] all = { "Fabrics", "Categories", "Suppliers", "Sales", "Users", "SaleItems" };

        foreach (string name in all)
            Assert((bool)Call(Type("AccessRules"), "CanWrite", L(name), admin), "administrator can edit " + name);
        foreach (string name in new[] { "Fabrics", "Categories", "Suppliers" })
            Assert((bool)Call(Type("AccessRules"), "CanWrite", L(name), expert), "expert can edit " + name);
        foreach (string name in new[] { "Sales", "Users", "SaleItems" })
            Assert(!(bool)Call(Type("AccessRules"), "CanWrite", L(name), expert), "expert cannot edit " + name);
        foreach (string name in new[] { "Sales", "SaleItems" })
            Assert((bool)Call(Type("AccessRules"), "CanWrite", L(name), seller), "seller can edit " + name);
        foreach (string name in new[] { "Fabrics", "Categories", "Suppliers", "Users" })
            Assert(!(bool)Call(Type("AccessRules"), "CanWrite", L(name), seller), "seller cannot edit " + name);
        foreach (string name in all)
            Assert(!(bool)Call(Type("AccessRules"), "CanWrite", L(name), guest), "guest cannot edit " + name);

        CheckCrudButtons("Fabrics", admin, true);
        CheckCrudButtons("Sales", seller, true);
        CheckCrudButtons("Suppliers", expert, true);
        CheckCrudButtons("Fabrics", guest, false);
        CheckCrudButtons("Fabrics", seller, false);
        CheckCrudButtons("Sales", expert, false);

        CheckRecordPreview(admin);

        using (IDisposable db = (IDisposable)Activator.CreateInstance(Type("Database")))
        {
            long supplier = Scalar(db, "SELECT idSuppliers FROM Suppliers ORDER BY idSuppliers LIMIT 1");
            long sellerId = Convert.ToInt64(seller.GetType().GetProperty("Id").GetValue(seller, null));
            long sellerRole = Scalar(db, "SELECT Id FROM roles WHERE Name = 'Продавец' LIMIT 1");

            long fabric = SaveRecord(fabrics, admin, null, 0, e =>
            {
                SetText(e, "Name", "Тестовая ткань");
                SetCategories(e, "Тест-категория");
                SetNumber(e, "Width", 2.5m);
                SetNumber(e, "Length", 40m);
                SetNumber(e, "PricePerMeter", 500m);
                SetNumber(e, "Quantity", 15m);
                SetText(e, "Color", "Синий");
                SetLookup(e, "Supplier", supplier);
            });
            Assert(fabric > 0, "fabric added through form");
            Assert(Scalar(db, "SELECT COUNT(*) FROM fabrics WHERE Id = ? AND Name = 'Тестовая ткань' AND PricePerMeter = 500", fabric) == 1, "fabric fields saved");
            Assert(Scalar(db, "SELECT COUNT(*) FROM categories WHERE fabrics_Id = ? AND Name = 'Тест-категория'", fabric) == 1, "fabric category saved");

            SaveRecord(fabrics, admin, Row(fabric), 0, e =>
            {
                SetText(e, "Name", "Тестовая ткань 2");
                SetNumber(e, "Quantity", 12.5m);
                SetCategories(e, "Тест-категория 2");
            });
            Assert(Scalar(db, "SELECT COUNT(*) FROM fabrics WHERE Id = ? AND Name = 'Тестовая ткань 2' AND Quantity = 12.5", fabric) == 1, "fabric edited through form");
            Assert(Scalar(db, "SELECT COUNT(*) FROM categories WHERE fabrics_Id = ? AND Name IN ('Тест-категория', 'Тест-категория 2')", fabric) == 2, "old and new categories kept");

            SaveRecord(categories, admin, CategoryRow("Тест-категория 2"), 0, e => SetText(e, "Name", "Тест-категория 3"));
            Assert(Scalar(db, "SELECT COUNT(*) FROM categories WHERE fabrics_Id = ? AND Name = 'Тест-категория 3'", fabric) == 1, "category renamed through form");
            Assert(Scalar(db, "SELECT COUNT(*) FROM categories WHERE fabrics_Id = ? AND Name = 'Тест-категория'", fabric) == 1, "other category kept after rename");
            using (UserControl categoryListing = ListingControl("Categories", admin, 0)) Call(categoryListing, "DeleteCategoryConfirmed", "Тест-категория 3");
            Assert(Scalar(db, "SELECT COUNT(*) FROM categories WHERE fabrics_Id = ? AND Name = 'Тест-категория'", fabric) == 1, "other category kept after delete");
            Assert(Scalar(db, "SELECT COUNT(*) FROM categories WHERE fabrics_Id = ? AND Name = 'Тест-категория 3'", fabric) == 0, "category deleted without removing fabric");

            SaveRecord(categories, expert, null, 0, e =>
            {
                SetText(e, "Name", "Тест-категория 4");
                SetLookup(e, "Fabric", fabric);
            });
            Assert(Scalar(db, "SELECT COUNT(*) FROM categories WHERE fabrics_Id = ? AND Name = 'Тест-категория 4'", fabric) == 1, "expert added category");
            Assert(Scalar(db, "SELECT COUNT(*) FROM categories WHERE fabrics_Id = ? AND Name = 'Тест-категория'", fabric) == 1, "category add keeps existing categories");

            long testSupplier = SaveRecord(suppliers, admin, null, 0, e =>
            {
                SetText(e, "NameCompani", "Тестовый поставщик");
                SetText(e, "Phone", "9001234567");
                SetText(e, "Email", "test@example.ru");
            });
            Assert(Scalar(db, "SELECT COUNT(*) FROM Suppliers WHERE idSuppliers = ? AND Email = 'test@example.ru'", testSupplier) == 1, "supplier added");
            Assert(Scalar(db, "SELECT COUNT(*) FROM Suppliers WHERE idSuppliers = ? AND Phone = '+7 (900) 123-45-67'", testSupplier) == 1, "phone saved through input mask");
            SaveRecord(suppliers, admin, Row(testSupplier), 0, e => SetText(e, "NameCompani", "Тестовый поставщик 2"));
            Assert(Scalar(db, "SELECT COUNT(*) FROM Suppliers WHERE idSuppliers = ? AND NameCompani = 'Тестовый поставщик 2' AND Phone = '+7 (900) 123-45-67'", testSupplier) == 1, "supplier edited, masked phone kept");
            using (UserControl supplierListing = ListingControl("Suppliers", admin, 0)) Call(supplierListing, "DeleteConfirmed", testSupplier);
            Assert(Scalar(db, "SELECT COUNT(*) FROM Suppliers WHERE idSuppliers = ?", testSupplier) == 0, "supplier deleted");

            long expertSupplier = SaveRecord(suppliers, expert, null, 0, e => SetText(e, "NameCompani", "Поставщик товароведа"));
            using (UserControl supplierListing = ListingControl("Suppliers", expert, 0)) Call(supplierListing, "DeleteConfirmed", expertSupplier);
            Assert(Scalar(db, "SELECT COUNT(*) FROM Suppliers WHERE idSuppliers = ?", expertSupplier) == 0, "expert deleted supplier");

            long testUser = SaveRecord(users, admin, null, 0, e =>
            {
                SetText(e, "Login", "crud_user");
                SetText(e, "FullName", "тестовый пользователь");
                Assert(e["FullName"].Text == "Тестовый Пользователь", "full name capitalized while typing");
                SetLookup(e, "Role", sellerRole);
                SetCheck(e, "IsActive", true);
                SetText(e, "Password", "secret123");
            });
            Assert(Scalar(db, "SELECT COUNT(*) FROM users WHERE Id = ? AND FullName = 'Тестовый Пользователь'", testUser) == 1, "capitalized full name saved");
            Assert(Call(Type("Session"), "Authenticate", "crud_user", "secret123") != null, "added user can log in");
            SaveRecord(users, admin, Row(testUser), 0, e =>
            {
                SetText(e, "FullName", "Тестовый пользователь Второй");
                SetText(e, "Phone", "9119876543");
                SetText(e, "Password", "secret456");
            });
            Assert(Scalar(db, "SELECT COUNT(*) FROM users WHERE Id = ? AND Phone = '+7 (911) 987-65-43'", testUser) == 1, "user phone saved");
            Assert(Call(Type("Session"), "Authenticate", "crud_user", "secret456") != null, "edited user password works");
            Assert(Call(Type("Session"), "Authenticate", "crud_user", "secret123") == null, "old user password rejected");
            try
            {
                using (UserControl userListing = ListingControl("Users", admin, 0)) Call(userListing, "DeleteConfirmed", 1L);
                throw new Exception("current user deletion accepted");
            }
            catch (TargetInvocationException error) { Assert(error.InnerException is InvalidOperationException, "current user cannot be deleted"); }
            using (UserControl userListing = ListingControl("Users", admin, 0)) Call(userListing, "DeleteConfirmed", testUser);
            Assert(Scalar(db, "SELECT COUNT(*) FROM users WHERE Id = ?", testUser) == 0, "user deleted");

            long sale = SaveRecord(sales, admin, null, 0, e =>
            {
                SetText(e, "CustomerName", "Тестовый покупатель");
                SetChoice(e, "Status", "Новый");
                SetLookup(e, "User", 1);
            });
            Assert(sale > 0 && Scalar(db, "SELECT COUNT(*) FROM sales WHERE Id = ? AND TotalAmount = 0", sale) == 1, "sale added");
            SaveRecord(sales, admin, Row(sale), 0, e =>
            {
                SetText(e, "CustomerName", "Тестовый покупатель 2");
                SetChoice(e, "Status", "Завершён");
            });
            Assert(Scalar(db, "SELECT COUNT(*) FROM sales WHERE Id = ? AND CustomerName = 'Тестовый покупатель 2' AND Status = 'Завершён'", sale) == 1, "sale edited");
            CheckValidation(admin, fabrics, suppliers, users, saleItems, supplier, fabric, sale);

            long item = SaveRecord(saleItems, admin, null, sale, e =>
            {
                SetLookup(e, "Fabric", fabric);
                SetNumber(e, "Meters", 2.5m);
                SetNumber(e, "Price", 100m);
            });
            Assert(Scalar(db, "SELECT COUNT(*) FROM saleitems WHERE Id = ? AND Sum = 250", item) == 1, "sale item added");
            Assert(Scalar(db, "SELECT TotalAmount FROM sales WHERE Id = ?", sale) == 250, "sale total recalculated after add");
            SaveRecord(saleItems, admin, Row(item), sale, e =>
            {
                SetNumber(e, "Meters", 3m);
                SetNumber(e, "Price", 120m);
            });
            Assert(Scalar(db, "SELECT COUNT(*) FROM saleitems WHERE Id = ? AND Sum = 360", item) == 1, "sale item edited");
            Assert(Scalar(db, "SELECT TotalAmount FROM sales WHERE Id = ?", sale) == 360, "sale total recalculated after edit");
            long discountItem = SaveRecord(saleItems, admin, null, sale, e =>
            {
                SetLookup(e, "Fabric", fabric);
                SetNumber(e, "Meters", 7m);
                SetNumber(e, "Price", 100m);
            });
            Assert(Scalar(db, "SELECT COUNT(*) FROM sales WHERE Id = ? AND DiscountPercent = 15 AND TotalAmount = 901", sale) == 1,
                "discount uses sum of meters across order positions");
            using (UserControl itemListing = ListingControl("SaleItems", admin, sale)) Call(itemListing, "DeleteConfirmed", discountItem);
            Assert(Scalar(db, "SELECT COUNT(*) FROM sales WHERE Id = ? AND DiscountPercent = 0 AND TotalAmount = 360", sale) == 1,
                "discount removed when order drops below threshold");
            using (UserControl itemListing = ListingControl("SaleItems", admin, sale)) Call(itemListing, "DeleteConfirmed", item);
            Assert(Scalar(db, "SELECT COUNT(*) FROM saleitems WHERE Id = ?", item) == 0, "sale item deleted");
            Assert(Scalar(db, "SELECT TotalAmount FROM sales WHERE Id = ?", sale) == 0, "sale total recalculated after delete");

            long secondItem = SaveRecord(saleItems, admin, null, sale, e =>
            {
                SetLookup(e, "Fabric", fabric);
                SetNumber(e, "Meters", 1m);
                SetNumber(e, "Price", 50m);
            });
            using (UserControl saleListing = ListingControl("Sales", admin, 0)) Call(saleListing, "DeleteConfirmed", sale);
            Assert(Scalar(db, "SELECT COUNT(*) FROM sales WHERE Id = ?", sale) == 0, "sale deleted");
            Assert(Scalar(db, "SELECT COUNT(*) FROM saleitems WHERE Id = ?", secondItem) == 0, "sale composition cascaded");

            long sellerSale = SaveRecord(sales, seller, null, 0, e => SetText(e, "CustomerName", "Заказ продавца"));
            Assert(Scalar(db, "SELECT COUNT(*) FROM sales WHERE Id = ? AND UserId = ?", sellerSale, sellerId) == 1, "seller sale assigned to seller");
            SaveRecord(sales, seller, Row(sellerSale), 0, e => SetText(e, "CustomerName", "Заказ продавца 2"));
            Assert(Scalar(db, "SELECT COUNT(*) FROM sales WHERE Id = ? AND CustomerName = 'Заказ продавца 2'", sellerSale) == 1, "seller edited own sale");
            using (UserControl saleListing = ListingControl("Sales", seller, 0)) Call(saleListing, "DeleteConfirmed", sellerSale);
            Assert(Scalar(db, "SELECT COUNT(*) FROM sales WHERE Id = ?", sellerSale) == 0, "seller deleted own sale");

            long adminSale = SaveRecord(sales, admin, null, 0, e => SetText(e, "CustomerName", "Чужой заказ"));
            try
            {
                using (Form form = (Form)Activator.CreateInstance(Type("RecordForm"), sales, seller, Row(adminSale), 0L)) { }
                throw new Exception("seller edited foreign sale");
            }
            catch (TargetInvocationException error) { Assert(error.InnerException is UnauthorizedAccessException, "seller cannot edit foreign sale"); }
            try
            {
                using (Form form = (Form)Activator.CreateInstance(Type("RecordForm"), fabrics, seller, null, 0L)) { }
                throw new Exception("seller edited fabrics");
            }
            catch (TargetInvocationException error) { Assert(error.InnerException is UnauthorizedAccessException, "seller cannot edit fabrics"); }
            try
            {
                using (Form form = (Form)Activator.CreateInstance(Type("RecordForm"), sales, expert, null, 0L)) { }
                throw new Exception("expert edited sales");
            }
            catch (TargetInvocationException error) { Assert(error.InnerException is UnauthorizedAccessException, "expert cannot edit sales"); }
            using (UserControl saleListing = ListingControl("Sales", admin, 0)) Call(saleListing, "DeleteConfirmed", adminSale);

            using (UserControl fabricListing = ListingControl("Fabrics", admin, 0)) Call(fabricListing, "DeleteConfirmed", fabric);
            Assert(Scalar(db, "SELECT COUNT(*) FROM fabrics WHERE Id = ?", fabric) == 0, "fabric deleted");
            Assert(Scalar(db, "SELECT COUNT(*) FROM categories WHERE fabrics_Id = ?", fabric) == 0, "fabric category cascaded");
        }
    }
}
