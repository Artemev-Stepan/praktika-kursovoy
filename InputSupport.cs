using System;
using System.IO;
using System.Media;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using MySql.Data.MySqlClient;

namespace concept_FabricaStore
{
    /// <summary>Ошибка введённых данных: сообщение показывается пользователю как предупреждение.</summary>
    internal sealed class InputException : Exception
    {
        public InputException(string message) : base(message) { }
    }

    /// <summary>Единые сообщения приложения: успех, предупреждение, ошибка, подтверждение.</summary>
    internal static class Messages
    {
        public const string AppTitle = "Магазин тканей";

        public static void Success(IWin32Window owner, string text, string caption = AppTitle)
        {
            MessageBox.Show(owner, text, caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static void Warning(IWin32Window owner, string text, string caption = AppTitle)
        {
            MessageBox.Show(owner, text, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public static void Error(IWin32Window owner, string text, string caption = AppTitle)
        {
            MessageBox.Show(owner, text, caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        public static bool Confirm(IWin32Window owner, string text, string caption)
        {
            return MessageBox.Show(owner, text, caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        /// <summary>Показывает ошибку операции: неверный ввод — предупреждением, сбой БД — ошибкой.</summary>
        public static void Failure(IWin32Window owner, string action, Exception error, string caption)
        {
            if (error is InputException)
            {
                Warning(owner, "Проверьте введённые данные:\n\n" + error.Message, caption);
                return;
            }
            ErrorLog.Write(error);
            Error(owner, action + "\n\n" + DataErrors.Describe(error), caption);
        }
    }

    /// <summary>Журнал ошибок в %LocalAppData%\FabricaStore\errors.log.</summary>
    internal static class ErrorLog
    {
        public static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FabricaStore", "errors.log");

        public static void Write(Exception error)
        {
            System.Diagnostics.Trace.TraceError(Convert.ToString(error));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + error + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Допустимые символы полей ввода и проверки форматов.</summary>
    internal static class InputRules
    {
        public const string PhoneMask = "+7 (000) 000-00-00";

        public static bool IsRussianLetter(char c) { return (c >= 'А' && c <= 'я') || c == 'Ё' || c == 'ё'; }
        public static bool IsLatinLetter(char c) { return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'); }

        /// <summary>ФИО: только русские буквы, пробел, дефис и точка для инициалов.</summary>
        public static bool PersonChar(char c) { return IsRussianLetter(c) || c == ' ' || c == '-' || c == '.'; }

        /// <summary>Логин: латинские буквы, цифры, «_», «.», «-».</summary>
        public static bool LoginChar(char c) { return IsLatinLetter(c) || char.IsDigit(c) || c == '_' || c == '.' || c == '-'; }

        /// <summary>Цвет: буквы, пробел и дефис.</summary>
        public static bool ColorChar(char c) { return IsRussianLetter(c) || IsLatinLetter(c) || c == ' ' || c == '-'; }

        /// <summary>Названия справочников и покупатель: буквы, цифры, пробел, дефис, точка.</summary>
        public static bool TitleChar(char c) { return IsRussianLetter(c) || IsLatinLetter(c) || char.IsDigit(c) || c == ' ' || c == '-' || c == '.'; }

        public static bool All(string text, Func<char, bool> allowed)
        {
            foreach (char c in text) if (!allowed(c)) return false;
            return true;
        }

        /// <summary>Делает заглавной первую букву каждого слова; остальные символы не меняет.</summary>
        public static string CapitalizeWords(string value)
        {
            if (string.IsNullOrEmpty(value)) return value ?? "";
            char[] chars = value.ToCharArray();
            bool wordStart = true;
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (wordStart && char.IsLetter(c))
                {
                    chars[i] = char.ToUpperInvariant(c);
                    wordStart = false;
                }
                else if (c == ' ' || c == '-' || c == '.') wordStart = true;
                else if (!char.IsWhiteSpace(c)) wordStart = false;
            }
            return new string(chars);
        }

        /// <summary>Автоматически делает первые буквы слов заглавными при вводе и вставке текста.</summary>
        public static void AutoCapitalize(Control box)
        {
            if (box == null) return;
            string initial = CapitalizeWords(box.Text);
            if (initial != box.Text) box.Text = initial;

            bool formatting = false;
            box.TextChanged += (s, e) =>
            {
                if (formatting) return;
                string text = box.Text;
                string formatted = CapitalizeWords(text);
                if (formatted == text) return;

                TextBox textBox = box as TextBox;
                ComboBox combo = box as ComboBox;
                int start = textBox != null ? textBox.SelectionStart : combo != null ? combo.SelectionStart : 0;
                int length = textBox != null ? textBox.SelectionLength : combo != null ? combo.SelectionLength : 0;
                formatting = true;
                try
                {
                    box.Text = formatted;
                    int caret = Math.Min(start, box.Text.Length);
                    int selection = Math.Min(length, box.Text.Length - caret);
                    if (textBox != null) { textBox.SelectionStart = caret; textBox.SelectionLength = selection; }
                    else if (combo != null) { combo.SelectionStart = caret; combo.SelectionLength = selection; }
                }
                finally { formatting = false; }
            };
        }

        /// <summary>Запрещает ввод с клавиатуры символов, не прошедших проверку.</summary>
        public static void Restrict(Control box, Func<char, bool> allowed)
        {
            box.KeyPress += (s, e) =>
            {
                if (char.IsControl(e.KeyChar) || allowed(e.KeyChar)) return;
                e.Handled = true;
                SystemSounds.Beep.Play();
            };
        }

        public static bool IsEmail(string value)
        {
            return Regex.IsMatch(value, @"^[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}$");
        }

        public static string Digits(string value)
        {
            StringBuilder digits = new StringBuilder();
            foreach (char c in value ?? "") if (char.IsDigit(c)) digits.Append(c);
            return digits.ToString();
        }

        /// <summary>Десять цифр номера без кода страны: «+7 (900) 100-00-01» → «9001000001».</summary>
        public static string PhoneDigits(string stored)
        {
            string digits = Digits(stored);
            if (digits.Length == 11 && (digits[0] == '7' || digits[0] == '8')) digits = digits.Substring(1);
            return digits.Length == 10 ? digits : "";
        }

        public static string FormatPhone(string tenDigits)
        {
            return string.Format("+7 ({0}) {1}-{2}-{3}", tenDigits.Substring(0, 3), tenDigits.Substring(3, 3),
                tenDigits.Substring(6, 2), tenDigits.Substring(8, 2));
        }

        /// <summary>Поле телефона с маской «+7 (000) 000-00-00».</summary>
        public static MaskedTextBox PhoneBox(string stored)
        {
            MaskedTextBox box = new MaskedTextBox
            {
                Mask = PhoneMask,
                TextMaskFormat = MaskFormat.ExcludePromptAndLiterals,
                CutCopyMaskFormat = MaskFormat.IncludeLiterals,
                PromptChar = '_',
                HidePromptOnLeave = false,
                BeepOnError = true
            };
            string digits = PhoneDigits(stored);
            if (digits.Length == 10) box.Text = digits;
            return box;
        }

        /// <summary>Сообщение об ошибке номера или null; пустой номер допустим, если поле необязательное.</summary>
        public static string PhoneError(MaskedTextBox box, bool required)
        {
            string digits = Digits(box.Text);
            if (digits.Length == 0) return required ? "Введите номер телефона." : null;
            return digits.Length == 10 ? null : "Номер телефона введён не полностью: нужно 10 цифр после +7.";
        }

        public static string PhoneValue(MaskedTextBox box)
        {
            string digits = Digits(box.Text);
            return digits.Length == 10 ? FormatPhone(digits) : "";
        }
    }

    internal static class DataErrors
    {
        public static string Describe(Exception error)
        {
            MySqlException mysql = error as MySqlException;
            if (mysql == null) return error.Message;
            switch (mysql.Number)
            {
                case 0:
                case 1042:
                case 2002:
                case 2003:
                case 2013:
                    return "Нет соединения с сервером MySQL. Проверьте, что сервер запущен, и настройки подключения.";
                case 1045:
                    return "Сервер MySQL отклонил логин или пароль подключения.";
                case 1062:
                    return "Такая запись уже существует. Проверьте уникальные поля (логин, название поставщика).";
                case 1451:
                    return "Нельзя удалить запись: на неё ссылаются другие таблицы.";
                case 1452:
                    return "Связанная запись не найдена. Обновите список и повторите попытку.";
                case 1406:
                    return "Значение слишком длинное для выбранного поля.";
                case 3819:
                    return "Значение не соответствует ограничению базы данных.";
                default:
                    return "Ошибка базы данных (" + mysql.Number + "): " + mysql.Message;
            }
        }
    }
}
