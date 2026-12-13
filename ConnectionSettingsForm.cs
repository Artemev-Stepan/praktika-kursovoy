using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using MySql.Data.MySqlClient;

namespace concept_FabricaStore
{
    internal sealed class ConnectionSettingsForm : Form
    {
        private readonly TextBox server = new TextBox();
        private readonly NumericUpDown port = new NumericUpDown { Minimum = 1, Maximum = 65535 };
        private readonly TextBox database = new TextBox();
        private readonly TextBox user = new TextBox();
        private readonly TextBox password = new TextBox { UseSystemPasswordChar = true };
        private readonly MySqlConnectionStringBuilder settings;

        public ConnectionSettingsForm()
        {
            Text = "Подключение к MySQL";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 340);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;

            try { settings = new MySqlConnectionStringBuilder(Database.CurrentConnectionString); }
            catch { settings = new MySqlConnectionStringBuilder("Server=localhost;Port=3306;Database=fabrica_store;User ID=root;Password=;"); }

            server.Text = settings.Server;
            port.Value = Math.Max(1m, Math.Min(65535m, settings.Port));
            database.Text = settings.Database;
            user.Text = settings.UserID;
            password.Text = settings.Password;

            AddField("Сервер", server, 16, 0);
            AddField("Порт", port, 54, 1);
            AddField("База данных", database, 92, 2);
            AddField("Пользователь", user, 130, 3);
            AddField("Пароль", password, 168, 4);

            CheckBox show = new CheckBox { Text = "Показать пароль", AutoSize = true, Location = new Point(150, 206), TabIndex = 5 };
            show.CheckedChanged += (s, e) => password.UseSystemPasswordChar = !show.Checked;

            Label hint = new Label
            {
                Text = "Сохраняется только для текущего пользователя Windows.\nПароль защищён средствами Windows. Проверка не создаёт базу.",
                Location = new Point(16, 238),
                Size = new Size(528, 40)
            };

            Button test = new Button { Text = "Проверить", Location = new Point(16, 292), Size = new Size(115, 32), TabIndex = 6 };
            Button importDump = new Button { Text = "Импорт БД", Location = new Point(139, 292), Size = new Size(115, 32), TabIndex = 7 };
            Button save = new Button { Text = "Сохранить", Location = new Point(306, 292), Size = new Size(115, 32), TabIndex = 8 };
            Button cancel = new Button { Text = "Отмена", Location = new Point(429, 292), Size = new Size(115, 32), DialogResult = DialogResult.Cancel, TabIndex = 9 };

            test.Click += (s, e) => RunAction(false);
            importDump.Click += (s, e) => ImportDump();
            save.Click += (s, e) => RunAction(true);

            Controls.AddRange(new Control[] { show, hint, test, importDump, save, cancel });
            AcceptButton = save;
            CancelButton = cancel;
        }

        private void AddField(string title, Control field, int top, int tabIndex)
        {
            Controls.Add(new Label { Text = title, AutoSize = true, Location = new Point(16, top + 4) });
            field.SetBounds(150, top, 394, 26);
            field.TabIndex = tabIndex;
            Controls.Add(field);
        }

