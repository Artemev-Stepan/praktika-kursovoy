using System;
using System.Configuration;
using System.Data;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MySql.Data.MySqlClient;

namespace concept_FabricaStore
{
    internal sealed class Database : IDisposable
    {
        private readonly MySqlConnection connection;
        private MySqlTransaction transaction;

        private static readonly string ConnectionFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FabricaStore", "connection.bin");

        public static string CurrentConnectionString
        {
            get { return Settings().ConnectionString; }
        }

        public static void SaveConnectionString(string value)
        {
            MySqlConnectionStringBuilder settings = ParseSettings(value);
            byte[] encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(settings.ConnectionString), null, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(ConnectionFile));
            File.WriteAllBytes(ConnectionFile, encrypted);
        }

        public static void TestConnectionString(string value)
        {
            MySqlConnectionStringBuilder settings = ParseSettings(value);
            // Проверяем вход на сервер: база может быть создана при запуске.
            settings.Database = "";
            settings.ConnectionTimeout = 5;
            using (MySqlConnection probe = new MySqlConnection(settings.ConnectionString)) probe.Open();
        }

        private static MySqlConnectionStringBuilder Settings()
        {
            string configured = Environment.GetEnvironmentVariable("FABRICASTORE_MYSQL_CONNECTION");
            if (string.IsNullOrWhiteSpace(configured) && File.Exists(ConnectionFile))
                configured = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(ConnectionFile), null, DataProtectionScope.CurrentUser));
            if (string.IsNullOrWhiteSpace(configured))
            {
                ConnectionStringSettings entry = ConfigurationManager.ConnectionStrings["FabricaStore"];
                if (entry == null) throw new ConfigurationErrorsException("Укажите подключение FabricaStore в App.config.");
                configured = entry.ConnectionString;
            }
            return ParseSettings(configured);
        }

        private static MySqlConnectionStringBuilder ParseSettings(string configured)
        {
            if (string.IsNullOrWhiteSpace(configured)) throw new ConfigurationErrorsException("Введите строку подключения.");
            MySqlConnectionStringBuilder settings = new MySqlConnectionStringBuilder(configured);
            if (string.IsNullOrWhiteSpace(settings.Database) || !Regex.IsMatch(settings.Database, "^[a-zA-Z0-9_]{1,64}$"))
                throw new ConfigurationErrorsException("Имя базы MySQL должно содержать от 1 до 64 латинских букв, цифр или символов подчёркивания.");
            return settings;
        }

        public static string ConnectionTarget
        {
            get
            {
                MySqlConnectionStringBuilder settings = Settings();
                return settings.Server + ":" + settings.Port + "/" + settings.Database;
            }
        }

        public Database()
        {
            connection = new MySqlConnection(Settings().ConnectionString);
            try { connection.Open(); }
            catch { connection.Dispose(); throw; }
        }

        private MySqlCommand Prepare(string sql, object[] values)
        {
            MySqlCommand command = connection.CreateCommand();
            try
            {
                // Convert positional placeholders to MySQL named parameters, preserving quoted text.
                StringBuilder text = new StringBuilder();
                char quote = '\0';
                int index = 0;
                for (int i = 0; i < sql.Length; i++)
                {
                    char c = sql[i];
                    if (quote != '\0')
                    {
                        text.Append(c);
                        if (c == '\\' && quote != '`' && i + 1 < sql.Length) text.Append(sql[++i]);
                        else if (c == quote)
                        {
                            if (i + 1 < sql.Length && sql[i + 1] == quote) text.Append(sql[++i]);
                            else quote = '\0';
                        }
                    }
                    else if (c == '\'' || c == '"' || c == '`') { quote = c; text.Append(c); }
                    else if (c == '?')
                    {
                        if (index >= values.Length) throw new ArgumentException("Неверное количество параметров SQL.");
                        string name = "@p" + index;
                        text.Append(name);
                        command.Parameters.AddWithValue(name, values[index++] ?? DBNull.Value);
                    }
                    else text.Append(c);
                }
                if (index != values.Length) throw new ArgumentException("Неверное количество параметров SQL.");
                command.CommandText = text.ToString();
                command.Transaction = transaction;
                return command;
            }
            catch { command.Dispose(); throw; }
        }

        public void BeginTransaction()
        {
            if (transaction != null) throw new InvalidOperationException("Транзакция уже открыта.");
            transaction = connection.BeginTransaction();
        }

        public void Commit()
        {
            if (transaction == null) return;
            try { transaction.Commit(); }
            finally { transaction.Dispose(); transaction = null; }
        }

        public void Rollback()
        {
            if (transaction == null) return;
            try { transaction.Rollback(); }
            catch { }
            finally { transaction.Dispose(); transaction = null; }
        }

        public void Execute(string sql, params object[] values)
        {
            using (MySqlCommand command = Prepare(sql, values)) command.ExecuteNonQuery();
        }

        public DataTable Query(string sql, params object[] values)
        {
            using (MySqlCommand command = Prepare(sql, values))
            using (MySqlDataAdapter adapter = new MySqlDataAdapter(command))
            {
                DataTable table = new DataTable();
                try { adapter.Fill(table); return table; }
                catch { table.Dispose(); throw; }
            }
        }

        public long Scalar(string sql, params object[] values)
        {
            using (MySqlCommand command = Prepare(sql, values)) return Convert.ToInt64(command.ExecuteScalar());
        }

        private static void EnsureDatabase()
        {
            MySqlConnectionStringBuilder settings = Settings();
            try
            {
                using (MySqlConnection probe = new MySqlConnection(settings.ConnectionString)) probe.Open();
            }
            catch (MySqlException error)
            {
                if (error.Number != 1049) throw; // Create only when MySQL reports an unknown database.
                string name = settings.Database;
                settings.Database = "";
                using (MySqlConnection server = new MySqlConnection(settings.ConnectionString))
                {
                    server.Open();
                    using (MySqlCommand command = server.CreateCommand())
                    {
                        command.CommandText = "CREATE DATABASE IF NOT EXISTS `" + name + "` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci";
                        command.ExecuteNonQuery();
                    }
                }
            }
        }

        public static void Initialize()
        {
            EnsureDatabase();
            using (Database db = new Database())
            {
                string lockName = "FabricaStore.init." + db.connection.Database;
                if (lockName.Length > 64) lockName = lockName.Substring(0, 64);
                if (db.Scalar("SELECT GET_LOCK(?, 10)", lockName) != 1)
                    throw new InvalidOperationException("Не удалось получить блокировку для инициализации БД.");
                try
                {
                    // MySQL DDL commits implicitly. Create tables before the seed transaction.
                    string schema = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Database", "schema.sql"));
                    foreach (string command in schema.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                        if (!string.IsNullOrWhiteSpace(command)) db.Execute(command);
                    Migrate(db);
                    using (db.transaction = db.connection.BeginTransaction())
                    {
                        try
                        {
                            if (db.Scalar("SELECT COUNT(*) FROM AppMetadata WHERE `Key` = 'DemoSeedVersion'") == 0)
                            {
                                if (db.Scalar("SELECT (SELECT COUNT(*) FROM fabrics) + (SELECT COUNT(*) FROM Suppliers) + (SELECT COUNT(*) FROM users) + (SELECT COUNT(*) FROM sales) + (SELECT COUNT(*) FROM categories) + (SELECT COUNT(*) FROM roles)") == 0)
                                    Seed(db);
                                db.Execute("INSERT INTO AppMetadata(`Key`, `Value`) VALUES ('DemoSeedVersion', '1')");
                            }
                            if (db.Scalar("SELECT COUNT(*) FROM AppMetadata WHERE `Key` = 'DiscountAndDemoNames'") == 0)
                            {
                                MigrateDiscountAndNames(db);
                                db.Execute("INSERT INTO AppMetadata(`Key`, `Value`) VALUES ('DiscountAndDemoNames', '1')");
                            }
                            db.transaction.Commit();
                        }
                        catch { db.transaction.Rollback(); throw; }
                    }
                }
                finally { db.transaction = null; db.Scalar("SELECT RELEASE_LOCK(?)", lockName); }
            }
        }

        // ФИО демонстрационных сотрудников: в поле ФИО допускаются только русские буквы.
        private static readonly string[] EmployeeNames =
        {
            "Артемьев Степан Андреевич", "Иванова Анна Викторовна", "Петров Алексей Сергеевич", "Смирнова Ольга Ивановна",
            "Кузнецов Дмитрий Николаевич", "Попова Мария Александровна", "Васильев Игорь Павлович", "Соколова Елена Олеговна",
            "Михайлов Андрей Ильич", "Новикова Татьяна Игоревна", "Фёдоров Сергей Валерьевич", "Морозова Наталья Юрьевна"
        };

        private static readonly string[] CustomerNames =
        {
            "Волкова Дарья Сергеевна", "Орлов Максим Андреевич", "Лебедева Ирина Павловна", "Козлов Роман Викторович",
            "Павлова Анна Дмитриевна", "Егоров Иван Николаевич", "Степанова Елена Петровна", "Никитин Артём Юрьевич",
            "Крылова Софья Олеговна", "Громов Денис Ильич", "Захарова Марина Алексеевна", "Белов Кирилл Евгеньевич",
            "Киселёва Юлия Романовна", "Макаров Павел Валерьевич", "Данилова Вера Михайловна", "Титов Андрей Владимирович",
            "Антонова Полина Игоревна", "Жуков Николай Сергеевич", "Филиппова Нина Борисовна", "Семёнов Виктор Олегович",
            "Котова Людмила Ивановна", "Калинин Михаил Дмитриевич", "Виноградова Алина Романовна", "Ильин Глеб Павлович"
        };

        private static readonly string[] DemoLogins = { "admin", "tovar", "seller" };

        private static string DemoLogin(int number) { return number <= DemoLogins.Length ? DemoLogins[number - 1] : "employee" + number; }
        private static string DemoPhone(long id) { return "+7 (900) 200-00-" + (id % 100).ToString("00"); }

        private static void MigrateDiscountAndNames(Database db)
        {
            for (int i = 0; i < EmployeeNames.Length; i++)
            {
                int number = i + 1;
                string name = EmployeeNames[i];
                db.Execute("UPDATE users SET FullName = ? WHERE Id = ? AND (CAST(LOWER(FullName) AS BINARY) IN (?, ?) " +
                    "OR (Login = ? AND CAST(FullName AS BINARY) = ?))", name, number,
                    "пользователь " + number, "сотрудник магазина " + number, DemoLogin(number), name.Substring(0, name.LastIndexOf(' ')));
            }
            for (int i = 0; i < CustomerNames.Length; i++)
                db.Execute("UPDATE sales SET CustomerName = ? WHERE CAST(LOWER(CustomerName) AS BINARY) IN (?, ?)",
                    CustomerNames[i], "покупатель " + (i + 1), "пользователь " + (i + 1));

            using (DataTable openOrders = db.Query("SELECT Id FROM sales WHERE Status = 'Новый' FOR UPDATE"))
                foreach (DataRow order in openOrders.Rows)
                    SaleTotals.Save(db, Convert.ToInt64(order["Id"]));
        }

        /// <summary>Обновляет базу, созданную предыдущей версией приложения.</summary>
        private static void Migrate(Database db)
        {
            if (db.Scalar("SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sales' AND COLUMN_NAME = 'DiscountPercent'") == 0)
                db.Execute("ALTER TABLE sales ADD COLUMN DiscountPercent TINYINT UNSIGNED NOT NULL DEFAULT 0 AFTER TotalAmount, " +
                    "ADD CONSTRAINT CK_sales_discount CHECK (DiscountPercent <= 100)");

            if (db.Scalar("SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND COLUMN_NAME = 'Phone'") == 0)
            {
                db.Execute("ALTER TABLE users ADD COLUMN Phone VARCHAR(20) NOT NULL DEFAULT '' AFTER FullName");
                using (DataTable users = db.Query("SELECT Id FROM users"))
                    foreach (DataRow row in users.Rows)
                    {
                        long id = Convert.ToInt64(row["Id"]);
                        db.Execute("UPDATE users SET Phone = ? WHERE Id = ?", DemoPhone(id), id);
                    }
            }

            // В старой схеме уникальный индекс мог быть единственным индексом внешнего ключа.
            // Добавляем обычный индекс до снятия ограничения, чтобы сохранить внешний ключ.
            const string categoryIndexes = "FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'categories'";
            if (db.Scalar("SELECT COUNT(*) " + categoryIndexes +
                " AND COLUMN_NAME = 'fabrics_Id' AND SEQ_IN_INDEX = 1 AND NON_UNIQUE = 1 AND IS_VISIBLE = 'YES'") == 0)
            {
                bool nameAvailable = db.Scalar("SELECT COUNT(*) " + categoryIndexes + " AND INDEX_NAME = 'IX_categories_fabric'") == 0;
                db.Execute(nameAvailable ? "ALTER TABLE categories ADD INDEX IX_categories_fabric (fabrics_Id)"
                    : "ALTER TABLE categories ADD INDEX (fabrics_Id)");
            }

            // Убираем только уникальность самой связи. Составные индексы сохраняются.
            using (DataTable unique = db.Query(
                "SELECT INDEX_NAME " + categoryIndexes + " AND NON_UNIQUE = 0 AND INDEX_NAME <> 'PRIMARY' " +
                "GROUP BY INDEX_NAME HAVING COUNT(*) = 1 AND MAX(COLUMN_NAME = 'fabrics_Id') = 1"))
                foreach (DataRow row in unique.Rows)
                {
                    string index = Convert.ToString(row["INDEX_NAME"]).Replace("`", "``");
                    db.Execute("ALTER TABLE categories DROP INDEX `" + index + "`");
                }
        }

        private static void Seed(Database db)
        {
            string[] roles = { "Администратор", "Товаровед", "Продавец" };
            for (int i = 0; i < roles.Length; i++) db.Execute("INSERT INTO roles(Id, Name) VALUES (?, ?)", i + 1, roles[i]);
            for (int i = 0; i < 12; i++)
            {
                string login = DemoLogin(i + 1);
                string password = i < DemoLogins.Length ? login + "123" : "employee123";
                byte[] salt = Passwords.Salt();
                db.Execute("INSERT INTO users(Id, Login, FullName, Phone, PasswordHash, PasswordSalt, RoleId, IsActive) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                    i + 1, login, EmployeeNames[i], DemoPhone(i + 1), Passwords.Hash(password, salt), salt, i % 3 + 1, i == 11 ? 0 : 1);
            }
            for (int i = 1; i <= 12; i++)
                db.Execute("INSERT INTO Suppliers(idSuppliers, NameCompani, Phone, Email) VALUES (?, ?, ?, ?)",
                    i, "Текстильная компания №" + i, "+7 (900) 100-00-" + i.ToString("00"), "supplier" + i + "@example.ru");
            string[] kinds = { "Хлопок", "Лён", "Шёлк", "Шерсть", "Вискоза", "Сатин" };
            string[] colors = { "Синий", "Бежевый", "Бордовый", "Зелёный", "Серый", "Розовый" };
            Color[] palette = { Color.SteelBlue, Color.Tan, Color.Maroon, Color.SeaGreen, Color.SlateGray, Color.PaleVioletRed };
            for (int i = 1; i <= 48; i++)
            {
                int index = (i - 1) % 6;
                decimal quantity = i % 9 == 0 ? 0 : i % 5 == 0 ? 3.5m : 20 + i;
                db.Execute("INSERT INTO fabrics(Id, Name, Width, Length, PricePerMeter, Quantity, Color, Suppliers_idSuppliers, Image) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
                    i, kinds[index] + " — коллекция " + ((i - 1) / 6 + 1), 1.4m + index * 0.05m, 50m,
                    180m + i * 25m, quantity, colors[index], (i - 1) % 12 + 1, Swatch(palette[index], index));
                // Retain the direction of categories.fabrics_Id from the supplied ER diagram.
                db.Execute("INSERT INTO categories(Name, fabrics_Id) VALUES (?, ?)", kinds[index], i);
            }
            for (int i = 1; i <= 24; i++)
            {
                db.Execute("INSERT INTO sales(Id, SaleDate, CustomerName, TotalAmount, Status, UserId) VALUES (?, ?, ?, 0, ?, ?)",
                    i, DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd HH:mm:ss"), CustomerNames[i - 1],
                    i % 4 == 0 ? "Отменён" : i % 3 == 0 ? "Новый" : "Завершён", (i - 1) % 3 + 1);
                for (int j = 0; j < 2; j++)
                {
                    int fabric = (i * 2 + j) % 48 + 1;
                    decimal meters = i == 3 ? 5m : i == 6 ? 7.5m : 1.5m + j;
                    decimal price = 180m + fabric * 25m;
                    db.Execute("INSERT INTO saleitems(SaleId, FabricId, Meters, PricePerMeter, Sum) VALUES (?, ?, ?, ?, ?)",
                        i, fabric, meters, price, Math.Round(meters * price, 2));
                }
                SaleTotals.Save(db, i);
            }
        }

        private static byte[] Swatch(Color color, int pattern)
        {
            using (Bitmap image = new Bitmap(160, 100))
            using (Graphics graphics = Graphics.FromImage(image))
            using (Pen thread = new Pen(Color.FromArgb(60, Color.White)))
            using (MemoryStream stream = new MemoryStream())
            {
                graphics.Clear(color);
                for (int x = 0; x < 160; x += 4) graphics.DrawLine(thread, x, 0, x, 100);
                for (int y = 0; y < 100; y += 4) graphics.DrawLine(thread, 0, y, 160, y);
                if (pattern % 2 == 0)
                    for (int x = -100; x < 160; x += 20) graphics.DrawLine(thread, x, 0, x + 100, 100);
                image.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }

        public void Dispose() { connection.Dispose(); }
    }



    internal static class Passwords
    {
        public static byte[] Salt()
        {
            byte[] salt = new byte[16];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(salt);
            return salt;
        }
        public static byte[] Hash(string password, byte[] salt)
        {
            using (var derive = new Rfc2898DeriveBytes(password, salt, 100000, HashAlgorithmName.SHA256))
                return derive.GetBytes(32);
        }
        public static bool Verify(string password, byte[] salt, byte[] expected)
        {
            byte[] actual = Hash(password, salt);
            int difference = actual.Length ^ expected.Length;
            for (int i = 0; i < actual.Length && i < expected.Length; i++) difference |= actual[i] ^ expected[i];
            return difference == 0;
        }
    }

    internal sealed class Session
    {
        public long Id { get; private set; }
        public string FullName { get; private set; }
        public string Role { get; private set; }
        /// <summary>Режим сокрытия персональных данных, общий для всех окон текущего сеанса.</summary>
        public bool HidePersonalData { get; set; }
        public bool IsAdmin { get { return Role == "Администратор"; } }
        public bool IsGuest { get { return Id == 0; } }
        public static Session Guest() { return new Session { FullName = "Гость", Role = "Гость" }; }
        public static Session Authenticate(string login, string password)
        {
            using (Database db = new Database())
            using (DataTable table = db.Query("SELECT u.Id, u.FullName, u.PasswordHash, u.PasswordSalt, r.Name AS Role FROM users u JOIN roles r ON r.Id = u.RoleId WHERE u.Login = ? AND u.IsActive = 1", login))
            {
                if (table.Rows.Count != 1) return null;
                DataRow row = table.Rows[0];
                if (!Passwords.Verify(password, (byte[])row["PasswordSalt"], (byte[])row["PasswordHash"])) return null;
                return new Session { Id = Convert.ToInt64(row["Id"]), FullName = Convert.ToString(row["FullName"]), Role = Convert.ToString(row["Role"]) };
            }
        }
    }
}

