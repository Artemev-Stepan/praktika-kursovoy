using System;
using System.Text;

namespace concept_FabricaStore
{
    /// <summary>
    /// Скрытие персональных данных в интерфейсе. Исходные значения в базе не изменяются:
    /// маскируются только отображаемые строки, поэтому поиск, фильтры и сортировка
    /// продолжают работать с реальными данными.
    /// </summary>
    internal static class Privacy
    {
        /// <summary>Маскирует значение персонального столбца по его названию.</summary>
        public static string Mask(string column, string value)
        {
            switch (column)
            {
                case "ФИО":
                case "Покупатель":
                case "Сотрудник":
                    return MaskName(value);
                case "Телефон":
                    return MaskPhone(value);
                case "Email":
                    return MaskEmail(value);
                default:
                    return value;
            }
        }

        /// <summary>ФИО и имена: «Артемьев Степан» → «А*** С***».</summary>
        public static string MaskName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value ?? "";
            string[] words = value.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
                if (words[i].Length > 1) words[i] = words[i].Substring(0, 1) + "***";
            return string.Join(" ", words);
        }

        /// <summary>Телефон: остаются код страны и две последние цифры, остальное скрывается.</summary>
        public static string MaskPhone(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value ?? "";
            int digits = 0;
            foreach (char c in value) if (char.IsDigit(c)) digits++;
            if (digits == 0) return value;
            if (digits <= 2) return new string('*', digits);

            StringBuilder result = new StringBuilder(value.Length);
            int index = 0;
            foreach (char c in value)
            {
                if (!char.IsDigit(c)) { result.Append(c); continue; }
                // Первая цифра (код страны) и последние две остаются видимыми.
                result.Append(index == 0 || index >= digits - 2 ? c : '*');
                index++;
            }
            return result.ToString();
        }

        /// <summary>Email: «supplier1@example.ru» → «s***@example.ru».</summary>
        public static string MaskEmail(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value ?? "";
            string text = value.Trim();
            int at = text.IndexOf('@');
            if (at <= 0) return MaskName(text);
            string local = text.Substring(0, at);
            string masked = local.Length <= 1 ? "*" : local.Substring(0, 1) + "***";
            return masked + text.Substring(at);
        }
    }
}
