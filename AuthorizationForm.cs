using System;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace concept_FabricaStore
{
    public partial class AuthorizationForm : Form
    {
        private sealed class UserItem
        {
            public string Login { get; set; }
            public string FullName { get; set; }
            public override string ToString()
            {
                return string.IsNullOrWhiteSpace(FullName) ? Login : FullName + " (" + Login + ")";
            }
        }

        private const int MaxCaptchaErrors = 3;
        private const int CaptchaLength = 4;
        private const string CaptchaChars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        private readonly Random random = new Random();
        private readonly PictureBox captcha = new PictureBox();
        private readonly Button guest = new Button();
        private readonly ComboBox userBox = new ComboBox();
        private string currentCaptcha;
        private int captchaErrors;
        /// <summary>Капча показывается только после первой неудачной попытки входа.</summary>
        private bool captchaRequired = true;
        private int captchaRowHeight;

        public AuthorizationForm()
        {
            InitializeComponent();
            StartPosition = FormStartPosition.CenterScreen;

            userBox.Bounds = textBox1.Bounds;
            userBox.Font = textBox1.Font;
            userBox.DropDownStyle = ComboBoxStyle.DropDownList;
            userBox.TabIndex = 0;
            textBox1.Visible = false;
            Controls.Add(userBox);

            textBox2.Multiline = textBox3.Multiline = false;
            textBox2.TabIndex = 1;
            textBox3.TabIndex = 2;
            textBox2.UseSystemPasswordChar = true;
            textBox2.MaxLength = 64;
            textBox3.MaxLength = CaptchaLength;
            textBox3.CharacterCasing = CharacterCasing.Upper;
            InputRules.Restrict(textBox3, c => InputRules.IsLatinLetter(c) || char.IsDigit(c));
            label4.Text = "Код";
            captcha.SetBounds(textBox3.Right + 12, textBox3.Top - 8, 160, 50);
            captcha.BorderStyle = BorderStyle.FixedSingle;
            // Картинка рисуется в постоянном размере и растягивается: форма масштабируется под DPI и шрифт системы.
            captcha.SizeMode = PictureBoxSizeMode.StretchImage;
            captcha.Cursor = Cursors.Hand;
            captcha.Click += (s, e) => { GenerateCaptcha(); textBox3.Focus(); };
            new ToolTip().SetToolTip(captcha, "Нажмите, чтобы получить другой код");
            Controls.Add(captcha);
            captchaRowHeight = button1.Top - textBox3.Top;
            int designWidth = textBox2.Width;
            Load += (s, e) =>
            {
                // К моменту загрузки форма уже масштабирована: пересчитываем высоту строки капчи в тех же пропорциях.
                captchaRowHeight = captchaRowHeight * textBox2.Width / designWidth;
                PlaceCaptcha();
                LoadUsers();
            };
            button1.Click += Login;
            button2.Click += (s, e) => Close();
            AcceptButton = button1;
            CancelButton = button2;
            guest.Text = "Войти как гость";
            guest.SetBounds(button2.Left, button2.Bottom + 8, button2.Width, 32);
            guest.Click += (s, e) => OpenStore(Session.Guest());
            Controls.Add(guest);
            ClientSize = new Size(ClientSize.Width, Math.Max(ClientSize.Height, guest.Bottom + 12));
            MenuStrip menu = new MenuStrip();
            ToolStripMenuItem databaseMenu = new ToolStripMenuItem("Подключение к БД");
            databaseMenu.Click += (s, e) =>
            {
                using (ConnectionSettingsForm settings = new ConnectionSettingsForm())
                {
                    if (settings.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        Database.Initialize();
                        LoadUsers();
                        Messages.Success(this, "Подключение к базе данных " + Database.ConnectionTarget + " выполнено.", "Подключение");
                    }
                    catch (Exception error) { Messages.Failure(this, "Ошибка инициализации БД.", error, "Подключение"); }
                }
            };
            menu.Items.Add(databaseMenu);
            foreach (Control control in Controls) control.Top += menu.Height;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + menu.Height);
            Controls.Add(menu);
            MainMenuStrip = menu;
            SetCaptchaVisible(false);
            FormClosed += (s, e) => { if (captcha.Image != null) captcha.Image.Dispose(); };
        }

        /// <summary>Загружает список активных пользователей из БД в выпадающий список.</summary>
        private void LoadUsers()
        {
            try
            {
                userBox.Items.Clear();
                using (Database db = new Database())
                using (DataTable table = db.Query("SELECT Login, FullName FROM users WHERE IsActive = 1 ORDER BY FullName, Login"))
                {
                    foreach (DataRow row in table.Rows)
                    {
                        userBox.Items.Add(new UserItem
                        {
                            Login = Convert.ToString(row["Login"]),
                            FullName = Convert.ToString(row["FullName"])
                        });
                    }
                }
                if (userBox.Items.Count > 0)
                    userBox.SelectedIndex = 0;
            }
            catch (Exception error)
            {
                Messages.Failure(this, "Ошибка загрузки списка пользователей из БД.", error, "Авторизация");
            }
        }

        /// <summary>Показывает или скрывает строку с капчей, сдвигая кнопки, чтобы на форме не оставалось пустого места.</summary>
        private void SetCaptchaVisible(bool visible)
        {
            if (captchaRequired == visible) return;
            captchaRequired = visible;
            label4.Visible = textBox3.Visible = captcha.Visible = visible;
            int shift = visible ? captchaRowHeight : -captchaRowHeight;
            button1.Top += shift;
            button2.Top += shift;
            guest.Top += shift;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + shift);
            if (visible) GenerateCaptcha();
            else { currentCaptcha = null; textBox3.Clear(); }
        }

        /// <summary>После масштабирования формы картинка занимает место от поля кода до правого края поля пароля.</summary>
        private void PlaceCaptcha()
        {
            int gap = textBox3.Height / 3;
            int left = textBox3.Right + gap;
            int width = Math.Max(textBox2.Right - left, 40);
            int height = width * 50 / 160;
            captcha.SetBounds(left, textBox3.Top + (textBox3.Height - height) / 2, width, height);
        }

        private void GenerateCaptcha()
        {
            currentCaptcha = "";
            for (int i = 0; i < CaptchaLength; i++) currentCaptcha += CaptchaChars[random.Next(CaptchaChars.Length)];
            Image old = captcha.Image;
            captcha.Image = DrawCaptcha(currentCaptcha, 160, 50);
            if (old != null) old.Dispose();
            textBox3.Clear();
        }

        /// <summary>Рисует код с искажениями: символы разного размера и наклона, смещены по высоте, перечёркнуты линиями и покрыты шумом.</summary>
        private Bitmap DrawCaptcha(string code, int width, int height)
        {
            Bitmap bitmap = new Bitmap(Math.Max(width, 1), Math.Max(height, 1));
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.Clear(Color.FromArgb(225 + random.Next(30), 225 + random.Next(30), 240));
                for (int i = 0; i < width * height / 25; i++)
                    bitmap.SetPixel(random.Next(width), random.Next(height), RandomColor(100, 200));
                float step = (float)width / (code.Length + 1);
                for (int i = 0; i < code.Length; i++)
                {
                    using (Font font = new Font(i % 2 == 0 ? "Arial" : "Times New Roman", 18 + random.Next(6), FontStyle.Bold))
                    using (Brush brush = new SolidBrush(RandomColor(20, 110)))
                    {
                        GraphicsState state = g.Save();
                        g.TranslateTransform(step * (i + 0.6f), height / 2f + random.Next(-6, 7));
                        g.RotateTransform(random.Next(-30, 31));
                        SizeF size = g.MeasureString(code[i].ToString(), font);
                        g.DrawString(code[i].ToString(), font, brush, -size.Width / 2, -size.Height / 2);
                        g.Restore(state);
                    }
                }
                for (int i = 0; i < 4; i++)
                    using (Pen pen = new Pen(RandomColor(60, 160), 1 + random.Next(2)))
                        g.DrawBezier(pen, 0, random.Next(height), random.Next(width), random.Next(height),
                            random.Next(width), random.Next(height), width, random.Next(height));
            }
            return bitmap;
        }

        private Color RandomColor(int min, int max)
        {
            return Color.FromArgb(random.Next(min, max), random.Next(min, max), random.Next(min, max));
        }

        private void Login(object sender, EventArgs e)
        {
            UserItem selectedUser = userBox.SelectedItem as UserItem;
            if (selectedUser == null || textBox2.Text.Length == 0)
            {
                Messages.Warning(this, "Выберите пользователя и введите пароль.", "Авторизация");
                (selectedUser == null ? (Control)userBox : textBox2).Focus();
                return;
            }
            if (captchaRequired && !CheckCaptcha()) return;
            button1.Enabled = false;
            try
            {
                Session session = Session.Authenticate(selectedUser.Login, textBox2.Text);
                if (session == null)
                {
                    bool firstFailure = !captchaRequired;
                    if (firstFailure) SetCaptchaVisible(true); else GenerateCaptcha();
                    Messages.Warning(this, "Неверный пароль или учетная запись заблокирована." +
                    (firstFailure ? "\nДля следующей попытки введите также код с картинки." : ""), "Авторизация");
                    textBox2.Clear();
                    textBox2.Focus();
                    return;
                }
                OpenStore(session);
            }
            catch (Exception error)
            {
                Messages.Failure(this, "Ошибка чтения данных из БД при входе.", error, "Авторизация");
            }
            finally { button1.Enabled = true; }
        }
        /// Проверяет код с картинки; после трех ошибок подряд вход блокируется на 10 секунд.
        private bool CheckCaptcha()
        {
            if (string.IsNullOrWhiteSpace(textBox3.Text))
            {
                Messages.Warning(this, "Введите код с картинки.", "Авторизация");
                textBox3.Focus();
                return false;
            }
            if (string.Equals(textBox3.Text.Trim(), currentCaptcha, StringComparison.OrdinalIgnoreCase))
            {
                captchaErrors = 0;
                return true;
            }
            captchaErrors++;
            GenerateCaptcha();
            if (captchaErrors >= MaxCaptchaErrors)
            {
                captchaErrors = 0;
                using (Blocking blocking = new Blocking(10)) blocking.ShowDialog(this);
            }
            else Messages.Warning(this, "Неверный код с картинки. Осталось попыток до блокировки: " +
            (MaxCaptchaErrors - captchaErrors) + ".\nНажмите на картинку, чтобы получить другой код.", "Авторизация");
            textBox3.Focus();
            return false;
        }
        private void OpenStore(Session session)
        {
            using (StoreForm form = new StoreForm(session))
            using (InactivityMonitor monitor = new InactivityMonitor())
            {
                bool lockedByTimeout = false;

                monitor.OnTimeout += () =>
                {
                    lockedByTimeout = true;
                    // Закрываем все открытые окна (включая модальные диалоги поверх StoreForm)
                    for (int i = Application.OpenForms.Count - 1; i >= 0; i--)
                    {
                        Form openForm = Application.OpenForms[i];
                        if (openForm != this)
                            openForm.Close();
                    }
                };

                Hide();
                monitor.Start();
                try
                {
                    form.ShowDialog();
                }
                finally
                {
                    monitor.Stop();
                    Show();
                    textBox2.Clear();
                    captchaErrors = 0;
                    SetCaptchaVisible(false);
                    LoadUsers();
                    userBox.Focus();

                    if (lockedByTimeout)
                    {
                        Messages.Warning(this, "Сеанс завершён из-за длительного бездействия. Выполните вход повторно.", "Блокировка системы");
                    }
                }
            }
        }

    }
}
