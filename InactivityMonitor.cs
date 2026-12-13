using System;
using System.Configuration;
using System.Windows.Forms;

namespace concept_FabricaStore
{
    internal sealed class InactivityMonitor : IMessageFilter, IDisposable
    {
        private readonly Timer timer;
        private readonly int timeoutSeconds;
        private DateTime lastActivity;
        private bool isRunning;

        public event Action OnTimeout;

        public InactivityMonitor()
        {
            timeoutSeconds = ReadTimeoutFromConfig();
            timer = new Timer { Interval = 1000 }; // Проверка каждую секунду
            timer.Tick += Timer_Tick;
        }

        /// <summary>Читает настройку времени бездействия из App.config (по умолчанию 30 сек).</summary>
        private static int ReadTimeoutFromConfig()
        {
            string raw = ConfigurationManager.AppSettings["InactivityTimeoutSeconds"];
            int seconds;
            if (int.TryParse(raw, out seconds) && seconds > 0)
                return seconds;
            return 30;
        }

        public void Start()
        {
            if (isRunning) return;
            lastActivity = DateTime.UtcNow;
            Application.AddMessageFilter(this);
            timer.Start();
            isRunning = true;
        }

        public void Stop()
        {
            if (!isRunning) return;
            timer.Stop();
            Application.RemoveMessageFilter(this);
            isRunning = false;
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            if ((DateTime.UtcNow - lastActivity).TotalSeconds >= timeoutSeconds)
            {
                Stop();
                if (OnTimeout != null) OnTimeout();
            }
        }

        public bool PreFilterMessage(ref Message m)
        {
            // Коды сообщений Windows: движение мыши, клики, колесо, нажатия клавиш
            const int WM_MOUSEMOVE = 0x0200;
            const int WM_LBUTTONDOWN = 0x0201;
            const int WM_RBUTTONDOWN = 0x0204;
            const int WM_MBUTTONDOWN = 0x0207;
            const int WM_MOUSEWHEEL = 0x020A;
            const int WM_KEYDOWN = 0x0100;
            const int WM_SYSKEYDOWN = 0x0104;

            if (m.Msg == WM_MOUSEMOVE || m.Msg == WM_LBUTTONDOWN ||
                m.Msg == WM_RBUTTONDOWN || m.Msg == WM_MBUTTONDOWN ||
                m.Msg == WM_MOUSEWHEEL || m.Msg == WM_KEYDOWN || m.Msg == WM_SYSKEYDOWN)
            {
                lastActivity = DateTime.UtcNow;
            }
            return false; // Пропускаем сообщение дальше к контролам
        }

        public void Dispose()
        {
            Stop();
            timer.Dispose();
        }
    }
}