        private void RunAction(bool save)
        {
            UseWaitCursor = true;
            try
            {
                if (string.IsNullOrWhiteSpace(server.Text) || string.IsNullOrWhiteSpace(user.Text))
                    throw new ArgumentException("Заполните сервер и пользователя.");

                settings.Server = server.Text.Trim();
                settings.Port = (uint)port.Value;
                settings.Database = database.Text.Trim();
                settings.UserID = user.Text.Trim();
                settings.Password = password.Text;

                Database.TestConnectionString(settings.ConnectionString);
                if (save)
                {
                    Database.SaveConnectionString(settings.ConnectionString);
                    DialogResult = DialogResult.OK;
                    Close();
                }
                else
                {
                    MessageBox.Show(this, "Вход на сервер MySQL выполнен успешно.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception error)
            {
                MessageBox.Show(this, "Не удалось проверить или сохранить подключение.\n" + error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                UseWaitCursor = false;
            }
        }

        private void ImportDump()
        {
            if (string.IsNullOrWhiteSpace(server.Text) || string.IsNullOrWhiteSpace(user.Text))
            {
                MessageBox.Show(this, "Сначала заполните поля «Сервер» и «Пользователь».", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using (var dialog = new OpenFileDialog
            {
                Title = "Выберите SQL-дамп базы данных",
                Filter = "SQL файлы (*.sql)|*.sql|Все файлы (*.*)|*.*"
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;

                UseWaitCursor = true;
                try
                {
                    string sqlScript = File.ReadAllText(dialog.FileName, Encoding.UTF8);
                    string dumpFolder = Path.GetDirectoryName(dialog.FileName);

                    string targetDb = database.Text.Trim();
                    if (!string.IsNullOrEmpty(targetDb))
                    {
                        sqlScript = Regex.Replace(sqlScript, @"CREATE DATABASE IF NOT EXISTS `[^`]+`", $"CREATE DATABASE IF NOT EXISTS `{targetDb}`", RegexOptions.IgnoreCase);
                        sqlScript = Regex.Replace(sqlScript, @"USE `[^`]+`;", $"USE `{targetDb}`;", RegexOptions.IgnoreCase);
                    }

                    var importBuilder = new MySqlConnectionStringBuilder
                    {
                        Server = server.Text.Trim(),
                        Port = (uint)port.Value,
                        UserID = user.Text.Trim(),
                        Password = password.Text,
                        AllowUserVariables = true,
                        AllowLoadLocalInfile = true,
                        CharacterSet = "utf8mb4",
                        ConnectionTimeout = 30
                    };

                    using (var conn = new MySqlConnection(importBuilder.ConnectionString))
                    {
                        conn.Open();

                        try
                        {
                            using (var cmd = new MySqlCommand("SET GLOBAL local_infile = 1;", conn))
                                cmd.ExecuteNonQuery();
                        }
                        catch { }

                        // Разделяем скрипт на отдельные SQL-команды, не ломая строковые литералы ';'
                        var statements = Regex.Split(sqlScript, @";(?=(?:[^']*'[^']*')*[^']*$)");
                        int count = 0;

                        foreach (string rawStatement in statements)
                        {
                            string sql = rawStatement.Trim();
                            if (string.IsNullOrEmpty(sql))
                                continue;

                            // Удаляем однострочные комментарии в начале блока
                            sql = Regex.Replace(sql, @"^\s*--.*$", "", RegexOptions.Multiline).Trim();
                            if (string.IsNullOrEmpty(sql))
                                continue;

                            // Если команда — загрузка CSV, обрабатываем через MySqlBulkLoader
                            var csvMatch = Regex.Match(
                                sql,
                                @"LOAD\s+DATA\s+LOCAL\s+INFILE\s+'([^']+)'\s+INTO\s+TABLE\s+`?(\w+)`?[\s\S]*?FIELDS\s+TERMINATED\s+BY\s+'([^']+)'[\s\S]*?IGNORE\s+(\d+)\s+LINES\s*\(([^)]+)\)",
                                RegexOptions.IgnoreCase
                            );

                            if (csvMatch.Success)
                            {
                                string fileName = csvMatch.Groups[1].Value;
                                string fullCsvPath = Path.IsPathRooted(fileName) ? fileName : Path.Combine(dumpFolder, fileName);

                                if (!File.Exists(fullCsvPath))
                                    throw new FileNotFoundException($"Не найден CSV-файл для импорта: {fullCsvPath}");

                                var bulk = new MySqlBulkLoader(conn)
                                {
                                    Local = true,
                                    FileName = fullCsvPath,
                                    TableName = csvMatch.Groups[2].Value,
                                    FieldTerminator = csvMatch.Groups[3].Value,
                                    FieldQuotationCharacter = '"',
                                    FieldQuotationOptional = true,
                                    LineTerminator = "\r\n",
                                    NumberOfLinesToSkip = int.Parse(csvMatch.Groups[4].Value),
                                    CharacterSet = "utf8mb4"
                                };

                                foreach (string col in csvMatch.Groups[5].Value.Split(','))
                                    bulk.Columns.Add(col.Trim());

                                bulk.Load();
                                count++;
                            }

                            else
                            {
                                using (var cmd = new MySqlCommand(sql, conn) { CommandTimeout = 60 })
                                {
                                    cmd.ExecuteNonQuery();
                                    count++;
                                }
                            }
                        }
                        byte[] salt = Passwords.Salt();
                        byte[] hash = Passwords.Hash("admin123", salt);
                        using (var upd = new MySqlCommand("UPDATE users SET PasswordHash = @h, PasswordSalt = @s, IsActive = 1 WHERE Login = 'admin'", conn))
                        {
                            upd.Parameters.AddWithValue("@h", hash);
                            upd.Parameters.AddWithValue("@s", salt);
                            upd.ExecuteNonQuery();
                        }
                        MessageBox.Show(
                            this,
                            $"База данных успешно создана и заполнена! Выполнено операций: {count}.\n\nДанные для входа:\nЛогин: admin\nПароль: admin123",
                            "Импорт завершён",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information
                        );
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        this,
                        "Ошибка при импорте дампа:\n" + (ex.InnerException?.Message ?? ex.Message),
                        Text,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                }
                finally
                {
                    UseWaitCursor = false;
                }
            }
        }
    }
}
