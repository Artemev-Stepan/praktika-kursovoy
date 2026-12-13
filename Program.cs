using System;
using System.Windows.Forms;

namespace concept_FabricaStore
{
    static class Program
    {
        /// <summary>
        /// Главная точка входа для приложения.
        /// </summary>
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Непредвиденные ошибки не закрывают приложение молча: пользователь получает сообщение, ошибка пишется в журнал.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => ReportCrash(e.Exception, false);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ReportCrash(e.ExceptionObject as Exception, true);
            while (true)
            {
                try { Database.Initialize(); break; }
                catch (Exception error)

                {
                    ErrorLog.Write(error);
                    MessageBox.Show("Не удалось запустить приложение.\n" + DataErrors.Describe(error) +
                        "\nУкажите подключение в следующем окне или нажмите «Отмена» для выхода.",
                        "Ошибка запуска", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    using (ConnectionSettingsForm settings = new ConnectionSettingsForm())
                        if (settings.ShowDialog() != DialogResult.OK) return;
                }
            }
            Application.Run(new AuthorizationForm());
        }

        private static void ReportCrash(Exception error, bool fatal)
        {
            if (error == null) return;
            ErrorLog.Write(error);
            MessageBox.Show("Ошибка в работе приложения:\n" + DataErrors.Describe(error) +
                (fatal ? "\n\nПриложение будет закрыто." : "\n\nМожно продолжить работу.") +
                "\nПодробности записаны в журнал:\n" + ErrorLog.FilePath,
                Messages.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
